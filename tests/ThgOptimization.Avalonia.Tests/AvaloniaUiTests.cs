using Avalonia;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using ThgOptimization.Views;
using ThgOptimization.Views.Controls;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(ThgOptimization.Avalonia.Tests.TestAppBuilder))]

namespace ThgOptimization.Avalonia.Tests;

public sealed class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions());
}

public sealed class AvaloniaUiTests
{
    [AvaloniaFact]
    public void ThemeManager_switches_between_dark_obsidian_light_and_system()
    {
        ThemeManager.SetMode(ThemeManager.Dark);
        Assert.False(ThemeManager.IsLight);
        Assert.Equal(ThemeManager.Dark, ThemeManager.Mode);
        Assert.True(Application.Current!.Resources.TryGetResource("Bg0Brush", null, out var darkBg));
        Assert.Equal(Color.Parse("#0A0E14"), Assert.IsType<SolidColorBrush>(darkBg).Color);

        ThemeManager.SetMode(ThemeManager.Obsidian);
        Assert.False(ThemeManager.IsLight);
        Assert.Equal(ThemeManager.Obsidian, ThemeManager.Mode);
        Assert.True(Application.Current.Resources.TryGetResource("Bg0Brush", null, out var obsidianBg));
        Assert.Equal(Color.Parse("#05070A"), Assert.IsType<SolidColorBrush>(obsidianBg).Color);

        ThemeManager.SetMode(ThemeManager.Light);
        Assert.True(ThemeManager.IsLight);
        Assert.Equal(ThemeManager.Light, ThemeManager.Mode);
        Assert.True(Application.Current.Resources.TryGetResource("Bg0Brush", null, out var lightBg));
        Assert.Equal(Color.Parse("#F4F6F9"), Assert.IsType<SolidColorBrush>(lightBg).Color);

        ThemeManager.SetMode(ThemeManager.System);
        Assert.Equal(ThemeManager.System, ThemeManager.Mode);
    }

    [AvaloniaFact]
    public void MainWindow_lazy_loads_all_seven_pages_on_demand_and_caches_them()
    {
        using var monitor = new SensorMonitor();
        var win = new MainWindow(new AppSettings(), monitor, null);
        try
        {
            Assert.Equal("Dash", win.CurrentArea);
            Assert.Single(win.InstantiatedPages);
            Assert.Contains("Dash", win.InstantiatedPages);

            string[] areas = ["Games", "Optimize", "Hardware", "Bench", "Peripherals", "Settings"];
            foreach (string area in areas)
            {
                win.NavigateTo(area);
                Assert.Equal(area, win.CurrentArea);
            }

            Assert.Equal(7, win.InstantiatedPages.Count);
            foreach (string area in areas)
                Assert.Contains(area, win.InstantiatedPages);

            // Revisit cached page — count stays 7
            win.NavigateTo("Dash");
            Assert.Equal("Dash", win.CurrentArea);
            Assert.Equal(7, win.InstantiatedPages.Count);
        }
        finally
        {
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public void MainWindow_FilterSearch_finds_matching_areas()
    {
        using var monitor = new SensorMonitor();
        var win = new MainWindow(new AppSettings(), monitor, null);
        try
        {
            var presentMon = win.FilterSearch("presentmon");
            Assert.Contains("Games", presentMon);

            var shield = win.FilterSearch("shield");
            Assert.Contains("Optimize", shield);

            var obsidian = win.FilterSearch("obsidian");
            Assert.Contains("Settings", obsidian);

            var all = win.FilterSearch("");
            Assert.True(all.Count >= 7);
        }
        finally
        {
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public void Auxiliary_windows_and_sparkline_construct_and_measure_cleanly()
    {
        var spark = new SparklineControl
        {
            Width = 180,
            Height = 40,
            Values = [12, 24, 18, 36, 30, 48],
            Stroke = Brushes.Cyan,
            MinFloor = 0,
        };
        spark.Measure(new Size(180, 40));
        spark.Arrange(new Rect(0, 0, 180, 40));
        Assert.Equal(180, spark.Bounds.Width);
        Assert.Equal(40, spark.Bounds.Height);

        var overlay = new OverlayWindow();
        var dialog = new DialogWindow();
        var toast = new ToastWindow();
        try
        {
            Assert.Equal(global::Avalonia.Controls.SizeToContent.WidthAndHeight, overlay.SizeToContent);
            Assert.True(dialog.Width > 0);
            Assert.True(toast.Width > 0);
            Assert.Equal(new Version(2, 5, 0), AppUpdater.Current);
        }
        finally
        {
            overlay.Close();
            dialog.Close();
            toast.Close();
        }
    }
}
