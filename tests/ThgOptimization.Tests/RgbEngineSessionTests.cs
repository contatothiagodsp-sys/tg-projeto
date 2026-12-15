using System.Collections.Concurrent;

namespace ThgOptimization.Tests;

public class RgbEngineSessionTests
{
    private sealed class RecordingBackend : ILightBackend
    {
        private int _sends;
        private int _sendsAfterRelease;
        private int _acquires;
        private int _releases;
        private int _endSessions;
        private int _released;

        public RecordingBackend(string name) => Name = name;

        public string Name { get; }
        public int MinIntervalMs => 0;
        public LightBackendContract Contract => LightBackendContract.NormalizedRgb;

        public int Acquires => Volatile.Read(ref _acquires);
        public int Releases => Volatile.Read(ref _releases);
        public int EndSessions => Volatile.Read(ref _endSessions);
        public int Sends => Volatile.Read(ref _sends);
        public int SendsAfterRelease => Volatile.Read(ref _sendsAfterRelease);
        public ConcurrentQueue<string> Events { get; } = new();
        public ManualResetEventSlim? HoldSend { get; init; }
        public ManualResetEventSlim SendEntered { get; } = new(false);

        public int Acquire(LightDevice d, bool exclusive)
        {
            Interlocked.Increment(ref _acquires);
            Events.Enqueue($"acquire:{d.Id}");
            return 0;
        }

        public int Send(LightDevice d, ReadOnlySpan<(byte R, byte G, byte B)> colors)
        {
            SendEntered.Set();
            HoldSend?.Wait(TimeSpan.FromSeconds(10));
            Interlocked.Increment(ref _sends);
            if (Volatile.Read(ref _released) != 0) Interlocked.Increment(ref _sendsAfterRelease);
            Events.Enqueue($"send:{d.Id}");
            return 0;
        }

        public void Release(LightDevice d)
        {
            Volatile.Write(ref _released, 1);
            Interlocked.Increment(ref _releases);
            Events.Enqueue($"release:{d.Id}");
        }

        public void EndSession()
        {
            Interlocked.Increment(ref _endSessions);
            Events.Enqueue("end");
        }

        public string ErrorText(int e) => "";
        public void Shutdown() { }
    }

    private static LightDevice Device(ILightBackend backend, string id) =>
        new() { Backend = backend, Id = id, Name = id, LedX = new[] { 0.0 } };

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
    public async Task Nova_busca_encerra_sessao_anterior_e_nao_entrega_depois_da_retirada()
    {
        var a = new RecordingBackend("A");
        var b = new RecordingBackend("B");
        using var engine = new RgbEngine();

        await engine.ReplaceDevicesAsync(new[] { Device(a, "a1") }, RgbEffectMode.Static, (0, 229, 255), 30);
        await WaitUntilAsync(() => a.Sends > 0, "o backend A receber um quadro");

        await engine.ReplaceDevicesAsync(new[] { Device(b, "b1") }, RgbEffectMode.Static, (0, 229, 255), 30);
        await WaitUntilAsync(() => b.Sends > 0, "o backend B receber um quadro");

        Assert.Equal(1, a.Acquires);
        Assert.Equal(1, a.Releases);
        Assert.Equal(1, a.EndSessions);
        Assert.Equal(0, a.SendsAfterRelease);
        Assert.Equal(1, b.Acquires);

        await engine.StopAsync();
        Assert.Equal(1, b.Releases);
        Assert.Equal(1, b.EndSessions);
        Assert.Equal(0, b.SendsAfterRelease);
    }

    [Fact]
    public async Task Varredura_vazia_encerra_a_sessao_anterior()
    {
        var a = new RecordingBackend("A");
        using var engine = new RgbEngine();

        await engine.ReplaceDevicesAsync(new[] { Device(a, "a1") }, RgbEffectMode.Static, (0, 229, 255), 30);
        await WaitUntilAsync(() => a.Sends > 0, "o backend A receber um quadro");

        await engine.ReplaceDevicesAsync(Array.Empty<LightDevice>(), RgbEffectMode.Static, (0, 229, 255), 30);
        await Task.Delay(80);

        Assert.Equal(1, a.Acquires);
        Assert.Equal(1, a.Releases);
        Assert.Equal(1, a.EndSessions);
        Assert.Equal(0, a.SendsAfterRelease);
        Assert.False(engine.Running);
    }

    [Fact]
    public async Task Troca_espera_a_drenagem_do_envio_anterior_antes_de_liberar_e_assumir()
    {
        using var hold = new ManualResetEventSlim(false);
        var a = new RecordingBackend("A") { HoldSend = hold };
        var b = new RecordingBackend("B");
        using var engine = new RgbEngine();

        await engine.ReplaceDevicesAsync(new[] { Device(a, "a1") }, RgbEffectMode.Static, (0, 229, 255), 30);
        Assert.True(a.SendEntered.Wait(TimeSpan.FromSeconds(5)), "o envio antigo deveria estar em andamento");

        var replace = engine.ReplaceDevicesAsync(new[] { Device(b, "b1") }, RgbEffectMode.Static, (0, 229, 255), 30);
        await Task.Delay(120);
        Assert.Equal(0, a.Releases);
        Assert.Equal(0, b.Acquires);

        hold.Set();
        await replace;
        Assert.Equal(1, a.Releases);
        Assert.Equal(1, a.EndSessions);
        Assert.Equal(1, b.Acquires);
        Assert.Equal(0, a.SendsAfterRelease);
        Assert.True(a.SendEntered.IsSet);
    }

    [Fact]
    public async Task Buscas_concorrentes_serializam_sessoes_sem_acervo_orfa()
    {
        var a = new RecordingBackend("A");
        var b = new RecordingBackend("B");
        using var engine = new RgbEngine();

        await engine.ReplaceDevicesAsync(new[] { Device(a, "a1") }, RgbEffectMode.Static, (0, 229, 255), 30);
        await WaitUntilAsync(() => a.Sends > 0, "o backend A receber um quadro");

        var first = Task.Run(() => engine.ReplaceDevicesAsync(new[] { Device(b, "b1") }, RgbEffectMode.Static, (0, 229, 255), 30));
        var second = Task.Run(() => engine.ReplaceDevicesAsync(Array.Empty<LightDevice>(), RgbEffectMode.Static, (0, 229, 255), 30));
        await Task.WhenAll(first, second);
        await engine.StopAsync();

        Assert.Equal(1, a.Acquires);
        Assert.Equal(1, a.Releases);
        Assert.Equal(1, a.EndSessions);
        Assert.Equal(b.Acquires, b.Releases);
        Assert.Equal(b.Acquires, b.EndSessions);
        Assert.True(b.Acquires <= 1);
        Assert.Equal(0, a.SendsAfterRelease);
        Assert.Equal(0, b.SendsAfterRelease);
        Assert.False(engine.Running);
    }
}
