using System.Globalization;

namespace ThgOptimization.Core.Benchmark;

/// <summary>Um frame como o PresentMon 2.x escreve no CSV. Campos sem valor ("NA") ficam null.</summary>
public readonly record struct PresentMonFrame(
    double MsBetweenPresents,
    double? MsBetweenDisplayChange,
    double? MsGpuBusy,
    double? MsGpuWait,
    double? MsCpuBusy,
    double? MsCpuWait,
    double? DisplayLatency,
    double? MsAnimationError,
    double? MsPcLatency,
    string Runtime,
    string PresentMode);

/// <summary>
/// Lê o CSV do PresentMon pelo nome das colunas (a ordem muda entre versões e conforme as opções). Só exige
/// MsBetweenPresents; o resto é opcional, porque cada versão e cada placa de vídeo entrega um conjunto diferente.
/// </summary>
public sealed class PresentMonCsvParser
{
    private readonly int _between, _display, _gpuBusy, _gpuWait, _cpuBusy, _cpuWait, _latency, _anim, _pcl, _runtime, _mode, _app, _pid;
    public int Columns { get; }

    private PresentMonCsvParser(string[] header)
    {
        int Col(string name) => Array.FindIndex(header, h => h.Trim().Equals(name, StringComparison.OrdinalIgnoreCase));
        Columns = header.Length;
        _between = Col("MsBetweenPresents");
        _display = Col("MsBetweenDisplayChange");
        _gpuBusy = Col("MsGPUBusy");
        _gpuWait = Col("MsGPUWait");
        _cpuBusy = Col("MsCPUBusy");
        _cpuWait = Col("MsCPUWait");
        _latency = Col("DisplayLatency");
        _anim = Col("MsAnimationError");
        _pcl = Col("MsPCLatency");
        _runtime = Col("PresentRuntime");
        _mode = Col("PresentMode");
        _app = Col("Application");
        _pid = Col("ProcessID");
    }

    /// <summary>Reconhece a linha de cabeçalho. Null se não for um cabeçalho do PresentMon com frametime.</summary>
    public static PresentMonCsvParser? FromHeader(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var p = new PresentMonCsvParser(line.Split(','));
        return p._between >= 0 ? p : null;
    }

    public bool TryParse(string line, out PresentMonFrame frame, out int processId)
    {
        frame = default;
        processId = 0;
        if (string.IsNullOrWhiteSpace(line)) return false;

        ReadOnlySpan<char> span = line.AsSpan();
        int needed = Columns;
        int idx = 0;
        int pos = 0;
        double? between = null, display = null, gpuBusy = null, gpuWait = null, cpuBusy = null, cpuWait = null, latency = null, anim = null, pcl = null;
        string runtime = "", mode = "";

        while (pos <= span.Length)
        {
            int next = span[pos..].IndexOf(',');
            ReadOnlySpan<char> cell = next < 0 ? span[pos..] : span.Slice(pos, next);

            if (idx == _between)
            {
                if (!double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out double b) || !double.IsFinite(b) || b <= 0 || b > 5000)
                    return false;
                between = b;
            }
            else if (idx == _pid) int.TryParse(cell, NumberStyles.Integer, CultureInfo.InvariantCulture, out processId);
            else if (idx == _display) display = ParseOpt(cell);
            else if (idx == _gpuBusy) gpuBusy = ParseOpt(cell);
            else if (idx == _gpuWait) gpuWait = ParseOpt(cell);
            else if (idx == _cpuBusy) cpuBusy = ParseOpt(cell);
            else if (idx == _cpuWait) cpuWait = ParseOpt(cell);
            else if (idx == _latency) latency = ParseOpt(cell);
            else if (idx == _anim) anim = ParseOpt(cell);
            else if (idx == _pcl) pcl = ParseOpt(cell);
            else if (idx == _runtime) runtime = cell.Trim().ToString();
            else if (idx == _mode) mode = cell.Trim().ToString();

            idx++;
            if (next < 0) break;
            pos += next + 1;
        }

        if (idx < needed || between is not double bt) return false;
        frame = new PresentMonFrame(bt, display, gpuBusy, gpuWait, cpuBusy, cpuWait, latency, anim, pcl, runtime, mode);
        return true;
    }

    public string? Application(string line)
    {
        if (_app < 0 || string.IsNullOrWhiteSpace(line)) return null;
        ReadOnlySpan<char> span = line.AsSpan();
        int idx = 0, pos = 0;
        while (pos <= span.Length)
        {
            int next = span[pos..].IndexOf(',');
            if (idx == _app)
            {
                ReadOnlySpan<char> cell = next < 0 ? span[pos..] : span.Slice(pos, next);
                return cell.Trim().ToString();
            }
            idx++;
            if (next < 0) break;
            pos += next + 1;
        }
        return null;
    }

    private static double? ParseOpt(ReadOnlySpan<char> cell) =>
        double.TryParse(cell, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : null;
}

public enum PresentMonLimit { Unknown, Gpu, Cpu, Balanced }

/// <summary>Resumo de uma captura do PresentMon, com o gargalo medido pelo GPU Busy (não estimado).</summary>
public sealed record PresentMonSummary(
    string Application,
    int Frames,
    double Seconds,
    double AvgFps,
    double Low1Fps,
    double? DisplayedFps,
    double? GpuBusyRatio,
    double? AvgCpuBusyMs,
    double? AvgDisplayLatencyMs,
    double? AnimationErrorP99Ms,
    double? AvgPcLatencyMs,
    string Runtime,
    string PresentMode,
    PresentMonLimit Limit)
{
    /// <summary>Acima disso a GPU passa quase o frame inteiro trabalhando: ela é o limite.</summary>
    public const double GpuBoundRatio = 0.85;
    /// <summary>MsBetweenPresents é o intervalo observado pela CPU entre apresentações, não um tempo interno da GPU.</summary>
    public FrameIntervalOrigin IntervalOrigin { get; init; } = FrameIntervalOrigin.CpuObserved;
    public int PercentileRuleVersion { get; init; } = FrameStatistics.CurrentPercentileRuleVersion;
    /// <summary>Abaixo disso a GPU fica ociosa boa parte do frame esperando a CPU (ou uma trava de FPS).</summary>
    public const double CpuBoundRatio = 0.65;

    public static PresentMonSummary? From(IReadOnlyList<PresentMonFrame> frames, string application)
    {
        if (frames.Count < 10) return null;
        var ft = frames.Select(f => f.MsBetweenPresents).ToArray();
        double total = ft.Sum();
        double avgFt = total / ft.Length;
        var sorted = ft.OrderBy(x => x).ToArray();
        double p99 = FrameStatistics.Percentile(sorted, 0.99);

        double? Mean(Func<PresentMonFrame, double?> sel)
        {
            var v = frames.Select(sel).Where(x => x is >= 0).Select(x => x!.Value).ToArray();
            return v.Length >= frames.Count / 4 && v.Length > 0 ? v.Average() : null;
        }

        var shown = frames.Select(f => f.MsBetweenDisplayChange).Where(x => x is > 0).Select(x => x!.Value).ToArray();
        double? displayed = shown.Length >= frames.Count / 4 && shown.Length > 0 ? 1000.0 / shown.Average() : null;
        double? gpuBusy = Mean(f => f.MsGpuBusy);
        double? ratio = gpuBusy is double gb && avgFt > 0 ? Math.Clamp(gb / avgFt, 0, 1.5) : null;
        var anim = frames.Select(f => f.MsAnimationError).Where(x => x != null).Select(x => Math.Abs(x!.Value)).OrderBy(x => x).ToArray();
        double? animP99 = anim.Length >= 10 ? FrameStatistics.Percentile(anim, 0.99) : null;

        var limit = ratio switch
        {
            null => PresentMonLimit.Unknown,
            >= GpuBoundRatio => PresentMonLimit.Gpu,
            <= CpuBoundRatio => PresentMonLimit.Cpu,
            _ => PresentMonLimit.Balanced,
        };
        string Most(Func<PresentMonFrame, string> sel) =>
            frames.Select(sel).Where(s => s.Length > 0).GroupBy(s => s).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? "";

        return new PresentMonSummary(application, frames.Count, total / 1000.0, 1000.0 / avgFt, 1000.0 / p99, displayed, ratio,
                                     Mean(f => f.MsCpuBusy), Mean(f => f.DisplayLatency), animP99, Mean(f => f.MsPcLatency),
                                     Most(f => f.Runtime), Most(f => f.PresentMode), limit);
    }

    /// <summary>Veredito em português para a tela, com o número que o sustenta.</summary>
    public string Verdict => Limit switch
    {
        PresentMonLimit.Gpu => $"Limitado pela GPU: ela trabalha {GpuBusyRatio:P0} de cada frame. Para mais FPS: resolução, qualidade gráfica, DLSS/FSR/XeSS.",
        PresentMonLimit.Cpu => $"Limitado pela CPU (ou por uma trava de FPS): a GPU fica ociosa {1 - GpuBusyRatio:P0} de cada frame esperando. " +
                               "Gráficos mais altos custam quase nada aqui; para mais FPS: menos NPCs/distância de visão, RAM em dual channel com XMP/EXPO e o GAME BOOST.",
        PresentMonLimit.Balanced => $"Equilibrado: a GPU trabalha {GpuBusyRatio:P0} de cada frame. CPU e GPU estão no limite juntas.",
        _ => "O driver não informou o tempo de trabalho da GPU (GPU Busy). Atualize o driver de vídeo e meça de novo.",
    };
}
