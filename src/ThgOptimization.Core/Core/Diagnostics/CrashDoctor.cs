using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Core.Diagnostics;

public enum CrashEventKind { UnexpectedShutdown, BugCheck, Whea, GpuReset }

public enum CrashCategory { Power, CpuOc, Memory, Gpu, Driver, Storage, Hardware, Unknown }

/// <summary>Um evento do registro do Windows ligado a travamento. BugCheck = código da tela azul (null = não informado).</summary>
public sealed record CrashEvent(DateTime Time, CrashEventKind Kind, uint? BugCheck, string Source, string Detail);

/// <summary>Uma queda do PC: o reinício inesperado e o que veio antes dele.</summary>
public sealed record CrashIncident(DateTime Time, uint? BugCheck, CrashCategory Category, string Cause, string Advice,
                                   int WheaBefore, int GpuResetsBefore, string? DumpFile)
{
    public string Code => BugCheck is uint c and > 0 ? $"0x{c:X}" : "sem tela azul";

    public string Text =>
        $"{Time:dd/MM HH:mm} · {Code} · {Cause}" +
        (WheaBefore > 0 ? $" · {WheaBefore} erro(s) de hardware (WHEA) nas 24 h antes" : "") +
        (GpuResetsBefore > 0 ? $" · {GpuResetsBefore} reinício(s) do driver de vídeo nas 24 h antes" : "") +
        (DumpFile != null ? $" · dump: {Path.GetFileName(DumpFile)}" : "") +
        $"\n   O que fazer: {Advice}";
}

/// <summary>Mudança no PC que pode explicar o começo dos travamentos (driver novo, overclock, ajuste).</summary>
public sealed record PcChange(DateTime Time, string What);

public sealed record CrashReport(IReadOnlyList<CrashIncident> Incidents, int WheaTotal, int GpuResetTotal, int Days, string? ChangeNote, string? ReadError)
{
    public string Headline
    {
        get
        {
            if (ReadError != null) return "Não foi possível ler o registro de eventos do Windows: " + ReadError;
            if (Incidents.Count == 0)
                return WheaTotal + GpuResetTotal == 0
                    ? $"Nenhum travamento, tela azul ou erro de hardware nos últimos {Days} dias."
                    : $"Nenhuma queda do PC nos últimos {Days} dias, mas houve {WheaTotal} erro(s) de hardware (WHEA) e {GpuResetTotal} reinício(s) do driver de vídeo. É sinal de instabilidade: rode o stress.";
            var main = Incidents.GroupBy(i => i.Category).OrderByDescending(g => g.Count()).First();
            return $"{Incidents.Count} queda(s) nos últimos {Days} dias. Causa mais provável: {CrashDoctor.CategoryText(main.Key)}.";
        }
    }

    public string Text => string.Join("\n", new[] { Headline, ChangeNote }.Where(s => s != null).Concat(Incidents.Select(i => "• " + i.Text)));
}

/// <summary>
/// "Por que meu PC travou?": lê o registro do Windows (desligamento inesperado 41 e 6008, tela azul 1001, WHEA e reinício do
/// driver de vídeo), junta os eventos de cada queda e explica em português a causa provável pelo código da tela azul e pelo que
/// aconteceu nas 24 horas antes. A análise é separada da leitura para ser testada com eventos prontos.
/// </summary>
public static class CrashDoctor
{
    public const int DefaultDays = 30;
    private static readonly TimeSpan SameCrash = TimeSpan.FromMinutes(10);

    public static string CategoryText(CrashCategory c) => c switch
    {
        CrashCategory.Power => "energia (queda de luz, fonte ou desligamento forçado)",
        CrashCategory.CpuOc => "instabilidade da CPU (overclock, undervolt ou Curve Optimizer)",
        CrashCategory.Memory => "memória RAM (perfil EXPO/XMP, timings ou tensão)",
        CrashCategory.Gpu => "placa de vídeo (driver ou overclock da GPU)",
        CrashCategory.Driver => "um driver com defeito",
        CrashCategory.Storage => "disco ou SSD",
        CrashCategory.Hardware => "erro de hardware (CPU, RAM ou PCIe)",
        _ => "não identificada",
    };

    /// <summary>Código da tela azul → categoria, nome curto e o que fazer.</summary>
    public static (CrashCategory Category, string Cause, string Advice) Explain(uint? code, int wheaBefore, int gpuBefore)
    {
        var r = code switch
        {
            null or 0 => gpuBefore > 0
                ? (CrashCategory.Gpu, "desligou sem tela azul logo depois de o driver de vídeo reiniciar", "Volte a GPU ao padrão (sem overclock/undervolt) e reinstale o driver de vídeo com o DDU.")
                : wheaBefore > 0
                ? (CrashCategory.Hardware, "desligou sem tela azul depois de erros de hardware (WHEA)", "Desfaça overclock/undervolt de CPU e RAM e rode o stress de CPU e RAM.")
                : (CrashCategory.Power, "desligou de repente, sem tela azul", "Comum em queda de energia, fonte fraca ou velha, cabo de força solto ou overclock muito agressivo. Se aconteceu em jogo pesado, desconfie da fonte."),
            0x124 => (CrashCategory.Hardware, "WHEA_UNCORRECTABLE_ERROR (erro de hardware)", "Quase sempre overclock, undervolt ou tensão de CPU/RAM. Volte a BIOS ao padrão e rode o stress e o teste por núcleo."),
            0x101 => (CrashCategory.CpuOc, "CLOCK_WATCHDOG_TIMEOUT (um núcleo parou de responder)", "Típico de Curve Optimizer ou undervolt da CPU agressivo. Rode o teste por núcleo e afrouxe os núcleos que errarem."),
            0x116 or 0x117 or 0x113 or 0x119 or 0x10E => (CrashCategory.Gpu, "VIDEO_TDR (a placa de vídeo parou de responder)", "Volte a GPU ao padrão, reinstale o driver de vídeo com o DDU e rode o stress de GPU."),
            0x1A or 0x4E or 0x50 or 0x139 or 0x19 => (CrashCategory.Memory, $"{Name(code!.Value)} (memória corrompida)", "Desligue o EXPO/XMP ou afrouxe os timings e rode o Validar EXPO/XMP. Se seguir com a RAM no padrão, pode ser driver."),
            0xA or 0xD1 or 0x3B or 0x7E or 0x1E or 0xC4 or 0x9F or 0xC2 => (CrashCategory.Driver, $"{Name(code!.Value)} (driver)", "Atualize chipset, vídeo e rede. O minidump aponta o driver: abra com o WinDbg ou o BlueScreenView."),
            0x133 or 0x7A or 0xEF or 0x7B or 0xF4 => (CrashCategory.Storage, $"{Name(code!.Value)} (disco)", "Veja o S.M.A.R.T. em Meu PC, atualize o firmware do SSD e o driver de armazenamento (NVMe/SATA)."),
            _ => (CrashCategory.Unknown, $"tela azul 0x{code:X}", "Pesquise o nome do código. O minidump indica o driver envolvido."),
        };
        // Erros WHEA antes de uma tela azul de driver ou memória: o hardware vem primeiro.
        if (wheaBefore > 0 && r.Item1 is CrashCategory.Driver or CrashCategory.Memory or CrashCategory.Unknown)
            r = (CrashCategory.Hardware, r.Item2 + ", com erros de hardware antes", "Os erros WHEA antes da queda apontam para CPU/RAM instáveis: desfaça overclock/undervolt antes de culpar o driver.");
        return r;
    }

    private static string Name(uint code) => code switch
    {
        0x1A => "MEMORY_MANAGEMENT", 0x4E => "PFN_LIST_CORRUPT", 0x50 => "PAGE_FAULT_IN_NONPAGED_AREA", 0x139 => "KERNEL_SECURITY_CHECK_FAILURE",
        0x19 => "BAD_POOL_HEADER", 0xA => "IRQL_NOT_LESS_OR_EQUAL", 0xD1 => "DRIVER_IRQL_NOT_LESS_OR_EQUAL", 0x3B => "SYSTEM_SERVICE_EXCEPTION",
        0x7E => "SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", 0x1E => "KMODE_EXCEPTION_NOT_HANDLED", 0xC4 => "DRIVER_VERIFIER_DETECTED_VIOLATION",
        0x9F => "DRIVER_POWER_STATE_FAILURE", 0xC2 => "BAD_POOL_CALLER", 0x133 => "DPC_WATCHDOG_VIOLATION", 0x7A => "KERNEL_DATA_INPAGE_ERROR",
        0xEF => "CRITICAL_PROCESS_DIED", 0x7B => "INACCESSIBLE_BOOT_DEVICE", 0xF4 => "CRITICAL_OBJECT_TERMINATION",
        _ => $"0x{code:X}",
    };

    public static CrashReport Diagnose(IReadOnlyList<CrashEvent> events, IReadOnlyList<(DateTime Time, string Path)> dumps,
                                       IReadOnlyList<PcChange> changes, int days = DefaultDays)
    {
        var sorted = events.OrderBy(e => e.Time).ToList();
        var crashes = sorted.Where(e => e.Kind is CrashEventKind.UnexpectedShutdown or CrashEventKind.BugCheck).ToList();
        var incidents = new List<CrashIncident>();
        int i = 0;
        while (i < crashes.Count)
        {
            var group = new List<CrashEvent> { crashes[i] };
            while (i + 1 < crashes.Count && crashes[i + 1].Time - group[0].Time <= SameCrash) group.Add(crashes[++i]);
            i++;
            DateTime t = group[0].Time;
            uint? code = group.Select(e => e.BugCheck).FirstOrDefault(c => c is > 0) ?? group.Select(e => e.BugCheck).FirstOrDefault(c => c != null);
            int whea = sorted.Count(e => e.Kind == CrashEventKind.Whea && e.Time <= t && t - e.Time <= TimeSpan.FromHours(24));
            int gpu = sorted.Count(e => e.Kind == CrashEventKind.GpuReset && e.Time <= t && t - e.Time <= TimeSpan.FromHours(24));
            var (cat, cause, advice) = Explain(code, whea, gpu);
            string? dump = dumps.Where(d => Math.Abs((d.Time - t).TotalMinutes) <= 30).OrderBy(d => Math.Abs((d.Time - t).Ticks)).Select(d => d.Path).FirstOrDefault();
            incidents.Add(new CrashIncident(t, code, cat, cause, advice, whea, gpu, dump));
        }
        incidents.Reverse(); // mais recente primeiro

        string? note = null;
        if (incidents.Count > 0)
        {
            DateTime first = incidents[^1].Time;
            var before = changes.Where(c => c.Time <= first && first - c.Time <= TimeSpan.FromDays(3)).OrderByDescending(c => c.Time).FirstOrDefault();
            if (before != null)
                note = $"As quedas começaram {Ago(first - before.Time)} depois de: {before.What} ({before.Time:dd/MM HH:mm}). Desfazer essa mudança é o primeiro teste.";
        }
        return new CrashReport(incidents, sorted.Count(e => e.Kind == CrashEventKind.Whea), sorted.Count(e => e.Kind == CrashEventKind.GpuReset), days, note, null);
    }

    private static string Ago(TimeSpan t) => t.TotalHours < 1 ? "menos de 1 hora" : t.TotalHours < 48 ? $"{t.TotalHours:0} hora(s)" : $"{t.TotalDays:0} dia(s)";

    // ------------------------------------------------------------ leitura do Windows

    private const string KernelPower = "Microsoft-Windows-Kernel-Power", Wer = "Microsoft-Windows-WER-SystemErrorReporting", EventLogProvider = "EventLog";

    /// <summary>Lê os eventos dos últimos dias e os minidumps. Erros de leitura viram ReadError no relatório.</summary>
    public static CrashReport Run(IReadOnlyList<PcChange> changes, int days = DefaultDays)
    {
        try
        {
            var events = ReadEvents(DateTime.Now.AddDays(-days));
            return Diagnose(events, ReadDumps(), changes, days);
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or InvalidOperationException)
        {
            AppLog.Warn("travamento", ex);
            return new CrashReport(Array.Empty<CrashIncident>(), 0, 0, days, null, ex.Message);
        }
    }

    internal static List<CrashEvent> ReadEvents(DateTime since)
    {
        string t = since.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        string xpath = $"*[System[TimeCreated[@SystemTime>='{t}'] and (" +
                       $"(Provider[@Name='{KernelPower}'] and EventID=41) or (Provider[@Name='{Wer}'] and EventID=1001) or " +
                       $"(Provider[@Name='{EventLogProvider}'] and EventID=6008) or {OcCheck.WheaSelector} or {OcCheck.GpuResetSelector})]]";
        var list = new List<CrashEvent>();
        using var reader = new EventLogReader(new EventLogQuery("System", PathType.LogName, xpath));
        for (EventRecord? rec = reader.ReadEvent(); rec != null; rec = reader.ReadEvent())
        {
            using (rec)
            {
                var time = rec.TimeCreated ?? DateTime.MinValue;
                string provider = rec.ProviderName ?? "";
                if (provider == KernelPower)
                    list.Add(new CrashEvent(time, CrashEventKind.UnexpectedShutdown, PropUInt(rec, 0), provider, "Kernel-Power 41"));
                else if (provider == Wer)
                    list.Add(new CrashEvent(time, CrashEventKind.BugCheck, ParseBugCheck(PropString(rec, 0)), provider, PropString(rec, 0) ?? ""));
                else if (provider == EventLogProvider)
                    list.Add(new CrashEvent(time, CrashEventKind.UnexpectedShutdown, null, provider, "EventLog 6008"));
                else if (provider.Contains("WHEA", StringComparison.OrdinalIgnoreCase))
                    list.Add(new CrashEvent(time, CrashEventKind.Whea, null, provider, $"WHEA {rec.Id}"));
                else
                    list.Add(new CrashEvent(time, CrashEventKind.GpuReset, null, provider, $"{provider} {rec.Id}"));
            }
        }
        return list;
    }

    private static uint? PropUInt(EventRecord rec, int i)
    {
        try
        {
            object? v = rec.Properties.Count > i ? rec.Properties[i].Value : null;
            return v switch { uint u => u, int n => (uint)n, ulong l => (uint)l, long l => (uint)l, _ => null };
        }
        catch (EventLogException) { return null; }
    }

    private static string? PropString(EventRecord rec, int i)
    {
        try { return rec.Properties.Count > i ? rec.Properties[i].Value?.ToString() : null; }
        catch (EventLogException) { return null; }
    }

    /// <summary>"0x00000124 (0x0000000000000000, ...)" → 0x124.</summary>
    internal static uint? ParseBugCheck(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        string s = text.Trim();
        int sp = s.IndexOfAny([' ', '(']);
        if (sp > 0) s = s[..sp];
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v) ? v : null;
    }

    internal static List<(DateTime, string)> ReadDumps()
    {
        var list = new List<(DateTime, string)>();
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Minidump");
            if (!Directory.Exists(dir)) return list;
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*.dmp")) list.Add((f.LastWriteTime, f.FullName));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { AppLog.Debug("travamento", ex); }
        return list;
    }
}
