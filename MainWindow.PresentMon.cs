using System.Runtime.InteropServices;
using System.Windows;
using ThgOptimization.Core.Benchmark;

namespace ThgOptimization;

/// <summary>Gargalo medido pelo Intel PresentMon (ver <see cref="Infrastructure.PresentMonTool"/>).</summary>
public partial class MainWindow
{
    private CancellationTokenSource? _pmCts;

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    private async void BtnPmMeasure_Click(object sender, RoutedEventArgs e)
    {
        if (_pmCts != null) { _pmCts.Cancel(); return; } // segundo clique: cancela
        if (!RequireAdmin()) return;
        _pmCts = new CancellationTokenSource();
        var ct = _pmCts.Token;
        BtnPmMeasure.Content = "CANCELAR";
        PmResult.Visibility = Visibility.Collapsed;
        try
        {
            int pid;
            if (_gm?.ActiveGamePid is int gamePid) pid = gamePid;
            else
            {
                // Sem jogo detectado: o usuário volta para o jogo e a medição pega o que estiver em primeiro plano.
                for (int s = 5; s > 0; s--)
                {
                    PmHeadline.Text = $"Volte para o jogo: a medição começa em {s} s";
                    await Task.Delay(1000, ct);
                }
                GetWindowThreadProcessId(GetForegroundWindow(), out uint fg);
                pid = (int)fg;
                if (pid == 0 || pid == Environment.ProcessId)
                {
                    PmHeadline.Text = "Nenhum jogo em primeiro plano";
                    PmStatus.Text = "Clique em MEDIR e, nos 5 segundos seguintes, volte para a janela do jogo.";
                    return;
                }
            }
            string name = Infrastructure.ProcessUtil.NameOf(pid) ?? $"PID {pid}";
            PmHeadline.Text = Infrastructure.PresentMonTool.IsDownloaded ? $"Medindo {name}…" : "Baixando o Intel PresentMon (1 MB)…";
            var summary = await Infrastructure.PresentMonTool.CaptureAsync(pid, TimeSpan.FromSeconds(30),
                n => Dispatcher.BeginInvoke(() => { PmHeadline.Text = $"Medindo {name}… {n:N0} frames"; }), ct);
            if (summary == null)
            {
                PmHeadline.Text = $"{name} não desenhou frames";
                PmStatus.Text = "Ele estava minimizado ou num menu parado? Meça com o jogo rodando na tela.";
                return;
            }
            ShowPresentMonSummary(summary, name);
        }
        catch (OperationCanceledException) { PmHeadline.Text = "Medição cancelada"; }
        catch (Exception ex)
        {
            PmHeadline.Text = "Não foi possível medir";
            PmStatus.Text = Err(ex);
            Infrastructure.AppLog.Warn("presentmon", ex);
        }
        finally
        {
            _pmCts?.Dispose();
            _pmCts = null;
            BtnPmMeasure.Content = "MEDIR 30 s";
        }
    }

    private void ShowPresentMonSummary(PresentMonSummary s, string name)
    {
        PmHeadline.Text = s.Limit switch
        {
            PresentMonLimit.Gpu => $"{name}: limitado pela GPU",
            PresentMonLimit.Cpu => $"{name}: limitado pela CPU",
            PresentMonLimit.Balanced => $"{name}: CPU e GPU equilibradas",
            _ => $"{name}: medido",
        };
        PmStatus.Text = s.Verdict;
        var pt = System.Globalization.CultureInfo.GetCultureInfo("pt-BR");
        string Ms(double? v) => v is double d ? d.ToString("0.0", pt) + " ms" : "—";
        var lines = new List<string>
        {
            $"FPS médio {s.AvgFps.ToString("0", pt)} · 1% low {s.Low1Fps.ToString("0", pt)}" +
                (s.DisplayedFps is double shown ? $" · exibido na tela {shown.ToString("0", pt)}" : ""),
            $"GPU Busy {(s.GpuBusyRatio is double r ? r.ToString("P0", pt) : "—")} do frame · CPU por frame {Ms(s.AvgCpuBusyMs)}",
            $"Latência até a tela {Ms(s.AvgDisplayLatencyMs)}" + (s.AvgPcLatencyMs is double pcl ? $" · latência do PC {Ms(pcl)}" : "") +
                $" · erro de animação p99 {Ms(s.AnimationErrorP99Ms)}",
            $"{s.Frames:N0} frames em {s.Seconds.ToString("0", pt)} s · {(s.Runtime.Length > 0 ? s.Runtime : "API ?")} · {(s.PresentMode.Length > 0 ? s.PresentMode : "modo ?")}",
        };
        if (s.PresentMode.Contains("Composed", StringComparison.OrdinalIgnoreCase) && s.PresentMode.Contains("Copy", StringComparison.OrdinalIgnoreCase))
            lines.Add("Atenção: o jogo está em modo de cópia pelo Windows (mais latência). Use tela cheia ou ligue \"Otimizações para jogos em janela\".");
        if (s.AnimationErrorP99Ms is > 4)
            lines.Add("Erro de animação alto: o movimento na tela não acompanha o tempo do jogo (sensação de engasgo mesmo com FPS alto). Uma trava de FPS estável costuma resolver.");
        PmResult.Text = string.Join("\n", lines);
        PmResult.Visibility = Visibility.Visible;
    }
}
