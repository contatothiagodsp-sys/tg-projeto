using System.IO;
using System.Text.RegularExpressions;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

/// <summary>O registro é um só por processo: os testes que escrevem nele ficam em série.</summary>
[Collection(TimerRegistryCollection.Name)]
public class TimerRegistryTests
{
    public TimerRegistryTests() => TimerRegistry.Clear();

    [Fact]
    public void Registry_devolve_apenas_timers_registrados()
    {
        TimerRegistry.Register("a", "x", TimeSpan.FromSeconds(1), true);
        TimerRegistry.Register("b", "x", TimeSpan.FromSeconds(2), false, () => false);
        Assert.Equal(new[] { "a", "b" }, TimerRegistry.Snapshot().Select(e => e.Name));
    }

    [Fact]
    public void Unregister_remove()
    {
        TimerRegistry.Register("a", "x", TimeSpan.FromSeconds(1), true);
        TimerRegistry.Unregister("a");
        TimerRegistry.Unregister("nunca existiu");
        Assert.Empty(TimerRegistry.Snapshot());
    }

    [Fact]
    public void Snapshot_e_estavel_e_nao_lanca()
    {
        TimerRegistry.Register("quebrado", "z", TimeSpan.FromSeconds(1), true, () => throw new InvalidOperationException("timer já foi embora"));
        TimerRegistry.Register("ok", "a", () => TimeSpan.FromSeconds(5), () => true);
        var snapshot = TimerRegistry.Snapshot();
        TimerRegistry.Register("depois", "a", TimeSpan.Zero, true);
        Assert.Equal(new[] { "ok", "quebrado" }, snapshot.Select(e => e.Name)); // ordenado por área, e não muda depois
        Assert.False(snapshot[1].Running);
        Assert.Equal("Parado", snapshot[1].StateText);
        Assert.Equal("5 s", snapshot[0].IntervalText);
    }

    [Fact]
    public void Intervalo_abaixo_de_um_segundo_aparece_em_ms()
    {
        TimerRegistry.Register("a", "x", TimeSpan.FromMilliseconds(250), true);
        Assert.Equal("250 ms", TimerRegistry.Snapshot()[0].IntervalText);
    }

    [Fact]
    public void Pausar_e_retomar_devolve_os_ativos()
    {
        bool on = true, off = false;
        int resumedOff = 0;
        TimerRegistry.RegisterPausable("ligado", "x", TimeSpan.FromSeconds(1), () => on, () => on = false, () => on = true);
        TimerRegistry.RegisterPausable("desligado", "x", TimeSpan.FromSeconds(1), () => off, () => off = false, () => resumedOff++);
        TimerRegistry.Register("essencial", "x", TimeSpan.FromSeconds(1), true, () => true);

        Assert.Equal(1, TimerRegistry.PauseNonEssential());
        Assert.False(on);
        Assert.True(TimerRegistry.AnyPaused);
        Assert.True(TimerRegistry.Snapshot().Single(e => e.Name == "essencial").Running);

        Assert.Equal(1, TimerRegistry.ResumePaused());
        Assert.True(on);
        Assert.Equal(0, resumedOff); // já estava parado antes de pausar: continua parado
        Assert.False(TimerRegistry.AnyPaused);
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TimerRegistryCollection
{
    public const string Name = "TimerRegistry";
}
