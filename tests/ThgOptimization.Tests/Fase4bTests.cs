using ThgOptimization.Services;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Fase 4, segunda metade: alertas em segundo plano, backup das configurações, primeira abertura e bandeja. Nada grava em disco.</summary>
public class Fase4bTests
{
    private static readonly DateTime T0 = new(2026, 12, 10, 20, 0, 0);

    [Fact]
    public void Temperatura_so_avisa_depois_de_um_minuto_e_respeita_o_intervalo()
    {
        var a = new BackgroundAlerts();
        Assert.Null(a.Temperature(101, 50, T0));
        Assert.Null(a.Temperature(101, 50, T0.AddSeconds(59)));
        var alert = a.Temperature(102, 50, T0.AddSeconds(60));
        Assert.NotNull(alert);
        Assert.Contains("Processador", alert!.Title);
        Assert.Contains("102 °C", alert.Text);
        // Continua quente: não repete antes de 30 min.
        Assert.Null(a.Temperature(102, 50, T0.AddMinutes(10)));
        Assert.NotNull(a.Temperature(102, 50, T0.AddMinutes(31)));
    }

    [Fact]
    public void Temperatura_que_cai_zera_a_contagem_e_gpu_tem_limite_proprio()
    {
        var a = new BackgroundAlerts();
        Assert.Null(a.Temperature(100, null, T0));
        Assert.Null(a.Temperature(80, null, T0.AddSeconds(30)));
        Assert.Null(a.Temperature(100, null, T0.AddSeconds(70)));
        Assert.Null(a.Temperature(95, 89, T0.AddSeconds(200)));     // Ryzen a 95 °C é normal; GPU abaixo de 90
        Assert.Null(a.Temperature(null, 91, T0.AddSeconds(300)));
        var gpu = a.Temperature(null, 91, T0.AddSeconds(361));
        Assert.Contains("Placa de vídeo", gpu!.Title);
    }

    private static DiskHealthCard Card(string serial, DiskVerdict v) => new() { Title = "SSD " + serial, Serial = serial, Verdict = v };

    [Fact]
    public void Saude_avisa_so_quando_piora()
    {
        var (first, known) = BackgroundAlerts.HealthChanges(new[] { Card("A", DiskVerdict.Good), Card("B", DiskVerdict.Warning) }, new List<string>());
        Assert.Empty(first);                                   // primeira leitura só guarda
        Assert.Equal(new[] { "A=Good", "B=Warning" }, known);

        var (same, _) = BackgroundAlerts.HealthChanges(new[] { Card("A", DiskVerdict.Good), Card("B", DiskVerdict.Unknown) }, known);
        Assert.Empty(same);                                    // desconhecido não conta

        var (worse, known2) = BackgroundAlerts.HealthChanges(new[] { Card("A", DiskVerdict.Critical), Card("B", DiskVerdict.Good) }, known);
        var alert = Assert.Single(worse);
        Assert.Contains("SSD A", alert.Title);
        Assert.Contains("backup", alert.Text);
        Assert.Contains("B=Good", known2);
    }

    [Fact]
    public void Backup_leva_preferencias_e_deixa_o_que_e_deste_pc()
    {
        var src = new AppSettings { ThemeMode = "dark", CloseToTray = false, GameModeTimer = true, OverlayScale = 1.4, AlertsEnabled = false };
        src.GameProfiles["CS2"] = new GameProfile { Priority = "high", TimerResolution = "off" };
        src.CustomGames.Add(new CustomGame { Name = "Meu jogo", Exe = @"C:\Jogos\x.exe" });
        src.TweakBackup["net.dns"] = "1.1.1.1";
        src.OcRiskAccepted = true;
        string json = SettingsBackup.Export(src);
        Assert.Contains("\"thgBackup\": 1", json);
        Assert.DoesNotContain("TweakBackup", json);
        Assert.DoesNotContain("OcRiskAccepted", json);
        Assert.DoesNotContain("Fans", json);

        var dst = new AppSettings();
        var (applied, error) = SettingsBackup.Import(dst, json);
        Assert.Null(error);
        Assert.Equal(SettingsBackup.Keys.Length, applied);
        Assert.Equal("dark", dst.ThemeMode);
        Assert.False(dst.CloseToTray);
        Assert.False(dst.AlertsEnabled);
        Assert.True(dst.GameModeTimer);
        Assert.Equal(1.4, dst.OverlayScale);
        Assert.Equal("high", dst.GameProfiles["CS2"].Priority);
        Assert.Equal("Meu jogo", Assert.Single(dst.CustomGames).Name);
        Assert.False(dst.TweakBackup.ContainsKey("net.dns"));
        Assert.False(dst.OcRiskAccepted);
    }

    [Fact]
    public void Backup_recusa_arquivo_errado_e_versao_nova_e_ignora_nulos()
    {
        var s = new AppSettings();
        Assert.Contains("JSON inválido", SettingsBackup.Import(s, "não é json").Error);
        Assert.Contains("não é um backup", SettingsBackup.Import(s, "{\"ThemeMode\":\"dark\"}").Error);
        Assert.Contains("mais nova", SettingsBackup.Import(s, "{\"thgBackup\":99}").Error);
        Assert.Contains("nenhuma preferência", SettingsBackup.Import(s, "{\"thgBackup\":1,\"Outra\":1}").Error);

        var (n, err) = SettingsBackup.Import(s, "{\"thgBackup\":1,\"GameProfiles\":null,\"CustomGames\":null,\"ThemeMode\":null,\"OverlayItems\":null,\"OverlayScale\":\"x\",\"CloseToTray\":false}");
        Assert.Null(err);
        Assert.Equal(2, n);                                    // OverlayItems (nulo = padrão) e CloseToTray
        Assert.NotNull(s.GameProfiles);
        Assert.NotNull(s.CustomGames);
        Assert.False(s.CloseToTray);
    }

    [Fact]
    public void Toda_chave_do_backup_existe_nas_configuracoes()
    {
        foreach (var k in SettingsBackup.Keys)
            Assert.NotNull(typeof(AppSettings).GetProperty(k));
        Assert.Equal(SettingsBackup.Keys.Length, SettingsBackup.Keys.Distinct().Count());
    }

    [Fact]
    public async Task Primeira_abertura_pergunta_e_leva_ao_primeiro_passo()
    {
        var s = new AppSettings { FirstRunPending = true };
        Assert.True(FirstRunAssistant.ShouldRun(s));
        var answers = new Queue<bool>(new[] { true, false, true, false, true });
        var titles = new List<string>();
        var startWithWindows = new List<bool>();
        string? went = null;
        int saves = 0;
        var fr = new FirstRunAssistant((t, _, _, _) => { titles.Add(t); return Task.FromResult(answers.Dequeue()); }, a => went = a, () => saves++,
            enabled => { startWithWindows.Add(enabled); return StartWithWindowsResult.Success(enabled); });
        await fr.RunAsync(s);
        Assert.Equal(5, titles.Count);
        Assert.Contains("Iniciar com o Windows?", titles);
        Assert.Empty(startWithWindows);   // padrão não: recusar não grava nada
        Assert.False(s.AlertsEnabled);
        Assert.True(s.CloseToTray);
        Assert.Equal("Bench", went);
        Assert.False(FirstRunAssistant.ShouldRun(s));
        Assert.True(saves >= 1);
    }

    [Fact]
    public async Task Primeira_abertura_com_sim_grava_iniciar_com_windows_com_tray()
    {
        var s = new AppSettings { FirstRunPending = true };
        var answers = new Queue<bool>(new[] { true, true, true, true, false });
        var backend = new FakeStartWithWindowsBackend();
        const string exe = @"C:\Program Files\tHg Optimization\tHgOptimization.exe";
        var fr = new FirstRunAssistant((_, _, _, _) => Task.FromResult(answers.Dequeue()), _ => { }, () => { },
            enabled => StartWithWindows.SetEnabled(backend, enabled, exe));

        await fr.RunAsync(s);

        Assert.Equal($"\"{exe}\" --tray", backend.Value);
        Assert.Equal("tHg Optimization", backend.WrittenName);
    }

    [Fact]
    public async Task Primeira_abertura_pulada_nao_volta_e_quem_atualiza_nao_ve()
    {
        Assert.False(FirstRunAssistant.ShouldRun(new AppSettings()));   // quem atualiza: FirstRunPending fica false
        Assert.True(FirstRunAssistant.ShouldRun(Infrastructure.SettingsMigration.NewInstall("3.2.0")));

        var s = new AppSettings { FirstRunPending = true };
        string? went = null;
        await new FirstRunAssistant((_, _, _, _) => Task.FromResult(false), a => went = a, () => { }).RunAsync(s);
        Assert.Null(went);
        Assert.True(s.AlertsEnabled);
        Assert.False(FirstRunAssistant.ShouldRun(s));
    }

    [Fact]
    public void Bandeja_dica_e_atalhos()
    {
        Assert.Equal("tHg Optimization", TrayMenu.Tooltip(null, null, false));
        Assert.Equal("tHg Optimization · GAME BOOST ligado\nCPU 61 °C · GPU 55 °C", TrayMenu.Tooltip(61.4, 55, true));
        Assert.Equal("tHg Optimization\nGPU 70 °C", TrayMenu.Tooltip(null, 70, false));
        Assert.True(TrayMenu.Tooltip(105, 105, true).Length < 127);
        Assert.Contains(TrayMenu.Areas, a => a.Area == "Optimize:Turbo");
        Assert.Contains(TrayMenu.Areas, a => a.Area == "Settings");
    }
}
