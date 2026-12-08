using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ThgOptimization.Views.Controls;

/// <summary>Gráfico sparkline leve renderizado pelo motor Skia do Avalonia, sem alocações de UI por frame.</summary>
public sealed class SparklineControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty =
        AvaloniaProperty.Register<SparklineControl, IReadOnlyList<double>?>(nameof(Values));

    public static readonly StyledProperty<IBrush?> StrokeProperty =
        AvaloniaProperty.Register<SparklineControl, IBrush?>(nameof(Stroke));

    public static readonly StyledProperty<double> MinFloorProperty =
        AvaloniaProperty.Register<SparklineControl, double>(nameof(MinFloor), 0.0);

    public IReadOnlyList<double>? Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public IBrush? Stroke
    {
        get => GetValue(StrokeProperty);
        set => SetValue(StrokeProperty, value);
    }

    public double MinFloor
    {
        get => GetValue(MinFloorProperty);
        set => SetValue(MinFloorProperty, value);
    }

    static SparklineControl()
    {
        AffectsRender<SparklineControl>(ValuesProperty, StrokeProperty, MinFloorProperty);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var values = Values;
        if (values == null || values.Count < 2) return;

        double w = Bounds.Width;
        double h = Bounds.Height;
        if (w <= 2 || h <= 2) return;

        double min = double.MaxValue, max = double.MinValue;
        for (int i = 0; i < values.Count; i++)
        {
            double v = values[i];
            if (!double.IsFinite(v)) continue;
            if (v < min) min = v;
            if (v > max) max = v;
        }
        if (min == double.MaxValue) return;
        min = Math.Min(min, MinFloor);
        double span = Math.Max(1.0, max - min);

        var brush = Stroke ?? Brushes.Cyan;
        var pen = new Pen(brush, 1.8, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

        var lineGeo = new StreamGeometry();
        var fillGeo = new StreamGeometry();

        using (var lc = lineGeo.Open())
        using (var fc = fillGeo.Open())
        {
            double stepX = w / (values.Count - 1);
            bool started = false;
            double firstX = 0, lastX = 0;

            for (int i = 0; i < values.Count; i++)
            {
                double v = double.IsFinite(values[i]) ? values[i] : min;
                double x = i * stepX;
                double y = h - 2 - ((v - min) / span) * (h - 4);
                var pt = new Point(x, y);

                if (!started)
                {
                    lc.BeginFigure(pt, false);
                    fc.BeginFigure(new Point(x, h), true);
                    fc.LineTo(pt);
                    firstX = x;
                    started = true;
                }
                else
                {
                    lc.LineTo(pt);
                    fc.LineTo(pt);
                }
                lastX = x;
            }

            if (started)
            {
                lc.EndFigure(false);
                fc.LineTo(new Point(lastX, h));
                fc.LineTo(new Point(firstX, h));
                fc.EndFigure(true);
            }
        }

        if (brush is ISolidColorBrush sb)
        {
            var c = sb.Color;
            var fill = new SolidColorBrush(Color.FromArgb(40, c.R, c.G, c.B));
            context.DrawGeometry(fill, null, fillGeo);
        }
        context.DrawGeometry(null, pen, lineGeo);
    }
}
