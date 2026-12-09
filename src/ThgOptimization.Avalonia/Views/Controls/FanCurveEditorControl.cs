using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace ThgOptimization.Views.Controls;

/// <summary>
/// Editor interativo de curva de fan (Temperatura °C × Duty %) desenhado no pipeline Skia do Avalonia.
/// Permite clicar e arrastar pontos mantendo monotonicidade de segurança.
/// </summary>
public sealed class FanCurveEditorControl : Control
{
    public static readonly StyledProperty<string> CurveTextProperty =
        AvaloniaProperty.Register<FanCurveEditorControl, string>(nameof(CurveText), "30:25, 50:40, 65:60, 75:80, 85:100");

    public static readonly StyledProperty<double?> CurrentTempCProperty =
        AvaloniaProperty.Register<FanCurveEditorControl, double?>(nameof(CurrentTempC));

    public string CurveText
    {
        get => GetValue(CurveTextProperty);
        set => SetValue(CurveTextProperty, value);
    }

    public double? CurrentTempC
    {
        get => GetValue(CurrentTempCProperty);
        set => SetValue(CurrentTempCProperty, value);
    }

    public event Action<string>? CurveChanged;

    private List<(double T, double P)> _points = new();
    private int _dragIndex = -1;
    private const double PadL = 36, PadR = 14, PadT = 14, PadB = 26;

    static FanCurveEditorControl()
    {
        AffectsRender<FanCurveEditorControl>(CurveTextProperty, CurrentTempCProperty);
    }

    public FanCurveEditorControl()
    {
        MinHeight = 170;
        Cursor = new Cursor(StandardCursorType.Hand);
        SyncFromText(CurveText);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CurveTextProperty && _dragIndex < 0)
            SyncFromText(CurveText);
    }

    private void SyncFromText(string text) => _points = FanCurves.ParseCustom(text);

    private Rect PlotRect() => new(PadL, PadT, Math.Max(10, Bounds.Width - PadL - PadR), Math.Max(10, Bounds.Height - PadT - PadB));

    private Point ToScreen(double t, double p, Rect plot)
    {
        double x = plot.Left + Math.Clamp((t - 20.0) / 80.0, 0, 1) * plot.Width;
        double y = plot.Bottom - Math.Clamp(p / 100.0, 0, 1) * plot.Height;
        return new Point(x, y);
    }

    private (double T, double P) FromScreen(Point pt, Rect plot)
    {
        double t = 20.0 + Math.Clamp((pt.X - plot.Left) / plot.Width, 0, 1) * 80.0;
        double p = Math.Clamp((plot.Bottom - pt.Y) / plot.Height, 0, 1) * 100.0;
        return (Math.Round(t), Math.Round(p));
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_points.Count == 0) SyncFromText(CurveText);
        var pos = e.GetPosition(this);
        var plot = PlotRect();
        double bestDist = 18;
        int hit = -1;
        for (int i = 0; i < _points.Count; i++)
        {
            var s = ToScreen(_points[i].T, _points[i].P, plot);
            double d = double.Hypot(s.X - pos.X, s.Y - pos.Y);
            if (d < bestDist) { bestDist = d; hit = i; }
        }
        if (hit >= 0)
        {
            _dragIndex = hit;
            e.Pointer.Capture(this);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragIndex < 0 || _dragIndex >= _points.Count) return;
        var plot = PlotRect();
        var (t, p) = FromScreen(e.GetPosition(this), plot);
        double minT = _dragIndex > 0 ? _points[_dragIndex - 1].T + 2 : 20;
        double maxT = _dragIndex + 1 < _points.Count ? _points[_dragIndex + 1].T - 2 : 100;
        t = Math.Clamp(t, minT, Math.Max(minT, maxT));

        double minP = _dragIndex > 0 ? _points[_dragIndex - 1].P : 0;
        double maxP = _dragIndex + 1 < _points.Count ? _points[_dragIndex + 1].P : 100;
        p = Math.Clamp(p, minP, Math.Max(minP, maxP));

        _points[_dragIndex] = (t, p);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragIndex < 0) return;
        _dragIndex = -1;
        e.Pointer.Capture(null);
        string updated = string.Join(", ", _points.Select(pt => $"{pt.T:0}:{pt.P:0}"));
        SetCurrentValue(CurveTextProperty, updated);
        CurveChanged?.Invoke(updated);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (_points.Count == 0) SyncFromText(CurveText);
        var plot = PlotRect();
        if (plot.Width < 20 || plot.Height < 20) return;

        var gridPen = new Pen(new SolidColorBrush(Color.FromArgb(40, 148, 163, 184)), 1);
        var linePen = new Pen(new SolidColorBrush(Color.Parse("#00E5FF")), 2.2, lineCap: PenLineCap.Round);
        var fillBrush = new SolidColorBrush(Color.FromArgb(45, 0, 229, 255));
        var labelBrush = new SolidColorBrush(Color.FromArgb(180, 148, 163, 184));
        var nodeBrush = new SolidColorBrush(Color.Parse("#0A0E14"));
        var nodeStroke = new Pen(new SolidColorBrush(Color.Parse("#00E5FF")), 2);

        for (int p = 0; p <= 100; p += 25)
        {
            double y = plot.Bottom - (p / 100.0) * plot.Height;
            context.DrawLine(gridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            var ft = new FormattedText($"{p}%", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 10, labelBrush);
            context.DrawText(ft, new Point(4, y - 6));
        }

        for (int t = 20; t <= 100; t += 20)
        {
            double x = plot.Left + ((t - 20.0) / 80.0) * plot.Width;
            context.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            var ft = new FormattedText($"{t}°", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 10, labelBrush);
            context.DrawText(ft, new Point(x - 8, plot.Bottom + 5));
        }

        var lineGeo = new StreamGeometry();
        var fillGeo = new StreamGeometry();
        using (var lc = lineGeo.Open())
        using (var fc = fillGeo.Open())
        {
            var p0 = ToScreen(_points[0].T, _points[0].P, plot);
            lc.BeginFigure(p0, false);
            fc.BeginFigure(new Point(p0.X, plot.Bottom), true);
            fc.LineTo(p0);
            for (int i = 1; i < _points.Count; i++)
            {
                var pt = ToScreen(_points[i].T, _points[i].P, plot);
                lc.LineTo(pt);
                fc.LineTo(pt);
            }
            var last = ToScreen(_points[^1].T, _points[^1].P, plot);
            fc.LineTo(new Point(last.X, plot.Bottom));
            fc.EndFigure(true);
            lc.EndFigure(false);
        }

        context.DrawGeometry(fillBrush, null, fillGeo);
        context.DrawGeometry(null, linePen, lineGeo);

        if (CurrentTempC is double ct && double.IsFinite(ct))
        {
            double cx = ToScreen(ct, 0, plot).X;
            var markerPen = new Pen(new SolidColorBrush(Color.Parse("#00FF88")), 1.5, new DashStyle(new double[] { 4, 3 }, 0));
            context.DrawLine(markerPen, new Point(cx, plot.Top), new Point(cx, plot.Bottom));
        }

        for (int i = 0; i < _points.Count; i++)
        {
            var pt = ToScreen(_points[i].T, _points[i].P, plot);
            context.DrawEllipse(nodeBrush, nodeStroke, pt, i == _dragIndex ? 6.5 : 5, i == _dragIndex ? 6.5 : 5);
        }
    }
}
