using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.Win32;
using ThgOptimization.Infrastructure;

namespace ThgOptimization;

/// <summary>Jogo instalado (de qualquer loja) ou adicionado à mão.</summary>
public sealed class LibGame
{
    public string Store { get; init; } = "";
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string InstallDir { get; init; } = "";
    public string? ExePath { get; set; }
    public string? LaunchUri { get; init; }
    public string Args { get; init; } = "";
    public string Key => Store + ":" + Id;
    public string Subtitle => Store;
    public bool IsSteam => Store == "Steam";
}

/// <summary>Procura jogos instalados: Steam, Epic Games, GOG, Ubisoft Connect e os adicionados manualmente. Só lê arquivos e registro.</summary>
public static class GameLibrary
{
    private static readonly Lock CacheGate = new();
    private static (string Key, DateTime AtUtc, List<LibGame> Games)? _cache;
    internal static readonly TimeSpan CacheAge = TimeSpan.FromMinutes(5);

    /// <summary>
    /// A mesma varredura, guardada por 5 minutos (ou até mudar a lista de jogos adicionados à mão). Trocar de página e
    /// ligar o boost não leem de novo todas as lojas; o botão "procurar jogos" passa <paramref name="force"/>.
    /// </summary>
    public static List<LibGame> ScanCached(IEnumerable<CustomGame> custom, bool force = false)
    {
        var list = custom.ToList();
        string key = string.Join("\n", list.Select(c => c.Name + "\t" + c.Exe));
        lock (CacheGate)
        {
            if (!force && _cache is { } c && c.Key == key && DateTime.UtcNow - c.AtUtc < CacheAge) return new List<LibGame>(c.Games);
        }
        var games = Scan(list);
        lock (CacheGate) _cache = (key, DateTime.UtcNow, games);
        return new List<LibGame>(games);
    }

    public static List<LibGame> Scan(IEnumerable<CustomGame> custom)
    {
        var all = new List<LibGame>();
        try { all.AddRange(Steam()); } catch (Exception ex) { AppLog.Warn("gamelibrary", ex); }
        try { all.AddRange(Epic()); } catch (Exception ex) { AppLog.Warn("gamelibrary", ex); }
        try { all.AddRange(Gog()); } catch (Exception ex) { AppLog.Warn("gamelibrary", ex); }
        try { all.AddRange(Ubisoft()); } catch (Exception ex) { AppLog.Warn("gamelibrary", ex); }
        try { all.AddRange(EaApp()); } catch (Exception ex) { AppLog.Warn("gamelibrary", ex); }
        try { all.AddRange(BattleNet()); } catch (Exception ex) { AppLog.Warn("gamelibrary", ex); }
        try { all.AddRange(Xbox()); } catch (Exception ex) { AppLog.Warn("gamelibrary", ex); }
        try { all.AddRange(Riot()); } catch (Exception ex) { AppLog.Warn("gamelibrary", ex); }
        foreach (var c in custom)
        {
            if (!File.Exists(c.Exe)) continue;
            all.Add(new LibGame
            {
                Store = "Manual", Id = c.Exe, Name = string.IsNullOrWhiteSpace(c.Name) ? Path.GetFileNameWithoutExtension(c.Exe) : c.Name,
                InstallDir = Path.GetDirectoryName(c.Exe) ?? "", ExePath = c.Exe, Args = c.Args,
            });
        }
        return all.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    // ---------------- Steam ----------------

    private static IEnumerable<LibGame> Steam()
    {
        string? steam = SteamInfo.SteamPath();
        if (steam == null) yield break;
        foreach (var lib in SteamInfo.LibraryFolders(steam))
        {
            string apps = Path.Combine(lib, "steamapps");
            IEnumerable<string> manifests;
            try
            {
                if (!Directory.Exists(apps)) continue;
                manifests = Directory.EnumerateFiles(apps, "appmanifest_*.acf").ToList();
            }
            catch { continue; }
            foreach (var acf in manifests)
            {
                LibGame? g = null;
                try
                {
                    var st = Vdf.Parse(File.ReadAllText(acf)).Child("AppState");
                    if (st == null) continue;
                    string? id = st.Get("appid"), name = st.Get("name"), dir = st.Get("installdir");
                    if (id == null || name == null || dir == null) continue;
                    if (long.TryParse(st.Get("StateFlags"), out long flags) && (flags & 4) == 0) continue; // 4 = instalado por completo
                    if (id == "228980" || name.StartsWith("Steamworks Common", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase)) continue;
                    string full = Path.Combine(apps, "common", dir);
                    if (!Directory.Exists(full)) continue;
                    g = new LibGame { Store = "Steam", Id = id, Name = name, InstallDir = full };
                }
                catch (Exception swallowed) { Infrastructure.AppLog.Debug("gamelibrary", swallowed); }
                if (g != null) yield return g;
            }
        }
    }

    // ---------------- Epic ----------------

    private static IEnumerable<LibGame> Epic()
    {
        string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(dir)) yield break;
        foreach (var f in Directory.EnumerateFiles(dir, "*.item"))
        {
            LibGame? g = null;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(f));
                var r = doc.RootElement;
                string? S(string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                if (r.TryGetProperty("bIsIncompleteInstall", out var inc) && inc.ValueKind == JsonValueKind.True) continue;
                string? name = S("DisplayName"), loc = S("InstallLocation"), app = S("AppName"), ns = S("CatalogNamespace"), cat = S("CatalogItemId"), exe = S("LaunchExecutable");
                string? mainApp = S("MainGameAppName");
                if (mainApp != null && !string.Equals(mainApp, app, StringComparison.OrdinalIgnoreCase)) continue; // DLC
                if (name == null || loc == null || app == null || !Directory.Exists(loc)) continue;
                string? exePath = !string.IsNullOrEmpty(exe) ? Path.Combine(loc, exe) : null;
                g = new LibGame
                {
                    Store = "Epic Games", Id = app, Name = name, InstallDir = loc,
                    ExePath = exePath != null && File.Exists(exePath) ? exePath : null,
                    LaunchUri = ns != null && cat != null ? $"com.epicgames.launcher://apps/{ns}%3A{cat}%3A{app}?action=launch&silent=true" : null,
                };
            }
            catch (Exception swallowed) { Infrastructure.AppLog.Debug("gamelibrary", swallowed); }
            if (g != null) yield return g;
        }
    }

    // ---------------- GOG ----------------

    private static IEnumerable<LibGame> Gog()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games");
        if (root == null) yield break;
        foreach (var sub in root.GetSubKeyNames())
        {
            LibGame? g = null;
            try
            {
                using var k = root.OpenSubKey(sub);
                string? name = k?.GetValue("gameName") as string, path = k?.GetValue("path") as string, exe = k?.GetValue("exe") as string;
                if (name == null || path == null || !Directory.Exists(path)) continue;
                g = new LibGame
                {
                    Store = "GOG", Id = sub, Name = name, InstallDir = path,
                    ExePath = exe != null && File.Exists(exe) ? exe : null,
                    Args = k?.GetValue("launchParam") as string ?? "",
                };
            }
            catch (Exception swallowed) { Infrastructure.AppLog.Debug("gamelibrary", swallowed); }
            if (g != null) yield return g;
        }
    }

    // ---------------- Ubisoft Connect ----------------

    private static IEnumerable<LibGame> Ubisoft()
    {
        using var root = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs");
        if (root == null) yield break;
        foreach (var sub in root.GetSubKeyNames())
        {
            LibGame? g = null;
            try
            {
                using var k = root.OpenSubKey(sub);
                string? dir = (k?.GetValue("InstallDir") as string)?.Replace('/', '\\').TrimEnd('\\');
                if (dir == null || !Directory.Exists(dir)) continue;
                g = new LibGame { Store = "Ubisoft Connect", Id = sub, Name = Path.GetFileName(dir), InstallDir = dir, LaunchUri = $"uplay://launch/{sub}/0" };
            }
            catch (Exception swallowed) { Infrastructure.AppLog.Debug("gamelibrary", swallowed); }
            if (g != null) yield return g;
        }
    }

    // ---------------- EA App ----------------

    private static IEnumerable<LibGame> EaApp()
    {
        var seenDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string regPath in new[] { @"SOFTWARE\WOW6432Node\EA Games", @"SOFTWARE\EA Games", @"SOFTWARE\Electronic Arts" })
        {
            using var root = Registry.LocalMachine.OpenSubKey(regPath);
            if (root == null) continue;
            foreach (var sub in root.GetSubKeyNames())
            {
                LibGame? g = null;
                try
                {
                    using var k = root.OpenSubKey(sub);
                    string? dir = (k?.GetValue("Install Dir") as string ?? k?.GetValue("InstallLocation") as string)?.TrimEnd('\\');
                    string name = (k?.GetValue("DisplayName") as string) ?? sub;
                    if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || !seenDirs.Add(dir)) continue;
                    g = new LibGame { Store = "EA App", Id = sub, Name = name, InstallDir = dir };
                }
                catch (Exception swallowed) { Infrastructure.AppLog.Debug("gamelibrary", swallowed); }
                if (g != null) yield return g;
            }
        }
        foreach (string uninstPath in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            using var uninst = Registry.LocalMachine.OpenSubKey(uninstPath);
            if (uninst == null) continue;
            foreach (string sub in uninst.GetSubKeyNames())
            {
                LibGame? g = null;
                try
                {
                    using var k = uninst.OpenSubKey(sub);
                    string pub = k?.GetValue("Publisher") as string ?? "";
                    if (!pub.Contains("Electronic Arts", StringComparison.OrdinalIgnoreCase)) continue;
                    string? name = k?.GetValue("DisplayName") as string;
                    string? dir = (k?.GetValue("InstallLocation") as string)?.TrimEnd('\\');
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || !seenDirs.Add(dir)) continue;
                    if (name.Contains("EA app", StringComparison.OrdinalIgnoreCase)) continue;
                    g = new LibGame { Store = "EA App", Id = sub, Name = name, InstallDir = dir };
                }
                catch (Exception swallowed) { Infrastructure.AppLog.Debug("gamelibrary", swallowed); }
                if (g != null) yield return g;
            }
        }
    }

    // ---------------- Battle.net ----------------

    private static IEnumerable<LibGame> BattleNet()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string uninst in new[] { @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" })
        {
            using var root = Registry.LocalMachine.OpenSubKey(uninst);
            if (root == null) continue;
            foreach (var sub in root.GetSubKeyNames())
            {
                LibGame? g = null;
                try
                {
                    using var k = root.OpenSubKey(sub);
                    string? pub = k?.GetValue("Publisher") as string;
                    if (pub == null || (!pub.Contains("Blizzard", StringComparison.OrdinalIgnoreCase) && !pub.Contains("Battle.net", StringComparison.OrdinalIgnoreCase))) continue;
                    string? name = k?.GetValue("DisplayName") as string, dir = (k?.GetValue("InstallLocation") as string)?.TrimEnd('\\');
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir) || !seen.Add(dir)) continue;
                    if (name.Equals("Battle.net", StringComparison.OrdinalIgnoreCase)) continue;
                    g = new LibGame { Store = "Battle.net", Id = sub, Name = name, InstallDir = dir };
                }
                catch (Exception swallowed) { Infrastructure.AppLog.Debug("gamelibrary", swallowed); }
                if (g != null) yield return g;
            }
        }
    }

    // ---------------- Xbox / Microsoft Game Pass ----------------

    private static IEnumerable<LibGame> Xbox()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
        {
            string xboxDir = Path.Combine(d.RootDirectory.FullName, "XboxGames");
            if (Directory.Exists(xboxDir)) roots.Add(xboxDir);
            string gamingRoot = Path.Combine(d.RootDirectory.FullName, ".GamingRoot");
            if (File.Exists(gamingRoot))
            {
                try
                {
                    string raw = File.ReadAllText(gamingRoot, System.Text.Encoding.Unicode).Trim('\0', ' ', '\r', '\n');
                    int idx = raw.IndexOf("RGBX", StringComparison.OrdinalIgnoreCase);
                    if (idx < 0)
                    {
                        foreach (string seg in raw.Split('\0', StringSplitOptions.RemoveEmptyEntries))
                        {
                            string clean = seg.Trim();
                            if (clean.Length >= 2)
                            {
                                string cand = Path.Combine(d.RootDirectory.FullName, clean);
                                if (Directory.Exists(cand)) roots.Add(cand);
                            }
                        }
                    }
                }
                catch (Exception swallowed) { Infrastructure.AppLog.Debug("gamelibrary", swallowed); }
            }
        }
        foreach (string r in roots)
        {
            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(r); }
            catch { continue; }
            foreach (string gameDir in dirs)
            {
                string content = Path.Combine(gameDir, "Content");
                string checkDir = Directory.Exists(content) ? content : gameDir;
                if (!File.Exists(Path.Combine(checkDir, "MicrosoftGame.Config"))) continue;
                string name = Path.GetFileName(gameDir);
                if (!seen.Add(checkDir)) continue;
                yield return new LibGame { Store = "Xbox", Id = name, Name = name, InstallDir = checkDir };
            }
        }
    }

    // ---------------- Riot Client ----------------

    private static IEnumerable<LibGame> Riot()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string riotMeta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Riot Games", "Metadata");
        if (Directory.Exists(riotMeta))
        {
            foreach (string productDir in Directory.EnumerateDirectories(riotMeta))
            {
                LibGame? g = null;
                try
                {
                    string slug = Path.GetFileName(productDir);
                    string yaml = Directory.EnumerateFiles(productDir, "*.product_settings.yaml").FirstOrDefault() ?? "";
                    if (yaml.Length == 0) continue;
                    string txt = File.ReadAllText(yaml);
                    var m = System.Text.RegularExpressions.Regex.Match(txt, @"product_install_full_path:\s*[""']?([^""'\r\n]+)");
                    if (!m.Success) continue;
                    string dir = m.Groups[1].Value.Trim().Replace('/', '\\').TrimEnd('\\');
                    if (!Directory.Exists(dir) || !seen.Add(dir)) continue;
                    string title = slug.StartsWith("valorant", StringComparison.OrdinalIgnoreCase) ? "VALORANT"
                                 : slug.StartsWith("league_of_legends", StringComparison.OrdinalIgnoreCase) ? "League of Legends"
                                 : slug;
                    string productId = slug.Split('.')[0];
                    g = new LibGame { Store = "Riot Client", Id = productId, Name = title, InstallDir = dir, LaunchUri = $"riotclient://launch-product={productId}&patchline=live" };
                }
                catch (Exception swallowed) { Infrastructure.AppLog.Debug("gamelibrary", swallowed); }
                if (g != null) yield return g;
            }
        }
    }
}

/// <summary>Informações da instalação da Steam e edição das "Opções de inicialização" (localconfig.vdf).</summary>
public static class SteamInfo
{
    public static string? SteamPath()
    {
        try
        {
            string? p = null;
            using (var cu = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                p = cu?.GetValue("SteamPath") as string;
            if (p == null)
            {
                using var lm = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
                p = lm?.GetValue("InstallPath") as string;
            }
            if (p != null) p = Path.GetFullPath(p.Replace('/', '\\'));
            if (p != null && Directory.Exists(p)) return p;
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("gamelibrary", swallowed); }
        string def = @"C:\Program Files (x86)\Steam";
        return Directory.Exists(def) ? def : null;
    }

    public static List<string> LibraryFolders(string steam)
    {
        var list = new List<string> { steam };
        try
        {
            string f = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(f))
            {
                var root = Vdf.Parse(File.ReadAllText(f)).Child("libraryfolders");
                if (root != null)
                    foreach (var (_, c) in root.Children)
                    {
                        string? p = c.Get("path");
                        if (p != null)
                        {
                            string norm = Path.GetFullPath(p.Replace('/', '\\')).TrimEnd('\\');
                            if (Directory.Exists(norm) && !list.Contains(norm, StringComparer.OrdinalIgnoreCase)) list.Add(norm);
                        }
                    }
            }
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("gamelibrary", swallowed); }
        return list;
    }

    public static bool IsRunning => Infrastructure.ProcessUtil.IsRunning("steam");

    /// <summary>localconfig.vdf mais recente (a conta que usou a Steam por último).</summary>
    private static string? LocalConfig()
    {
        string? steam = SteamPath();
        if (steam == null) return null;
        string ud = Path.Combine(steam, "userdata");
        if (!Directory.Exists(ud)) return null;
        return Directory.GetDirectories(ud).Select(d => Path.Combine(d, "config", "localconfig.vdf")).Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    private static VdfNode? AppsNode(VdfNode root, bool create)
    {
        VdfNode? n = root.Child("UserLocalConfigStore");
        foreach (var key in new[] { "Software", "Valve", "Steam", "apps" })
        {
            if (n == null) return null;
            n = create ? n.GetOrAddChild(key) : n.Child(key);
        }
        return n;
    }

    public static string? GetLaunchOptions(string appId)
    {
        try
        {
            string? f = LocalConfig();
            if (f == null) return null;
            return AppsNode(Vdf.Parse(File.ReadAllText(f)), false)?.Child(appId)?.Get("LaunchOptions");
        }
        catch { return null; }
    }

    /// <summary>Grava as opções de inicialização do jogo. A Steam precisa estar fechada (senão ela sobrescreve ao sair). Devolve null se deu certo, ou o erro.</summary>
    public static string? SetLaunchOptions(string appId, string options)
    {
        if (IsRunning) return "A Steam está aberta. Feche-a para gravar as opções (ela sobrescreve o arquivo ao sair).";
        string? f = LocalConfig();
        if (f == null) return "Não achei o localconfig.vdf da Steam (entre na Steam ao menos uma vez neste PC).";
        if (DduCleaner.PassesThroughReparse(f))
            return "Arquivo localconfig.vdf atravessa um atalho/reparse não confiável.";
        try
        {
            var root = Vdf.Parse(File.ReadAllText(f));
            var apps = AppsNode(root, true)!;
            var app = apps.GetOrAddChild(appId);
            if (string.IsNullOrWhiteSpace(options)) app.Remove("LaunchOptions"); else app.Set("LaunchOptions", options.Trim());
            string bak = f + ".thg.bak";
            if (!File.Exists(bak)) File.Copy(f, bak, overwrite: false); // backup único do original
            string tmp = f + ".tmp." + Environment.ProcessId;
            File.WriteAllText(tmp, Vdf.Serialize(root), new System.Text.UTF8Encoding(false));
            File.Move(tmp, f, overwrite: true);
            return null;
        }
        catch (Exception ex) { return "Não consegui gravar: " + ex.Message; }
    }

    /// <summary>Pede à Steam para fechar (steam.exe -shutdown) e espera até 25 s.</summary>
    public static async Task<bool> ShutdownAsync()
    {
        string? steam = SteamPath();
        if (steam == null) return false;
        if (!IsRunning) return true; // nada a fechar: não inicia a Steam só para pedir que ela feche
        // Sem administrador, como tudo que é da Steam: o pedido só avisa a Steam que já está aberta.
        var asked = Unelevated.TryStart(Path.Combine(steam, "steam.exe"), "-shutdown", steam);
        if (!asked.Started) { Infrastructure.AppLog.Warn("steam", "Pedido de fechamento não enviado: " + asked.Error); return false; }
        asked.Process?.Dispose();
        for (int i = 0; i < 50 && IsRunning; i++) await Task.Delay(500);
        return !IsRunning;
    }
}
