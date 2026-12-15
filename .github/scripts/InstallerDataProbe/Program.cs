using System.Globalization;
using System.Text;
using System.Text.Json;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.InstallerDataProbe;

/// <summary>
/// Utilitário de teste do instalador: grava e lê os dados sintéticos (preferência, sessão e original) pelo mesmo cofre
/// e formato do app. Fica fora do pacote publicado e só roda no runner descartável do CI.
/// </summary>
public static class InstallerDataProbe
{
    public static string CurrentFolder() => AppSettings.Folder;

    public static void Seed(string folder, string fixturePath)
    {
        Directory.CreateDirectory(folder);
        using var fixture = JsonDocument.Parse(File.ReadAllText(fixturePath));
        JsonElement root = fixture.RootElement;
        JsonElement pref = root.GetProperty("preferencia");
        JsonElement sess = root.GetProperty("sessao");
        JsonElement original = root.GetProperty("original");

        using var vault = CryptoVault.ForDirectory(folder);
        var options = ThgJson.Options(indented: true);

        var settings = new AppSettings
        {
            SettingsVersion = SettingsMigration.Current,
            LastSeenVersion = AppUpdater.Current.ToString(),
            FirstRunPending = false,
            ThemeMode = pref.GetProperty("ThemeMode").GetString()!,
            OverlayCorner = pref.GetProperty("OverlayCorner").GetString()!,
            LightMaxFps = pref.GetProperty("LightMaxFps").GetInt32(),
        };
        vault.WriteJsonAtomic(Path.Combine(folder, "settings.json"), settings, VaultPurpose.Settings, options,
            keepBackup: true, contextName: "settings.json");

        var backups = new AppSettings.AppBackupsDoc();
        string key = original.GetProperty("chave").GetString()!;
        backups.TweakBackup[key] = original.GetProperty("valor").GetString();
        vault.WriteJsonAtomic(Path.Combine(folder, "backups.json"), backups, VaultPurpose.Settings, options,
            keepBackup: true, contextName: "backups.json");

        var sessions = new AppSettings.AppSessionsDoc();
        sessions.GameSessions.Add(new GameSessionRecord(
            DateTime.Parse(sess.GetProperty("Start").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
            sess.GetProperty("Game").GetString()!,
            sess.GetProperty("Minutes").GetDouble(),
            sess.GetProperty("AvgFps").GetDouble(),
            sess.GetProperty("Low1Fps").GetDouble(),
            sess.GetProperty("AfterTurbo").GetBoolean()));
        vault.WriteJsonAtomic(Path.Combine(folder, "sessions.json"), sessions, VaultPurpose.Settings, options,
            keepBackup: true, contextName: "sessions.json");

        File.WriteAllText(Path.Combine(folder, ".vault-migrated"), "v3");
    }

    public static string ReadLogical(string folder)
    {
        using var vault = CryptoVault.ForDirectory(folder);
        var options = ThgJson.Options();
        AppSettings? settings = ReadDoc<AppSettings>(vault, folder, "settings.json", options);
        AppSettings.AppBackupsDoc? backups = ReadDoc<AppSettings.AppBackupsDoc>(vault, folder, "backups.json", options);
        AppSettings.AppSessionsDoc? sessions = ReadDoc<AppSettings.AppSessionsDoc>(vault, folder, "sessions.json", options);

        var snapshot = new
        {
            preferencia = settings is null ? null : new
            {
                settings.ThemeMode,
                settings.OverlayCorner,
                settings.LightMaxFps,
            },
            sessao = sessions?.GameSessions.Select(g => new
            {
                Start = g.Start.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                g.Game,
                g.Minutes,
                g.AvgFps,
                g.Low1Fps,
                g.AfterTurbo,
            }).ToArray(),
            original = backups?.TweakBackup,
        };
        return JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
    }

    private static T? ReadDoc<T>(CryptoVault vault, string folder, string name, JsonSerializerOptions options) where T : class
    {
        foreach (string path in new[] { Path.Combine(folder, name), Path.Combine(folder, name + ".bak") })
        {
            if (!File.Exists(path))
                continue;
            var read = vault.ReadJsonCompat<T>(path, VaultPurpose.Settings, options, name);
            if (read.Tampered)
                throw new InvalidOperationException($"Arquivo {Path.GetFileName(path)} ilegível: {read.Error}");
            if (read.Value is not null)
                return read.Value;
        }
        return null;
    }

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length >= 1 && args[0] == "pasta")
            {
                Console.WriteLine(CurrentFolder());
                return 0;
            }
            if (args.Length >= 3 && args[0] == "semear")
            {
                Seed(args[1], args[2]);
                return 0;
            }
            if (args.Length >= 3 && args[0] == "ler")
            {
                File.WriteAllText(args[2], ReadLogical(args[1]), new UTF8Encoding(false));
                return 0;
            }
            Console.Error.WriteLine("Uso: InstallerDataProbe pasta | semear <pasta> <fixture.json> | ler <pasta> <saida.json>");
            return 2;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }
}
