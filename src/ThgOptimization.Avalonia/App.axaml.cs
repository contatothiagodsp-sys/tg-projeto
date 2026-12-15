using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using ThgOptimization.Infrastructure;
using ThgOptimization.ViewModels;
using ThgOptimization.Views;

namespace ThgOptimization;

public partial class App : Application
{
    public IServiceProvider? Services { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // UiGuard global: exceção que escapou de um botão não derruba a sessão (nem deixa fans/ETW presas), mas também não
        // some em silêncio: fica no registro e aparece um aviso com a mensagem amigável.
        Dispatcher.UIThread.UnhandledException += (_, ev) =>
        {
            CrashReporter.Log(ev.Exception, "ui-guard");
            AppLog.Error("ui-guard", ev.Exception);
            ev.Handled = true;
            try
            {
                if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: MainWindow mw })
                    mw.ShowToast("Algo deu errado", FriendlyError.Of(ev.Exception));
            }
            catch (Exception ex) { AppLog.Debug("ui-guard", ex); }
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var sc = new ServiceCollection();
            var settings = AppSettings.Load();
            ThemeManager.SetMode(settings.ThemeMode);

            sc.AddSingleton(settings);
            sc.AddSingleton(desktop);
            sc.AddSingleton<SensorMonitor>();
            sc.AddSingleton<FrameMonitor>();
            sc.AddSingleton<RgbEngine>();
            Services = sc.BuildServiceProvider();

            string[] args = Program.LaunchArgs;
            if (args.Contains("--ddu"))
            {
                var dduWin = new DduRunWindow(settings);
                dduWin.Closed += (_, _) => desktop.Shutdown();
                desktop.MainWindow = dduWin;
                dduWin.Show();
                base.OnFrameworkInitializationCompleted();
                return;
            }

            var monitor = Services.GetRequiredService<SensorMonitor>();
            var main = new MainWindow(settings, monitor, desktop, Services);
            desktop.MainWindow = main;

            Program.ListenForShowRequests(() => Dispatcher.UIThread.Post(main.ShowFromTray));
            InitTrayIcon(main);

            if (args.Contains("--after-update"))
                main.AnnounceUpdated();
            else if (args.Contains("--tray"))
                main.StartInTray();
            else
                main.Show();
        }

        base.OnFrameworkInitializationCompleted();
    }

    internal void InitTrayIcon(MainWindow main)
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

            var measure = new NativeMenuItem("Medir jogo aberto (30 s)");
            measure.Click += (_, _) => _ = main.MeasureForegroundAsync();

            var exit = new NativeMenuItem("Sair do tHg");
            exit.Click += (_, _) => main.ExitApp();

            var stopAgent = new NativeMenuItem("Sair e parar o agente")
            {
                IsVisible = main.IsAgentActive,
            };
            stopAgent.Click += (_, _) => _ = main.ExitAndStopAgentAsync();

            // O atalho aparece ao lado do nome enquanto estiver registrado.
            main.AttachTrayItem(HotkeyAction.ShowWindow, open, "Abrir tHg Optimization");
            main.AttachTrayItem(HotkeyAction.Overlay, overlay, "Overlay de FPS");
            main.AttachTrayItem(HotkeyAction.Boost, boost, "GAME BOOST (um clique)");
            main.AttachTrayItem(HotkeyAction.PurgeRam, purge, "Limpar memória RAM agora");
            main.AttachTrayItem(HotkeyAction.Measure, measure, "Medir jogo aberto (30 s)");

            menu.Items.Add(open);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(overlay);
            menu.Items.Add(boost);
            menu.Items.Add(purge);
            menu.Items.Add(measure);
            menu.Items.Add(new NativeMenuItemSeparator());

            // Ir direto para uma área, sem abrir a janela e procurar no menu.
            var go = new NativeMenuItem("Ir para") { Menu = new NativeMenu() };
            foreach (var (label, area) in TrayMenu.Areas)
            {
                var item = new NativeMenuItem(label);
                item.Click += (_, _) => main.OpenAreaFromTray(area);
                go.Menu.Items.Add(item);
            }
            menu.Items.Add(go);

            var alerts = new NativeMenuItem("Alertas em segundo plano") { ToggleType = MenuItemToggleType.CheckBox, IsChecked = main.AlertsEnabled };
            alerts.Click += (_, _) => alerts.IsChecked = main.ToggleAlertsFromTray();
            menu.Items.Add(alerts);

            var startup = new NativeMenuItem("Iniciar com o Windows") { ToggleType = MenuItemToggleType.CheckBox };
            main.AttachTrayStartupItem(startup);
            startup.Click += async (_, _) =>
            {
                if (!startup.IsEnabled) return;
                startup.IsEnabled = false;
                try
                {
                    var result = await main.ToggleStartWithWindowsFromTrayAsync();
                    if (!result.Ok && !string.IsNullOrEmpty(result.Message))
                        main.ShowToast("Iniciar com o Windows", result.Message!);
                }
                finally { startup.IsEnabled = true; }
            };
            menu.Items.Add(startup);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(update);
            menu.Items.Add(exit);
            menu.Items.Add(stopAgent);
            menu.NeedsUpdate += (_, _) => stopAgent.IsVisible = main.IsAgentActive;

            var tray = new TrayIcon
            {
                Icon = new WindowIcon(iconStream),
                ToolTipText = "tHg Optimization",
                Menu = menu,
                IsVisible = true,
            };
            tray.Clicked += (_, _) => main.ShowFromTray();
            TrayIcon.SetIcons(this, new TrayIcons { tray });
            main.AttachTray(tray);
        }
        catch (Exception ex)
        {
            AppLog.Warn("bandeja", ex);
        }
    }
}
