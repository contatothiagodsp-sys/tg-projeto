using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using ThgOptimization.Infrastructure;
using ThgOptimization.Views;

namespace ThgOptimization;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var settings = AppSettings.Load();
            ThemeManager.SetMode(settings.ThemeMode);

            var monitor = new SensorMonitor();
            var main = new MainWindow(settings, monitor, desktop);
            desktop.MainWindow = main;

            Program.ListenForShowRequests(() => Dispatcher.UIThread.Post(main.ShowFromTray));

            string[] args = Program.LaunchArgs;
            if (args.Contains("--after-update"))
                main.AnnounceUpdated();
            else if (args.Contains("--tray"))
                main.StartInTray();
            else
                main.Show();

            InitTrayIcon(main, settings);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void InitTrayIcon(MainWindow main, AppSettings settings)
    {
        try
        {
            using var iconStream = AssetLoader.Open(new Uri("avares://tHgOptimization/Assets/app.ico"));
            var menu = new NativeMenu();

            var open = new NativeMenuItem("Abrir tHg Optimization");
            open.Click += (_, _) => main.ShowFromTray();

            var overlay = new NativeMenuItem("Overlay de FPS");
            overlay.Click += (_, _) => main.ToggleOverlayFromTray();

            var boost = new NativeMenuItem("GAME BOOST (um clique)");
            boost.Click += (_, _) => _ = main.ToggleBoostFromTrayAsync();

            var purge = new NativeMenuItem("Limpar memória RAM agora");
            purge.Click += (_, _) => main.PurgeRamFromTray();

            var update = new NativeMenuItem("Procurar atualização");
            update.Click += (_, _) => { main.ShowFromTray(); _ = main.CheckUpdateAsync(manual: true); };

            var exit = new NativeMenuItem("Sair do tHg");
            exit.Click += (_, _) => main.ExitApp();

            menu.Items.Add(open);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(overlay);
            menu.Items.Add(boost);
            menu.Items.Add(purge);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(update);
            menu.Items.Add(exit);

            var tray = new TrayIcon
            {
                Icon = new WindowIcon(iconStream),
                ToolTipText = "tHg Optimization",
                Menu = menu,
                IsVisible = true,
            };
            tray.Clicked += (_, _) => main.ShowFromTray();
            main.AttachTray(tray);
        }
        catch (Exception ex)
        {
            AppLog.Warn("bandeja", ex);
        }
    }
}
