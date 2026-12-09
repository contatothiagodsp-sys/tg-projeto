namespace ThgOptimization.Core.Oc;

/// <summary>
/// Proteção do overclock: antes de aplicar, grava um aviso na pasta protegida; se o tHg seguir rodando 30 minutos sem
/// erro, ou fechar normalmente, o aviso é apagado. Se o PC reiniciar no meio (aviso ainda lá), se houver desligamento inesperado
/// (Kernel-Power 41) ou erro do driver de vídeo recente (TDR / evento 4101 do "Display" / LiveKernelEvent), o perfil não é reaplicado na próxima abertura.
/// </summary>
public static class OcWatchdog
{
    /// <summary>Um ajuste instável costuma cair só com o jogo aberto, não nos primeiros minutos.</summary>
    internal static readonly TimeSpan ClearAfter = TimeSpan.FromMinutes(30);
    private const string Last24Hours = "TimeCreated[timediff(@SystemTime) <= 86400000]";
    internal const string UnexpectedShutdownQuery = "*[System[(EventID=41) and Provider[@Name='Microsoft-Windows-Kernel-Power'] and " + Last24Hours + "]]";
    internal const string DriverResetQuery = "*[System[(Provider[@Name='Display'] and EventID=4101) and " + Last24Hours + "]]";

    private static string LockPath => System.IO.Path.Combine(AppSettings.Folder, "oc_applying.lock");
    private static System.Threading.Timer? _clear;

    public static void Arm()
    {
        try { System.IO.File.WriteAllText(LockPath, DateTime.Now.ToString("o")); } catch (Exception ex) { Infrastructure.AppLog.Error("oc", ex); }
        _clear?.Dispose();
        _clear = new System.Threading.Timer(_ => DeleteLock(LockPath), null, ClearAfter, System.Threading.Timeout.InfiniteTimeSpan);
    }

    /// <summary>Ajuste que não ficou valendo, ou tHg fechado normalmente: o aviso não tem mais o que avisar.</summary>
    public static void Disarm()
    {
        _clear?.Dispose();
        _clear = null;
        DeleteLock(LockPath);
    }

    private static void DeleteLock(string path)
    {
        try { System.IO.File.Delete(path); } catch (Exception ex) { Infrastructure.AppLog.Error("oc", ex); }
    }

    /// <summary>Texto do reset com o resultado de cada parte. Complete = energia e clock voltaram ao padrão.</summary>
    /// <param name="explain">Motivo de um código NVML; null = deu certo.</param>
    internal static (bool Complete, string Message) DescribeReset(int powerCode, int clockCode, Func<int, string?> explain)
    {
        string? power = explain(powerCode), clock = explain(clockCode);
        if (power == null && clock == null) return (true, "GPU de volta ao padrão de fábrica.");
        return (false, "Restauração parcial. " +
                       (power == null ? "Limite de energia: de volta ao padrão. " : $"Limite de energia: {power}. ") +
                       (clock == null ? "Clock: de volta ao padrão." : $"Clock: {clock}."));
    }

    public static string? BlockReason() => BlockReason(LockPath, HasEvent);

    /// <param name="hasEvent">Procura no log System. Sem conseguir ler, responde false: o aviso em disco continua valendo por conta própria.</param>
    internal static string? BlockReason(string lockPath, Func<string, bool> hasEvent)
    {
        if (System.IO.File.Exists(lockPath))
        {
            bool recent = true;
            try
            {
                string raw = System.IO.File.ReadAllText(lockPath).Trim();
                if (DateTime.TryParse(raw, out var armedAt) && (DateTime.Now - armedAt) > TimeSpan.FromDays(7))
                    recent = false;
            }
            catch (Exception ex) { Infrastructure.AppLog.Debug("oc", ex); }
            DeleteLock(lockPath);
            if (recent) return "O PC reiniciou ou travou logo depois do último ajuste de overclock.";
        }
        if (hasEvent(UnexpectedShutdownQuery)) return "O PC reiniciou inesperadamente nas últimas 24 horas (Kernel-Power 41).";
        if (hasEvent(DriverResetQuery)) return "O driver de vídeo parou de responder e foi recuperado nas últimas 24 horas (TDR).";
        return null;
    }

    private static bool HasEvent(string query)
    {
        try
        {
            var q = new System.Diagnostics.Eventing.Reader.EventLogQuery("System", System.Diagnostics.Eventing.Reader.PathType.LogName, query);
            using var r = new System.Diagnostics.Eventing.Reader.EventLogReader(q);
            if (r.ReadEvent() is not { } ev) return false;
            ev.Dispose();
            return true;
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Error("oc", ex);
            return false;
        }
    }
}
