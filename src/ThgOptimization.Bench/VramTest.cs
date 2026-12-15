using System.Diagnostics;
using System.Globalization;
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
    public double ReservedGb { get; private set; }
    public double VerifiedGb { get; private set; }
    public double TestedGb { get; private set; }
    public long Errors => Interlocked.Read(ref _errors);
    public int Passes { get; private set; }
    public double Progress { get; private set; }
    public bool Cancelled { get; private set; }
    private long _errors;

    internal interface IVramPassOps
    {
        void BeginFill();
        void FillChunk(int chunkIndex, uint seed, bool invert);
        void BeginCheck();
        void CheckChunk(int chunkIndex, uint seed, bool invert);
        uint EndPassAndReadErrors();
    }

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
            var candidates = new List<(IDXGIAdapter1 Adapter, GpuAdapterCandidate Candidate)>();
            for (uint i = 0; factory.EnumAdapters1(i, out var a).Success; i++)
            {
                Keep(a);
                var d = a.Description1;
                candidates.Add((a, new GpuAdapterCandidate(d.Description, (ulong)d.DedicatedVideoMemory,
                    (d.Flags & AdapterFlags.Software) != 0, i.ToString(CultureInfo.InvariantCulture))));
            }
            var selection = GpuAdapterSelector.Select(candidates.Select(c => c.Candidate), AdapterName);
            if (!selection.Succeeded)
                throw new InvalidOperationException(selection.Error ?? GpuAdapterSelector.MissingGpuMessage);
            var adapter = candidates[selection.Index].Adapter;
            AdapterUsed = selection.Adapter!.Name;
            ulong dedicated = selection.Adapter!.DedicatedVideoMemory;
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
            ReservedGb = chunks.Count * (double)ChunkMb / 1024;
            TestedGb = ReservedGb;

            void SetParams(uint seed, bool invert)
            {
                var map = ctx.Map(cb, MapMode.WriteDiscard);
                Marshal.StructureToPtr(new Params { Count = count, Seed = seed, Invert = invert ? 1u : 0u }, map.DataPointer, false);
                ctx.Unmap(cb);
            }

            ctx.CSSetConstantBuffer(0, cb);
            var ops = new D3D11PassOps(device, ctx, fill, check, errUav, errBuf, staging, chunks, SetParams);
            RunPassLoop(chunks.Count, ops, ct, onStatus);
        }
        finally
        {
            for (int i = disposables.Count - 1; i >= 0; i--)
                try { disposables[i].Dispose(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
        }
    }

    internal void RunPassLoop(int chunkCount, IVramPassOps ops, CancellationToken ct, Action? onStatus = null, TimeProvider? timeProvider = null)
    {
        if (chunkCount <= 0) throw new ArgumentOutOfRangeException(nameof(chunkCount));
        if (ReservedGb <= 0)
        {
            ReservedGb = chunkCount * (double)ChunkMb / 1024;
            TestedGb = ReservedGb;
        }
        var time = timeProvider ?? TimeProvider.System;
        long startTicks = time.GetTimestamp();
        while (!ct.IsCancellationRequested && time.GetElapsedTime(startTicks) < Duration)
        {
            bool invert = (Passes & 1) == 1;
            ops.BeginFill();
            for (int c = 0; c < chunkCount; c++)
            {
                if (ct.IsCancellationRequested) { Cancelled = true; return; }
                ops.FillChunk(c, Seed(Passes, c), invert);
            }
            if (ct.IsCancellationRequested) { Cancelled = true; return; }

            ops.BeginCheck();
            int checkedChunks = 0;
            for (int c = 0; c < chunkCount; c++)
            {
                if (ct.IsCancellationRequested) { Cancelled = true; break; }
                ops.CheckChunk(c, Seed(Passes, c), invert);
                if (ct.IsCancellationRequested) { Cancelled = true; break; }
                checkedChunks++;
            }
            if (checkedChunks > 0)
            {
                uint bad = ops.EndPassAndReadErrors();
                Interlocked.Add(ref _errors, bad);
                double verified = checkedChunks * (double)ChunkMb / 1024;
                if (verified > VerifiedGb) VerifiedGb = verified;
            }
            if (Cancelled || ct.IsCancellationRequested || checkedChunks < chunkCount)
            {
                Cancelled = true;
                onStatus?.Invoke();
                return;
            }
            Passes++;
            var elapsed = time.GetElapsedTime(startTicks);
            Progress = Duration > TimeSpan.Zero ? Math.Min(1, elapsed / Duration) : 1;
            onStatus?.Invoke();
        }
        if (ct.IsCancellationRequested) Cancelled = true;
    }

    private sealed class D3D11PassOps : IVramPassOps
    {
        private readonly ID3D11Device _device;
        private readonly ID3D11DeviceContext _ctx;
        private readonly ID3D11ComputeShader _fill, _check;
        private readonly ID3D11UnorderedAccessView _errUav;
        private readonly ID3D11Buffer _errBuf, _staging;
        private readonly List<ID3D11UnorderedAccessView> _chunks;
        private readonly Action<uint, bool> _setParams;

        public D3D11PassOps(
            ID3D11Device device,
            ID3D11DeviceContext ctx,
            ID3D11ComputeShader fill,
            ID3D11ComputeShader check,
            ID3D11UnorderedAccessView errUav,
            ID3D11Buffer errBuf,
            ID3D11Buffer staging,
            List<ID3D11UnorderedAccessView> chunks,
            Action<uint, bool> setParams)
        {
            _device = device; _ctx = ctx; _fill = fill; _check = check;
            _errUav = errUav; _errBuf = errBuf; _staging = staging;
            _chunks = chunks; _setParams = setParams;
        }

        public void BeginFill() => _ctx.CSSetShader(_fill);

        public void FillChunk(int chunkIndex, uint seed, bool invert)
        {
            _setParams(seed, invert);
            _ctx.CSSetUnorderedAccessView(0, _chunks[chunkIndex]);
            _ctx.Dispatch(Groups, 1, 1);
        }

        public void BeginCheck()
        {
            _ctx.ClearUnorderedAccessView(_errUav, new Vortice.Mathematics.Int4(0, 0, 0, 0));
            _ctx.CSSetShader(_check);
            _ctx.CSSetUnorderedAccessView(1, _errUav);
        }

        public void CheckChunk(int chunkIndex, uint seed, bool invert)
        {
            _setParams(seed, invert);
            _ctx.CSSetUnorderedAccessView(0, _chunks[chunkIndex]);
            _ctx.Dispatch(Groups, 1, 1);
        }

        public uint EndPassAndReadErrors()
        {
            _ctx.CopyResource(_staging, _errBuf);
            var read = _ctx.Map(_staging, MapMode.Read); // espera a GPU terminar a passada
            uint bad = (uint)Marshal.ReadInt32(read.DataPointer);
            _ctx.Unmap(_staging);
            if (_device.DeviceRemovedReason.Failure)
                throw new InvalidOperationException($"o driver de vídeo reiniciou durante o teste ({_device.DeviceRemovedReason.Description}).");
            return bad;
        }
    }

    private static uint Seed(int pass, int chunk) => (uint)(pass * 7919 + chunk * 104729 + 0x5A17);
}
