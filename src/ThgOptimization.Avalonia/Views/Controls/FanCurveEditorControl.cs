using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace ThgOptimization.Views.Controls;

/// <summary>
/// Editor interativo de curva de fan (Temperatura °C × Duty %) desenhado no pipeline Skia do Avalonia.
/// Permite clicar e arrastar pontos mantendo monotonicidade de segurança, e também selecionar e ajustar
/// pontos pelo teclado (setas e Ctrl+setas), com foco visível e valores anunciados para o leitor de tela.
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
    public event Action? SelectionChanged;

    private List<(double T, double P)> _points = new();
    private int _selectedIndex;
    private int _dragIndex = -1;
    private const double PadL = 36, PadR = 14, PadT = 14, PadB = 26;

    static FanCurveEditorControl()
    {
        AffectsRender<FanCurveEditorControl>(CurveTextProperty, CurrentTempCProperty);
    }

    public FanCurveEditorControl()
    {
        MinHeight = 170;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Hand);
        SyncFromText(CurveText);
    }

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (_points.Count == 0) SyncFromText(CurveText);
            int clamped = _points.Count == 0 ? 0 : Math.Clamp(value, 0, _points.Count - 1);
            if (clamped == _selectedIndex) return;
            _selectedIndex = clamped;
            UpdateAutomation();
            InvalidateVisual();
            SelectionChanged?.Invoke();
        }
    }

    public (double T, double P)? SelectedPoint =>
        _selectedIndex >= 0 && _selectedIndex < _points.Count ? _points[_selectedIndex] : null;

    public string ValueLabel
    {
        get
        {
            if (SelectedPoint is not { } pt) return "Curva de fan";
            return $"Ponto {_selectedIndex + 1} de {_points.Count}: {pt.T:0} °C · {pt.P:0}%";
        }
    }

    public bool SetSelectedPoint(double t, double p)
    {
        if (_points.Count == 0) SyncFromText(CurveText);
        if (_selectedIndex < 0 || _selectedIndex >= _points.Count) return false;
        if (!double.IsFinite(t) || !double.IsFinite(p)) return false;
        var (ct, cp) = ClampToNeighbors(_selectedIndex, Math.Round(t), Math.Round(p));
        var cur = _points[_selectedIndex];
        if (Math.Abs(cur.T - ct) < 0.0001 && Math.Abs(cur.P - cp) < 0.0001) return false;
        _points[_selectedIndex] = (ct, cp);
        CommitPoints();
        return true;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CurveTextProperty && _dragIndex < 0)
            SyncFromText(CurveText);
    }

    protected override void OnGotFocus(FocusChangedEventArgs e)
    {
        base.OnGotFocus(e);
        InvalidateVisual();
    }

    protected override void OnLostFocus(FocusChangedEventArgs e)
    {
        base.OnLostFocus(e);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled) return;
        if (_points.Count == 0) SyncFromText(CurveText);
        if (_points.Count == 0) return;

        bool ctrl = (e.KeyModifiers & KeyModifiers.Control) != 0;
        double step = (e.KeyModifiers & KeyModifiers.Shift) != 0 ? 5 : 1;
        switch (e.Key)
        {
            case Key.Left:
            case Key.Right:
                if (ctrl)
                {
                    var pt = _points[_selectedIndex];
                    double dt = e.Key == Key.Right ? step : -step;
                    SetSelectedPoint(pt.T + dt, pt.P);
                }
                else
                {
                    int next = Math.Clamp(_selectedIndex + (e.Key == Key.Right ? 1 : -1), 0, _points.Count - 1);
                    SelectedIndex = next;
                }
                e.Handled = true;
                break;
            case Key.Up:
            case Key.Down:
            {
                var pt = _points[_selectedIndex];
                double dp = e.Key == Key.Up ? step : -step;
                SetSelectedPoint(pt.T, pt.P + dp);
                e.Handled = true;
                break;
            }
            case Key.Home:
                SelectedIndex = 0;
                e.Handled = true;
                break;
            case Key.End:
                SelectedIndex = _points.Count - 1;
                e.Handled = true;
                break;
        }
    }

    private void SyncFromText(string text)
    {
        _points = FanCurves.ParseCustom(text);
        _selectedIndex = _points.Count == 0 ? 0 : Math.Clamp(_selectedIndex, 0, _points.Count - 1);
        UpdateAutomation();
        SelectionChanged?.Invoke();
    }

    private void UpdateAutomation()
    {
        if (SelectedPoint is not { } pt)
        {
            AutomationProperties.SetName(this, "Curva de fan");
            return;
        }
        AutomationProperties.SetName(this,
            $"Curva de fan. Ponto {_selectedIndex + 1} de {_points.Count}: {pt.T:0} °C, {pt.P:0}%. " +
            "Setas esquerda e direita escolhem o ponto; cima e baixo ajustam o percentual; Ctrl com esquerda e direita ajustam a temperatura.");
        AutomationProperties.SetHelpText(this,
            "Arraste os pontos com o ponteiro ou use o teclado e os campos numéricos de temperatura e percentual.");
    }

    private (double T, double P) ClampToNeighbors(int index, double t, double p)
    {
        double minT = index > 0 ? _points[index - 1].T + 2 : 20;
        double maxT = index + 1 < _points.Count ? _points[index + 1].T - 2 : 100;
        t = Math.Clamp(t, minT, Math.Max(minT, maxT));

        double minP = index > 0 ? _points[index - 1].P : 0;
        double maxP = index + 1 < _points.Count ? _points[index + 1].P : 100;
        p = Math.Clamp(p, minP, Math.Max(minP, maxP));
        return (t, p);
    }

    private void CommitPoints()
    {
        string updated = string.Join(", ", _points.Select(pt => FormattableString.Invariant($"{pt.T:0}:{pt.P:0}")));
        SetCurrentValue(CurveTextProperty, updated);
        CurveChanged?.Invoke(updated);
    }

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
            SelectedIndex = hit;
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
        (t, p) = ClampToNeighbors(_dragIndex, t, p);
        _points[_dragIndex] = (t, p);
        UpdateAutomation();
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_dragIndex < 0) return;
        _dragIndex = -1;
        e.Pointer.Capture(null);
        CommitPoints();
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
            var ft = new FormattedText($"{p}%", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 10, labelBrush);
            context.DrawText(ft, new Point(4, y - 6));
        }

        for (int t = 20; t <= 100; t += 20)
        {
            double x = plot.Left + ((t - 20.0) / 80.0) * plot.Width;
            context.DrawLine(gridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            var ft = new FormattedText($"{t}°", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 10, labelBrush);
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

        var selectedStroke = new Pen(new SolidColorBrush(Color.Parse("#00FF88")), 2.5);
        for (int i = 0; i < _points.Count; i++)
        {
            var pt = ToScreen(_points[i].T, _points[i].P, plot);
            bool selected = i == _selectedIndex;
            context.DrawEllipse(nodeBrush, selected ? selectedStroke : nodeStroke, pt, selected ? 6.5 : 5, selected ? 6.5 : 5);
        }

        var tag = new FormattedText(ValueLabel, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11,
            new SolidColorBrush(Color.Parse("#E5E7EB")));
        var tagOrigin = new Point(plot.Left + 6, plot.Top + 4);
        context.DrawRectangle(new SolidColorBrush(Color.FromArgb(200, 10, 14, 20)), null,
            new Rect(tagOrigin.X - 4, tagOrigin.Y - 2, tag.Width + 8, tag.Height + 4), 3, 3);
        context.DrawText(tag, tagOrigin);

        if (IsFocused)
        {
            var focusPen = new Pen(new SolidColorBrush(Color.Parse("#00E5FF")), 2, new DashStyle(new double[] { 3, 2 }, 0));
            context.DrawRectangle(null, focusPen, new Rect(1.5, 1.5, Math.Max(0, Bounds.Width - 3), Math.Max(0, Bounds.Height - 3)), 6, 6);
        }
    }
}
