using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;

namespace ThgOptimization.Views;

public partial class OverlayWindow : Window
{
    private const int GwlExStyle = -20;
    private const nint WsExTransparent = 0x00000020;
    private const nint WsExToolWindow = 0x00000080;
    private const nint WsExNoActivate = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    private readonly double[] _history = new double[60];
    private int _histCount;

    public OverlayWindow()
    {
        InitializeComponent();
        Opened += (_, _) => MakeClickThrough();
    }

    private void MakeClickThrough()
    {
        try
        {
            if (TryGetPlatformHandle()?.Handle is nint hwnd && hwnd != 0)
            {
                nint ex = GetWindowLongPtr(hwnd, GwlExStyle);
                SetWindowLongPtr(hwnd, GwlExStyle, ex | WsExTransparent | WsExToolWindow | WsExNoActivate);
            }
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("overlay", $"MakeClickThrough: {ex.Message}"); }
    }

    public void UpdateMetrics(FrameStats? fps, SensorMonitor monitor, string layout = "card", string corner = "top-left")
    {
        bool bar = string.Equals(layout, "bar", StringComparison.OrdinalIgnoreCase);
        CardPanel.IsVisible = !bar;
        BarPanel.IsVisible = bar;

        string cpu = $"{monitor.CpuTemperature?.ToString("0") ?? "—"}°C {monitor.CpuLoad?.ToString("0") ?? "—"}%";
        string gpu = $"{monitor.GpuTemperature?.ToString("0") ?? "—"}°C {monitor.GpuCoreLoad?.ToString("0") ?? "—"}%";

        if (fps != null && fps.Fps > 0)
        {
            if (bar)
            {
                TxtBar.Text = $"{fps.Fps:0} FPS · 1% {fps.Low1Fps:0} · {fps.FrameTimeMs:0.0} ms · CPU {cpu} · GPU {gpu}";
            }
            else
            {
                TxtFps.Text = $"{fps.Fps:0}";
                TxtFrameTime.Text = $"{fps.FrameTimeMs:0.0} ms";
                TxtLow.Text = $"1% low {fps.Low1Fps:0} FPS";
                TxtSensors.Text = $"CPU {cpu}  ·  GPU {gpu}";
                TxtGame.Text = fps.ProcessName;
                TxtGame.IsVisible = !string.IsNullOrWhiteSpace(fps.ProcessName);

                int n = Math.Min(_history.Length, fps.RecentFrameTimes.Length);
                if (n > 1)
                {
                    var span = fps.RecentFrameTimes.Span;
                    int start = span.Length - n;
                    for (int i = 0; i < n; i++) _history[i] = span[start + i];
                    _histCount = n;
                    FrametimeSpark.Values = _history.Take(_histCount).ToArray();
                }
            }
        }
        else
        {
            if (bar)
                TxtBar.Text = $"— FPS · CPU {cpu} · GPU {gpu}";
            else
            {
                TxtFps.Text = "—";
                TxtFrameTime.Text = "";
                TxtLow.Text = "Aguardando jogo";
                TxtSensors.Text = $"CPU {cpu}  ·  GPU {gpu}";
                TxtGame.IsVisible = false;
            }
        }

        if (Screens.Primary is { } scr)
        {
            var wa = scr.WorkingArea;
            double sc = scr.Scaling > 0 ? scr.Scaling : 1.0;
            int pad = (int)(16 * sc);
            Position = corner switch
            {
                "top-right" => new PixelPoint(wa.Right - (int)(260 * sc) - pad, wa.Y + pad),
                "bottom-left" => new PixelPoint(wa.X + pad, wa.Bottom - (int)(150 * sc) - pad),
                "bottom-right" => new PixelPoint(wa.Right - (int)(260 * sc) - pad, wa.Bottom - (int)(150 * sc) - pad),
                _ => new PixelPoint(wa.X + pad, wa.Y + pad),
            };
        }
    }
}
