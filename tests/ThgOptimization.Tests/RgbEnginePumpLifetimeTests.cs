namespace ThgOptimization.Tests;

public class RgbEnginePumpLifetimeTests
{
    private sealed class CountingBackend : ILightBackend
    {
        public CountingBackend(string name) => Name = name;

        public string Name { get; }
        public int MinIntervalMs => 0;
        public LightBackendContract Contract => LightBackendContract.NormalizedRgb;
        public int Acquires { get; private set; }
        public int Releases { get; private set; }
        public int EndSessions { get; private set; }

        public int Acquire(LightDevice d, bool exclusive)
        {
            Acquires++;
            return 0;
        }

        public int Send(LightDevice d, ReadOnlySpan<(byte R, byte G, byte B)> colors) => 0;

        public void Release(LightDevice d) => Releases++;

        public void EndSession() => EndSessions++;

        public string ErrorText(int e) => "";
        public void Shutdown() { }
    }

    private sealed class RefusingBackend : ILightBackend
    {
        public string Name => "recusa";
        public int MinIntervalMs => 0;
        public LightBackendContract Contract => LightBackendContract.NormalizedRgb;
        public int Acquire(LightDevice d, bool exclusive) => 5;
        public int Send(LightDevice d, ReadOnlySpan<(byte R, byte G, byte B)> colors) => 0;
        public void Release(LightDevice d) { }
        public void EndSession() { }
        public string ErrorText(int e) => "recusado";
        public void Shutdown() { }
    }

    private static LightDevice Device(ILightBackend backend, string id) =>
        new() { Backend = backend, Id = id, Name = id, LedX = new[] { 0.0 } };

    private static Task Replace(RgbEngine engine, ILightBackend backend, string id) =>
        engine.ReplaceDevicesAsync(new[] { Device(backend, id) }, RgbEffectMode.Static, (0, 229, 255), 30);

    [Fact]
    public void Construir_o_motor_nao_cria_a_fila()
    {
        using var engine = new RgbEngine();
        Assert.Null(engine.PumpForTests);
    }

    [Fact]
    public async Task Contador_e_saida_sem_uso_nao_criam_a_fila()
    {
        var engine = new RgbEngine();
        Assert.Equal(0, engine.FailedSends);
        Assert.False(engine.Running);

        await engine.StopAsync();
        Assert.Null(engine.PumpForTests);

        engine.Dispose();
        Assert.Null(engine.PumpForTests);
    }

    [Fact]
    public async Task Falha_ao_assumir_o_aparelho_nao_cria_a_fila()
    {
        using var engine = new RgbEngine();

        await Replace(engine, new RefusingBackend(), "r1");

        Assert.False(engine.Running);
        Assert.Null(engine.PumpForTests);
    }

    [Fact]
    public async Task Primeiro_uso_cria_a_fila_uma_unica_vez_inclusive_na_reconexao()
    {
        var a = new CountingBackend("A");
        var b = new CountingBackend("B");
        using var engine = new RgbEngine();
        Assert.Null(engine.PumpForTests);

        await Replace(engine, a, "a1");
        var pump = engine.PumpForTests;
        Assert.NotNull(pump);

        await engine.ReplaceDevicesAsync(Array.Empty<LightDevice>(), RgbEffectMode.Static, (0, 229, 255), 30);
        Assert.Same(pump, engine.PumpForTests);

        await Replace(engine, b, "b1");
        Assert.Same(pump, engine.PumpForTests);

        await engine.StopAsync();
        Assert.Same(pump, engine.PumpForTests);
    }

    [Fact]
    public async Task Inicios_concorrentes_criam_uma_fila_so()
    {
        var a = new CountingBackend("A");
        var b = new CountingBackend("B");
        using var engine = new RgbEngine();

        var first = Task.Run(() => Replace(engine, a, "a1"));
        var second = Task.Run(() => Replace(engine, b, "b1"));
        await Task.WhenAll(first, second);

        var pump = engine.PumpForTests;
        Assert.NotNull(pump);
        Assert.Same(pump, engine.PumpForTests);
        Assert.Equal(1, a.Acquires - a.Releases + (b.Acquires - b.Releases));
    }

    [Fact]
    public async Task Saida_concorrente_com_o_inicio_nao_cria_duas_filas()
    {
        var a = new CountingBackend("A");
        var engine = new RgbEngine();

        var start = Task.Run(() => Replace(engine, a, "a1"));
        var dispose = Task.Run(engine.Dispose);
        await Task.WhenAll(start, dispose);

        var pump = engine.PumpForTests;
        if (pump != null) Assert.Same(pump, engine.PumpForTests);
        Assert.False(engine.Running);
    }
}
