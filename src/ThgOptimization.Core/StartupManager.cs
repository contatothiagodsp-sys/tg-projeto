using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace ThgOptimization;

/// <summary>Programa que abre junto com o Windows (chave Run do registro ou atalho na pasta Inicializar).</summary>
public sealed class StartupEntry
{
    public string Name { get; init; } = "";
    public string Command { get; init; } = "";
    public string Source { get; init; } = "";          // ex.: "Registro · usuário"
    public bool Machine { get; init; }                 // HKLM / pasta comum: precisa de administrador
    public bool Enabled { get; set; }
    public string Detail { get; init; } = "";          // descrição · fabricante
    public bool FileMissing { get; init; }

    internal string Kind { get; init; } = "";          // Run | Run32 | Folder
    internal string? FilePath { get; init; }           // só para Folder

    public string State => FileMissing ? "ARQUIVO NÃO EXISTE" : Enabled ? "ATIVADO" : "DESATIVADO";
}

/// <summary>Item removido, guardado para "Restaurar removidos".</summary>
public sealed class StartupBackup
{
    public string Kind { get; set; } = "";
    public bool Machine { get; set; }
    public string Name { get; set; } = "";
    public string? Command { get; set; }   // registro
    public string? Backup { get; set; }    // pasta: cópia do atalho em %AppData%\ThgOptimization\Startup
    public string? Original { get; set; }  // pasta: caminho original
}

public sealed class StartupApprovedOrigin
{
    public byte[]? Before { get; set; }
    public byte[]? After { get; set; }
}

public sealed class StartupApprovedBackup
{
    public string Kind { get; set; } = "";
    public bool Machine { get; set; }
    public string Name { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Source { get; set; } = "";
    public StartupApprovedOrigin? Target { get; set; } = new();
    public StartupApprovedOrigin? Override { get; set; }
}

internal enum StartupApprovedHive { User, Machine }

internal interface IStartupApprovedStore
{
    byte[]? Read(StartupApprovedHive hive, string kind, string name);
    void Write(StartupApprovedHive hive, string kind, string name, byte[]? data);
}

/// <summary>
/// Lista, ativa/desativa e remove programas de inicialização. Desativar usa as mesmas chaves StartupApproved do
/// Gerenciador de Tarefas (a entrada continua lá e pode ser religada); remover apaga a entrada, com cópia para desfazer.
/// </summary>
public static class StartupManager
{
    private const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";
    public static string BackupFolder => Path.Combine(AppSettings.Folder, "Startup");

    public static List<StartupEntry> List()
    {
        var list = new List<StartupEntry>();
        ReadRun(list, RegistryHive.CurrentUser, RegistryView.Default, "Run", false, "Registro · usuário");
        ReadRun(list, RegistryHive.LocalMachine, RegistryView.Registry64, "Run", true, "Registro · todos os usuários");
        ReadRun(list, RegistryHive.LocalMachine, RegistryView.Registry32, "Run32", true, "Registro · todos os usuários (32 bits)");
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), false, "Pasta Inicializar · usuário");
        ReadFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), true, "Pasta Inicializar · todos os usuários");
        return list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    private static void ReadRun(List<StartupEntry> list, RegistryHive hive, RegistryView view, string kind, bool machine, string source)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            using var key = baseKey.OpenSubKey(RunPath);
            if (key == null) return;
            foreach (var name in key.GetValueNames())
            {
                if (string.IsNullOrEmpty(name)) continue;
                string cmd = key.GetValue(name)?.ToString() ?? "";
                string? exe = ExeFromCommand(cmd);
                list.Add(new StartupEntry
                {
                    Name = name, Command = cmd, Source = source, Machine = machine, Kind = kind,
                    Enabled = IsApproved(machine, kind, name),
                    Detail = Describe(exe), FileMissing = exe != null && !File.Exists(exe),
                });
            }
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("startupmanager", swallowed); }
    }

    private static void ReadFolder(List<StartupEntry> list, string folder, bool machine, string source)
    {
        try
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
            foreach (var file in Directory.GetFiles(folder))
            {
                string fn = Path.GetFileName(file);
                if (fn.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                string? target = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? ShortcutTarget(file) : null;
                string? exe = target != null ? ExeFromCommand(target) : file;
                list.Add(new StartupEntry
                {
                    Name = Path.GetFileNameWithoutExtension(fn), Command = target ?? file, Source = source, Machine = machine,
                    Kind = "Folder", FilePath = file,
                    Enabled = IsApproved(machine, "StartupFolder", fn),
                    Detail = Describe(exe), FileMissing = target != null && exe != null && !File.Exists(exe),
                });
            }
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("startupmanager", swallowed); }
    }

    // ----- ativar / desativar (StartupApproved, como o Gerenciador de Tarefas) -----

    private static string ApprovedKind(StartupEntry e) => e.Kind == "Folder" ? "StartupFolder" : e.Kind;
    private static string ApprovedName(StartupEntry e) => e.Kind == "Folder" ? Path.GetFileName(e.FilePath!) : e.Name;

    private sealed class RegistryStartupApprovedStore : IStartupApprovedStore
    {
        public static readonly RegistryStartupApprovedStore Instance = new();

        private static RegistryKey Root(StartupApprovedHive hive) =>
            hive == StartupApprovedHive.Machine ? Registry.LocalMachine : Registry.CurrentUser;

        public byte[]? Read(StartupApprovedHive hive, string kind, string name)
        {
            using var key = Root(hive).OpenSubKey(ApprovedPath + kind);
            return key?.GetValue(name) as byte[];
        }

        public void Write(StartupApprovedHive hive, string kind, string name, byte[]? data)
        {
            string sub = ApprovedPath + kind;
            if (data == null)
            {
                using var key = Root(hive).OpenSubKey(sub, writable: true);
                key?.DeleteValue(name, throwOnMissingValue: false);
                return;
            }
            using var write = Root(hive).CreateSubKey(sub);
            write.SetValue(name, data, RegistryValueKind.Binary);
        }
    }

    internal static string ApprovedLabel(StartupApprovedBackup b) =>
        !string.IsNullOrWhiteSpace(b.DisplayName) ? b.DisplayName : b.Name ?? "";

    internal static bool IsValidApprovedBackup(StartupApprovedBackup? b) =>
        b != null && !string.IsNullOrWhiteSpace(b.Name) && b.Name.Length <= 1024
        && b.Name.IndexOf('\0') < 0 && b.Kind is "Run" or "Run32" or "StartupFolder"
        && b.Target != null;

    internal static StartupApprovedBackup CloneApprovedBackup(StartupApprovedBackup b) => new()
    {
        Kind = b.Kind, Machine = b.Machine, Name = b.Name, DisplayName = b.DisplayName, Source = b.Source,
        Target = b.Target == null ? null : new StartupApprovedOrigin { Before = CopyBytes(b.Target.Before), After = CopyBytes(b.Target.After) },
        Override = b.Override == null ? null : new StartupApprovedOrigin { Before = CopyBytes(b.Override.Before), After = CopyBytes(b.Override.After) },
    };

    private static byte[]? CopyBytes(byte[]? bytes) => bytes == null ? null : (byte[])bytes.Clone();
    private static bool BytesEqual(byte[]? a, byte[]? b) =>
        a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);

    private static StartupApprovedBackup? FindApprovedBackup(AppSettings settings, bool machine, string kind, string name) =>
        settings.Read(x => x.StartupApproved.FirstOrDefault(b => b != null && b.Machine == machine && b.Kind == kind && b.Name == name));

    private static bool IsApproved(bool machine, string kind, string name)
    {
        try
        {
            static bool CheckHive(RegistryKey root, string subKey, string entry)
            {
                using var key = root.OpenSubKey(subKey);
                return key?.GetValue(entry) is not byte[] { Length: > 0 } b || (b[0] & 1) == 0;
            }
            string path = ApprovedPath + kind;
            if (!machine) return CheckHive(Registry.CurrentUser, path, name);
            // No Windows, itens de HKLM desativados no Gerenciador de Tarefas gravam override em HKCU\...\StartupApproved.
            return CheckHive(Registry.LocalMachine, path, name) && CheckHive(Registry.CurrentUser, path, name);
        }
        catch { return true; }
    }

    public static void SetEnabled(StartupEntry e, bool enabled, AppSettings settings) =>
        SetEnabledCore(e, enabled, settings, RegistryStartupApprovedStore.Instance);

    internal static void SetEnabledCore(StartupEntry e, bool enabled, AppSettings settings, IStartupApprovedStore store, Action? save = null)
    {
        string kind = ApprovedKind(e);
        string name = ApprovedName(e);
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidOperationException("Item de inicialização sem nome.");
        var targetHive = e.Machine ? StartupApprovedHive.Machine : StartupApprovedHive.User;
        var data = new byte[12];
        data[0] = enabled ? (byte)2 : (byte)3;
        if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);

        byte[]? targetNow = store.Read(targetHive, kind, name);
        byte[]? overrideNow = e.Machine ? store.Read(StartupApprovedHive.User, kind, name) : null;
        var existing = FindApprovedBackup(settings, e.Machine, kind, name);
        var beforeTarget = existing?.Target != null ? CopyBytes(existing.Target.Before) : CopyBytes(targetNow);
        var beforeOverride = existing?.Override != null ? CopyBytes(existing.Override.Before) : (e.Machine ? CopyBytes(overrideNow) : null);
        var afterTarget = CopyBytes(data);
        var afterOverride = e.Machine ? (enabled ? null : CopyBytes(overrideNow)) : null;

        bool needsBackup = !BytesEqual(beforeTarget, afterTarget) || (e.Machine && !BytesEqual(beforeOverride, afterOverride));
        var updated = needsBackup
            ? new StartupApprovedBackup
            {
                Kind = kind, Machine = e.Machine, Name = name,
                DisplayName = string.IsNullOrWhiteSpace(e.Name) ? name : e.Name,
                Source = e.Source,
                Target = new StartupApprovedOrigin { Before = beforeTarget, After = afterTarget },
                Override = e.Machine ? new StartupApprovedOrigin { Before = beforeOverride, After = afterOverride } : null,
            }
            : null;
        var oldSnapshot = existing == null ? null : CloneApprovedBackup(existing);
        bool recordChanged = existing != null || updated != null;
        if (recordChanged)
        {
            settings.Mutate(() =>
            {
                settings.StartupApproved.RemoveAll(b => b != null && b.Machine == e.Machine && b.Kind == kind && b.Name == name);
                if (updated != null) settings.StartupApproved.Add(updated);
            });
            try { (save ?? settings.Save)(); }
            catch
            {
                settings.Mutate(() =>
                {
                    settings.StartupApproved.RemoveAll(b => b != null && b.Machine == e.Machine && b.Kind == kind && b.Name == name);
                    if (oldSnapshot != null) settings.StartupApproved.Add(oldSnapshot);
                });
                throw;
            }
        }

        store.Write(targetHive, kind, name, data);
        if (e.Machine && enabled && overrideNow != null)
            store.Write(StartupApprovedHive.User, kind, name, null);
        e.Enabled = enabled;
    }

    public static IReadOnlyList<string> RestoreApproved(AppSettings settings) => RestoreApprovedCore(settings);

    internal static IReadOnlyList<string> RestoreApprovedCore(AppSettings settings, IStartupApprovedStore? store = null, Action? save = null)
    {
        store ??= RegistryStartupApprovedStore.Instance;
        var backups = settings.Read(x => x.StartupApproved.Where(b => b != null).Select(CloneApprovedBackup).ToList());
        var failures = new List<string>();
        var removed = new List<StartupApprovedBackup>();
        foreach (var b in backups)
        {
            string label = ApprovedLabel(b);
            if (!IsValidApprovedBackup(b) || b.Target == null)
            {
                failures.Add($"Cópia de inicialização inválida ({label}): mantida pendente.");
                continue;
            }
            var origins = new List<(StartupApprovedHive Hive, StartupApprovedOrigin Origin)>
            {
                (b.Machine ? StartupApprovedHive.Machine : StartupApprovedHive.User, b.Target),
            };
            if (b.Machine && b.Override != null) origins.Add((StartupApprovedHive.User, b.Override));

            bool conflict = false;
            foreach (var (hive, origin) in origins)
            {
                if (BytesEqual(origin.Before, origin.After)) continue;
                var current = store.Read(hive, b.Kind, b.Name);
                if (BytesEqual(current, origin.After) || BytesEqual(current, origin.Before)) continue;
                failures.Add($"{label}: StartupApproved foi alterado fora do tHg e foi preservado.");
                conflict = true;
                break;
            }
            if (conflict) continue;

            bool confirmed = true;
            foreach (var (hive, origin) in origins)
            {
                if (BytesEqual(origin.Before, origin.After)) continue;
                try
                {
                    var current = store.Read(hive, b.Kind, b.Name);
                    if (BytesEqual(current, origin.Before)) continue;
                    store.Write(hive, b.Kind, b.Name, CopyBytes(origin.Before));
                    var reread = store.Read(hive, b.Kind, b.Name);
                    if (!BytesEqual(reread, origin.Before))
                    {
                        failures.Add($"{label}: não foi possível confirmar a restauração do estado anterior.");
                        confirmed = false;
                        break;
                    }
                }
                catch (Exception ex)
                {
                    Infrastructure.AppLog.Warn("startupmanager", ex);
                    failures.Add($"{label}: {Infrastructure.FriendlyError.Of(ex)}");
                    confirmed = false;
                    break;
                }
            }
            if (!confirmed) continue;
            settings.Mutate(() => settings.StartupApproved.RemoveAll(x => x != null && x.Machine == b.Machine && x.Kind == b.Kind && x.Name == b.Name));
            removed.Add(b);
        }
        if (removed.Count > 0)
        {
            try { (save ?? settings.Save)(); }
            catch (Exception ex)
            {
                Infrastructure.AppLog.Warn("startupmanager", ex);
                settings.Mutate(() =>
                {
                    foreach (var b in removed)
                        if (!settings.StartupApproved.Any(x => x != null && x.Machine == b.Machine && x.Kind == b.Kind && x.Name == b.Name))
                            settings.StartupApproved.Add(CloneApprovedBackup(b));
                });
                failures.Add("Não foi possível salvar a limpeza das cópias de inicialização: " + Infrastructure.FriendlyError.Of(ex));
            }
        }
        return failures;
    }

    [Obsolete("Use SetEnabled(entry, enabled, settings) para registrar o estado anterior.")]
    public static void SetEnabled(StartupEntry e, bool enabled)
    {
        var data = new byte[12];
        data[0] = enabled ? (byte)2 : (byte)3;
        if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
        string sub = ApprovedPath + ApprovedKind(e);
        string name = ApprovedName(e);
        using var key = (e.Machine ? Registry.LocalMachine : Registry.CurrentUser).CreateSubKey(sub);
        key.SetValue(name, data, RegistryValueKind.Binary);
        if (e.Machine && enabled)
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(sub, writable: true);
            hkcu?.DeleteValue(name, throwOnMissingValue: false);
        }
        e.Enabled = enabled;
    }

    // ----- remover / restaurar -----

    public static StartupBackup Remove(StartupEntry e)
    {
        StartupBackup b;
        if (e.Kind == "Folder")
        {
            Directory.CreateDirectory(BackupFolder);
            if (DduCleaner.PassesThroughReparse(BackupFolder))
                throw new UnauthorizedAccessException($"A pasta de backup {BackupFolder} passa por um atalho/reparse point.");
            string fileName = Path.GetFileName(e.FilePath!);
            string copy = Path.Combine(BackupFolder, $"{DateTime.Now:yyyyMMdd-HHmmss}-{fileName}");
            if (File.Exists(copy))
                copy = Path.Combine(BackupFolder, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}-{fileName}");
            File.Move(e.FilePath!, copy, overwrite: true);
            b = new StartupBackup { Kind = e.Kind, Machine = e.Machine, Name = e.Name, Backup = copy, Original = e.FilePath };
        }
        else
        {
            using var baseKey = RegistryKey.OpenBaseKey(e.Machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser,
                                                        e.Kind == "Run32" ? RegistryView.Registry32 : e.Machine ? RegistryView.Registry64 : RegistryView.Default);
            using var key = baseKey.OpenSubKey(RunPath, writable: true)
                            ?? throw new InvalidOperationException("Chave Run não encontrada.");
            key.DeleteValue(e.Name);
            b = new StartupBackup { Kind = e.Kind, Machine = e.Machine, Name = e.Name, Command = e.Command };
        }
        try
        {
            using var ap = (e.Machine ? Registry.LocalMachine : Registry.CurrentUser).OpenSubKey(ApprovedPath + ApprovedKind(e), writable: true);
            ap?.DeleteValue(ApprovedName(e), throwOnMissingValue: false);
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("startupmanager", swallowed); }
        return b;
    }

    private static bool IsDirectChildOf(string filePath, string parentDir)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(parentDir)) return false;
        string fullFile = Path.GetFullPath(filePath);
        string fullDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(parentDir));
        return string.Equals(Path.GetDirectoryName(fullFile), fullDir, StringComparison.OrdinalIgnoreCase);
    }

    public static void Restore(StartupBackup b)
    {
        if (b.Kind == "Folder")
        {
            if (b.Backup == null || b.Original == null || !File.Exists(b.Backup)) return;
            string expectedStartupDir = Environment.GetFolderPath(b.Machine ? Environment.SpecialFolder.CommonStartup : Environment.SpecialFolder.Startup);
            if (!IsDirectChildOf(b.Backup, BackupFolder) || !IsDirectChildOf(b.Original, expectedStartupDir))
                throw new UnauthorizedAccessException("Caminho de restauração de inicialização fora da pasta permitida.");
            if (DduCleaner.PassesThroughReparse(b.Backup) || DduCleaner.PassesThroughReparse(expectedStartupDir))
                throw new UnauthorizedAccessException("Restauração recusada: o caminho contém atalho/reparse point.");
            Directory.CreateDirectory(expectedStartupDir);
            File.Move(Path.GetFullPath(b.Backup), Path.GetFullPath(b.Original), overwrite: true);
            return;
        }
        if (b.Kind is not ("Run" or "Run32") || string.IsNullOrWhiteSpace(b.Name)) return;
        using var baseKey = RegistryKey.OpenBaseKey(b.Machine ? RegistryHive.LocalMachine : RegistryHive.CurrentUser,
                                                    b.Kind == "Run32" ? RegistryView.Registry32 : b.Machine ? RegistryView.Registry64 : RegistryView.Default);
        using var key = baseKey.CreateSubKey(RunPath);
        key.SetValue(b.Name, b.Command ?? "", RegistryValueKind.String);
    }

    // ----- utilidades -----

    /// <summary>Extrai o executável da linha de comando ("C:\x\a.exe" -min  →  C:\x\a.exe).</summary>
    public static string? ExeFromCommand(string cmd)
    {
        cmd = Environment.ExpandEnvironmentVariables(cmd.Trim());
        if (cmd.Length == 0) return null;
        string path;
        if (cmd[0] == '"')
        {
            int end = cmd.IndexOf('"', 1);
            if (end <= 1) return null;
            path = cmd[1..end];
        }
        else
        {
            var m = System.Text.RegularExpressions.Regex.Match(cmd, @"^(.+?\.(?:exe|bat|cmd|com))(?=\s|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (m.Success) path = m.Groups[1].Value;
            else
            {
                int sp = cmd.IndexOf(' ');
                path = sp > 0 ? cmd[..sp] : cmd;
            }
        }
        if (Path.IsPathRooted(path)) return path;
        // "rundll32.exe ..." e afins: procura no System32; se não achar, não dá para saber onde está
        string sys = Path.Combine(Environment.SystemDirectory, path);
        return File.Exists(sys) ? sys : null;
    }

    private static string Describe(string? exe)
    {
        try
        {
            if (exe == null || !File.Exists(exe)) return "";
            var v = FileVersionInfo.GetVersionInfo(exe);
            return string.Join(" · ", new[] { v.FileDescription, v.CompanyName }
                .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).Distinct());
        }
        catch { return ""; }
    }

    private static string? ShortcutTarget(string lnk)
    {
        object? shellObj = null, scObj = null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return null;
            shellObj = Activator.CreateInstance(type)!;
            dynamic shell = shellObj;
            scObj = shell.CreateShortcut(lnk);
            dynamic sc = scObj;
            string target = sc.TargetPath;
            string args = sc.Arguments;
            if (string.IsNullOrEmpty(target)) return null;
            return string.IsNullOrEmpty(args) ? target : $"\"{target}\" {args}";
        }
        catch { return null; }
        finally
        {
            if (scObj != null && System.Runtime.InteropServices.Marshal.IsComObject(scObj))
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(scObj);
            if (shellObj != null && System.Runtime.InteropServices.Marshal.IsComObject(shellObj))
                System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shellObj);
        }
    }
}
