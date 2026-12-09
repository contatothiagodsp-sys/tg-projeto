using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ThgOptimization.Views.Controls;

/// <summary>Gráfico Skia de frametime (ms) com faixa alvo 60/144 Hz e destaque visual para picos (engasgos).</summary>
public sealed class FrametimeChartControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> FrameTimesMsProperty =
        AvaloniaProperty.Register<FrametimeChartControl, IReadOnlyList<double>?>(nameof(FrameTimesMs));

    public IReadOnlyList<double>? FrameTimesMs
    {
        get => GetValue(FrameTimesMsProperty);
        set => SetValue(FrameTimesMsProperty, value);
    }

    static FrametimeChartControl()
    {
        AffectsRender<FrametimeChartControl>(FrameTimesMsProperty);
    }

    public FrametimeChartControl()
    {
        MinHeight = 110;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 8 || h <= 8) return;

        var data = FrameTimesMs;
        if (data == null || data.Count < 2)
        {
            var hint = new FormattedText("Aguardando amostras de frametime…", System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, Typeface.Default, 11.5, new SolidColorBrush(Color.FromArgb(140, 148, 163, 184)));
            context.DrawText(hint, new Point(8, h * 0.4));
            return;
        }

        double maxMs = Math.Max(20.0, data.Where(double.IsFinite).DefaultIfEmpty(16.6).Max());
        maxMs = Math.Min(maxMs * 1.1, 60.0);

        double ref16 = h - (16.67 / maxMs) * (h - 10) - 4;
        if (ref16 > 4 && ref16 < h - 4)
        {
            var refPen = new Pen(new SolidColorBrush(Color.FromArgb(60, 0, 255, 136)), 1, new DashStyle(new double[] { 4, 4 }, 0));
            context.DrawLine(refPen, new Point(0, ref16), new Point(w, ref16));
        }

        var okPen = new Pen(new SolidColorBrush(Color.Parse("#00E5FF")), 1.6);
        var spikePen = new Pen(new SolidColorBrush(Color.Parse("#FF3860")), 2.0);
        double step = w / (data.Count - 1);

        for (int i = 1; i < data.Count; i++)
        {
            double v0 = Math.Clamp(double.IsFinite(data[i - 1]) ? data[i - 1] : 0, 0, maxMs);
            double v1 = Math.Clamp(double.IsFinite(data[i]) ? data[i] : 0, 0, maxMs);
            var p0 = new Point((i - 1) * step, h - 4 - (v0 / maxMs) * (h - 10));
            var p1 = new Point(i * step, h - 4 - (v1 / maxMs) * (h - 10));
            context.DrawLine(v1 > 22.0 ? spikePen : okPen, p0, p1);
        }
    }
}
