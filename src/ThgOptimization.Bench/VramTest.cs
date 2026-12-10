using System.Diagnostics;
using System.Runtime.InteropServices;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace ThgOptimization;

/// <summary>
/// Teste da memória de vídeo (como o OCCT VRAM): enche a maior parte da VRAM com blocos de 128 MB, grava em cada um um padrão
/// que depende do endereço e da passada, e só depois de gravar todos volta a conferir cada bloco num compute shader. Um bit trocado
/// vira erro contado na GPU e lido de volta. O padrão muda a cada passada (e se inverte) para pegar bits presos em 0 e em 1.
/// Valida overclock e undervolt da memória da placa. Roda no processo separado: um TDR derruba só ele.
/// </summary>
public sealed class VramTest
{
    public const int ChunkMb = 128;
    private const int Threads = 256, Groups = 4096;

    public string AdapterName { get; init; } = "";
    /// <summary>Quanto da VRAM dedicada tentar usar (10 a 90%). O que o driver recusar fica de fora, sem erro.</summary>
    public int Percent { get; init; } = 70;
    public TimeSpan Duration { get; init; } = TimeSpan.FromMinutes(5);

    public string AdapterUsed { get; private set; } = "";
    public double TestedGb { get; private set; }
    public long Errors => Interlocked.Read(ref _errors);
    public int Passes { get; private set; }
    public double Progress { get; private set; }
    private long _errors;

    [StructLayout(LayoutKind.Sequential)]
    private struct Params { public uint Count, Seed, Invert, Pad; }

    private const string Hlsl = @"
cbuffer P : register(b0) { uint Count; uint Seed; uint Invert; uint Pad; };
RWStructuredBuffer<uint> Buf : register(u0);
RWStructuredBuffer<uint> Err : register(u1);
uint Hash(uint x) { x ^= x >> 16; x *= 0x7feb352d; x ^= x >> 15; x *= 0x846ca68b; x ^= x >> 16; return x; }
uint Want(uint i) { uint v = Hash(i * 2654435761u ^ Seed); return Invert != 0 ? ~v : v; }
[numthreads(256, 1, 1)]
void Fill(uint3 id : SV_DispatchThreadID) { for (uint i = id.x; i < Count; i += 256 * 4096) Buf[i] = Want(i); }
[numthreads(256, 1, 1)]
void Check(uint3 id : SV_DispatchThreadID)
{
    uint bad = 0;
    for (uint i = id.x; i < Count; i += 256 * 4096) if (Buf[i] != Want(i)) bad++;
    if (bad > 0) InterlockedAdd(Err[0], bad);
}";

    public void Run(CancellationToken ct, Action? onStatus = null)
    {
        var disposables = new List<IDisposable>();
        T Keep<T>(T d) where T : IDisposable { disposables.Add(d); return d; }
        try
        {
            var factory = Keep(DXGI.CreateDXGIFactory1<IDXGIFactory1>());
            var candidates = new List<IDXGIAdapter1>();
            for (uint i = 0; factory.EnumAdapters1(i, out var a).Success; i++)
            {
                Keep(a);
                if ((a.Description1.Flags & AdapterFlags.Software) == 0) candidates.Add(a);
            }
            var adapter = candidates.FirstOrDefault(a => AdapterName.Length > 0 && a.Description1.Description.Contains(AdapterName, StringComparison.OrdinalIgnoreCase))
                          ?? candidates.OrderByDescending(a => a.Description1.DedicatedVideoMemory).FirstOrDefault()
                          ?? throw new InvalidOperationException("Nenhuma GPU compatível com Direct3D 11.");
            AdapterUsed = adapter.Description1.Description;
            ulong dedicated = (ulong)adapter.Description1.DedicatedVideoMemory;
            if (dedicated < 512UL << 20) throw new InvalidOperationException("A placa tem menos de 512 MB de memória dedicada: não há o que testar.");

            D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.None,
                                    new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
                                    out ID3D11Device device, out ID3D11DeviceContext ctx).CheckError();
            Keep(device); Keep(ctx);

            var fill = Keep(device.CreateComputeShader(Compiler.Compile(Hlsl, "Fill", "vram.hlsl", "cs_5_0", ShaderFlags.OptimizationLevel3).Span));
            var check = Keep(device.CreateComputeShader(Compiler.Compile(Hlsl, "Check", "vram.hlsl", "cs_5_0", ShaderFlags.OptimizationLevel3).Span));
            var cb = Keep(device.CreateBuffer((uint)Marshal.SizeOf<Params>(), BindFlags.ConstantBuffer, ResourceUsage.Dynamic, CpuAccessFlags.Write));

            var errBuf = Keep(device.CreateBuffer(new BufferDescription(4, BindFlags.UnorderedAccess, ResourceUsage.Default, CpuAccessFlags.None,
                                                                        ResourceOptionFlags.BufferStructured, 4)));
            var errUav = Keep(device.CreateUnorderedAccessView(errBuf, new UnorderedAccessViewDescription(errBuf, Format.Unknown, 0, 1)));
            var staging = Keep(device.CreateBuffer(new BufferDescription(4, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read)));

            // Blocos de 128 MB até a porcentagem pedida. O driver pode recusar antes (memória já em uso): fica o que couber.
            uint count = (uint)(ChunkMb * 1024 * 1024 / 4);
            ulong target = dedicated * (ulong)Math.Clamp(Percent, 10, 90) / 100;
            var chunks = new List<ID3D11UnorderedAccessView>();
            string? refused = null;
            while ((ulong)(chunks.Count + 1) * ((ulong)ChunkMb << 20) <= target && !ct.IsCancellationRequested)
            {
                try
                {
                    var buf = Keep(device.CreateBuffer(new BufferDescription(count * 4, BindFlags.UnorderedAccess, ResourceUsage.Default, CpuAccessFlags.None,
                                                                             ResourceOptionFlags.BufferStructured, 4)));
                    chunks.Add(Keep(device.CreateUnorderedAccessView(buf, new UnorderedAccessViewDescription(buf, Format.Unknown, 0, count))));
                }
                catch (Exception ex) when (ex is SharpGen.Runtime.SharpGenException or OutOfMemoryException) { refused = ex.Message; break; }
            }
            if (chunks.Count == 0) throw new InvalidOperationException("O driver não liberou memória de vídeo para o teste" + (refused != null ? $" ({refused})." : "."));
            TestedGb = chunks.Count * (double)ChunkMb / 1024;

            void SetParams(uint seed, bool invert)
            {
                var map = ctx.Map(cb, MapMode.WriteDiscard);
                Marshal.StructureToPtr(new Params { Count = count, Seed = seed, Invert = invert ? 1u : 0u }, map.DataPointer, false);
                ctx.Unmap(cb);
            }

            var sw = Stopwatch.StartNew();
            ctx.CSSetConstantBuffer(0, cb);
            while (!ct.IsCancellationRequested && sw.Elapsed < Duration)
            {
                bool invert = (Passes & 1) == 1;
                ctx.CSSetShader(fill);
                for (int c = 0; c < chunks.Count && !ct.IsCancellationRequested; c++)
                {
                    SetParams(Seed(Passes, c), invert);
                    ctx.CSSetUnorderedAccessView(0, chunks[c]);
                    ctx.Dispatch(Groups, 1, 1);
                }
                ctx.ClearUnorderedAccessView(errUav, new Vortice.Mathematics.Int4(0, 0, 0, 0));
                ctx.CSSetShader(check);
                ctx.CSSetUnorderedAccessView(1, errUav);
                for (int c = 0; c < chunks.Count && !ct.IsCancellationRequested; c++)
                {
                    SetParams(Seed(Passes, c), invert);
                    ctx.CSSetUnorderedAccessView(0, chunks[c]);
                    ctx.Dispatch(Groups, 1, 1);
                }
                ctx.CopyResource(staging, errBuf);
                var read = ctx.Map(staging, MapMode.Read); // espera a GPU terminar a passada
                uint bad = (uint)Marshal.ReadInt32(read.DataPointer);
                ctx.Unmap(staging);
                if (device.DeviceRemovedReason.Failure)
                    throw new InvalidOperationException($"o driver de vídeo reiniciou durante o teste ({device.DeviceRemovedReason.Description}).");
                Interlocked.Add(ref _errors, bad);
                Passes++;
                Progress = Math.Min(1, sw.Elapsed / Duration);
                onStatus?.Invoke();
            }
        }
        finally
        {
            for (int i = disposables.Count - 1; i >= 0; i--)
                try { disposables[i].Dispose(); } catch { }
        }
    }

    private static uint Seed(int pass, int chunk) => (uint)(pass * 7919 + chunk * 104729 + 0x5A17);
}
