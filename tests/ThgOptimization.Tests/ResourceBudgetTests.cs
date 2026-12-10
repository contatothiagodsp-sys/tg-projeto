using System.Diagnostics;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

/// <summary>
/// Orçamento do que o app gasta (volta da 2.4.0, sem as partes de WPF). Tempo depende da máquina: o que mede tempo fica
/// com o melhor de várias rodadas, para outro teste em paralelo não reprovar. Abertura, memória parada e CPU em repouso do
/// app real são medidas pelo .github/workflows/medir.yml; ver docs/auditoria-consumo.md.
/// </summary>
public class ResourceBudgetTests
{
    [Fact]
    public void Snapshot_do_AppSettings_serializa_em_menos_de_50ms()
    {
        var s = new AppSettings();
        for (int i = 0; i < 500; i++)
        {
            s.BenchRecords.Add(new BenchRecord(DateTime.Now, "gpu", i, "resumo"));
            s.GameSessions.Add(new GameSessionRecord(DateTime.Now, "jogo", 1, i, 1, false));
            s.PinnedSensors.Add($"/amdcpu/0/temperature/{i}");
            s.OpenNavGroups.Add($"grupo{i}");
            s.RemovedApps.Add($"app{i}");
            s.TweakBackup[$"k{i}"] = "v";
        }
        _ = s.SerializeSnapshot(); // a primeira chamada monta o cache de tipos do serializador
        long best = long.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            var sw = Stopwatch.StartNew();
            _ = s.SerializeSnapshot();
            best = Math.Min(best, sw.ElapsedMilliseconds);
        }
        Assert.True(best < 50, $"Melhor de 5 rodadas: {best} ms.");
    }

    [Fact]
    public void Medicao_de_cpu_e_sobre_todos_os_nucleos()
    {
        Assert.Equal(25, ResourceProbe.CpuPercent(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), 4));
        Assert.Equal(100, ResourceProbe.CpuPercent(TimeSpan.FromSeconds(99), TimeSpan.FromSeconds(1), 4));
        Assert.Equal(0, ResourceProbe.CpuPercent(TimeSpan.FromSeconds(1), TimeSpan.Zero, 4));
        Assert.Equal(0, ResourceProbe.CpuPercent(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), 0));
    }

    [Fact]
    public async Task Medicao_devolve_memoria_e_duracao_reais()
    {
        var result = await ResourceProbe.MeasureAsync(TimeSpan.FromMilliseconds(60), TimeSpan.FromMilliseconds(10));
        Assert.True(result.PeakWorkingSetMb > 0);
        Assert.InRange(result.AverageWorkingSetMb, 1, result.PeakWorkingSetMb);
        Assert.True(result.Duration >= TimeSpan.FromMilliseconds(60));
        Assert.Contains("pico", result.Summary);
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    public void Painel_nao_desenha_com_jogo_em_primeiro_plano(bool game, bool windowActive, bool skip)
    {
        Assert.Equal(skip, UiThrottle.SkipDashDraw(game, windowActive));
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, false)]
    public void Dica_da_bandeja_nao_repete_o_que_a_pagina_mostra(bool sensors, bool dash, bool skip)
    {
        Assert.Equal(skip, UiThrottle.SkipTrayTip(sensors, dash));
    }

    /// <summary>O stress não pode deixar GBs presos no processo depois de parar (problema da 1.x com arrays do .NET).</summary>
    [Fact]
    public void Stress_de_ram_devolve_a_memoria_ao_parar()
    {
        using var s = new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 64L << 20 };
        s.Start(cpu: false, ram: true, cpuTemp: () => 50);
        var sw = Stopwatch.StartNew();
        while (s.MemoryPasses < 1 && sw.Elapsed < TimeSpan.FromSeconds(15)) Thread.Sleep(20);
        Assert.Equal(64L << 20, s.MemoryAllocatedBytes);
        s.Stop();
        Assert.Equal(0, s.MemoryAllocatedBytes);
    }
}
