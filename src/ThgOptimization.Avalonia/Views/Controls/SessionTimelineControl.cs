using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ThgOptimization.Views.Controls;

/// <summary>Linha do tempo visual da sessão de jogo (FPS e eventos de engasgo renderizados em Skia).</summary>
public sealed class SessionTimelineControl : Control
{
    public static readonly StyledProperty<IReadOnlyList<double>?> FpsSeriesProperty =
        AvaloniaProperty.Register<SessionTimelineControl, IReadOnlyList<double>?>(nameof(FpsSeries));

    public static readonly StyledProperty<IReadOnlyList<int>?> StutterCountsProperty =
        AvaloniaProperty.Register<SessionTimelineControl, IReadOnlyList<int>?>(nameof(StutterCounts));

    public IReadOnlyList<double>? FpsSeries
    {
        get => GetValue(FpsSeriesProperty);
        set => SetValue(FpsSeriesProperty, value);
    }

    public IReadOnlyList<int>? StutterCounts
    {
        get => GetValue(StutterCountsProperty);
        set => SetValue(StutterCountsProperty, value);
    }

    static SessionTimelineControl()
    {
        AffectsRender<SessionTimelineControl>(FpsSeriesProperty, StutterCountsProperty);
    }

    public SessionTimelineControl()
    {
        MinHeight = 96;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 8 || h <= 8) return;

        var fps = FpsSeries;
        if (fps == null || fps.Count < 2)
        {
            var hint = new FormattedText("Nenhuma linha do tempo de sessão selecionada.", System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, Typeface.Default, 11.5, new SolidColorBrush(Color.FromArgb(140, 148, 163, 184)));
            context.DrawText(hint, new Point(8, h * 0.4));
            return;
        }

        double maxFps = Math.Max(60, fps.Where(double.IsFinite).DefaultIfEmpty(60).Max() * 1.1);
        double step = w / (fps.Count - 1);
        var lineGeo = new StreamGeometry();
        using (var lc = lineGeo.Open())
        {
            for (int i = 0; i < fps.Count; i++)
            {
                double val = double.IsFinite(fps[i]) ? Math.Max(0, fps[i]) : 0;
                var pt = new Point(i * step, h - 6 - (val / maxFps) * (h - 14));
                if (i == 0) lc.BeginFigure(pt, false);
                else lc.LineTo(pt);
            }
            lc.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(new SolidColorBrush(Color.Parse("#00FF88")), 1.8), lineGeo);

        var stutters = StutterCounts;
        if (stutters != null)
        {
            var badBrush = new SolidColorBrush(Color.Parse("#FF3860"));
            int limit = Math.Min(stutters.Count, fps.Count);
            for (int i = 0; i < limit; i++)
            {
                if (stutters[i] <= 0) continue;
                double x = i * step;
                context.DrawEllipse(badBrush, null, new Point(x, h - 5), 3.5, 3.5);
            }
        }
    }
}
