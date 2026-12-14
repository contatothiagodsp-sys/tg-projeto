using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using ThgOptimization.Infrastructure;

namespace ThgOptimization;

/// <summary>
/// Pastas do tHg que só administradores (e o SYSTEM) podem alterar, em %ProgramData%\tHgOptimization.
///
/// Por quê: o tHg roda como administrador. Tudo que ele executa ou carrega (instaladores baixados, drivers, a DLL do iCUE)
/// e tudo que ele lê para decidir o que executar (settings.json: programas auxiliares, instalador pendente, valores a
/// restaurar) não pode ficar numa pasta que um programa comum, sem administrador, consiga trocar. Antes isso ficava em
/// %AppData% e %TEMP%, onde qualquer processo do usuário escreve: um malware sem privilégio poderia trocar um instalador
/// entre a verificação e a execução, ou incluir um "programa auxiliar" e ganhar administrador.
/// </summary>
public static class SecureFolder
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "tHgOptimization");

    internal static readonly object Gate = new();
    private static readonly HashSet<string> Done = new(StringComparer.OrdinalIgnoreCase);
    [ThreadStatic] private static List<string>? _pendingWarnings;

    private const int GenericAll = 0x10000000, GenericWrite = 0x40000000;
    // Quem não é SYSTEM nem administrador não pode ter nenhum destes direitos: cada um permite trocar o conteúdo ou as próprias regras.
    private const int WriteLikeRights = (int)(FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes
                                              | FileSystemRights.WriteAttributes | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.Delete
                                              | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership)
                                        | GenericAll | GenericWrite;

    internal static bool IsElevated
    {
        get
        {
            try { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); }
            catch { return false; }
        }
    }

    /// <summary>Caminho que <see cref="User"/> usaria neste processo, sem criar nem verificar a pasta no disco.</summary>
    internal static string UserPathOnly()
    {
        string sid = WindowsIdentity.GetCurrent().User?.Value ?? "default";
        return IsElevated
            ? Path.Combine(Root, "users", sid)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "tHgOptimization", "users", sid);
    }

    /// <summary>Pasta protegida do usuário atual (%LocalAppData% quando UI roda sem elevação; %ProgramData% quando elevado).</summary>
    public static string User
    {
        get
        {
            if (!IsElevated)
            {
                string localRoot = UserPathOnly();
                Directory.CreateDirectory(localRoot);
                if (DduCleaner.PassesThroughReparse(localRoot))
                    throw new UnauthorizedAccessException($"A pasta local {localRoot} contém um atalho/reparse point.");
                return localRoot;
            }
            string sid = WindowsIdentity.GetCurrent().User?.Value ?? "default";
            return Secure(Root, Path.Combine("users", sid), EnsureTrustedPrivate, VerifyTrustedDirectory);
        }
    }

    /// <summary>
    /// Pasta protegida (criada e travada quando elevado; acessível somente leitura quando UI roda sem elevação).
    /// </summary>
    public static string Get(string sub)
    {
        if (!IsElevated)
        {
            string candidate = Path.Combine(Root, sub);
            if (Directory.Exists(candidate))
            {
                var di = new DirectoryInfo(candidate);
                if (!di.Attributes.HasFlag(FileAttributes.ReparsePoint)) return candidate;
            }
            string localSub = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "tHgOptimization", sub);
            Directory.CreateDirectory(localSub);
            if (DduCleaner.PassesThroughReparse(localSub))
                throw new UnauthorizedAccessException($"A pasta local {localSub} contém um atalho/reparse point.");
            return localSub;
        }
        return Secure(Root, sub, EnsureTrusted, VerifyTrustedDirectory);
    }

    /// <summary>Protege e confere cada nível, da raiz até a pasta pedida. Só entra no cache o que passou pela conferência.</summary>
    internal static string Secure(string root, string sub, Action<string> ensure, Action<string> verify)
    {
        string dir = Path.Combine(root, sub);
        var warnings = new List<string>();
        Exception? failure = null;
        lock (Gate)
        {
            if (Done.Contains(dir) && Directory.Exists(dir)) return dir;
            var prevWarnings = _pendingWarnings;
            _pendingWarnings = warnings;
            try
            {
                string level = root;
                ensure(level);
                verify(level);
                foreach (string part in sub.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
                {
                    level = Path.Combine(level, part);
                    ensure(level);
                    verify(level);
                }
                Done.Add(dir);
            }
            catch (Exception ex) { failure = ex; }
            finally { _pendingWarnings = prevWarnings; }
        }
        // Fora da trava: o registro fica nesta mesma pasta, então AppLog segura a trava dele e pede esta. Registrar aqui dentro seria um deadlock.
        foreach (string w in warnings)
            AppLog.Warn("secure-folder", w);
        if (failure == null) return dir;
        AppLog.Error("secure-folder", $"{dir}: {failure.GetType().Name}: {failure.Message}");
        throw new UnauthorizedAccessException($"Não foi possível garantir a proteção da pasta {dir}: {failure.Message}", failure);
    }

    internal static void EnsureTrusted(string dir) => EnsureTrustedCore(dir, allowUsersRead: true);

    internal static void EnsureTrustedPrivate(string dir) => EnsureTrustedCore(dir, allowUsersRead: false);

    private static void EnsureTrustedCore(string dir, bool allowUsersRead)
    {
        var info = new DirectoryInfo(dir);
        SecurityIdentifier? currentUser = CurrentUserSid();
        if (info.Exists && (!IsTrustedOwner(info) || info.Attributes.HasFlag(FileAttributes.ReparsePoint)
                            || EnsureChildrenOrFindProblem(info, currentUser) != null))
        {
            // Criada por outro usuário, contém item não confiável ou é um atalho de pasta: tira do caminho e cria uma nova, nossa.
            string quarantine = UniqueQuarantinePath(dir);
            Directory.Move(dir, quarantine);
            info = new DirectoryInfo(dir);
        }

        var sec = TrustedRules(allowUsersRead);
        sec.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        // Criada já com as regras: em %ProgramData% um usuário comum pode escrever em pastas novas até o ACL ser trocado.
        if (!info.Exists) { info.Create(sec); return; }
        try { info.SetAccessControl(sec); }
        // O Windows recusou a dona: aplica só as regras. Se a dona atual não servir, VerifyTrustedDirectory recusa a pasta.
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException) { info.SetAccessControl(TrustedRules(allowUsersRead)); }
    }

    private static string UniqueQuarantinePath(string dir)
    {
        string basePath = dir + ".nao-confiavel-" + DateTime.Now.ToString("yyyyMMddHHmmss");
        if (!Directory.Exists(basePath) && !File.Exists(basePath)) return basePath;
        for (int i = 1; i < 1000; i++)
        {
            string candidate = $"{basePath}-{i}";
            if (!Directory.Exists(candidate) && !File.Exists(candidate)) return candidate;
        }
        return $"{basePath}-{Guid.NewGuid():N}";
    }

    internal static bool IsQuarantineDirectoryName(string name)
    {
        int idx = name.IndexOf(".nao-confiavel-", StringComparison.OrdinalIgnoreCase);
        if (idx <= 0) return false;
        string suffix = name[(idx + ".nao-confiavel-".Length)..];
        return suffix.Length >= 14 && suffix[..14].All(char.IsAsciiDigit);
    }

    private static DirectorySecurity TrustedRules(bool allowUsersRead = true)
    {
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
        if (allowUsersRead)
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null), FileSystemRights.ReadAndExecute, inherit, PropagationFlags.None, AccessControlType.Allow));
        return sec;
    }

    /// <summary>Relê do disco o que ficou gravado: o que vale é o estado real da pasta, não o que foi pedido ao Windows.</summary>
    internal static void VerifyTrustedDirectory(string dir)
    {
        var info = new DirectoryInfo(dir);
        if (!info.Exists) throw new DirectoryNotFoundException($"A pasta {dir} não existe.");
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new UnauthorizedAccessException($"A pasta {dir} é um atalho.");
        if (FindAclProblem(info.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access)) is string problem)
            throw new UnauthorizedAccessException($"{dir}: {problem}");
        if (FindFirstChildProblem(info) is string childProblem)
            throw new UnauthorizedAccessException($"{dir}: {childProblem}");
    }

    internal enum ChildAclAction
    {
        Ok,
        FixOwner,
        Quarantine,
    }

    internal readonly record struct ChildAclCheck(ChildAclAction Action, string? Detail = null);

    internal static string? FindFirstChildProblem(DirectoryInfo dir) =>
        EnsureChildrenOrFindProblem(dir, currentUserSid: null);

    internal static string? EnsureChildrenOrFindProblem(
        DirectoryInfo dir,
        SecurityIdentifier? currentUserSid,
        Action<FileSystemInfo, SecurityIdentifier>? setOwner = null,
        Func<FileSystemInfo, FileSystemSecurity>? readSecurity = null)
    {
        try
        {
            var adminsSid = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var reader = readSecurity ?? ReadEntrySecurity;
            foreach (var entry in dir.EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = 0, RecurseSubdirectories = false }))
            {
                if (entry is DirectoryInfo && IsQuarantineDirectoryName(entry.Name))
                    continue;
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    return $"{entry.Name}: é um atalho/reparse point";

                FileSystemSecurity sec = reader(entry);
                var check = InspectChildAcl(sec, currentUserSid, isReparsePoint: false);
                switch (check.Action)
                {
                    case ChildAclAction.Ok:
                        continue;
                    case ChildAclAction.Quarantine:
                        return $"{entry.Name}: {check.Detail}";
                    case ChildAclAction.FixOwner:
                        string oldOwner = (sec.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier)?.Value ?? "desconhecida";
                        (setOwner ?? SetEntryOwner)(entry, adminsSid);
                        FileSystemSecurity reread = reader(entry);
                        var verified = InspectChildAcl(reread, currentUserSid: null, isReparsePoint: false);
                        if (verified.Action != ChildAclAction.Ok)
                            return $"{entry.Name}: troca de dona não confirmada ({verified.Detail})";
                        EmitWarn($"{entry.Name}: dona corrigida de {oldOwner} para Administradores.");
                        continue;
                }
            }
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return ex.Message;
        }
    }

    private static FileSystemSecurity ReadEntrySecurity(FileSystemInfo entry) => entry switch
    {
        DirectoryInfo subDir => subDir.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access),
        FileInfo file => file.GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access),
        _ => throw new UnauthorizedAccessException($"{entry.Name}: item inesperado."),
    };

    private static void SetEntryOwner(FileSystemInfo entry, SecurityIdentifier newOwner)
    {
        switch (entry)
        {
            case DirectoryInfo subDir:
            {
                var sec = new DirectorySecurity();
                sec.SetOwner(newOwner);
                subDir.SetAccessControl(sec);
                break;
            }
            case FileInfo file:
            {
                var sec = new FileSecurity();
                sec.SetOwner(newOwner);
                file.SetAccessControl(sec);
                break;
            }
            default:
                throw new UnauthorizedAccessException($"{entry.Name}: item inesperado.");
        }
    }

    private static void EmitWarn(string message)
    {
        if (_pendingWarnings != null) _pendingWarnings.Add(message);
        else if (!Monitor.IsEntered(Gate)) AppLog.Warn("secure-folder", message);
    }

    private static SecurityIdentifier? CurrentUserSid()
    {
        try { return WindowsIdentity.GetCurrent().User; }
        catch { return null; }
    }

    /// <summary>
    /// Classifica um arquivo ou subpasta imediato em Ok, FixOwner (dona = usuário atual só com regras herdadas) ou Quarantine.
    /// Ordem: (a) reparse point, (b) regras protegidas, (c) escrita explícita para não privilegiado,
    /// (f) escrita herdada para não privilegiado, (d) dona = usuário atual, (e) outra dona.
    /// </summary>
    internal static ChildAclCheck InspectChildAcl(FileSystemSecurity sec, SecurityIdentifier? currentUserSid, bool isReparsePoint = false)
    {
        if (isReparsePoint)
            return new(ChildAclAction.Quarantine, "é um atalho/reparse point");

        if (sec.AreAccessRulesProtected)
        {
            // Subpastas próprias do SecureFolder já protegidas com FindAclProblem == null continuam válidas.
            if (sec is DirectorySecurity dirSec && FindAclProblem(dirSec) == null)
                return new(ChildAclAction.Ok);
            return new(ChildAclAction.Quarantine, "tem regras protegidas");
        }

        foreach (FileSystemAccessRule rule in sec.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow) continue;
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (!IsPrivileged(sid) && ((int)rule.FileSystemRights & WriteLikeRights) != 0)
            {
                string kind = rule.IsInherited ? "regra herdada" : "regra explícita";
                return new(ChildAclAction.Quarantine, $"{sid.Value} pode alterar o item ({kind})");
            }
        }

        var owner = sec.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner == null)
            return new(ChildAclAction.Quarantine, "a dona não é confiável (desconhecida)");
        if (IsPrivileged(owner))
            return new(ChildAclAction.Ok);
        if (currentUserSid != null && owner == currentUserSid)
            return new(ChildAclAction.FixOwner, $"dona anterior {owner.Value}");

        return new(ChildAclAction.Quarantine, $"a dona não é confiável ({owner.Value})");
    }

    /// <summary>O que impede um arquivo ou subpasta imediato de ser confiável; null se está certo.</summary>
    internal static string? FindChildAclProblem(FileSystemSecurity sec, bool isReparsePoint = false)
    {
        var check = InspectChildAcl(sec, currentUserSid: null, isReparsePoint);
        return check.Action == ChildAclAction.Ok ? null : check.Detail;
    }

    /// <summary>O que impede estas regras de proteger a pasta; null se estão certas.</summary>
    internal static string? FindAclProblem(DirectorySecurity sec)
    {
        // A dona sempre pode reescrever as regras. Uma conta de usuário não serve: sob o UAC, os programas dela sem elevação têm essa conta no token.
        var owner = sec.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner == null || !IsPrivileged(owner)) return $"a dona não é confiável ({owner?.Value ?? "desconhecida"})";
        if (!sec.AreAccessRulesProtected) return "as regras ainda herdam da pasta acima";

        bool system = false, admins = false;
        foreach (FileSystemAccessRule rule in sec.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)))
        {
            if (rule.AccessControlType != AccessControlType.Allow) continue;
            var sid = (SecurityIdentifier)rule.IdentityReference;
            int mask = (int)rule.FileSystemRights;
            if (!IsPrivileged(sid))
            {
                if ((mask & WriteLikeRights) != 0) return $"{sid.Value} pode alterar a pasta";
                continue;
            }
            bool full = (mask & GenericAll) != 0 || (rule.FileSystemRights & FileSystemRights.FullControl) == FileSystemRights.FullControl;
            bool appliesHereAndBelow = !rule.PropagationFlags.HasFlag(PropagationFlags.InheritOnly)
                                       && rule.InheritanceFlags == (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit);
            if (full && appliesHereAndBelow)
            {
                system |= sid.IsWellKnown(WellKnownSidType.LocalSystemSid);
                admins |= sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
            }
        }
        return system && admins ? null : "faltam as regras de SYSTEM e dos administradores";
    }

    private static bool IsPrivileged(SecurityIdentifier sid) =>
        sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);

    internal static bool IsTrustedOwnerSid(SecurityIdentifier? owner) =>
        owner != null && (owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid)
                          || owner.IsWellKnown(WellKnownSidType.LocalSystemSid)
                          || owner.IsWellKnown(WellKnownSidType.AccountAdministratorSid));

    private static bool IsTrustedOwner(DirectoryInfo d)
    {
        try
        {
            var owner = d.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            return IsTrustedOwnerSid(owner);
        }
        catch { return false; }
    }
}
