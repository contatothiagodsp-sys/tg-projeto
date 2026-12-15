using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security;
using Windows.Win32.System.SystemInformation;
using Win32GroupAffinity = Windows.Win32.System.SystemInformation.GROUP_AFFINITY;

namespace ThgOptimization.Infrastructure;

/// <summary>
/// Chamadas nativas de desempenho usadas pelo Modo Jogo e pelo OTIMIZA: resolução do timer do sistema (ntdll), listas de
/// memória (Standby e Modified) e máscaras de núcleos lógicos. Nada aqui abre processos externos.
/// </summary>
public static class NativePerfApi
{
    /// <summary>0,5 ms em unidades de 100 ns (o mínimo da maioria dos PCs).</summary>
    public const uint HalfMs = 5000;

    /// <summary>Resolução do timer em unidades de 100 ns. Coarsest = a mais lenta (15,6 ms), Finest = a mais fina permitida.</summary>
    public readonly record struct TimerResolution(uint Coarsest, uint Finest, uint Current);

    public static TimerResolution? QueryTimer()
    {
        try { return NtQueryTimerResolution(out uint max, out uint min, out uint cur) == 0 ? new TimerResolution(max, min, cur) : null; }
        catch { return null; }
    }

    /// <summary>Resolução atual do timer do sistema em milissegundos (ex.: 15,625 ms ou 0,5 ms).</summary>
    public static double? QueryTimerResolutionMs() =>
        QueryTimer() is { } t ? t.Current / 10_000.0 : null;

    /// <summary>Chamada crua, com o NTSTATUS: é o que WindowsTimerResolutionLease usa para registrar a recusa do Windows.</summary>
    internal static int NtQueryTimer(out uint coarsest, out uint finest, out uint current) => NtQueryTimerResolution(out coarsest, out finest, out current);

    internal static int NtSetTimer(uint desired, bool set, out uint current) => NtSetTimerResolution(desired, set, out current);

    private const int SystemMemoryListInformation = 80;
    private const int MemoryFlushModifiedList = 3, MemoryPurgeStandbyList = 4;

    /// <summary>
    /// Esvazia a memória em espera (Standby). Com <paramref name="flushModified"/>, antes grava no disco as páginas
    /// modificadas (Modified Page List), que passam para a espera e saem junto. Precisa de administrador.
    /// </summary>
    public static bool PurgeStandbyList(bool flushModified = false) => PurgeStandbyList(flushModified, out _);

    public static bool PurgeStandbyList(bool flushModified, out string? error)
    {
        error = null;
        try
        {
            EnablePrivilege("SeProfileSingleProcessPrivilege");
            if (flushModified)
            {
                int flush = MemoryFlushModifiedList;
                NtSetSystemInformation(SystemMemoryListInformation, ref flush, sizeof(int)); // falhar aqui não impede a purga
            }
            int command = MemoryPurgeStandbyList;
            int status = NtSetSystemInformation(SystemMemoryListInformation, ref command, sizeof(int));
            if (status != 0) error = $"o Windows recusou (0x{status:X8}); é preciso rodar como administrador";
            return status == 0;
        }
        catch (Exception ex) { error = ex.Message; return false; }
        finally
        {
            try { DisablePrivilege("SeProfileSingleProcessPrivilege"); } catch { /* retirar o privilégio é melhor esforço: ele pode já ter sido removido */ }
        }
    }

    private static readonly ConcurrentDictionary<string, bool> EnabledPrivileges = new(StringComparer.Ordinal);

    /// <summary>Liga um privilégio se ainda não estiver ligado no processo atual (idempotente e sem syscalls repetidas).</summary>
    public static bool EnsurePrivilege(string name)
    {
        if (EnabledPrivileges.GetValueOrDefault(name)) return true;
        try { EnablePrivilege(name); EnabledPrivileges[name] = true; return true; }
        catch { return false; }
    }

    /// <summary>Liga um privilégio que o token do processo já tem (administrador), mas que vem desligado.</summary>
    public static unsafe void EnablePrivilege(string name)
    {
        using var self = Process.GetCurrentProcess();
        if (!PInvoke.OpenProcessToken(self.SafeHandle, TOKEN_ACCESS_MASK.TOKEN_ADJUST_PRIVILEGES | TOKEN_ACCESS_MASK.TOKEN_QUERY, out var token))
            throw new Win32Exception();
        using (token) // dono desde a volta da chamada: nenhuma exceção daqui em diante deixa o handle aberto
        {
            if (!PInvoke.LookupPrivilegeValue(null, name, out LUID luid)) throw new Win32Exception();
            var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1 };
            tp.Privileges[0] = new LUID_AND_ATTRIBUTES { Luid = luid, Attributes = TOKEN_PRIVILEGES_ATTRIBUTES.SE_PRIVILEGE_ENABLED };
            bool addRef = false;
            token.DangerousAddRef(ref addRef);
            try
            {
                if (!PInvoke.AdjustTokenPrivileges((HANDLE)token.DangerousGetHandle(), false, &tp, 0, null, null)) throw new Win32Exception();
                ThrowIfNotAssigned(Marshal.GetLastWin32Error(), name); // devolver true não quer dizer que o privilégio veio
            }
            finally { if (addRef) token.DangerousRelease(); }
            EnabledPrivileges[name] = true;
        }
    }

    internal static unsafe void DisablePrivilege(string name)
    {
        using var self = Process.GetCurrentProcess();
        if (!PInvoke.OpenProcessToken(self.SafeHandle, TOKEN_ACCESS_MASK.TOKEN_ADJUST_PRIVILEGES | TOKEN_ACCESS_MASK.TOKEN_QUERY, out var token))
            return;
        using (token)
        {
            if (!PInvoke.LookupPrivilegeValue(null, name, out LUID luid)) return;
            var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1 };
            tp.Privileges[0] = new LUID_AND_ATTRIBUTES { Luid = luid, Attributes = 0 }; // desabilita privilégio no token
            bool addRef = false;
            token.DangerousAddRef(ref addRef);
            try { _ = PInvoke.AdjustTokenPrivileges((HANDLE)token.DangerousGetHandle(), false, &tp, 0, null, null); }
            finally { if (addRef) token.DangerousRelease(); }
            EnabledPrivileges.TryRemove(name, out _);
        }
    }

    internal const int ErrorNotAllAssigned = 1300;

    internal static void ThrowIfNotAssigned(int lastError, string privilege)
    {
        if (lastError == ErrorNotAllAssigned)
            throw new UnauthorizedAccessException($"O Windows não concedeu o privilégio {privilege}: é preciso rodar como administrador.");
    }

    /// <summary>Todos os núcleos lógicos do grupo 0 (onde ficam os processos comuns), até 64.</summary>
    public static ulong AllCoresMask()
    {
        int n = Math.Min(Environment.ProcessorCount, 64);
        return n >= 64 ? ulong.MaxValue : (1UL << n) - 1;
    }

    /// <summary>Os dois últimos núcleos lógicos (os de fundo do Modo Jogo), ou null em CPUs com menos de 6 threads.</summary>
    public static ulong? LastTwoCoresMask()
    {
        int n = Math.Min(Environment.ProcessorCount, 64);
        return n < 6 ? null : (1UL << (n - 1)) | (1UL << (n - 2));
    }

    /// <summary>
    /// O primeiro núcleo físico (o thread lógico 0 e o irmão de SMT dele, se houver): onde o Windows atende a maior parte
    /// das interrupções e DPCs. null se a CPU não informar.
    /// </summary>
    public static unsafe ulong? FirstCoreMask()
    {
        uint len = 0;
        PInvoke.GetLogicalProcessorInformationEx(LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorCore, null, &len);
        if (len == 0) return null;
        byte* buf = (byte*)NativeMemory.Alloc(len);
        try
        {
            if (!PInvoke.GetLogicalProcessorInformationEx(LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorCore, (SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX*)buf, &len)) return null;
            for (uint off = 0; off + 48 <= len;)
            {
                byte* p = buf + off;
                uint size = *(uint*)(p + 4);
                if (size < 48 || off + size > len) break;
                // PROCESSOR_RELATIONSHIP: GroupMask@32 (Mask, Group@40)
                if (*(ushort*)(p + 40) == 0 && (*(ulong*)(p + 32) & 1) != 0) return *(ulong*)(p + 32);
                off += size;
            }
            return null;
        }
        finally { NativeMemory.Free(buf); }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct GROUP_AFFINITY
    {
        public nuint Mask;
        public ushort Group;
        public ushort Reserved0, Reserved1, Reserved2;
    }

    /// <summary>Define a afinidade de grupo da thread via SetThreadGroupAffinity do CsWin32.</summary>
    public static unsafe bool SetThreadGroupAffinity(IntPtr hThread, ref GROUP_AFFINITY groupAffinity, out GROUP_AFFINITY previousGroupAffinity)
    {
        var aff = new Win32GroupAffinity { Mask = groupAffinity.Mask, Group = groupAffinity.Group };
        Win32GroupAffinity prev;
        bool ok = PInvoke.SetThreadGroupAffinity((HANDLE)hThread, &aff, &prev);
        previousGroupAffinity = new GROUP_AFFINITY
        {
            Mask = prev.Mask,
            Group = prev.Group,
            Reserved0 = prev.Reserved[0],
            Reserved1 = prev.Reserved[1],
            Reserved2 = prev.Reserved[2],
        };
        return ok;
    }

    /// <summary>Cria bytes para AssignmentSetOverride de afinidade de IRQ compatível com grupos de processadores (&gt;64 núcleos).</summary>
    public static byte[] BuildGroupAffinityMask(int logicalIndex, out ushort group)
    {
        int total = Environment.ProcessorCount;
        if (logicalIndex < 0 || logicalIndex >= total) throw new ArgumentOutOfRangeException(nameof(logicalIndex));
        group = (ushort)(logicalIndex / 64);
        int bit = logicalIndex % 64;
        return BitConverter.GetBytes(1UL << bit);
    }

    [DllImport("ntdll.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQueryTimerResolution(out uint maximumResolution, out uint minimumResolution, out uint currentResolution);
    [DllImport("ntdll.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtSetTimerResolution(uint desiredResolution, [MarshalAs(UnmanagedType.U1)] bool setResolution, out uint currentResolution);
    [DllImport("ntdll.dll"), DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtSetSystemInformation(int infoClass, ref int info, int length);
}
