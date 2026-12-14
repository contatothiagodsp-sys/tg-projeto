using System.IO;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

/// <summary>
/// Guarda de isolamento: falha se o isolamento do processo estiver desligado ou se qualquer teste criar/alterar a pasta
/// real de configurações (%LocalAppData%\tHgOptimization\users\&lt;SID&gt; ou %ProgramData%\tHgOptimization\users\&lt;SID&gt;).
/// </summary>
public sealed class SettingsIsolationGuardTests
{
    [Fact]
    public void Pasta_real_de_configuracoes_nao_e_criada_nem_alterada_durante_a_suite()
    {
        string realFolder = TestSetup.RealSettingsFolder;
        var after = RealFolderSnapshot.Capture(realFolder);
        string? diff = RealFolderSnapshot.Diff(TestSetup.RealSettingsBaseline, after, realFolder);
        Assert.True(diff is null, diff ?? "");

        string? overrideFolder = AppSettings.TestFolderOverride;
        Assert.False(string.IsNullOrWhiteSpace(overrideFolder),
            $"Isolamento desligado: AppSettings.TestFolderOverride está nulo e gravaria na pasta real ({realFolder}).");
        Assert.False(string.Equals(Path.GetFullPath(overrideFolder).TrimEnd('\\'), Path.GetFullPath(realFolder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase),
            $"Isolamento apontando para a pasta real: {overrideFolder}");
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(overrideFolder), StringComparison.OrdinalIgnoreCase);

        Assert.True(CryptoVault.HasTestDefault, "Isolamento desligado: CryptoVault.Default usaria a chave real do usuário.");
        Assert.True(AgentIpc.OfflineForTests, "Isolamento desligado: AgentIpc.OfflineForTests deveria estar ativo.");
        Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(AppLog.PathOnDisk), StringComparison.OrdinalIgnoreCase);

        // Exercita uma gravação real via AppSettings.Save(): deve cair na pasta isolada e manter a pasta real intacta.
        new AppSettings { ThemeMode = ThemeModes.Dark }.Save();
        Assert.True(File.Exists(Path.Combine(overrideFolder, "settings.json")));

        var afterSave = RealFolderSnapshot.Capture(realFolder);
        string? diffAfterSave = RealFolderSnapshot.Diff(TestSetup.RealSettingsBaseline, afterSave, realFolder);
        Assert.True(diffAfterSave is null, diffAfterSave ?? "");
    }

    [Fact]
    public void Detector_de_pasta_real_acusa_criacao_alteracao_e_remocao()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "thg-guard-sim-" + Guid.NewGuid().ToString("N"));
        try
        {
            var missing = RealFolderSnapshot.Capture(tempRoot);
            Assert.Null(RealFolderSnapshot.Diff(missing, RealFolderSnapshot.Capture(tempRoot), tempRoot));

            Directory.CreateDirectory(tempRoot);
            Assert.Contains("foi criada", RealFolderSnapshot.Diff(missing, RealFolderSnapshot.Capture(tempRoot), tempRoot));

            string cfg = Path.Combine(tempRoot, "settings.json");
            var beforeFile = RealFolderSnapshot.Capture(tempRoot);
            File.WriteAllText(cfg, "{}");
            Assert.Contains("Entrada criada", RealFolderSnapshot.Diff(beforeFile, RealFolderSnapshot.Capture(tempRoot), tempRoot));

            var withFile = RealFolderSnapshot.Capture(tempRoot);
            File.WriteAllText(cfg, "{\"v\":1}");
            File.SetLastWriteTimeUtc(cfg, withFile.Entries["settings.json"].LastWriteUtc.AddSeconds(5));
            Assert.Contains("Entrada alterada", RealFolderSnapshot.Diff(withFile, RealFolderSnapshot.Capture(tempRoot), tempRoot));

            var modified = RealFolderSnapshot.Capture(tempRoot);
            File.Delete(cfg);
            Assert.Contains("Entrada removida", RealFolderSnapshot.Diff(modified, RealFolderSnapshot.Capture(tempRoot), tempRoot));
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
        }
    }
}
