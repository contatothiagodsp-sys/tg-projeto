using System.Collections.Concurrent;

namespace ThgOptimization.Tests;

/// <summary>A medição de alocação é do processo inteiro: este teste roda sem os outros em paralelo.</summary>
[CollectionDefinition("Alocação RGB", DisableParallelization = true)]
public class RgbAllocationCollection { }

[Collection("Alocação RGB")]
public class RgbFrameAllocationTests
{
    private sealed class FastBackend : ILightBackend
    {
        public string Name => "rapido";
        public int MinIntervalMs => 0;
        public LightBackendContract Contract => LightBackendContract.NormalizedRgb;
        public int Acquire(LightDevice d, bool exclusive) => 0;
        public int Send(LightDevice d, ReadOnlySpan<(byte R, byte G, byte B)> colors) => 0;
        public void Release(LightDevice d) { }
        public void EndSession() { }
        public string ErrorText(int e) => "";
        public void Shutdown() { }
    }

    private sealed class RecordingBackend : ILightBackend
    {
        private readonly object _gate = new();
        private readonly List<string> _firstSeen = new();
        public ConcurrentDictionary<string, (byte R, byte G, byte B)[]> Latest { get; } = new();

        public string Name => "gravador";
        public int MinIntervalMs => 0;
        public LightBackendContract Contract => LightBackendContract.NormalizedRgb;

        public string[] FirstSeenOrder
        {
            get { lock (_gate) return _firstSeen.ToArray(); }
        }

        public int Acquire(LightDevice d, bool exclusive) => 0;

        public int Send(LightDevice d, ReadOnlySpan<(byte R, byte G, byte B)> colors)
        {
            lock (_gate)
            {
                if (!_firstSeen.Contains(d.Id)) _firstSeen.Add(d.Id);
            }
            Latest[d.Id] = colors.ToArray();
            return 0;
        }

        public void Release(LightDevice d) { }
        public void EndSession() { }
        public string ErrorText(int e) => "";
        public void Shutdown() { }
    }

    private sealed class BlockingBackend : ILightBackend
    {
        private int _sends;
        public ManualResetEventSlim FirstSendEntered { get; } = new(false);
        public ManualResetEventSlim ReleaseFirstSend { get; } = new(false);
        public ConcurrentQueue<(string Id, (byte R, byte G, byte B)[] Colors)> Sent { get; } = new();

        public string Name => "lento";
        public int MinIntervalMs => 0;
        public LightBackendContract Contract => LightBackendContract.NormalizedRgb;
        public int Acquire(LightDevice d, bool exclusive) => 0;

        public int Send(LightDevice d, ReadOnlySpan<(byte R, byte G, byte B)> colors)
        {
            if (Interlocked.Increment(ref _sends) == 1)
            {
                FirstSendEntered.Set();
                ReleaseFirstSend.Wait(TimeSpan.FromSeconds(5));
            }
            Sent.Enqueue((d.Id, colors.ToArray()));
            return 0;
        }

        public void Release(LightDevice d) { }
        public void EndSession() { }
        public string ErrorText(int e) => "";
        public void Shutdown() { }
    }

    private static LightDevice Device(ILightBackend backend, string id, int leds) =>
        new()
        {
            Backend = backend,
            Id = id,
            Name = id,
            LedX = Enumerable.Repeat(0.0, leds).ToArray(),
        };

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("Tempo esgotado aguardando: " + what);
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task Quatro_zonas_nao_alocam_vetor_por_quadro()
    {
        const int thresholdBytes = 4096;
        var backend = new FastBackend();
        var devices = Enumerable.Range(0, 4).Select(i => Device(backend, $"zona{i}", 1024)).ToArray();

        long previous = 0;
        long smallest = long.MaxValue;
        int samples = 0;
        using var enough = new ManualResetEventSlim(false);
        float? Temp()
        {
            long now = GC.GetTotalAllocatedBytes(precise: true);
            if (previous != 0)
            {
                long delta = now - previous;
                samples++;
                smallest = Math.Min(smallest, delta);
                if (delta < thresholdBytes) enough.Set();
            }
            previous = now;
            return 50f;
        }

        using var engine = new RgbEngine();
        await engine.ReplaceDevicesAsync(devices, RgbEffectMode.TemperatureReactive, (0, 229, 255), 30, Temp);
        Assert.True(enough.Wait(TimeSpan.FromSeconds(5)),
            $"Em {samples} quadros, a menor alocação por quadro foi {smallest} bytes (limite {thresholdBytes}).");
        await engine.StopAsync();
    }

    [Fact]
    public async Task Ordem_cores_e_comprimento_por_zona_sao_preservados_ao_alternar_tamanhos()
    {
        var backend = new RecordingBackend();
        using var engine = new RgbEngine();
        var primary = ((byte)0, (byte)229, (byte)255);

        int[] firstSizes = { 4, 8, 16, 32 };
        var first = firstSizes.Select((size, i) => Device(backend, $"zona{i}", size)).ToArray();
        await engine.ReplaceDevicesAsync(first, RgbEffectMode.Static, primary, 30);

        await WaitUntilAsync(
            () => firstSizes.Select((size, i) => backend.Latest.TryGetValue($"zona{i}", out var c) && c.Length == size).All(ok => ok),
            "os quatro primeiros quadros");

        Assert.Equal(new[] { "zona0", "zona1", "zona2", "zona3" }, backend.FirstSeenOrder);
        for (int i = 0; i < firstSizes.Length; i++)
        {
            var colors = backend.Latest[$"zona{i}"];
            Assert.Equal(firstSizes[i], colors.Length);
            Assert.All(colors, c => Assert.Equal(primary, c));
        }

        backend.Latest.Clear();
        int[] secondSizes = { 64, 2, 128, 1 };
        var second = secondSizes.Select((size, i) => Device(backend, $"zona{i}", size)).ToArray();
        await engine.ReplaceDevicesAsync(second, RgbEffectMode.Static, primary, 30);

        await WaitUntilAsync(
            () => secondSizes.Select((size, i) => backend.Latest.TryGetValue($"zona{i}", out var c) && c.Length == size).All(ok => ok),
            "os quadros com tamanhos alternados");

        for (int i = 0; i < secondSizes.Length; i++)
        {
            var colors = backend.Latest[$"zona{i}"];
            Assert.Equal(secondSizes[i], colors.Length);
            Assert.All(colors, c => Assert.Equal(primary, c));
        }
        await engine.StopAsync();
    }

    [Fact]
    public async Task Post_copia_as_cores_antes_de_retornar_mesmo_com_saida_lenta()
    {
        var backend = new BlockingBackend();
        using var pump = new LightPump();
        var a = Device(backend, "a", 2);
        var b = Device(backend, "b", 2);

        Assert.True(pump.Post(a, new (byte, byte, byte)[] { (1, 1, 1), (1, 1, 1) }, null));
        Assert.True(backend.FirstSendEntered.Wait(TimeSpan.FromSeconds(5)), "o primeiro envio deveria estar em andamento");

        var buffer = new (byte R, byte G, byte B)[] { (10, 20, 30), (40, 50, 60) };
        Assert.True(pump.Post(b, buffer, null));
        buffer[0] = (99, 99, 99);
        buffer[1] = (99, 99, 99);

        backend.ReleaseFirstSend.Set();
        await WaitUntilAsync(() => backend.Sent.Any(s => s.Id == "b"), "o envio de b");

        var sent = backend.Sent.First(s => s.Id == "b").Colors;
        Assert.Equal(new (byte, byte, byte)[] { (10, 20, 30), (40, 50, 60) }, sent);
        Assert.True(pump.Shutdown(TimeSpan.FromSeconds(2)));
    }

    [Fact]
    public async Task Saida_lenta_descarta_quadros_velhos_e_envia_o_ultimo()
    {
        var backend = new BlockingBackend();
        using var pump = new LightPump();
        var a = Device(backend, "a", 1);
        var oldColor = new (byte, byte, byte)[] { (0, 0, 0) };
        var middleColor = new (byte, byte, byte)[] { (20, 20, 20) };
        var lastColor = new (byte, byte, byte)[] { (30, 30, 30) };

        Assert.True(pump.Post(a, oldColor, null));
        Assert.True(backend.FirstSendEntered.Wait(TimeSpan.FromSeconds(5)), "o primeiro envio deveria estar em andamento");

        Assert.True(pump.Post(a, middleColor, null));
        Assert.True(pump.Post(a, lastColor, null));

        backend.ReleaseFirstSend.Set();
        await WaitUntilAsync(() => backend.Sent.Count >= 2, "os envios de a");
        await Task.Delay(80);

        var sends = backend.Sent.Where(s => s.Id == "a").Select(s => s.Colors).ToArray();
        Assert.Equal(2, sends.Length);
        Assert.Equal(oldColor, sends[0]);
        Assert.Equal(lastColor, sends[1]);
        Assert.True(pump.Shutdown(TimeSpan.FromSeconds(2)));
    }
}
