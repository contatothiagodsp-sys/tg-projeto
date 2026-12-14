using System;
using System.Collections.Generic;
using ThgOptimization;

namespace ThgOptimization.Tests;

public class GameModeLifecycleTests
{
    [Fact]
    public void A016_SetLibrary_invalida_cache_negativo_e_reconhece_mesmo_pid_sem_troca_de_foco()
    {
        var settings = new AppSettings { AutoGameMode = true };
        var time = new TestTimeProvider();
        using var frames = new FrameMonitor();
        var detected = new List<(int Pid, string Process, string Name)>();

        var probe = new GameModeEngine.ForegroundProbe
        {
            GetForegroundPid = () => 4242,
            GetProcessName = pid => pid == 4242 ? "meujogo_unico" : null,
            GetImagePath = pid => pid == 4242 ? @"C:\Jogos\MeuJogo\meujogo_unico.exe" : null,
            OnGameDetected = (pid, proc, name) => detected.Add((pid, proc, name)),
        };

        using var engine = new GameModeEngine(settings, null, probe, time);

        // Tick 1: biblioteca ainda vazia -> não é reconhecido como jogo.
        engine.Tick(frames);
        Assert.Empty(detected);

        // Biblioteca chega depois; foco não muda (mesmo PID 4242).
        engine.SetLibrary(new List<LibGame>
        {
            new()
            {
                Store = "Custom",
                Id = "meujogo",
                Name = "Meu Jogo Único",
                InstallDir = @"C:\Jogos\MeuJogo",
                ExePath = @"C:\Jogos\MeuJogo\meujogo_unico.exe",
            }
        });

        // Tick 2: deve reconhecer imediatamente no mesmo PID.
        engine.Tick(frames);
        var match = Assert.Single(detected);
        Assert.Equal(4242, match.Pid);
        Assert.Equal("Meu Jogo Único", match.Name);
    }

    [Fact]
    public void A016_Falha_transitoria_de_nome_nao_entra_no_cache_negativo()
    {
        var settings = new AppSettings { AutoGameMode = true };
        var time = new TestTimeProvider();
        using var frames = new FrameMonitor();
        var detected = new List<(int Pid, string Process, string Name)>();
        int nameAttempts = 0;

        var probe = new GameModeEngine.ForegroundProbe
        {
            GetForegroundPid = () => 5150,
            GetProcessName = _ => (++nameAttempts == 1 ? null : "meujogo_trans"),
            GetImagePath = pid => pid == 5150 ? @"C:\Jogos\Trans\meujogo_trans.exe" : null,
            OnGameDetected = (pid, proc, name) => detected.Add((pid, proc, name)),
        };

        using var engine = new GameModeEngine(settings, null, probe, time);
        engine.SetLibrary(new List<LibGame>
        {
            new()
            {
                Store = "Custom",
                Id = "trans",
                Name = "Jogo Transitório",
                InstallDir = @"C:\Jogos\Trans",
                ExePath = @"C:\Jogos\Trans\meujogo_trans.exe",
            }
        });

        // Tick 1: leitura do nome falha de forma transitória (null).
        engine.Tick(frames);
        Assert.Empty(detected);

        // Tick 2: nome volta no mesmo PID, sem SetLibrary nem troca de foco.
        engine.Tick(frames);
        var match = Assert.Single(detected);
        Assert.Equal(5150, match.Pid);
        Assert.Equal("Jogo Transitório", match.Name);
    }

    [Fact]
    public void A016_Cache_negativo_expira_apos_ttl()
    {
        var settings = new AppSettings { AutoGameMode = true };
        var time = new TestTimeProvider();
        using var frames = new FrameMonitor();
        int imageCalls = 0;

        var probe = new GameModeEngine.ForegroundProbe
        {
            GetForegroundPid = () => 6060,
            GetProcessName = _ => "bloco_notas",
            GetImagePath = _ => { imageCalls++; return @"C:\Windows\notepad.exe"; },
        };

        using var engine = new GameModeEngine(settings, null, probe, time);

        engine.Tick(frames);
        engine.Tick(frames);
        Assert.Equal(1, imageCalls);

        // Avança além do TTL do cache negativo: a próxima tentativa reavalia o PID.
        time.Advance(TimeSpan.FromSeconds(20));
        engine.Tick(frames);
        Assert.Equal(2, imageCalls);
    }
}
