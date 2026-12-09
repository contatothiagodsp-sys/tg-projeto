using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ThgOptimization;

/// <summary>Resultado de <see cref="Unelevated.TryStart"/>: ou o programa abriu sem administrador, ou não abriu (com o motivo).</summary>
public readonly record struct UnelevatedResult(bool Started, Process? Process, string? Error)
{
    public static UnelevatedResult Ok(Process? p) => new(true, p, null);
    public static UnelevatedResult Fail(string error) => new(false, null, error);
}

/// <summary>
/// Abre um programa SEM privilégio de administrador, com o mesmo token da Área de Trabalho (Explorer), mesmo o tHg rodando
/// elevado. Jogos e programas auxiliares não devem herdar administrador: é o que launchers como Steam esperam, evita
/// que um programa comprometido ganhe o PC inteiro e mantém arrastar-e-soltar e atalhos funcionando entre janelas.
/// É o método recomendado pela Microsoft (token do shell + CreateProcessWithTokenW).
/// Se não der para garantir o token comum, NÃO abre: abrir "do jeito normal" a partir do tHg daria administrador ao programa.
/// Quem chama avisa o usuário, que continua podendo abrir o programa pelo próprio Windows.
/// </summary>
public static class Unelevated
{
    /// <summary>Costura de teste: a criação real do processo com o token do Explorer.</summary>
    internal static Func<string, string, string?, Process?> ShellTokenStarter = StartWithShellToken;

    /// <summary>Abre sem administrador ou devolve a falha. Nunca cai para uma abertura elevada.</summary>
    public static UnelevatedResult TryStart(string exe, string args, string? workingDir)
    {
        if (string.IsNullOrWhiteSpace(exe) || exe.IndexOfAny(['"', '\0', '\r', '\n']) >= 0)
            return UnelevatedResult.Fail("Nenhum programa informado.");
        try
        {
            // UI Avalonia roda sem elevação (asInvoker): pode iniciar processos comuns diretamente.
            if (!SecureFolder.IsElevated && ReferenceEquals(ShellTokenStarter, (Func<string, string, string?, Process?>)StartWithShellToken))
            {
                var psi = new ProcessStartInfo(exe, args ?? "")
                {
                    WorkingDirectory = workingDir ?? "",
                };
                var proc = new Process { StartInfo = psi };
                if (!proc.Start())
                {
                    proc.Dispose();
                    return UnelevatedResult.Fail("O Windows não iniciou o programa.");
                }
                return UnelevatedResult.Ok(proc);
            }
            return UnelevatedResult.Ok(ShellTokenStarter(exe, args ?? "", workingDir));
        }
        catch (Exception ex)
        {
            // Só o nome do arquivo: caminho completo e argumentos podem trazer nome de usuário, contas e chaves.
            Infrastructure.AppLog.Warn("abrir-sem-admin", $"{SafeName(exe)}: {ex.GetType().Name}: {ex.Message}");
            return UnelevatedResult.Fail(Explain(ex));
        }
    }

    /// <summary>Caminho completo do Explorer: CreateProcessWithTokenW não procura o programa no PATH.</summary>
    internal static string ExplorerPath => System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

    /// <summary>O Explorer não abre endereços maiores que isto (limite de URL do Windows).</summary>
    internal const int MaxShellTarget = 2000;

    /// <summary>
    /// Abre uma pasta, um arquivo ou um endereço pelo Explorer do usuário: o programa que atende (navegador, launcher de jogos,
    /// leitor de relatório) nasce sem o administrador do tHg. Abrir direto pelo tHg daria administrador a ele.
    /// </summary>
    public static UnelevatedResult OpenInShell(string target)
    {
        if (!IsShellTarget(target)) return UnelevatedResult.Fail("O endereço não pode ser aberto pelo Windows (vazio, longo demais ou com caracteres inválidos).");
        if (!SecureFolder.IsElevated && ReferenceEquals(ShellTokenStarter, (Func<string, string, string?, Process?>)StartWithShellToken)
            && TryShellDispatchExecute(target))
        {
            return UnelevatedResult.Ok(null);
        }
        var res = TryStart(ExplorerPath, $"\"{target}\"", null);
        if (!res.Started && !SecureFolder.IsElevated && TryShellDispatchExecute(target))
            return UnelevatedResult.Ok(null);
        try { res.Process?.Dispose(); } catch { }
        return res with { Process = null };
    }

    /// <summary>Página da internet no navegador padrão, sem administrador. Só http e https: nada que o Windows possa executar.</summary>
    public static UnelevatedResult OpenUrl(string url) =>
        IsWebUrl(url) ? OpenInShell(url) : UnelevatedResult.Fail("O endereço não é uma página da internet (http ou https).");

    /// <summary>Endereço de launcher (steam://, com.epicgames.launcher://, uplay://): tem esquema próprio e não é arquivo nem página.</summary>
    public static UnelevatedResult OpenLauncherUri(string uri) =>
        IsLauncherUri(uri) ? OpenInShell(uri) : UnelevatedResult.Fail("O endereço do jogo não é um endereço de launcher válido.");

    private static readonly HashSet<string> AllowedLauncherSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "steam", "com.epicgames.launcher", "uplay", "battlenet", "origin", "origin2",
        "ea", "riotclient", "goggalaxy", "xbox", "ms-windows-store", "windowsdefender", "ms-settings",
    };

    /// <summary>Aspas fechariam o argumento; barra ou hífen no começo seriam lidos pelo Explorer como opção dele.</summary>
    internal static bool IsShellTarget(string? target)
    {
        if (string.IsNullOrWhiteSpace(target) || target.Length > MaxShellTarget || target != target.Trim()) return false;
        if (target.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0 || target[0] is '/' or '-') return false;
        if (target.StartsWith(@"\\", StringComparison.Ordinal)) return false;
        if (target.EndsWith('\\') && !(target.Length == 3 && target[1] == ':')) return false;
        if (Uri.TryCreate(target, UriKind.Absolute, out var u) && !u.IsFile)
        {
            if (u.Scheme is "http" or "https") return u.Host.Length > 0;
            return AllowedLauncherSchemes.Contains(u.Scheme);
        }
        return !target.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsWebUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) && u.Host.Length > 0;

    internal static bool IsLauncherUri(string? uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u)
        && (uri!.Contains("://") || u.Scheme.Equals("ms-settings", StringComparison.OrdinalIgnoreCase)
            || u.Scheme.Equals("windowsdefender", StringComparison.OrdinalIgnoreCase))
        && AllowedLauncherSchemes.Contains(u.Scheme);

    internal static string SafeName(string exe)
    {
        string name = exe.Trim().Trim('"');
        name = name[(name.LastIndexOfAny(new[] { '\\', '/' }) + 1)..];
        return name.Length > 0 ? name : "programa";
    }

    internal static string Explain(Exception ex) => ex switch
    {
        ShellUnavailableException => "O Explorer do Windows não está em execução, e sem ele o tHg não consegue abrir o programa sem " +
                                     "privilégio de administrador. Abra o programa pelo Windows ou reinicie o Explorer.",
        Win32Exception w => $"O Windows recusou abrir o programa sem privilégio de administrador ({w.Message.TrimEnd('.')}). " +
                            "Abra o programa pelo Windows.",
        _ => $"Não foi possível abrir o programa sem privilégio de administrador ({ex.Message.TrimEnd('.')}). Abra o programa pelo Windows.",
    };

    internal sealed class ShellUnavailableException() : InvalidOperationException("Sem Explorer");

    private static Process? StartWithShellToken(string exe, string args, string? workingDir)
    {
        if (exe.IndexOfAny(['"', '\0', '\r', '\n']) >= 0) throw new ArgumentException("Caminho de executável inválido.", nameof(exe));
        IntPtr shell = GetShellWindow();
        if (shell == IntPtr.Zero) throw new ShellUnavailableException();
        GetWindowThreadProcessId(shell, out uint pid);
        IntPtr hProc = OpenProcess(0x0400 /* QUERY_INFORMATION */, false, pid);
        if (hProc == IntPtr.Zero) throw new Win32Exception();
        IntPtr shellToken = IntPtr.Zero, token = IntPtr.Zero, envBlock = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(hProc, 0x000A /* QUERY | DUPLICATE */, out shellToken)) throw new Win32Exception();
            if (IsTokenElevated(shellToken)) throw new ShellUnavailableException();
            const uint access = 0x0008 | 0x0001 | 0x0002 | 0x0080 | 0x0100; // QUERY | ASSIGN_PRIMARY | DUPLICATE | ADJUST_DEFAULT | ADJUST_SESSIONID
            if (!DuplicateTokenEx(shellToken, access, IntPtr.Zero, 2 /* Impersonation */, 1 /* Primary */, out token)) throw new Win32Exception();
            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>() };
            string cmd = $"\"{exe}\"" + (string.IsNullOrWhiteSpace(args) ? "" : " " + args);
            // CreateProcessW/CreateProcessWithTokenW exige buffer mutável terminado em NUL.
            char[] cmdBuf = new char[cmd.Length + 1];
            cmd.CopyTo(0, cmdBuf, 0, cmd.Length);
            if (!CreateEnvironmentBlock(out envBlock, token, false)) throw new Win32Exception();
            uint flags = 0x00000400u; /* CREATE_UNICODE_ENVIRONMENT */
            if (!CreateProcessWithTokenW(token, 0, exe, cmdBuf, flags, envBlock, workingDir, ref si, out var pi)) throw new Win32Exception();
            CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
            try { return Process.GetProcessById(pi.dwProcessId); } catch { return null; }
        }
        finally
        {
            if (envBlock != IntPtr.Zero) DestroyEnvironmentBlock(envBlock);
            if (token != IntPtr.Zero) CloseHandle(token);
            if (shellToken != IntPtr.Zero) CloseHandle(shellToken);
            CloseHandle(hProc);
        }
    }

    private static bool TryShellDispatchExecute(string target)
    {
        object? shellObj = null;
        try
        {
            if (Type.GetTypeFromProgID("Shell.Application") is not Type t) return false;
            shellObj = Activator.CreateInstance(t);
            if (shellObj == null) return false;
            ((dynamic)shellObj).ShellExecute(target, "", "", "open", 1);
            return true;
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Warn("abrir-sem-admin", $"ShellDispatch fallback: {ex.Message}");
            return false;
        }
        finally
        {
            if (shellObj != null && Marshal.IsComObject(shellObj))
                Marshal.FinalReleaseComObject(shellObj);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb; public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool DuplicateTokenEx(IntPtr token, uint access, IntPtr attrs, int level, int type, out IntPtr newToken);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CreateProcessWithTokenW(IntPtr token, int logonFlags, string app, [In, Out] char[] cmd, uint flags, IntPtr env, string? dir,
                                                       ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("userenv.dll", SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);
    [DllImport("userenv.dll", SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);
    private static bool IsTokenElevated(IntPtr token)
    {
        int elevated = 0;
        return GetTokenInformation(token, 20 /* TokenElevation */, out elevated, 4, out _) && elevated != 0;
    }

    [DllImport("advapi32.dll", SetLastError = true)] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetTokenInformation(IntPtr token, int infoClass, out int info, int length, out int returnLength);

    [DllImport("kernel32.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)] private static extern bool CloseHandle(IntPtr h);
}
