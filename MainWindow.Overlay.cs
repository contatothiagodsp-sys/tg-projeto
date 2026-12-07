using System.Windows;
using System.Windows.Controls;
using LibreHardwareMonitor.Hardware;

namespace ThgOptimization;

/// <summary>Overlay: o que mostrar (escolhido na aba Overlay) e a montagem das linhas de sensores.</summary>
public partial class MainWindow
{
    private HashSet<string>? _ovShow;
    private HashSet<string> OvShow => _ovShow ??= _settings.OverlayItems is { } l ? l.ToHashSet() : OverlayMetrics.Defaults();
    private HashSet<string>? _ovEffective;
    /// <summary>O que foi escolhido, filtrado pelo perfil. Só muda quando o usuário mexe.</summary>
    private HashSet<string> OvEffective => _ovEffective ??= MonitorProfiles.Effective(Core.Performance.OverlayPerGame.Items(OvShow, OvGameProfile), Profile);
    /// <summary>Jogo aberto agora, para o layout próprio dele. Null = usa a escolha global.</summary>
    private string? _ovGameKey;
    private GameProfile? OvGameProfile => _ovGameKey is { } key ? _settings.Read(s => s.GameProfiles.GetValueOrDefault(key)) : null;

    /// <summary>O jogo abriu ou fechou: vale o layout dele, ou o global de volta. A escolha global nunca é alterada.</summary>
    private void SyncOverlayGame()
    {
        string? key = _gm?.ActiveGameKey;
        if (key == _ovGameKey) return;
        _ovGameKey = key;
        _ovEffective = null;
        if (_overlayTimer != null) _overlayTimer.Interval = MonitorProfiles.Interval(Profile);
        ApplyOverlayOptions();
        UpdateOverlayGameCard();
    }

    private void UpdateOverlayGameCard()
    {
        string? name = _gm?.ActiveGameName;
        OvGameCard.Visibility = name != null ? Visibility.Visible : Visibility.Collapsed;
        if (name == null) return;
        bool custom = Core.Performance.OverlayPerGame.HasOverride(OvGameProfile);
        OvGameText.Text = custom ? $"{name} usa um layout próprio." : $"{name} usa o layout geral.";
        OvGameClear.IsEnabled = custom;
    }

    private void OvGameUse_Click(object sender, RoutedEventArgs e)
    {
        if (_gm?.ActiveGameKey is not { } key) return;
        var items = OvShow.ToList();
        _settings.Mutate(() =>
        {
            if (!_settings.GameProfiles.TryGetValue(key, out var profile)) _settings.GameProfiles[key] = profile = new GameProfile();
            Core.Performance.OverlayPerGame.Use(profile, items, _settings.OverlayCorner);
        });
        AfterOverlayGameChange();
    }

    private void OvGameClear_Click(object sender, RoutedEventArgs e)
    {
        if (_gm?.ActiveGameKey is not { } key) return;
        _settings.Mutate(() =>
        {
            if (_settings.GameProfiles.TryGetValue(key, out var profile)) Core.Performance.OverlayPerGame.Clear(profile);
        });
        AfterOverlayGameChange();
    }

    private void AfterOverlayGameChange()
    {
        _settings.Save();
        _ovGameKey = _gm?.ActiveGameKey;
        _ovEffective = null;
        if (_overlayTimer != null) _overlayTimer.Interval = MonitorProfiles.Interval(Profile);
        ApplyOverlayOptions();
        UpdateOverlayGameCard();
        UpdateOverlay();
    }
    // Nível 1 ou mais do governador de consumo, ou opção econômica automática durante o jogo.
    private MonitorProfile Profile => _intelSelfLevel >= 1 || (_gm?.Active == true && _settings.GameModeAutoEconomyOverlay)
        ? MonitorProfile.Economy
        : MonitorProfiles.Parse(_settings.MonitorProfile);
    private long _ovEventsBefore;
    private long _ovEventsAt;

    private void SyncOverlayProfile()
    {
        var p = Profile;
        OvProfileEco.IsChecked = p == MonitorProfile.Economy;
        OvProfileBal.IsChecked = p == MonitorProfile.Balanced;
        OvProfileDet.IsChecked = p == MonitorProfile.Detailed;
    }

    private void OvProfile_Checked(object sender, RoutedEventArgs e)
    {
        if (!_overlayReady || sender is not FrameworkElement { Tag: string key } || key == _settings.MonitorProfile) return;
        _settings.MonitorProfile = key;
        _settings.Save();
        _ovEffective = null;
        if (_overlayTimer != null) _overlayTimer.Interval = MonitorProfiles.Interval(Profile);
        UpdateOverlay();
    }

    /// <summary>Cria as caixas de seleção da aba Overlay, agrupadas por componente.</summary>
    private void BuildOverlayPicker()
    {
        OvItemsPanel.Children.Clear();
        foreach (var group in OverlayMetrics.All.GroupBy(m => m.Group))
        {
            OvItemsPanel.Children.Add(new TextBlock
            {
                Text = group.Key.ToUpperInvariant(), Style = (Style)FindResource("Label"), Margin = new Thickness(0, 10, 0, 4),
            });
            var wrap = new WrapPanel();
            foreach (var m in group)
            {
                var cb = new CheckBox { Content = m.Label, Tag = m.Key, IsChecked = OvShow.Contains(m.Key), Margin = new Thickness(0, 0, 18, 6) };
                cb.Click += (_, _) =>
                {
                    if (cb.IsChecked == true) OvShow.Add(m.Key); else OvShow.Remove(m.Key);
                    SaveOverlayItems();
                };
                wrap.Children.Add(cb);
            }
            OvItemsPanel.Children.Add(wrap);
        }
    }

    private void SaveOverlayItems()
    {
        _settings.OverlayItems = OverlayMetrics.All.Select(m => m.Key).Where(OvShow.Contains).ToList();
        _ovEffective = null;
        _settings.Save();
        UpdateOverlay();
    }

    private void OvPreset_Click(object sender, RoutedEventArgs e)
    {
        var keys = (string)((FrameworkElement)sender).Tag switch
        {
            "all" => OverlayMetrics.All.Select(m => m.Key).ToHashSet(),
            "min" => new HashSet<string> { "fps", "frametime", "low1" },
            _ => OverlayMetrics.Defaults(),
        };
        _ovShow = keys;
        SaveOverlayItems();
        BuildOverlayPicker();
    }

    // ------------------------------------------------------------------ leitura dos sensores

    private SensorRow? GpuRow(SensorType type, string name, bool startsWith = false)
    {
        if (_gpus.Count == 0) return null;
        string targetNorm = Core.Hardware.GpuTelemetryBridge.NormalizeGpuName(_gpus[0].Name);
        foreach (var r in _monitor.Rows)
        {
            if (r.Type != type || r.RawValue == null) continue;
            if (!Core.Hardware.GpuTelemetryBridge.MatchesGpu(r.Hardware, targetNorm)) continue;
            if (startsWith ? r.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase) : r.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return r;
        }
        return null;
    }

    private uint? MainGpuClock(int nvmlType, string lhmName)
    {
        var snap = CurrentGpuSnapshot();
        if (nvmlType == Nvml.ClockGraphics && snap.CoreClockMhz is uint gc) return gc;
        if (nvmlType == Nvml.ClockMem && snap.MemClockMhz is uint mc) return mc;
        return GpuRow(SensorType.Clock, lhmName)?.RawValue is float v && v > 0 ? (uint)v : null;
    }

    /// <summary>VRAM usada e total em GB: usa snapshot unificado (NVML ou LibreHardwareMonitor/AMD/Intel).</summary>
    private (double Used, double Total)? MainGpuVram()
    {
        if (_gpus.Count == 0) return null;
        var snap = CurrentGpuSnapshot();
        if (snap.VramUsedGb is double u && snap.VramTotalGb is double t && t > 0)
            return (u, t);
        return null;
    }

    private (float? Avg, float? Max) CpuClocks()
    {
        var rows = _monitor.Rows;
        double sum = 0;
        float max = 0;
        int count = 0;
        for (int i = 0; i < rows.Count; i++)
        {
            var r = rows[i];
            if (r.HardwareType != HardwareType.Cpu || r.Type != SensorType.Clock || r.RawValue is not float v || v <= 0) continue;
            if (!r.Name.StartsWith("Core #", StringComparison.Ordinal) || r.Name.Contains("Effective")) continue;
            sum += v;
            if (v > max) max = v;
            count++;
        }
        return count > 0 ? ((float)(sum / count), max) : (null, null);
    }

    private string EtwStateText()
    {
        long events = _frames.EventsReceived, now = System.Diagnostics.Stopwatch.GetTimestamp();
        double seconds = _ovEventsAt != 0 ? System.Diagnostics.Stopwatch.GetElapsedTime(_ovEventsAt, now).TotalSeconds : 0;
        double rate = seconds > 0 ? (events - _ovEventsBefore) / seconds : 0;
        _ovEventsBefore = events;
        _ovEventsAt = now;
        return _frames.State switch
        {
            FrameCollectionState.Running => $"{rate:0} eventos/s" + (_frames.EventsLost > 0 ? $", {_frames.EventsLost} perdidos" : ""),
            FrameCollectionState.Failed => "falhou",
            _ => "desligado",
        };
    }

    private readonly List<OverlayLine> _ovLineCache = new();

    /// <summary>Monta as linhas GPU / VRAM / CPU / RAM só com o que foi escolhido; linha vazia não aparece.</summary>
    private List<OverlayLine> BuildOverlayLines(FrameStats? f)
    {
        var show = OvEffective;
        // A amostra percorre os sensores e consulta o driver de vídeo: só se algum item escolhido depende dela.
        var s = OverlayMetrics.NeedsLoadSample(show) ? BottleneckAnalyzer.Sample(_monitor, _gpus.FirstOrDefault(), f, CurrentGpuSnapshot()) : null;
        // Listas reaproveitadas a cada quadro: OverlayWindow.Update copia os textos antes da próxima chamada.
        var lines = _ovLineCache;
        lines.Clear();
        string T(float? v) => v is float x ? $"{x:0} °C" : "—";
        string P(double? v) => v is double x ? $"{x:0}%" : "—";
        void Line(string label, List<string> parts) { if (parts.Count > 0) lines.Add(new OverlayLine(label, string.Join("  ", parts))); }
        // Uma lista por linha, de propósito: reaproveitar uma só funcionava enquanto ninguém pedisse a próxima antes de terminar a anterior.
        static List<string> Parts() => new(4);

        var frame = Parts();
        var d = f?.Detail;
        if (show.Contains("low01")) frame.Add(d != null ? $"0,1% {d.Low01PercentileFps:0}" : "0,1% —");
        if (show.Contains("p99")) frame.Add(d != null ? $"P99 {d.P99Ms:0.0} ms" : "P99 —");
        if (show.Contains("p999")) frame.Add(d != null ? $"P99,9 {d.P999Ms:0.0} ms" : "P99,9 —");
        if (show.Contains("stutters_min")) frame.Add(d != null ? $"{d.StuttersPerMinute:0} engasgos/min" : "— engasgos/min");
        if (show.Contains("fps_per_watt"))
        {
            double watts = (MainGpuPower() ?? 0) + (_monitor.CpuPower ?? 0);
            frame.Add(f is { Fps: > 0 } && watts > 5 ? $"{f.Fps / watts:0.00} FPS/W" : "— FPS/W");
        }
        Line("Frame", frame);

        var snap = CurrentGpuSnapshot();
        var gpu = Parts();
        if (show.Contains("gpu_load")) gpu.Add(P(s?.GpuLoad ?? snap.LoadPercent));
        if (show.Contains("gpu_temp")) gpu.Add(T(s?.GpuTemp ?? snap.CoreTemp));
        if (show.Contains("gpu_hotspot")) gpu.Add("HS " + T(snap.HotspotTemp));
        if (show.Contains("gpu_clock")) gpu.Add(snap.CoreClockMhz is uint c ? $"{c} MHz" : "— MHz");
        if (show.Contains("gpu_memclock")) gpu.Add(snap.MemClockMhz is uint mc ? $"mem {mc} MHz" : "mem —");
        if (show.Contains("gpu_power")) gpu.Add(snap.PowerWatts is float w ? $"{w:0} W" : "— W");
        if (show.Contains("gpu_volt")) gpu.Add(snap.CoreVoltageV is float v ? $"{v:0.000} V" : "— V");
        if (show.Contains("gpu_fan"))
            gpu.Add(snap.FanRpm is float rpm && rpm > 0 ? $"{rpm:0} RPM"
                  : snap.FanPercent is float pct ? $"fan {pct:0}%" : "fan —");
        if (show.Contains("gpu_perfcap") && snap.PerfCapText is { Length: > 0 } cap) gpu.Add(cap);
        Line("GPU", gpu);

        var vram = Parts();
        var vr = OverlayMetrics.NeedsVram(show) ? MainGpuVram() : null;
        if (show.Contains("vram_used")) vram.Add(vr is { } a ? $"{a.Used:0.0} GB" : "—");
        if (show.Contains("vram_pct"))
            vram.Add(P(s?.VramPct ?? (vr is { Total: > 0 } vp ? vp.Used / vp.Total * 100.0 : (double?)null)));
        if (show.Contains("vram_temp")) vram.Add(T(snap.VramTemp));
        Line("VRAM", vram);

        var cpu = Parts();
        // CpuClocks percorre todos os sensores: só se algum clock foi escolhido.
        var (avg, max) = show.Contains("cpu_clock") || show.Contains("cpu_clockmax") ? CpuClocks() : (null, null);
        if (show.Contains("cpu_load")) cpu.Add(P(s?.CpuTotal));
        if (show.Contains("cpu_maxcore")) cpu.Add(s?.CpuMaxCore is float mx ? $"núcleo {mx:0}%" : "núcleo —");
        if (show.Contains("cpu_temp")) cpu.Add(T(s?.CpuTemp));
        if (show.Contains("cpu_clock")) cpu.Add(avg is float ca ? $"{ca / 1000:0.00} GHz" : "— GHz");
        if (show.Contains("cpu_clockmax")) cpu.Add(max is float cm ? $"pico {cm / 1000:0.00} GHz" : "pico —");
        if (show.Contains("cpu_power")) cpu.Add(_monitor.CpuPower is float cw && cw > 0 ? $"{cw:0} W" : "— W"); // 0 = sem leitura (precisa de administrador)
        Line("CPU", cpu);

        var ram = Parts();
        var (total, availB) = OverlayMetrics.NeedsMemoryStatus(show) ? Optimizer.MemoryStatus() : (0, 0);
        if (show.Contains("ram_used")) ram.Add(total > 0 ? $"{(total - availB) / 1073741824.0:0.0} GB" : "—");
        if (show.Contains("ram_pct")) ram.Add(P(s?.RamPct));
        Line("RAM", ram);

        if (show.Contains("mem_pressure") && total > 0)
            lines.Add(new OverlayLine("Mem", "pressão " + Infrastructure.MemoryDiagnostics.LevelText(Infrastructure.MemoryDiagnostics.Classify(availB * 100.0 / total, 0))));
        if (show.Contains("present_mode"))
        {
            if (f != null) SampleHudPresentation(f.ProcessId);
            lines.Add(new OverlayLine("Modo", _lastPresentation?.ModeText ?? (_hudPresentationBusy ? "coletando…" : "abra um jogo")));
        }
        if (show.Contains("etw_state")) lines.Add(new OverlayLine("ETW", EtwStateText()));
        // Classificação instantânea (a mesma do painel de gargalo). O diagnóstico da sessão, com confiança, sai no fim do jogo.
        if (show.Contains("limiter")) lines.Add(new OverlayLine("Limite", s != null ? BottleneckAnalyzer.Title(s.Classify()) : "—"));
        if (show.Contains("intel_profile")) lines.Add(new OverlayLine("Perfil", IntelOverlayText()));
        if (show.Contains("net_ping")) lines.Add(new OverlayLine("Ping", _gm?.LastNetLatencyMs is double pingMs ? $"{pingMs:0} ms" : "—"));
        if (show.Contains("disk_io")) lines.Add(new OverlayLine("Disco", _gm?.LastIoSample.DiskMbPerSec is double dio ? $"{dio:0.0} MB/s" : "—"));
        return lines;
    }
}
