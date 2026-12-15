using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LibreHardwareMonitor.Hardware;
using Microsoft.Extensions.DependencyInjection;
using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Oc;
using ThgOptimization.Services;
using ThgOptimization.ViewModels;
using ThgOptimization.Views;
using ThgOptimization.Views.Controls;
using ThgOptimization.Views.Pages;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(ThgOptimization.Avalonia.Tests.TestAppBuilder))]

namespace ThgOptimization.Avalonia.Tests;

public sealed class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHarfBuzz()
        .WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions
        {
            UseHeadlessDrawing = false,
            ShouldRenderOnUIThread = true,
        });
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
    public void MainWindow_uses_fluent_custom_titlebar_and_caption_buttons()
    {
        using var monitor = new SensorMonitor();
        var win = new MainWindow(new AppSettings(), monitor, null);
        try
        {
            Assert.True(win.ExtendClientAreaToDecorationsHint);
            Assert.NotNull(win.FindControl<Button>("BtnWinMin"));
            Assert.NotNull(win.FindControl<Button>("BtnWinMax"));
            Assert.NotNull(win.FindControl<Button>("BtnWinClose"));
            Assert.NotNull(win.FindControl<Button>("BtnTopBoost"));
        }
        finally
        {
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public async Task L023_construtor_nao_espera_wmi_de_pci_e_catalogo_chega_depois()
    {
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var previous = WindowsTweaks.PciWmiQuery;
        int calls = 0;
        WindowsTweaks.PciWmiQuery = (area, wql, map) =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(2));
            }
            return new List<string> { @"PCI\VEN_10DE&DEV_2684\0000", @"PCI\VEN_8086&DEV_15F3\0000" };
        };
        try
        {
            WindowsTweaks.InvalidateDeviceCache();
            using var monitor = new SensorMonitor();
            var sw = Stopwatch.StartNew();
            var win = new MainWindow(new AppSettings(), monitor, null);
            sw.Stop();
            try
            {
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1),
                    $"O construtor levou {sw.Elapsed.TotalMilliseconds:0} ms e deveria abrir antes da consulta WMI.");
                Assert.True(entered.Wait(TimeSpan.FromSeconds(5)), "A consulta WMI falsa deveria começar em segundo plano.");
                Assert.False(win.SessionContext.TweaksReady);
                Assert.DoesNotContain(win.SessionContext.Tweaks, t => t.Id == "gpumsi");

                win.NavigateTo("Optimize");
                var page = Assert.IsType<OptimizePage>(win.PageHost.Content);
                var tweaksVm = page.Tweaks!;
                Assert.False(tweaksVm.CatalogReady);
                Assert.False(tweaksVm.CanStartActions);
                Assert.False(tweaksVm.ApplyRecommendedCommand.CanExecute(null));
                Assert.NotEmpty(tweaksVm.Visible);
                Assert.All(tweaksVm.Visible, r => Assert.False(r.CanToggle));

                release.Set();
                var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
                while (!(win.SessionContext.TweaksReady && tweaksVm.CatalogReady) && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(20);
                    Dispatcher.UIThread.RunJobs();
                }
                Assert.True(win.SessionContext.TweaksReady);
                Assert.True(tweaksVm.CatalogReady);
                Assert.True(tweaksVm.CanStartActions);
                Assert.Contains(win.SessionContext.Tweaks, t => t.Id == "gpumsi");
                Assert.Contains(win.SessionContext.Tweaks, t => t.Id == "iomsi");
                page.SetTweakFilter("all");
                Dispatcher.UIThread.RunJobs();
                Assert.Contains(tweaksVm.Visible, r => r.Title.Contains("MSI", StringComparison.Ordinal));
                Assert.All(tweaksVm.Visible, r => Assert.True(r.CanToggle));
            }
            finally { release.Set(); win.ExitApp(); }
        }
        finally
        {
            release.Set();
            WindowsTweaks.PciWmiQuery = previous;
            WindowsTweaks.InvalidateDeviceCache();
        }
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

            win.NavigateTo("Optimize:Ddu");
            Assert.Equal("Optimize", win.CurrentArea);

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
    public void MainWindow_FilterSearch_finds_matching_areas_and_ddu()
    {
        using var monitor = new SensorMonitor();
        var win = new MainWindow(new AppSettings(), monitor, null);
        try
        {
            var presentMon = win.FilterSearch("presentmon");
            Assert.Contains("Games", presentMon);

            var shield = win.FilterSearch("shield");
            Assert.Contains("Optimize:Shield", shield);

            var ddu = win.FilterSearch("ddu");
            Assert.Contains("Optimize:Ddu", ddu);

            var obsidian = win.FilterSearch("obsidian");
            Assert.Contains("Settings", obsidian);

            var all = win.FilterSearch("");
            Assert.True(all.Count >= 9);

            Assert.Empty(win.FilterSearch("nist"));
            Assert.Empty(win.FilterSearch("arduino"));
            Assert.Contains("Peripherals", win.FilterSearch("rgb"));
            Assert.Contains("Hardware", win.FilterSearch("nvme"));
        }
        finally
        {
            win.ExitApp();
        }
    }

    private const string TestAppExe = @"C:\Program Files\tHg Optimization\tHgOptimization.exe";

    private static async Task WaitUntilAsync(Func<bool> condition, string? message = null)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(condition(), message ?? "Tempo esgotado aguardando a operação em segundo plano.");
    }

    private static AppSessionContext CreateContext(
        AppSettings settings,
        SensorMonitor monitor,
        FrameMonitor frames,
        IStartWithWindowsBackend? startWithWindows = null,
        IAgentWithWindowsBackend? agentWithWindows = null,
        Func<bool>? agentActive = null,
        Func<Task<bool>>? stopAgent = null) => new()
    {
        Settings = settings,
        Monitor = monitor,
        Frames = frames,
        StartWithWindowsBackend = startWithWindows ?? new FakeStartWithWindowsBackend(),
        AgentWithWindowsBackend = agentWithWindows ?? new FakeAgentWithWindowsBackend(),
        AgentActive = agentActive ?? (() => false),
        StopAgentAsync = stopAgent ?? (() => Task.FromResult(true)),
        AppExePath = TestAppExe,
        ConfirmAsync = (_, _, _, _) => Task.FromResult(true),
        InfoAsync = (_, _) => Task.CompletedTask,
        Toast = (_, _) => { },
        NavigateTo = _ => { },
        RefreshDashboard = () => { },
        CheckUpdateManualAsync = () => Task.CompletedTask,
        ToggleOverlay = () => { },
        ToggleBoostAsync = () => Task.CompletedTask,
    };

    [AvaloniaFact]
    public void OptimizePage_renders_recommended_cards_toggles_and_ddu_tab()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var ctx = CreateContext(new AppSettings(), monitor, frames);

        var page = new OptimizePage(ctx);
        Assert.Equal("rec", page.ActiveTweakFilter);
        int recCount = page.VisibleTweakCardsCount;
        Assert.True(recCount > 0);

        page.SetTweakFilter("all");
        int allCount = page.VisibleTweakCardsCount;
        Assert.True(allCount > recCount);
        Assert.NotEmpty(page.GetLogicalDescendants().OfType<ToggleSwitch>());

        page.SelectTab("Ddu");
        Assert.True(page.FindControl<Border>("PanelDdu")!.IsVisible);
        Assert.Contains("Active", page.FindControl<Button>("DduVendorNvidia")!.Classes);
        page.Ddu!.SelectVendorCommand.Execute(VideoVendor.Amd);
        Assert.Contains("Active", page.FindControl<Button>("DduVendorAmd")!.Classes);
        Assert.DoesNotContain("Active", page.FindControl<Button>("DduVendorNvidia")!.Classes);
    }

    [AvaloniaFact]
    public async Task OptimizePage_draws_audit_rows_from_the_view_model()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var ctx = CreateContext(new AppSettings(), monitor, frames);
        var page = new OptimizePage(ctx);
        var vm = new AuditViewModel(new AuditServices(
                () => [new GamerCheck { Id = "a", Title = "Plano de energia", Found = "Equilibrado", Level = CheckLevel.Warn, Fix = FixKind.Auto, AutoFix = _ => "" },
                       new GamerCheck { Id = "b", Title = "Resizable BAR", Found = "Ligado", Level = CheckLevel.Ok }],
                new AppSettings(), () => { }, (_, _, _, _) => Task.FromResult(false), (_, _) => { }),
            "TURBO", "Auditoria TURBO", "…", security: false, canFix: true);
        page.FindControl<Border>("PanelTurbo")!.DataContext = vm;
        await vm.Run();
        vm.ShowIssuesCommand.Execute("all");

        var win = new Window { Width = 1280, Height = 820, Content = page };
        win.Show();
        try
        {
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var list = page.FindControl<ItemsControl>("TurboList")!;
            var cards = list.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("TweakCard")).ToList();
            Assert.Equal(2, cards.Count);
            Assert.Contains(cards[0].GetVisualDescendants().OfType<Border>(), b => b.Classes.Contains("ToneBar") && b.Classes.Contains("Warn"));
            var fix = cards[0].GetVisualDescendants().OfType<Button>().Single();
            Assert.True(fix.IsVisible);
            Assert.Equal("Corrigir", fix.Content);
            Assert.False(cards[1].GetVisualDescendants().OfType<Button>().Single().IsVisible);
            Assert.StartsWith("Nota TURBO", page.FindControl<TextBlock>("TxtTurboScore")!.Text);
            Assert.Contains("Active", page.FindControl<Button>("ChipTurboAll")!.Classes);
        }
        finally { win.Close(); }
    }

    [AvaloniaFact]
    public async Task OptimizePage_draws_startup_toggles_and_app_buttons()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var ctx = CreateContext(new AppSettings(), monitor, frames);
        var page = new OptimizePage(ctx);
        var vm = new MaintenanceViewModel(new MaintenanceServices(
            () => [], _ => 0, _ => 0,
            () => [new StartupEntry { Name = "Discord", Command = "discord.exe", Source = "Registro", Enabled = true }], (_, _) => { },
            () => [new InstallableApp { Name = "VLC", Description = "vídeo" }], (_, _) => Task.FromResult((true, "")),
            () => [], (_, _) => { }));
        page.FindControl<Border>("PanelStartup")!.DataContext = vm;
        page.FindControl<Border>("PanelApps")!.DataContext = vm;
        await vm.LoadStartup();
        await vm.LoadAppsCommand.ExecuteAsync(null);

        var win = new Window { Width = 1280, Height = 820, Content = page };
        win.Show();
        try
        {
            page.SelectTab("Startup");
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var toggle = page.FindControl<ItemsControl>("StartupList")!.GetVisualDescendants().OfType<ToggleSwitch>().Single();
            Assert.True(toggle.IsVisible);
            Assert.True(toggle.IsChecked);

            page.SelectTab("Apps");
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var button = page.FindControl<ItemsControl>("AppsList")!.GetVisualDescendants().OfType<Button>().Single(b => b.IsVisible);
            Assert.Equal("Instalar", button.Content);
        }
        finally { win.Close(); }
    }

    [AvaloniaFact]
    public async Task L052_recovery_screen_lists_startup_items_before_undo_all_confirmation()
    {
        string? body = null;
        bool undone = false;
        int count = 1;
        var vm = new RecoveryViewModel(new RecoveryServices(
            () => new List<RecoveryGroup>
            {
                new("Itens de inicialização", "Programas de inicialização alterados pelo tHg: Discord.",
                    count, "item(ns)", () =>
                    {
                        undone = true;
                        count = 0;
                        return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
                    }, UndoItems: new[] { "Discord" }),
            },
            (_, b, _, _) => { body = b; return Task.FromResult(true); },
            (_, _) => { },
            () => { }));
        vm.Refresh();
        var page = new OptimizePage();
        page.FindControl<Border>("PanelRecovery")!.DataContext = vm;
        var win = new Window { Width = 1280, Height = 820, Content = page };
        win.Show();
        try
        {
            page.SelectTab("Recovery");
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var list = page.FindControl<ItemsControl>("RecoveryList")!;
            var texts = list.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            Assert.Contains("Itens de inicialização", texts);
            Assert.Contains(texts, t => t.Contains("Discord"));
            var button = page.FindControl<Button>("BtnRecoveryAll")!;
            Assert.True(button.IsEnabled);
            button.Command!.Execute(null);
            for (int i = 0; i < 100 && !undone; i++) await Task.Delay(10);
            Assert.True(undone);
            Assert.NotNull(body);
            Assert.Contains("Discord", body);
        }
        finally { win.Close(); }
    }

    private static MaintenanceViewModel MaintenanceStub(
        Func<List<StartupEntry>>? startup = null,
        Action<StartupEntry, bool>? setStartup = null,
        Func<List<DriverRow>>? drivers = null) => new(new MaintenanceServices(
            () => [], _ => 0, _ => 0,
            startup ?? (() => []),
            setStartup ?? ((_, _) => { }),
            () => [new InstallableApp { Name = "VLC", Description = "vídeo" }],
            (_, _) => Task.FromResult((true, "")),
            drivers ?? (() => []), (_, _) => { }));

    private static List<StartupEntry> StartupEntries(int count) =>
        Enumerable.Range(0, count).Select(i => new StartupEntry
        {
            Name = i == count - 1 ? "Zebra Último" : $"Programa {i:000}",
            Command = i == count - 1 ? "zebra.exe" : $"programa{i:000}.exe",
            Source = "Registro · usuário",
            Enabled = i % 2 == 0,
        }).ToList();

    private static List<DriverRow> DriverRows(int count) =>
        Enumerable.Range(0, count).Select(i => new DriverRow
        {
            Device = i == count - 1 ? "Zebra Último" : $"Dispositivo {i:000}",
            Vendor = i == count - 1 || i % 2 == 0 ? "Intel" : "AMD",
            Class = "Display",
            Version = $"1.{i}",
            Date = "2026",
            Signed = true,
        }).ToList();

    [AvaloniaFact]
    public async Task L053_startup_list_shows_every_item_and_filters_the_last_one()
    {
        foreach (int count in new[] { 0, 40, 41, 500 })
        {
            var vm = MaintenanceStub(startup: () => StartupEntries(count));
            await vm.LoadStartup();
            Assert.Equal(count, vm.Startup.Count);
            Assert.Equal(count, vm.StartupTotalCount);
            if (count == 0) continue;

            vm.StartupSearch = "zebra";
            Assert.Single(vm.Startup);
            Assert.Equal("Zebra Último", vm.Startup.Single().Title);

            vm.StartupSearch = "";
            Assert.Equal(count, vm.Startup.Count);
        }
    }

    [AvaloniaFact]
    public async Task L053_drivers_list_shows_every_item_and_filters_the_last_one()
    {
        foreach (int count in new[] { 0, 40, 41, 500 })
        {
            var vm = MaintenanceStub(drivers: () => DriverRows(count));
            await vm.LoadDriversCommand.ExecuteAsync(null);
            Assert.Equal(count, vm.Apps.Count);
            Assert.Equal(count, vm.DriverTotalCount);
            if (count == 0) continue;

            vm.DriverSearch = "zebra";
            Assert.Single(vm.Apps);
            Assert.Equal("Zebra Último (Intel)", vm.Apps.Single().Title);

            vm.DriverSearch = "";
            Assert.Equal(count, vm.Apps.Count);
        }
    }

    [AvaloniaFact]
    public async Task L053_two_startup_reloads_do_not_duplicate_items()
    {
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var vm = MaintenanceStub(startup: () =>
        {
            Interlocked.Increment(ref calls);
            release.Task.GetAwaiter().GetResult();
            return StartupEntries(500);
        });
        var first = vm.LoadStartup();
        var second = vm.LoadStartup();
        release.SetResult(true);
        await Task.WhenAll(first, second);
        Assert.Equal(500, vm.Startup.Count);
        Assert.Equal(500, vm.Startup.Select(c => c.Title).Distinct().Count());
    }

    [AvaloniaFact]
    public async Task L053_two_driver_reloads_do_not_duplicate_items()
    {
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        var vm = MaintenanceStub(drivers: () =>
        {
            Interlocked.Increment(ref calls);
            release.Task.GetAwaiter().GetResult();
            return DriverRows(500);
        });
        var first = vm.LoadDriversCommand.ExecuteAsync(null);
        var second = vm.LoadDriversCommand.ExecuteAsync(null);
        release.SetResult(true);
        await Task.WhenAll(first, second);
        Assert.Equal(500, vm.Apps.Count);
        Assert.Equal(500, vm.Apps.Select(c => c.Title).Distinct().Count());
    }

    [AvaloniaFact]
    public async Task L053_startup_with_500_entries_is_virtualized_and_last_is_found_by_keyboard()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var ctx = CreateContext(new AppSettings(), monitor, frames);
        var page = new OptimizePage(ctx);
        var vm = MaintenanceStub(startup: () => StartupEntries(500));
        page.FindControl<Border>("PanelStartup")!.DataContext = vm;
        await vm.LoadStartup();

        var win = new Window { Width = 1280, Height = 820, Content = page };
        win.Show();
        try
        {
            page.SelectTab("Startup");
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            var list = page.FindControl<ItemsControl>("StartupList")!;
            int realized = list.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("TweakCard"));
            Assert.InRange(realized, 1, 40);

            var search = page.FindControl<TextBox>("TxtStartupSearch")!;
            search.Focus();
            win.KeyTextInput("Zebra");
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Single(vm.Startup);
            Assert.Equal("Zebra Último", vm.Startup[0].Title);
            var cards = list.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("TweakCard")).ToList();
            Assert.Single(cards);
            Assert.Contains(cards[0].GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Zebra Último");
            Assert.Contains("1 de 500", page.FindControl<TextBlock>("TxtStartupCount")!.Text);
        }
        finally { win.Close(); }
    }

    [AvaloniaFact]
    public async Task L053_drivers_with_500_entries_are_virtualized_and_last_is_found_by_keyboard()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var ctx = CreateContext(new AppSettings(), monitor, frames);
        var page = new OptimizePage(ctx);
        var vm = MaintenanceStub(drivers: () => DriverRows(500));
        page.FindControl<Border>("PanelApps")!.DataContext = vm;
        await vm.LoadDriversCommand.ExecuteAsync(null);

        var win = new Window { Width = 1280, Height = 820, Content = page };
        win.Show();
        try
        {
            page.SelectTab("Apps");
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            var list = page.FindControl<ItemsControl>("AppsList")!;
            int realized = list.GetVisualDescendants().OfType<Border>().Count(b => b.Classes.Contains("TweakCard"));
            Assert.InRange(realized, 1, 40);

            var search = page.FindControl<TextBox>("TxtDriverSearch")!;
            Assert.True(search.IsVisible);
            search.Focus();
            win.KeyTextInput("Zebra");
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.Single(vm.Apps);
            Assert.Equal("Zebra Último (Intel)", vm.Apps[0].Title);
            var cards = list.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("TweakCard")).ToList();
            Assert.Single(cards);
            Assert.Contains("1 de 500", page.FindControl<TextBlock>("TxtDriverCount")!.Text);
        }
        finally { win.Close(); }
    }

    [AvaloniaFact]
    public void GamesPage_reflects_visual_game_boost_state()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var settings = new AppSettings { AutoGameMode = false };
        var ctx = CreateContext(settings, monitor, frames);
        var page = new GamesPage(ctx);

        var btn = page.FindControl<Button>("BtnToggleBoost")!;
        var stateTxt = page.FindControl<TextBlock>("TxtGamesBoostState")!;
        Assert.Equal("ATIVAR GAME BOOST", btn.Content);
        Assert.Equal("DESLIGADO", stateTxt.Text);

        settings.AutoGameMode = true;
        page.RefreshBoostVisual();
        Assert.Equal("DESLIGAR GAME BOOST", btn.Content);
        Assert.Equal("ATIVO", stateTxt.Text);
        Assert.Contains("Danger", btn.Classes);
        Assert.Contains("Active", page.FindControl<Border>("GamesBoostCard")!.Classes);

        // A chave da tela vai para as configurações.
        bool before = settings.GameModeTimer;
        page.FindControl<ToggleSwitch>("ChkTimer")!.IsChecked = !before;
        Assert.Equal(!before, settings.GameModeTimer);
    }

    [AvaloniaFact]
    public void GamesPage_tabs_fit_and_bind_lab_and_launcher()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var ctx = CreateContext(new AppSettings(), monitor, frames);
        var page = new GamesPage(ctx);
        var win = new Window { Width = 980, Height = 640, Content = page };
        win.Show();
        try
        {
            foreach (string tab in new[] { "TabLib", "TabIntel", "TabComp", "TabBoost", "TabPresentMon" })
            {
                page.FindControl<Button>(tab)!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                win.UpdateLayout();
                var scroll = page.FindControl<ScrollViewer>("PageScroll")!;
                Assert.True(scroll.Extent.Width <= scroll.Viewport.Width + 1, $"{tab} overflowed: {scroll.Extent.Width} > {scroll.Viewport.Width}");
            }
            Assert.NotNull(page.FindControl<Button>("BtnMeasurePm")!.Command);
            Assert.NotNull(page.FindControl<Button>("BtnLabA")!.Command);

            page.Lab!.ToggleLiveCommand.Execute(null);
            page.Lab.AddLive(new LoadSample(98, 40, 60, "Core #2", 50, 40, 70, 65, false, 140));
            Dispatcher.UIThread.RunJobs();
            Assert.StartsWith("GPU no limite", page.FindControl<TextBlock>("TxtLiveTitle")!.Text);

            page.Launch!.Select(new LibGame { Store = "Steam", Id = "730", Name = "Counter-Strike 2" });
            page.Launch.WinModeIndex = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("-fullscreen", page.FindControl<SelectableTextBlock>("TxtLaunchArgs")!.Text);
            Assert.Contains("Opções de inicialização da Steam", page.FindControl<SelectableTextBlock>("TxtLaunchArgs")!.Text);
        }
        finally
        {
            win.Close();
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
            Assert.Equal(TestIsolation.ProjectVersion(), AppUpdater.Current);
        }
        finally
        {
            overlay.Close();
            dialog.Close();
            toast.Close();
        }
    }

    [AvaloniaFact]
    public void HardwarePage_virtualized_ItemsControl_filters_and_updates_sensors_live()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();

        var cpuTemp = new SensorRow
        {
            Id = "cpu/temp/0",
            Hardware = "AMD Ryzen 7 9800X3D",
            Category = "Temperature",
            Name = "CPU Package",
            Type = SensorType.Temperature,
            HardwareType = HardwareType.Cpu,
        };
        cpuTemp.Update(62.5f, 45f, 74f);

        var gpuClock = new SensorRow
        {
            Id = "gpu/clock/0",
            Hardware = "RTX 5080",
            Category = "Clock",
            Name = "GPU Core",
            Type = SensorType.Clock,
            HardwareType = HardwareType.GpuNvidia,
        };
        gpuClock.Update(2715f, 300f, 2850f);

        monitor.Rows.Add(cpuTemp);
        monitor.Rows.Add(gpuClock);

        var ctx = CreateContext(new AppSettings(), monitor, frames);
        var page = new HardwarePage(ctx);
        var vm = Assert.IsType<HardwareViewModel>(page.DataContext);
        var items = page.FindControl<ItemsControl>("SensorsItems");
        Assert.NotNull(items);
        Assert.IsType<VirtualizingStackPanel>(items.ItemsPanel.Build());
        Assert.Same(vm.FilteredSensors, items.ItemsSource);
        Assert.Equal(2, vm.FilteredSensors.Count);

        vm.SelectedCategory = SensorType.Temperature;
        Assert.Single(vm.FilteredSensors);
        Assert.Equal("CPU Package", vm.FilteredSensors[0].Name);

        vm.SelectedCategory = null;
        vm.SearchText = "5080";
        Assert.Single(vm.FilteredSensors);
        Assert.Equal("GPU Core", vm.FilteredSensors[0].Name);

        gpuClock.Update(2805f, 300f, 2850f);
        Assert.Equal("2805 MHz", vm.FilteredSensors[0].Value);

        page.FindControl<Button>("ChipSenTemp")!.Command!.Execute("Temperature");
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Active", page.FindControl<Button>("ChipSenTemp")!.Classes);
        Assert.DoesNotContain("Active", page.FindControl<Button>("ChipSenAll")!.Classes);

        Assert.NotNull(page.Info);
        page.Info!.SpecQuery = "rx";
        page.Info.SpecLookupCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.StartsWith("Digite o nome da placa", page.FindControl<SelectableTextBlock>("TxtSpecResult")!.Text);
    }

    [AvaloniaFact]
    public void Skia_charts_and_fan_curve_editor_measure_and_arrange_preserve_bounds()
    {
        var fanEditor = new FanCurveEditorControl
        {
            Width = 360,
            Height = 200,
            CurveText = "30:25, 50:45, 70:75, 85:100",
            CurrentTempC = 64.0,
        };
        fanEditor.Measure(new Size(360, 200));
        fanEditor.Arrange(new Rect(0, 0, 360, 200));
        Assert.Equal(360, fanEditor.Bounds.Width);
        Assert.Equal(200, fanEditor.Bounds.Height);

        var frametime = new FrametimeChartControl
        {
            Width = 320,
            Height = 140,
            FrameTimesMs = [6.8, 7.1, 18.4, 7.0, 6.9, 25.0],
        };
        frametime.Measure(new Size(320, 140));
        frametime.Arrange(new Rect(0, 0, 320, 140));
        Assert.Equal(320, frametime.Bounds.Width);

        var timeline = new SessionTimelineControl
        {
            Width = 320,
            Height = 120,
            FpsSeries = [142, 144, 118, 141, 145],
            StutterCounts = [0, 0, 2, 0, 0],
        };
        timeline.Measure(new Size(320, 120));
        timeline.Arrange(new Rect(0, 0, 320, 120));
        Assert.Equal(320, timeline.Bounds.Width);
    }

    private const string RasterizationBackend = "Avalonia.Headless + Avalonia.Skia (RenderTargetBitmap)";

    private sealed class RasterFrame
    {
        private readonly SkiaSharp.SKColor[,] _pixels;

        public int Width { get; }
        public int Height { get; }

        public RasterFrame(int width, int height, SkiaSharp.SKColor[,] pixels)
        {
            Width = width;
            Height = height;
            _pixels = pixels;
        }

        public int Count(Func<SkiaSharp.SKColor, bool> match, int x0, int y0, int x1, int y1)
        {
            int count = 0;
            for (int y = Math.Max(0, y0); y < Math.Min(Height, y1); y++)
                for (int x = Math.Max(0, x0); x < Math.Min(Width, x1); x++)
                    if (match(_pixels[x, y])) count++;
            return count;
        }
    }

    private sealed class BlankControlDouble : Control
    {
    }

    private static bool IsCyan(SkiaSharp.SKColor c) =>
        c.Alpha >= 200 && c.Red <= 90 && c.Green >= 160 && c.Blue >= 190;

    private static bool IsGreen(SkiaSharp.SKColor c) =>
        c.Alpha >= 200 && c.Red <= 110 && c.Green >= 190 && c.Blue <= 190;

    private static bool IsRed(SkiaSharp.SKColor c) =>
        c.Alpha >= 200 && c.Red >= 200 && c.Green <= 130 && c.Blue <= 160;

    private static RasterFrame RenderToTestSurface(Control control, int width, int height)
    {
        control.Width = width;
        control.Height = height;
        control.Measure(new Size(width, height));
        control.Arrange(new Rect(0, 0, width, height));

        RenderTargetBitmap? bitmap = null;
        try
        {
            bitmap = new RenderTargetBitmap(new PixelSize(width, height), new Vector(96, 96));
            bitmap.Render(control);
        }
        catch (Exception ex)
        {
            Assert.Skip($"Rasterizacao indisponivel no backend {RasterizationBackend}: {ex.GetType().Name}: {ex.Message}");
            return null!;
        }

        using (bitmap)
        {
            using var stream = new MemoryStream();
            try
            {
                bitmap.Save(stream, PngBitmapEncoderOptions.Default);
            }
            catch (Exception ex)
            {
                Assert.Skip($"Rasterizacao indisponivel no backend {RasterizationBackend}: {ex.GetType().Name}: {ex.Message}");
                return null!;
            }

            stream.Position = 0;
            using var decoded = SkiaSharp.SKBitmap.Decode(stream);
            if (decoded is null)
                Assert.Skip($"Rasterizacao indisponivel no backend {RasterizationBackend}: PNG nao decodificado.");

            var pixels = new SkiaSharp.SKColor[width, height];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    pixels[x, y] = decoded!.GetPixel(x, y);
            return new RasterFrame(width, height, pixels);
        }
    }

    [AvaloniaFact]
    public void Skia_charts_render_curve_and_marks_in_expected_regions_with_fixed_data()
    {
        const int W = 360, H = 200;
        var fanEditor = new FanCurveEditorControl
        {
            Width = W,
            Height = H,
            CurveText = "30:25, 50:45, 70:75, 85:100",
            CurrentTempC = 64.0,
        };
        var fan = RenderToTestSurface(fanEditor, W, H);
        Assert.Equal(new Rect(0, 0, W, H), fanEditor.Bounds);

        (int X, int Y)[] nodes = [(75, 134), (152, 102), (230, 54), (288, 14)];
        foreach (var (nx, ny) in nodes)
            Assert.True(fan.Count(IsCyan, nx - 9, ny - 9, nx + 10, ny + 10) > 0,
                $"Curva ou no ausente na regiao ({nx},{ny}) no backend {RasterizationBackend}.");

        Assert.True(fan.Count(IsCyan, 110, 114, 119, 123) > 0,
            $"Curva ausente na regiao intermediaria (114,118) no backend {RasterizationBackend}.");
        Assert.True(fan.Count(IsGreen, 203, 14, 210, 174) > 0,
            $"Marca de temperatura ausente na regiao x=206 no backend {RasterizationBackend}.");
        Assert.Equal(0, fan.Count(IsGreen, 120, 14, 180, 174));

        var frametime = new FrametimeChartControl
        {
            Width = 320,
            Height = 140,
            FrameTimesMs = [6.8, 7.1, 18.4, 7.0, 6.9, 25.0],
        };
        var ft = RenderToTestSurface(frametime, 320, 140);
        Assert.Equal(new Rect(0, 0, 320, 140), frametime.Bounds);
        Assert.True(ft.Count(IsRed, 250, 0, 320, 140) > 0,
            $"Pico de frametime ausente na regiao final no backend {RasterizationBackend}.");
        Assert.Equal(0, ft.Count(IsRed, 0, 0, 250, 140));
        Assert.True(ft.Count(IsCyan, 0, 0, 250, 140) > 0,
            $"Linha normal de frametime ausente no backend {RasterizationBackend}.");

        var timeline = new SessionTimelineControl
        {
            Width = 320,
            Height = 120,
            FpsSeries = [142, 144, 118, 141, 145],
            StutterCounts = [0, 0, 2, 0, 0],
        };
        var tl = RenderToTestSurface(timeline, 320, 120);
        Assert.Equal(new Rect(0, 0, 320, 120), timeline.Bounds);
        Assert.True(tl.Count(IsRed, 150, 105, 171, 120) > 0,
            $"Marca de engasgo ausente na regiao x=160 no backend {RasterizationBackend}.");
        Assert.Equal(0, tl.Count(IsRed, 0, 95, 140, 120));
        Assert.True(tl.Count(IsGreen, 0, 0, 320, 110) > 0,
            $"Linha de FPS ausente na linha do tempo no backend {RasterizationBackend}.");
    }

    [AvaloniaFact]
    public void Blank_drawing_double_fails_drawing_comparison_even_with_identical_bounds()
    {
        const int W = 360, H = 200;
        var real = new FanCurveEditorControl
        {
            Width = W,
            Height = H,
            CurveText = "30:25, 50:45, 70:75, 85:100",
            CurrentTempC = 64.0,
        };
        var blank = new BlankControlDouble { Width = W, Height = H };

        var realFrame = RenderToTestSurface(real, W, H);
        var blankFrame = RenderToTestSurface(blank, W, H);

        Assert.Equal(new Rect(0, 0, W, H), real.Bounds);
        Assert.Equal(real.Bounds, blank.Bounds);

        Assert.True(realFrame.Count(IsCyan, 0, 0, W, H) > 0);
        Assert.Equal(0, blankFrame.Count(IsCyan, 0, 0, W, H));
        Assert.Equal(0, blankFrame.Count(IsGreen, 0, 0, W, H));
        Assert.NotEqual(
            (realFrame.Count(IsCyan, 0, 0, W, H), realFrame.Count(IsGreen, 0, 0, W, H)),
            (blankFrame.Count(IsCyan, 0, 0, W, H), blankFrame.Count(IsGreen, 0, 0, W, H)));
    }

    [AvaloniaFact]
    public void Hardware_sensors_list_materializes_a_fraction_of_1000_items_and_reaches_last_after_scroll()
    {
        const int total = 1000;
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        for (int i = 0; i < total; i++)
        {
            var row = new SensorRow
            {
                Id = $"cpu/temp/{i}",
                Hardware = "CPU sintetica",
                Category = "Temperature",
                Name = $"Sensor {i:0000}",
                Type = SensorType.Temperature,
                HardwareType = HardwareType.Cpu,
            };
            row.Update(i % 100, 0, 100);
            monitor.Rows.Add(row);
        }

        var ctx = CreateContext(new AppSettings(), monitor, frames);
        var page = new HardwarePage(ctx);
        var vm = Assert.IsType<HardwareViewModel>(page.DataContext);
        Assert.Equal(total, vm.FilteredSensors.Count);

        var win = new Window { Width = 1280, Height = 820, Content = page };
        win.Show();
        try
        {
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var scroll = page.FindControl<ScrollViewer>("SensorsScroll")!;
            var items = page.FindControl<ItemsControl>("SensorsItems")!;
            var panel = items.GetVisualDescendants().OfType<VirtualizingStackPanel>().Single();
            int realizedBefore = panel.Children.Count;
            Assert.InRange(realizedBefore, 1, total / 4);
            Assert.DoesNotContain(panel.Children, c => c.DataContext is SensorRow r && r.Name == "Sensor 0999");

            scroll.ScrollToEnd();
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            int realizedAfter = panel.Children.Count;
            Assert.InRange(realizedAfter, 1, total / 4);
            var lastContainer = panel.Children.OfType<Control>()
                .FirstOrDefault(c => c.DataContext is SensorRow r && r.Name == "Sensor 0999");
            Assert.NotNull(lastContainer);
            Assert.True(lastContainer!.IsVisible);
            var lastBottomLeft = lastContainer.TranslatePoint(new Point(0, lastContainer.Bounds.Height), scroll);
            Assert.NotNull(lastBottomLeft);
            Assert.True(lastBottomLeft!.Value.Y >= -1 && lastBottomLeft.Value.Y <= scroll.Viewport.Height + 1,
                $"Ultimo item fora da janela visivel: {lastBottomLeft.Value.Y} (viewport {scroll.Viewport.Height}).");
        }
        finally
        {
            win.Close();
        }
    }

    [AvaloniaFact]
    public void L030_fan_curve_editor_has_tab_focus_arrow_editing_limits_and_announces_values()
    {
        var before = new Button { Content = "Antes" };
        var editor = new FanCurveEditorControl
        {
            Width = 360,
            Height = 200,
            CurveText = "30:25, 50:45, 70:75, 85:100",
        };
        var win = new Window
        {
            Width = 400,
            Height = 300,
            Content = new StackPanel { Children = { before, editor } },
        };
        win.Show();
        try
        {
            Assert.True(editor.Focusable);
            string initialName = AutomationProperties.GetName(editor) ?? "";
            Assert.Contains("Ponto 1 de 4", initialName);
            Assert.Contains("30 °C", initialName);
            Assert.Contains("25%", initialName);

            void Press(PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None) => win.KeyPressQwerty(key, mods);

            Press(PhysicalKey.Tab);
            Press(PhysicalKey.Tab);
            Dispatcher.UIThread.RunJobs();
            Assert.True(editor.IsFocused, "Tab deve levar o foco até o editor da curva.");

            Press(PhysicalKey.ArrowRight);
            string second = AutomationProperties.GetName(editor) ?? "";
            Assert.Contains("Ponto 2 de 4", second);
            Assert.Contains("50 °C", second);
            Assert.Contains("45%", second);

            Press(PhysicalKey.ArrowUp);
            Assert.Contains("50:46", editor.CurveText);
            Assert.Contains("46%", AutomationProperties.GetName(editor) ?? "");

            Press(PhysicalKey.End);
            for (int i = 0; i < 30; i++) Press(PhysicalKey.ArrowUp);
            Assert.EndsWith("85:100", editor.CurveText);
            Press(PhysicalKey.ArrowDown);
            Assert.EndsWith("85:99", editor.CurveText);

            Press(PhysicalKey.Home);
            for (int i = 0; i < 40; i++) Press(PhysicalKey.ArrowDown);
            Assert.StartsWith("30:0", editor.CurveText);
            Press(PhysicalKey.ArrowRight);
            for (int i = 0; i < 60; i++) Press(PhysicalKey.ArrowDown);
            Assert.Contains("50:0", editor.CurveText);

            Press(PhysicalKey.Home);
            Press(PhysicalKey.ArrowLeft, RawInputModifiers.Control);
            Assert.StartsWith("29:0", editor.CurveText);
            for (int i = 0; i < 20; i++) Press(PhysicalKey.ArrowLeft, RawInputModifiers.Control);
            Assert.StartsWith("20:0", editor.CurveText);
            for (int i = 0; i < 40; i++) Press(PhysicalKey.ArrowRight, RawInputModifiers.Control);
            Assert.StartsWith("48:0", editor.CurveText);
        }
        finally
        {
            win.Close();
        }
    }

    [AvaloniaFact]
    public void L030_fan_curve_numeric_fields_edit_selected_point_with_constraints()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var ctx = CreateContext(new AppSettings(), monitor, frames);
        var page = new HardwarePage(ctx);
        var win = new Window { Width = 900, Height = 800, Content = page };
        win.Show();
        try
        {
            var output = new FanOutput("fan1", "Teste", "CPU Fan", _ => { }, () => { }, () => "1000 RPM");
            var view = new FanChannelView(output, new FanChannelSettings
            {
                Id = "fan1",
                Preset = "custom",
                Custom = "30:25, 50:45, 70:75, 85:100",
            });
            int saves = 0;
            var parts = page.BuildFanCard(view, () => saves++, () => { }, (_, _) => Task.CompletedTask);

            Assert.Equal(30m, parts.TempField.Value);
            Assert.Equal(25m, parts.PercentField.Value);
            Assert.Contains("Temperatura", AutomationProperties.GetName(parts.TempField) ?? "");
            Assert.Contains("Percentual", AutomationProperties.GetName(parts.PercentField) ?? "");

            parts.PercentField.Value = 30m;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("30:30", parts.Editor.CurveText);
            Assert.Equal("30:30, 50:45, 70:75, 85:100", view.Custom);
            Assert.Equal(1, saves);

            parts.Editor.SelectedIndex = 1;
            Assert.Equal(50m, parts.TempField.Value);
            Assert.Equal(45m, parts.PercentField.Value);

            parts.PercentField.Value = 100m;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("50:75", parts.Editor.CurveText);
            Assert.Equal(75m, parts.PercentField.Value);

            parts.TempField.Value = 80m;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("68:75", parts.Editor.CurveText);
            Assert.Equal(68m, parts.TempField.Value);

            parts.PercentField.Value = 10m;
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("68:30", parts.Editor.CurveText);

            parts.Editor.SelectedIndex = 0;
            parts.TempField.Value = 5m;
            Dispatcher.UIThread.RunJobs();
            Assert.StartsWith("20:30", parts.Editor.CurveText);

            parts.Editor.SelectedIndex = 1;
            parts.Editor.SetSelectedPoint(50, 40);
            Assert.Equal(40m, parts.PercentField.Value);

            var biosOutput = new FanOutput("fan2", "Teste", "Sys Fan", _ => { }, () => { }, () => "900 RPM");
            var biosView = new FanChannelView(biosOutput, new FanChannelSettings { Id = "fan2", Preset = "bios" });
            var bios = page.BuildFanCard(biosView, () => { }, () => { }, (_, _) => Task.CompletedTask);
            Assert.False(bios.Editor.IsEnabled);
            Assert.False(bios.TempField.IsEnabled);
            Assert.False(bios.PercentField.IsEnabled);
        }
        finally
        {
            win.Close();
        }
    }

    private static double ContrastRatio(Color a, Color b)
    {
        static double Channel(byte value)
        {
            double c = value / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        double l1 = Luminance(a), l2 = Luminance(b);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    [AvaloniaTheory]
    [InlineData(ThemeManager.Light)]
    [InlineData(ThemeManager.Dark)]
    [InlineData(ThemeManager.Obsidian)]
    public void L031_texto_verde_mantem_contraste_minimo_de_4_5_por_1(string mode)
    {
        ThemeManager.SetMode(mode);
        try
        {
            var pillText = new TextBlock { Text = "ATIVO", Classes = { "ToneText", "Ok" }, FontSize = 11.5 };
            var pill = new Border { Child = pillText, Classes = { "Pill", "Ok" } };
            var cardText = new TextBlock { Text = "OK", Classes = { "ToneText", "Ok" }, FontSize = 12 };
            var card = new Border { Child = cardText, Classes = { "Card" } };
            var activeButton = new Button { Content = "GAME BOOST ATIVO", Classes = { "TopBoostPill", "Active" } };
            var panel = new StackPanel { Children = { pill, card, activeButton } };
            var win = new Window { Width = 400, Height = 240, Content = panel };
            win.Show();
            try
            {
                win.UpdateLayout();
                Dispatcher.UIThread.RunJobs();

                var pillFg = Assert.IsType<SolidColorBrush>(pillText.Foreground).Color;
                var pillBg = Assert.IsType<SolidColorBrush>(pill.Background).Color;
                double pillRatio = ContrastRatio(pillFg, pillBg);
                Assert.True(pillRatio >= 4.5, $"{mode}: ToneText.Ok sobre Pill.Ok = {pillRatio:0.00}:1");

                var cardFg = Assert.IsType<SolidColorBrush>(cardText.Foreground).Color;
                var cardBg = Assert.IsType<SolidColorBrush>(card.Background).Color;
                double cardRatio = ContrastRatio(cardFg, cardBg);
                Assert.True(cardRatio >= 4.5, $"{mode}: ToneText.Ok sobre Card = {cardRatio:0.00}:1");

                var buttonFg = Assert.IsType<SolidColorBrush>(activeButton.Foreground).Color;
                double buttonRatio = ContrastRatio(buttonFg, pillBg);
                Assert.True(buttonRatio >= 4.5, $"{mode}: TopBoostPill.Active = {buttonRatio:0.00}:1");
            }
            finally
            {
                win.Close();
            }
        }
        finally
        {
            ThemeManager.SetMode(ThemeManager.Dark);
        }
    }

    [AvaloniaFact]
    public void L031_botoes_de_icone_da_janela_tem_nome_de_automacao_e_restaurar()
    {
        using var monitor = new SensorMonitor();
        var win = new MainWindow(new AppSettings(), monitor, null);
        win.Show();
        try
        {
            var min = win.FindControl<Button>("BtnWinMin")!;
            var max = win.FindControl<Button>("BtnWinMax")!;
            var close = win.FindControl<Button>("BtnWinClose")!;
            Assert.Equal("Minimizar", AutomationProperties.GetName(min));
            Assert.Equal("Maximizar", AutomationProperties.GetName(max));
            Assert.Equal("Fechar", AutomationProperties.GetName(close));

            win.WindowState = WindowState.Maximized;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Restaurar tamanho", AutomationProperties.GetName(max));

            win.WindowState = WindowState.Normal;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Maximizar", AutomationProperties.GetName(max));
        }
        finally
        {
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public void L050_SetTone_nao_altera_classes_quando_o_tom_ja_esta_aplicado()
    {
        var txt = new TextBlock { Classes = { "ToneText", "Ok" } };
        int changes = 0;
        ((INotifyCollectionChanged)txt.Classes).CollectionChanged += (_, _) => changes++;

        for (int i = 0; i < 60; i++) UiStyle.SetTone(txt, "Ok");
        Assert.Equal(0, changes);
        Assert.Contains("Ok", txt.Classes);

        UiStyle.SetTone(txt, null);
        Assert.Equal(1, changes);
        Assert.DoesNotContain("Ok", txt.Classes);
        UiStyle.SetTone(txt, null);
        Assert.Equal(1, changes);

        UiStyle.SetTone(txt, "Warn");
        Assert.Equal(2, changes);
        Assert.Contains("Warn", txt.Classes);
        Assert.Contains("ToneText", txt.Classes);
        UiStyle.SetTone(txt, "Warn");
        Assert.Equal(2, changes);
    }

    [AvaloniaFact]
    public void L050_pill_do_topo_nao_reaplica_classes_em_tiques_constantes()
    {
        using var monitor = new SensorMonitor();
        var settings = new AppSettings { AutoGameMode = true };
        var win = new MainWindow(settings, monitor, null);
        var btn = win.FindControl<Button>("BtnTopBoost")!;
        var dot = win.FindControl<Ellipse>("DotTopBoost")!;
        var txt = win.FindControl<TextBlock>("TxtTopBoost")!;
        int changes = 0;
        void Count(object? sender, NotifyCollectionChangedEventArgs e) => changes++;
        try
        {
            win.Show();
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            ((INotifyCollectionChanged)btn.Classes).CollectionChanged += Count;
            ((INotifyCollectionChanged)dot.Classes).CollectionChanged += Count;
            ((INotifyCollectionChanged)txt.Classes).CollectionChanged += Count;

            for (int i = 0; i < 60; i++) win.RefreshTopBoostPill();
            Assert.Equal(0, changes);
            Assert.Contains("Active", btn.Classes);
            Assert.Contains("Ok", dot.Classes);
            Assert.Contains("Ok", txt.Classes);
            Assert.Equal("GAME BOOST ATIVO", txt.Text);

            settings.AutoGameMode = false;
            win.RefreshTopBoostPill();
            Assert.True(changes > 0);
            Assert.DoesNotContain("Active", btn.Classes);
            Assert.DoesNotContain("Ok", dot.Classes);
            Assert.DoesNotContain("Ok", txt.Classes);
            Assert.Equal("GAME BOOST OFF", txt.Text);
            int afterOff = changes;
            for (int i = 0; i < 60; i++) win.RefreshTopBoostPill();
            Assert.Equal(afterOff, changes);

            settings.AutoGameMode = true;
            win.RefreshTopBoostPill();
            Assert.True(changes > afterOff);
            Assert.Contains("Active", btn.Classes);
            Assert.Contains("Ok", dot.Classes);
            Assert.Contains("Ok", txt.Classes);
            Assert.Equal("GAME BOOST ATIVO", txt.Text);
            int afterOn = changes;

            foreach (string mode in new[] { ThemeManager.Light, ThemeManager.Dark, ThemeManager.Obsidian })
            {
                ThemeManager.SetMode(mode);
                win.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(afterOn, changes);
                Assert.Contains("Active", btn.Classes);
                Assert.Contains("Ok", dot.Classes);
                Assert.Contains("Ok", txt.Classes);
                var expected = Assert.IsType<SolidColorBrush>(Application.Current!.Resources["GoodText"]).Color;
                Assert.Equal(expected, Assert.IsType<SolidColorBrush>(txt.Foreground).Color);
            }

            win.Hide();
            settings.AutoGameMode = false;
            win.RefreshTopBoostPill();
            win.ShowFromTray();
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(win.IsVisible);
            Assert.DoesNotContain("Active", btn.Classes);
            Assert.DoesNotContain("Ok", dot.Classes);
            Assert.DoesNotContain("Ok", txt.Classes);
            Assert.Equal("GAME BOOST OFF", txt.Text);
        }
        finally
        {
            ((INotifyCollectionChanged)btn.Classes).CollectionChanged -= Count;
            ((INotifyCollectionChanged)dot.Classes).CollectionChanged -= Count;
            ((INotifyCollectionChanged)txt.Classes).CollectionChanged -= Count;
            ThemeManager.SetMode(ThemeManager.Dark);
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public void DduRunWindow_constructs_safely_in_isolated_mode()
    {
        var dduWin = new DduRunWindow(new AppSettings());
        try
        {
            Assert.NotNull(dduWin.FindControl<TextBlock>("TxtSub"));
            Assert.NotNull(dduWin.FindControl<TextBlock>("TxtLog"));
            Assert.NotNull(dduWin.FindControl<Button>("BtnClose"));
        }
        finally
        {
            dduWin.Close();
        }
    }

    [AvaloniaFact]
    public void MainWindow_CloseToTray_false_exits_cleanly_without_hiding_to_tray()
    {
        using var monitor = new SensorMonitor();
        var settings = new AppSettings
        {
            CloseToTray = false,
            AutoGameMode = false,
            BoostKeepAfterExit = false,
        };
        var win = new MainWindow(settings, monitor, null);
        win.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(win.IsVisible);
        Assert.False(settings.AutoGameMode);
        Assert.True(win.IsExiting);
    }

    [AvaloniaFact]
    public void MainWindow_close_with_visible_tray_and_CloseToTray_hides_without_exiting()
    {
        using var monitor = new SensorMonitor();
        var settings = new AppSettings { CloseToTray = true, AutoGameMode = false, BoostKeepAfterExit = false };
        var win = new MainWindow(settings, monitor, null);
        try
        {
            win.Show();
            win.AttachTray(new TrayIcon { IsVisible = true });
            win.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(win.IsVisible);
            Assert.False(win.IsExiting);
        }
        finally
        {
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public void MainWindow_close_without_tray_minimizes_and_never_hides()
    {
        using var monitor = new SensorMonitor();
        var settings = new AppSettings { CloseToTray = true, AutoGameMode = false, BoostKeepAfterExit = false };
        var win = new MainWindow(settings, monitor, null);
        try
        {
            win.Show();
            win.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.True(win.IsVisible);
            Assert.Equal(WindowState.Minimized, win.WindowState);
            Assert.False(win.IsExiting);
        }
        finally
        {
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public void MainWindow_close_with_invisible_tray_minimizes_and_never_hides()
    {
        using var monitor = new SensorMonitor();
        var settings = new AppSettings { CloseToTray = true, AutoGameMode = false, BoostKeepAfterExit = false };
        var win = new MainWindow(settings, monitor, null);
        try
        {
            win.Show();
            win.AttachTray(new TrayIcon { IsVisible = false });
            win.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.True(win.IsVisible);
            Assert.Equal(WindowState.Minimized, win.WindowState);
            Assert.False(win.IsExiting);
        }
        finally
        {
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public void MainWindow_StartInTray_without_tray_shows_window()
    {
        using var monitor = new SensorMonitor();
        var settings = new AppSettings { CloseToTray = true, AutoGameMode = false, BoostKeepAfterExit = false };
        var win = new MainWindow(settings, monitor, null);
        try
        {
            win.StartInTray();
            Dispatcher.UIThread.RunJobs();
            Assert.True(win.IsVisible);
        }
        finally
        {
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public void MainWindow_StartInTray_with_visible_tray_hides_window()
    {
        using var monitor = new SensorMonitor();
        var settings = new AppSettings { CloseToTray = true, AutoGameMode = false, BoostKeepAfterExit = false };
        var win = new MainWindow(settings, monitor, null);
        try
        {
            win.AttachTray(new TrayIcon { IsVisible = true });
            win.StartInTray();
            Dispatcher.UIThread.RunJobs();
            Assert.False(win.IsVisible);
        }
        finally
        {
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public async Task App_registers_tray_icon_in_application_tray_icons_collection()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var monitor = new SensorMonitor();
        var backend = new FakeStartWithWindowsBackend { TaskExists = true };
        var win = new MainWindow(new AppSettings(), monitor, null, null, backend);
        try
        {
            app.InitTrayIcon(win);
            var icons = TrayIcon.GetIcons(app);
            Assert.NotNull(icons);
            var tray = Assert.Single(icons!);
            Assert.True(tray.IsVisible);
            Assert.Equal("tHg Optimization", tray.ToolTipText);
            Assert.NotNull(tray.Icon);
            Assert.NotNull(tray.Menu);

            var startup = tray.Menu!.Items.OfType<NativeMenuItem>().Single(i => Equals(i.Header, "Iniciar com o Windows"));
            Assert.Equal(MenuItemToggleType.CheckBox, startup.ToggleType);
            await WaitUntilAsync(() => startup.IsChecked);   // consulta da tarefa antiga terminou em segundo plano

            var toggleTask = win.ToggleStartWithWindowsFromTrayAsync();
            await WaitUntilAsync(() => toggleTask.IsCompleted);
            var toggled = await toggleTask;
            Assert.True(toggled.Ok);
            Assert.False(toggled.Enabled);
            Assert.Equal(1, backend.DeleteTaskCalls);
            Assert.False(await win.ReadStartWithWindowsEnabledAsync());
        }
        finally
        {
            TrayIcon.SetIcons(app, null);
            win.ExitApp();
        }
    }

    [Fact]
    public void Agent_status_says_whether_it_runs_as_administrator()
    {
        Assert.Contains("parado", SettingsPage.AgentStatusText(null));
        var elevated = new ThgOptimization.Infrastructure.AgentStatusPayload(7, 1, 29, 4000, 1, 1, "3.1.1", Elevated: true);
        Assert.Contains("como administrador", SettingsPage.AgentStatusText(elevated));
        Assert.Contains("1 h 6 min", SettingsPage.AgentStatusText(elevated));
        Assert.Contains("sem administrador", SettingsPage.AgentStatusText(elevated with { Elevated = false }));
    }

    [AvaloniaFact]
    public async Task SettingsPage_binds_options_theme_and_hotkeys_via_viewmodel()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var ctx = CreateContext(new AppSettings(), monitor, frames);
        var page = new SettingsPage(ctx);
        var saved = new List<SettingsOptions>();
        bool startWithWindows = false;
        var startWithWindowsSet = new List<bool>();
        var vm = new SettingsViewModel(new SettingsServices(
            () => new SettingsOptions(true, true, false, true),
            o => saved.Add(o),
            () => ThemeModes.Dark,
            _ => { },
            () => Task.CompletedTask,
            () => "{}",
            _ => Task.FromResult<string?>(null),
            () => Task.FromResult<string?>(null),
            (_, _, _, _) => Task.FromResult(false),
            _ => (0, null),
            () => new ThgOptimization.Infrastructure.CryptoVault.VaultHealth(true, "AES-256-GCM", 1, 0),
            () => new ThgOptimization.Infrastructure.MemorySnapshot(50, 60, 40, 20),
            () => { },
            (_, _) => { },
            () => Task.FromResult<ThgOptimization.Infrastructure.AgentResponse?>(null),
            () => Task.FromResult(false),
            () => "ok",
            GlobalHotkeys.Default,
            _ => true,
            _ => { },
            _ => { },
            (_, _, _) => null,
            () => startWithWindows,
            enabled =>
            {
                startWithWindowsSet.Add(enabled);
                startWithWindows = enabled;
                return StartWithWindowsResult.Success(enabled);
            },
            () => false,
            enabled => AgentWithWindowsResult.Success(enabled)),
            "3.1.3");
        vm.LoadAll();
        page.DataContext = vm;
        await WaitUntilAsync(() => !vm.StartWithWindowsBusy && !vm.AgentWithWindowsBusy);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Versão instalada: 3.1.3", page.FindControl<TextBlock>("TxtVersion")!.Text);
        Assert.Contains("Active", page.FindControl<Button>("BtnThemeDark")!.Classes);
        Assert.Equal(GlobalHotkeys.All.Length, page.FindControl<ItemsControl>("HotkeyRows")!.ItemsSource!.Cast<object>().Count());

        page.FindControl<ToggleSwitch>("ChkBetaUpdates")!.IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Single(saved);
        Assert.True(saved[0].BetaUpdates);

        var chkStart = page.FindControl<ToggleSwitch>("ChkStartWithWindows")!;
        Assert.False(chkStart.IsChecked);
        Assert.False(page.FindControl<TextBlock>("TxtStartWithWindowsMessage")!.IsVisible);
        chkStart.IsChecked = true;
        await WaitUntilAsync(() => startWithWindowsSet.Count == 1 && !vm.StartWithWindowsBusy);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { true }, startWithWindowsSet);
        Assert.True(chkStart.IsChecked);
        Assert.Contains("Iniciar com o Windows", page.FindControl<TextBlock>("ChkStartWithWindowsLabel")!.Text);
    }

    [AvaloniaFact]
    public async Task SettingsPage_start_with_windows_reads_real_backend_and_shows_permission_message()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var backend = new FakeStartWithWindowsBackend { TaskExists = true, DeleteTaskResult = false };
        var ctx = CreateContext(new AppSettings(), monitor, frames, backend);
        var page = new SettingsPage(ctx);
        var vm = page.Settings!;
        var chk = page.FindControl<ToggleSwitch>("ChkStartWithWindows")!;
        await WaitUntilAsync(() => !vm.StartWithWindowsBusy && chk.IsChecked == true);   // tarefa antiga existente aparece ligada

        chk.IsChecked = false;        // tenta desligar; o Windows nega apagar a tarefa
        await WaitUntilAsync(() => backend.DeleteTaskCalls == 1 && !vm.StartWithWindowsBusy);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, backend.DeleteTaskCalls);
        Assert.True(chk.IsChecked);
        var msg = page.FindControl<TextBlock>("TxtStartWithWindowsMessage")!;
        Assert.True(msg.IsVisible);
        Assert.Contains("permissão", msg.Text);
        Assert.Contains("schtasks /Delete /TN \"tHg Optimization\" /F", msg.Text);
    }

    [AvaloniaFact]
    public async Task SettingsPage_start_with_windows_writes_run_value_with_tray()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var backend = new FakeStartWithWindowsBackend();
        var ctx = CreateContext(new AppSettings(), monitor, frames, backend);
        var page = new SettingsPage(ctx);
        var vm = page.Settings!;
        var chk = page.FindControl<ToggleSwitch>("ChkStartWithWindows")!;
        await WaitUntilAsync(() => !vm.StartWithWindowsBusy);
        Assert.False(chk.IsChecked);

        chk.IsChecked = true;
        await WaitUntilAsync(() => backend.Value != null && !vm.StartWithWindowsBusy);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("tHg Optimization", backend.WrittenName);
        Assert.Equal($"\"{TestAppExe}\" --tray", backend.Value);
        Assert.False(page.FindControl<TextBlock>("TxtStartWithWindowsMessage")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task SettingsPage_agent_with_windows_reads_real_backend_and_toggles()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var backend = new FakeAgentWithWindowsBackend { Enabled = true };
        var ctx = CreateContext(new AppSettings(), monitor, frames, agentWithWindows: backend);
        var page = new SettingsPage(ctx);
        var vm = page.Settings!;
        var chk = page.FindControl<ToggleSwitch>("ChkAgentWithWindows")!;
        await WaitUntilAsync(() => !vm.AgentWithWindowsBusy && chk.IsChecked == true);

        Assert.True(chk.IsChecked);
        Assert.Contains("Iniciar o agente com o Windows", page.FindControl<TextBlock>("ChkAgentWithWindowsLabel")!.Text);
        var description = page.FindControl<TextBlock>("TxtAgentWithWindowsDescription")!.Text!;
        Assert.Contains("overlay", description);
        Assert.Contains("RAM", description);
        Assert.Contains("NVMe", description);
        Assert.False(page.FindControl<TextBlock>("TxtAgentWithWindowsMessage")!.IsVisible);

        chk.IsChecked = false;
        await WaitUntilAsync(() => backend.SetCalls.Count == 1 && !vm.AgentWithWindowsBusy);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(new[] { false }, backend.SetCalls);
        Assert.False(chk.IsChecked);
        Assert.False(page.FindControl<TextBlock>("TxtAgentWithWindowsMessage")!.IsVisible);
    }

    [AvaloniaFact]
    public async Task SettingsPage_agent_with_windows_shows_message_when_elevation_denied()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var backend = new FakeAgentWithWindowsBackend
        {
            Enabled = true,
            SetThrows = new System.ComponentModel.Win32Exception(1223, "A operação foi cancelada pelo usuário."),
        };
        var ctx = CreateContext(new AppSettings(), monitor, frames, agentWithWindows: backend);
        var page = new SettingsPage(ctx);
        var vm = page.Settings!;
        var chk = page.FindControl<ToggleSwitch>("ChkAgentWithWindows")!;
        await WaitUntilAsync(() => !vm.AgentWithWindowsBusy && chk.IsChecked == true);

        chk.IsChecked = false;
        await WaitUntilAsync(() => backend.SetCalls.Count == 1 && !vm.AgentWithWindowsBusy);
        Dispatcher.UIThread.RunJobs();

        Assert.True(chk.IsChecked);
        var msg = page.FindControl<TextBlock>("TxtAgentWithWindowsMessage")!;
        Assert.True(msg.IsVisible);
        Assert.Contains("Não foi possível alterar", msg.Text);
        Assert.Contains("UAC", msg.Text);
    }

    [AvaloniaFact]
    public async Task SettingsPage_disables_start_with_windows_switch_while_change_is_running()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        int backendThread = 0;
        var backend = new FakeStartWithWindowsBackend
        {
            OnWrite = () =>
            {
                backendThread = Environment.CurrentManagedThreadId;
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(5));
            },
        };
        var ctx = CreateContext(new AppSettings(), monitor, frames, backend);
        var page = new SettingsPage(ctx);
        var vm = page.Settings!;
        var chk = page.FindControl<ToggleSwitch>("ChkStartWithWindows")!;
        await WaitUntilAsync(() => !vm.StartWithWindowsBusy);

        int uiThread = Environment.CurrentManagedThreadId;
        chk.IsChecked = true;
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        Assert.NotEqual(uiThread, backendThread);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.StartWithWindowsBusy);
        Assert.False(chk.IsEnabled);

        release.Set();
        await WaitUntilAsync(() => !vm.StartWithWindowsBusy);
        Dispatcher.UIThread.RunJobs();
        Assert.True(chk.IsEnabled);
        Assert.True(chk.IsChecked);
        Assert.Equal($"\"{TestAppExe}\" --tray", backend.Value);
    }

    [AvaloniaFact]
    public async Task SettingsPage_disables_agent_switch_while_change_is_running()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var backend = new FakeAgentWithWindowsBackend
        {
            Enabled = true,
            OnSet = () =>
            {
                entered.Set();
                release.Wait(TimeSpan.FromSeconds(5));
            },
        };
        var ctx = CreateContext(new AppSettings(), monitor, frames, agentWithWindows: backend);
        var page = new SettingsPage(ctx);
        var vm = page.Settings!;
        var chk = page.FindControl<ToggleSwitch>("ChkAgentWithWindows")!;
        await WaitUntilAsync(() => !vm.AgentWithWindowsBusy && chk.IsChecked == true);

        chk.IsChecked = false;
        Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.AgentWithWindowsBusy);
        Assert.False(chk.IsEnabled);

        release.Set();
        await WaitUntilAsync(() => !vm.AgentWithWindowsBusy);
        Dispatcher.UIThread.RunJobs();
        Assert.True(chk.IsEnabled);
        Assert.False(chk.IsChecked);
        Assert.Equal(new[] { false }, backend.SetCalls);
    }

    [AvaloniaFact]
    public async Task Tray_startup_item_starts_with_run_value_and_updates_after_legacy_query()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var monitor = new SensorMonitor();
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        int legacyThread = 0;
        var backend = new FakeStartWithWindowsBackend { TaskExists = true };
        backend.OnLegacyTask = () =>
        {
            legacyThread = Environment.CurrentManagedThreadId;
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(5));
        };
        var win = new MainWindow(new AppSettings(), monitor, null, null, backend);
        try
        {
            int uiThread = Environment.CurrentManagedThreadId;
            app.InitTrayIcon(win);
            var tray = Assert.Single(TrayIcon.GetIcons(app)!);
            var startup = tray.Menu!.Items.OfType<NativeMenuItem>().Single(i => Equals(i.Header, "Iniciar com o Windows"));

            Assert.False(startup.IsChecked);   // começa pelo registro Run (ausente), sem esperar o schtasks
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.NotEqual(uiThread, legacyThread);
            Assert.False(startup.IsChecked);
            release.Set();
            await WaitUntilAsync(() => startup.IsChecked);
        }
        finally
        {
            TrayIcon.SetIcons(app, null);
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public async Task Tray_toggle_runs_off_ui_thread_and_applies_result_on_ui_thread()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var monitor = new SensorMonitor();
        using var entered = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        int backendThread = 0;
        var backend = new FakeStartWithWindowsBackend();
        backend.OnWrite = () =>
        {
            backendThread = Environment.CurrentManagedThreadId;
            entered.Set();
            release.Wait(TimeSpan.FromSeconds(5));
        };
        var win = new MainWindow(new AppSettings(), monitor, null, null, backend);
        try
        {
            int uiThread = Environment.CurrentManagedThreadId;
            app.InitTrayIcon(win);
            var tray = Assert.Single(TrayIcon.GetIcons(app)!);
            var startup = tray.Menu!.Items.OfType<NativeMenuItem>().Single(i => Equals(i.Header, "Iniciar com o Windows"));
            await WaitUntilAsync(() => backend.LegacyTaskCalls >= 1);
            Assert.False(startup.IsChecked);

            var toggle = win.ToggleStartWithWindowsFromTrayAsync();
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5)));
            Assert.NotEqual(uiThread, backendThread);
            Assert.False(toggle.IsCompleted);   // retornou antes de o backend terminar

            release.Set();
            await WaitUntilAsync(() => toggle.IsCompleted);
            var result = await toggle;
            Dispatcher.UIThread.RunJobs();
            Assert.True(result.Ok);
            Assert.True(result.Enabled);
            Assert.True(startup.IsChecked);
            Assert.Equal(StartWithWindows.CommandLine(Environment.ProcessPath ?? ""), backend.Value);
        }
        finally
        {
            TrayIcon.SetIcons(app, null);
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public void Tray_menu_omits_stop_agent_when_agent_is_inactive_and_shows_it_when_active()
    {
        var app = Assert.IsType<App>(Application.Current);
        using var monitor = new SensorMonitor();
        var active = false;
        var win = new MainWindow(new AppSettings(), monitor, null, null, null,
            agentActive: () => active,
            stopAgent: () => Task.FromResult(true));
        try
        {
            app.InitTrayIcon(win);
            var tray = Assert.Single(TrayIcon.GetIcons(app)!);
            var stop = tray.Menu!.Items.OfType<NativeMenuItem>().Single(i => Equals(i.Header, "Sair e parar o agente"));
            Assert.False(stop.IsVisible);
            Assert.Contains(tray.Menu.Items.OfType<NativeMenuItem>(), i => Equals(i.Header, "Sair do tHg"));

            TrayIcon.SetIcons(app, null);
            active = true;
            app.InitTrayIcon(win);
            tray = Assert.Single(TrayIcon.GetIcons(app)!);
            stop = tray.Menu!.Items.OfType<NativeMenuItem>().Single(i => Equals(i.Header, "Sair e parar o agente"));
            Assert.True(stop.IsVisible);
        }
        finally
        {
            TrayIcon.SetIcons(app, null);
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public async Task Exit_and_stop_agent_asks_agent_to_shutdown_then_exits()
    {
        using var monitor = new SensorMonitor();
        var stopped = 0;
        var win = new MainWindow(new AppSettings(), monitor, null, null, null,
            agentActive: () => true,
            stopAgent: () => { stopped++; return Task.FromResult(true); });
        try
        {
            await win.ExitAndStopAgentAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, stopped);
            Assert.True(win.IsExiting);
        }
        finally
        {
            if (!win.IsExiting) win.ExitApp();
        }
    }

    [AvaloniaFact]
    public void DashPage_binds_boost_telemetry_and_navigation_commands()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var settings = new AppSettings { AutoGameMode = false };
        var navigated = new List<string>();
        var ctx = new AppSessionContext
        {
            Settings = settings,
            Monitor = monitor,
            Frames = frames,
            ConfirmAsync = (_, _, _, _) => Task.FromResult(true),
            InfoAsync = (_, _) => Task.CompletedTask,
            Toast = (_, _) => { },
            NavigateTo = target => navigated.Add(target),
            RefreshDashboard = () => { },
            CheckUpdateManualAsync = () => Task.CompletedTask,
            ToggleOverlay = () => { },
            ToggleBoostAsync = () => Task.CompletedTask,
        };
        var page = new DashPage(ctx);
        Assert.NotNull(page.Dash);

        var btnBoost = page.FindControl<Button>("BtnBoost")!;
        Assert.Equal("ATIVAR GAME BOOST", btnBoost.Content);
        Assert.Equal("DESLIGADO", page.FindControl<TextBlock>("TxtBoostState")!.Text);

        settings.AutoGameMode = true;
        page.OnTick();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("DESLIGAR GAME BOOST", btnBoost.Content);
        Assert.Equal("ATIVO", page.FindControl<TextBlock>("TxtBoostState")!.Text);
        Assert.Contains("Danger", btnBoost.Classes);
        Assert.Contains("Active", page.FindControl<Border>("HeroBoostCard")!.Classes);

        page.Dash!.NavigateCommand.Execute("Optimize:Turbo");
        Assert.Equal(new[] { "Optimize:Turbo" }, navigated);
    }

    [AvaloniaFact]
    public void All_seven_pages_move_padding_off_root_ScrollViewer_and_disable_horizontal_scroll()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var ctx = CreateContext(new AppSettings(), monitor, frames);

        Control[] pages =
        [
            new DashPage(ctx),
            new GamesPage(ctx),
            new OptimizePage(ctx),
            new HardwarePage(ctx),
            new BenchPage(ctx),
            new PeripheralsPage(ctx),
            new SettingsPage(ctx),
        ];

        foreach (var page in pages)
        {
            var rootScroll = Assert.IsType<ScrollViewer>(page.GetLogicalChildren().FirstOrDefault());
            Assert.Equal(default, rootScroll.Padding);
            Assert.Equal(ScrollBarVisibility.Disabled, rootScroll.HorizontalScrollBarVisibility);
        }
    }

    [AvaloniaFact]
    public void OptimizePage_tweaks_scroll_to_end_without_clipping_bottom_cards()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var ctx = CreateContext(new AppSettings(), monitor, frames);

        var page = new OptimizePage(ctx);
        page.SelectTab("Tweaks");
        page.SetTweakFilter("all");

        var win = new Window { Width = 1280, Height = 820, Content = page };
        win.Show();
        try
        {
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var pageScroll = page.FindControl<ScrollViewer>("PageScroll")!;
            var panelTweaks = page.FindControl<Border>("PanelTweaks")!;
            var tweaksGrid = page.FindControl<ItemsControl>("TweaksGrid")!;
            var cards = tweaksGrid.GetLogicalDescendants().OfType<Border>().Where(b => b.Classes.Contains("TweakCard")).ToList();
            Assert.True(cards.Count > 2);
            Assert.True(pageScroll.Extent.Height > pageScroll.Viewport.Height);

            pageScroll.ScrollToEnd();
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            var lastCard = cards[^1];
            var bottomLeft = lastCard.TranslatePoint(new Point(0, lastCard.Bounds.Height), pageScroll);
            Assert.NotNull(bottomLeft);
            Assert.True(bottomLeft.Value.Y <= pageScroll.Bounds.Height - 16,
                $"Bottom of last tweak card ({bottomLeft.Value.Y}) exceeds viewport height ({pageScroll.Bounds.Height}). " +
                $"Extent={pageScroll.Extent}, Viewport={pageScroll.Viewport}, Offset={pageScroll.Offset}, " +
                $"PanelTweaks={panelTweaks.Bounds}, TweaksGrid={tweaksGrid.Bounds}, LastCard={lastCard.Bounds}");
        }
        finally
        {
            win.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(980, 640)]
    [InlineData(1280, 820)]
    public void All_seven_pages_have_no_horizontal_overflow_at_min_and_default_window_sizes(double width, double height)
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var ctx = CreateContext(new AppSettings(), monitor, frames);

        Control[] pages =
        [
            new DashPage(ctx),
            new GamesPage(ctx),
            new OptimizePage(ctx),
            new HardwarePage(ctx),
            new BenchPage(ctx),
            new PeripheralsPage(ctx),
            new SettingsPage(ctx),
        ];

        var host = new ContentControl { ClipToBounds = true };
        var win = new Window { Width = width, Height = height, Content = host };
        win.Show();
        try
        {
            foreach (var page in pages)
            {
                host.Content = page;
                win.UpdateLayout();

                var rootScroll = Assert.IsType<ScrollViewer>(page.GetLogicalChildren().FirstOrDefault());
                Assert.True(rootScroll.Extent.Width <= rootScroll.Viewport.Width + 1,
                    $"{page.GetType().Name} at {width}x{height} overflowed horizontally: Extent={rootScroll.Extent.Width}, Viewport={rootScroll.Viewport.Width}");
            }
        }
        finally
        {
            win.Close();
        }
    }

    /// <summary>As três abas de Testes cabem na janela mínima, e o texto da tela vem dos ViewModels (binding de verdade).</summary>
    [AvaloniaFact]
    public void BenchPage_tabs_fit_and_show_viewmodel_state()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var ctx = CreateContext(new AppSettings(), monitor, frames);
        var page = new BenchPage(ctx);
        var win = new Window { Width = 980, Height = 640, Content = page };
        win.Show();
        try
        {
            win.UpdateLayout();
            Assert.Equal("Parado", page.FindControl<TextBlock>("TxtStressStatus")!.Text);
            page.Stress!.StatusText = "Rodando 01:00 de 30:00";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Rodando 01:00 de 30:00", page.FindControl<TextBlock>("TxtStressStatus")!.Text);
            Assert.True(page.FindControl<Button>("BtnStressStart")!.Command != null);

            page.FindControl<Button>("TabOc")!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            win.UpdateLayout();
            Assert.True(page.FindControl<StackPanel>("PanelOc")!.IsVisible);
            Assert.NotNull(page.FindControl<Button>("BtnOcVerify")!.Command);
            Assert.NotNull(page.FindControl<Button>("BtnVram")!.Command);
            page.Oc!.VerdictText = "ESTÁVEL · teste";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("ESTÁVEL · teste", page.FindControl<SelectableTextBlock>("TxtOcVerdict")!.Text);

            foreach (string tab in new[] { "TabStress", "TabBench", "TabDiag", "TabOc", "TabTools" })
            {
                page.FindControl<Button>(tab)!.RaiseEvent(new global::Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                win.UpdateLayout();
                var scroll = page.FindControl<ScrollViewer>("PageScroll")!;
                Assert.True(scroll.Extent.Width <= scroll.Viewport.Width + 1, $"{tab} overflowed: {scroll.Extent.Width} > {scroll.Viewport.Width}");
            }
            Assert.True(page.FindControl<StackPanel>("PanelTools")!.IsVisible);
            Assert.False(page.FindControl<StackPanel>("PanelStress")!.IsVisible);
            Assert.NotNull(page.FindControl<Button>("BtnGpuBench")!.Command);

            // Diagnóstico: os botões vêm do ViewModel e o texto acompanha.
            Assert.NotNull(page.FindControl<Button>("BtnCrash")!.Command);
            Assert.NotNull(page.FindControl<Button>("BtnBundle")!.Command);
            page.Diag!.CrashText = "2 queda(s) nos últimos 30 dias.";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("2 queda(s) nos últimos 30 dias.", page.FindControl<SelectableTextBlock>("TxtCrash")!.Text);
        }
        finally
        {
            win.Close();
            page.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Validador_mostra_falha_sem_concluido()
    {
        var page = new BenchPage();
        try
        {
            var result = await page.RunValidatorAsync("Antes", () => throw new InvalidOperationException("falha simulada"));
            Assert.Null(result);
            string status = page.FindControl<TextBlock>("TxtValStatus")!.Text ?? "";
            Assert.StartsWith("Falhou:", status);
            Assert.DoesNotContain("Concluído", status);
        }
        finally
        {
            page.Dispose();
        }
    }

    [AvaloniaFact]
    public void DialogWindow_and_BenchPage_chart_respect_bounds()
    {
        var dialog = new DialogWindow();
        var bench = new BenchPage();
        try
        {
            var body = dialog.FindControl<TextBlock>("TxtBody")!;
            var scroller = body.GetLogicalAncestors().OfType<ScrollViewer>().FirstOrDefault();
            Assert.NotNull(scroller);
            Assert.False(double.IsInfinity(scroller.MaxHeight));

            var chart = bench.FindControl<FrametimeChartControl>("ChartFrametime")!;
            Assert.True(chart.Height >= chart.MinHeight);
        }
        finally
        {
            dialog.Close();
        }
    }

    private sealed class FakeOcGpu : IGpuTuningInfo
    {
        public uint Power = 250_000;
        public uint Default = 250_000;
        public uint? Cap;
        public int PowerWritesToDefault;
        public int Resets;

        public (uint Min, uint Max)? PowerConstraintsMw() => (150_000, 350_000);
        public uint? PowerDefaultMw() => Default;
        public uint? MaxClockMhz() => 2800;
        public double? TempC() => 55;
        public uint? PowerLimitMw() => Power;
        public int SetPowerLimitMw(uint mw)
        {
            Power = mw;
            if (mw == Default) PowerWritesToDefault++;
            return 0;
        }
        public uint? ClockMhz() => Cap is uint c ? Math.Min(c, 1500) : 1500u;
        public int LockClocks(uint minMhz, uint maxMhz) { Cap = maxMhz; return 0; }
        public int ResetClocks() { Resets++; Cap = null; return 0; }
    }

    private static (MainWindow Win, BenchPage Bench, FakeOcGpu Gpu, TestTimeProvider Time) CreateWindowWithFakeOc()
    {
        var time = new TestTimeProvider();
        var gpu = new FakeOcGpu();
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton<Func<AppSessionContext, GpuInfo?, StressSensors, OcServices>>(_ => (ctx, _, sensors) => new OcServices(
            Nvidia: () => gpu,
            OffsetProvider: () => null,
            GpuName: "NVIDIA GeForce RTX 4070 (Sim)",
            GpuVendor: "NVIDIA",
            CpuName: "AMD Ryzen 7 7800X3D",
            Confirm: (_, _, _, _) => Task.FromResult(true),
            IsAdmin: () => true,
            ArmWatchdog: () => { },
            DisarmWatchdog: () => { },
            RecentErrors: () => new HardwareErrors(0, 0, null, null),
            Motherboard: () => ("ASUS", "B650"),
            Backends: () => new OcBackends(false, false, false, false, false),
            GpuWorker: r => new GpuWorkerClient(r),
            Whea: () => (null, null),
            Sensors: sensors,
            NewStress: () => new StressTester(),
            SetGpuBeta: _ => { },
            TimeProvider: ctx.TimeProvider));

        var monitor = new SensorMonitor();
        var win = new MainWindow(new AppSettings(), monitor, null, services.BuildServiceProvider());
        win.NavigateTo("Bench");
        var bench = Assert.IsType<BenchPage>(win.PageHost.Content);
        return (win, bench, gpu, time);
    }

    [AvaloniaTheory]
    [InlineData("navigate")]
    [InlineData("minimize")]
    [InlineData("exit19")]
    [InlineData("notick21")]
    public async Task L001_oc_confirmation_reverts_exactly_once_without_page_tick(string scenario)
    {
        var (win, bench, gpu, time) = CreateWindowWithFakeOc();
        var vm = bench.Oc!;
        try
        {
            vm.PowerW = 310;
            vm.CapIndex = 2;
            await vm.ApplyCommand.ExecuteAsync(null);
            Assert.Equal(310_000u, gpu.Power);
            Assert.Equal(2300u, gpu.Cap);
            Assert.Equal(0, gpu.PowerWritesToDefault);

            switch (scenario)
            {
                case "navigate":
                    win.NavigateTo("Dash");
                    time.Advance(TimeSpan.FromSeconds(21));
                    await vm.PendingRevertTask.WaitAsync(TimeSpan.FromSeconds(5));
                    break;
                case "minimize":
                    win.WindowState = WindowState.Minimized;
                    time.Advance(TimeSpan.FromSeconds(21));
                    await vm.PendingRevertTask.WaitAsync(TimeSpan.FromSeconds(5));
                    break;
                case "exit19":
                    time.Advance(TimeSpan.FromSeconds(19));
                    Assert.Equal(0, gpu.PowerWritesToDefault);
                    win.ExitApp();
                    break;
                case "notick21":
                    time.Advance(TimeSpan.FromSeconds(21));
                    await vm.PendingRevertTask.WaitAsync(TimeSpan.FromSeconds(5));
                    break;
            }

            Assert.Equal(250_000u, gpu.Power);
            Assert.Null(gpu.Cap);
            Assert.Equal(1, gpu.PowerWritesToDefault);
            Assert.False(vm.KeepVisible);

            // Chamar Tick/Keep/Revert/ExitApp/avançar relógio depois não gera segunda volta.
            vm.Tick();
            vm.KeepCommand.Execute(null);
            await vm.RevertCommand.ExecuteAsync(null);
            time.Advance(TimeSpan.FromSeconds(30));
            win.ExitApp();
            Assert.Equal(1, gpu.PowerWritesToDefault);
        }
        finally
        {
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public async Task L003_temperatura_congelada_interrompe_no_orcamento_mesmo_na_bandeja()
    {
        var time = new TestTimeProvider();
        using var monitor = new SensorMonitor(enableStorage: false, enableMotherboard: false, timeProvider: time);
        monitor.RecordSyntheticSummaryForTests(65f, 55f);
        using var tester = new StressTester
        {
            CpuThreadsOverride = 1,
            RamBytesOverride = 4L << 20,
            TimeProvider = time,
            SensorLossGrace = TimeSpan.FromSeconds(10),
        };
        bool stressActiveInCtx = false;
        using var vm = new StressViewModel(
            StressSensors.From(monitor, () => ""),
            (_, _, _, _) => Task.FromResult(true),
            tester: tester,
            timeProvider: time,
            onRunningChanged: active => stressActiveInCtx = active);
        vm.Cpu = true;
        vm.Ram = false;
        vm.Gpu = false;

        await vm.StartAsync();
        Assert.True(vm.Running);
        Assert.True(stressActiveInCtx);
        // Mesmo em bandeja (janela oculta, sem chamar Tick()), o intervalo do timer principal não cai para 5 s durante o stress.
        Assert.Equal(TimeSpan.FromSeconds(1), UiThrottle.MainTimerInterval(idle: false));

        // Avança 5 s com leitura renovada (sem chamar vm.Tick(), simulando bandeja): continua ativo.
        for (int i = 0; i < 5; i++)
        {
            long prev = tester.WatchdogTicks;
            time.Advance(TimeSpan.FromSeconds(1));
            monitor.RecordSyntheticSummaryForTests(65f, 55f);
            for (int w = 0; w < 100 && tester.WatchdogTicks == prev; w++) await Task.Delay(10);
            Assert.True(tester.Running);
        }

        // Congela o sensor e avança exatamente 10 s sem chamar vm.Tick(): interrompe no orçamento.
        time.Advance(TimeSpan.FromSeconds(10));
        for (int w = 0; w < 200 && vm.Running; w++) await Task.Delay(20);
        Assert.False(tester.Running);
        Assert.Contains("temperatura da CPU sumiu", tester.AutoStoppedReason);

        Assert.False(vm.Running);
        Assert.False(stressActiveInCtx);
    }

    private sealed class CountingDisposable : IDisposable
    {
        public int DisposeCount;
        public void Dispose() => Interlocked.Increment(ref DisposeCount);
    }

    [AvaloniaFact]
    public async Task L014_verificacao_e_coletor_finalizam_sem_depender_de_navegacao()
    {
        var time = new TestTimeProvider();
        var gpu = new FakeOcGpu();
        var whea = new CountingDisposable();
        using var verifyTester = new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 4L << 20, TimeProvider = time };
        using var monitor = new SensorMonitor(enableStorage: false, enableMotherboard: false, timeProvider: time);
        monitor.RecordSyntheticSummaryForTests(60f, 55f);

        int sensorReadsAfterStop = 0;
        bool verifyFinished = false;
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton<Func<AppSessionContext, GpuInfo?, StressSensors, OcServices>>(_ => (ctx, _, sensors) => new OcServices(
            Nvidia: () => gpu,
            OffsetProvider: () => null,
            GpuName: "NVIDIA GeForce RTX 4070 (Sim)",
            GpuVendor: "NVIDIA",
            CpuName: "AMD Ryzen 7 7800X3D",
            Confirm: (_, _, _, _) => Task.FromResult(true),
            IsAdmin: () => true,
            ArmWatchdog: () => { },
            DisarmWatchdog: () => { },
            RecentErrors: () => new HardwareErrors(0, 0, null, null),
            Motherboard: () => ("ASUS", "B650"),
            Backends: () => new OcBackends(false, false, false, false, false),
            GpuWorker: r => new GpuWorkerClient(r),
            Whea: () => (() => 0, whea),
            Sensors: new StressSensors(
                () => { if (verifyFinished) Interlocked.Increment(ref sensorReadsAfterStop); return 60; },
                () => 55, () => 100, () => 4000, () => "NVIDIA GeForce RTX 4070 (Sim)",
                () => { if (verifyFinished) Interlocked.Increment(ref sensorReadsAfterStop); return monitor.CpuTempSample; },
                () => monitor.GpuCoreTempSample),
            NewStress: () => verifyTester,
            SetGpuBeta: _ => { },
            TimeProvider: ctx.TimeProvider,
            SetStressActive: ctx.SetStressActive));

        var win = new MainWindow(new AppSettings(), monitor, null, services.BuildServiceProvider());
        try
        {
            win.NavigateTo("Bench");
            var bench = Assert.IsType<BenchPage>(win.PageHost.Content);
            var oc = bench.Oc!;

            // Aplica e mantém ajuste gerido pelo tHg.
            oc.PowerW = 310;
            oc.CapIndex = 2;
            await oc.ApplyCommand.ExecuteAsync(null);
            oc.KeepCommand.Execute(null);
            Assert.Equal(310_000u, gpu.Power);
            Assert.Equal(0, gpu.PowerWritesToDefault);

            // Inicia verificador e navega para outra página (Bench inativa, sem OnTick).
            oc.TargetIndex = 2;
            oc.VerifyCommand.Execute(null);
            Assert.True(oc.VerifyRunning);
            win.NavigateTo("Dash");

            // Falha na CPU com a página Bench inativa.
            verifyTester.InjectCpuError = true;
            for (int i = 0; i < 200 && oc.VerifyRunning; i++) await Task.Delay(20);
            verifyFinished = true;

            Assert.False(oc.VerifyRunning);
            Assert.Equal(1, Volatile.Read(ref whea.DisposeCount));
            Assert.StartsWith("INSTÁVEL", oc.VerdictText);
            Assert.Equal(250_000u, gpu.Power);
            Assert.Equal(1, gpu.PowerWritesToDefault);

            // Avançar o relógio e encerrar o app sem reabrir Bench não gera novas amostras nem segunda recuperação.
            time.Advance(TimeSpan.FromSeconds(10));
            win.ExitApp();
            Assert.Equal(0, Volatile.Read(ref sensorReadsAfterStop));
            Assert.Equal(1, gpu.PowerWritesToDefault);
            Assert.StartsWith("INSTÁVEL", oc.VerdictText);
        }
        finally
        {
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public async Task L014_coletor_do_stress_para_no_erro_sem_tick_e_sem_amostras_adicionais()
    {
        var time = new TestTimeProvider();
        using var tester = new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 4L << 20, TimeProvider = time };
        int sampleReads = 0;
        var whea = new CountingDisposable();
        using var vm = new StressViewModel(
            new StressSensors(
                () => { Interlocked.Increment(ref sampleReads); return 60; },
                () => 55, () => 100, () => 4000, () => "SimGPU"),
            (_, _, _, _) => Task.FromResult(true),
            whea: () => (() => 0, whea),
            tester: tester,
            timeProvider: time);
        vm.Cpu = true;
        vm.Ram = false;
        vm.Gpu = false;

        await vm.StartAsync();
        Assert.True(vm.Running);

        tester.InjectCpuError = true;
        for (int i = 0; i < 200 && vm.Running; i++) await Task.Delay(20);

        Assert.False(vm.Running);
        Assert.Equal("REPROVADO", vm.StatusText);
        Assert.Equal(1, Volatile.Read(ref whea.DisposeCount));

        int readsAtStop = Volatile.Read(ref sampleReads);
        time.Advance(TimeSpan.FromSeconds(15));
        await Task.Delay(20);
        Assert.Equal(readsAtStop, Volatile.Read(ref sampleReads));
    }

    [AvaloniaFact]
    public async Task L015_abrir_testes_cedo_atualiza_painel_de_oc_quando_gpu_chega_e_revalida_hotplug()
    {
        var time = new TestTimeProvider();
        var gpu1 = new FakeOcGpu();
        var gpu2 = new FakeOcGpu();
        using var verifyTester = new StressTester { CpuThreadsOverride = 1, RamBytesOverride = 4L << 20, TimeProvider = time };
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(time);
        services.AddSingleton<Func<AppSessionContext, GpuInfo?, StressSensors, OcServices>>(_ => (ctx, gpu, sensors) => new OcServices(
            Nvidia: () => gpu is { Vendor: "NVIDIA", NvmlHandle: var h } && h != IntPtr.Zero
                ? (h == new IntPtr(101) ? gpu1 : gpu2)
                : null,
            OffsetProvider: () => null,
            GpuName: gpu?.Name ?? "",
            GpuVendor: gpu?.Vendor ?? "",
            CpuName: ctx.CpuName,
            Confirm: (_, _, _, _) => Task.FromResult(true),
            IsAdmin: () => true,
            ArmWatchdog: () => { },
            DisarmWatchdog: () => { },
            RecentErrors: () => new HardwareErrors(0, 0, null, null),
            Motherboard: () => ("ASUS", "B650"),
            Backends: () => new OcBackends(false, false, false, false, false),
            GpuWorker: r => new GpuWorkerClient(r),
            Whea: () => (() => 0, null),
            Sensors: sensors,
            NewStress: () => verifyTester,
            SetGpuBeta: _ => { },
            TimeProvider: ctx.TimeProvider));

        using var monitor = new SensorMonitor();
        var win = new MainWindow(new AppSettings(), monitor, null, services.BuildServiceProvider());
        try
        {
            // 1. Navega para Testes antes da coleta de GPU terminar (lista ainda vazia).
            win.NavigateTo("Bench");
            var bench = Assert.IsType<BenchPage>(win.PageHost.Content);
            Assert.False(bench.Oc?.HasNvidia ?? false);

            // 2. Entrega tardia da GPU virtual (sinal de inventário pronto).
            win.SessionContext.CpuName = "AMD Ryzen 7 7800X3D";
            win.SessionContext.Gpus = new List<GpuInfo>
            {
                new() { Name = "NVIDIA GeForce RTX 4070", Vendor = "NVIDIA", NvmlHandle = new IntPtr(101) }
            };
            win.SessionContext.NotifyHardwareReady();
            Dispatcher.UIThread.RunJobs();

            var oc1 = bench.Oc!;
            Assert.True(oc1.HasNvidia);
            Assert.Contains("RTX 4070", oc1.GpuTitle);
            Assert.Same(oc1, bench.FindControl<StackPanel>("PanelOc")!.DataContext);

            // Salva perfil 1 na placa 101.
            oc1.PowerW = 300;
            oc1.SaveProfileCommand.Execute("1");

            // 3. Durante verificação ativa (não ocioso), mudança de dispositivo não substitui o painel nem reutiliza após remoção.
            oc1.TargetIndex = 0;
            oc1.VerifyCommand.Execute(null);
            Assert.True(oc1.VerifyRunning);

            // Remove a placa 101 enquanto ocupado: painel não cai no meio do teste, mas LoadProfile recusa identidade divergente.
            win.SessionContext.Gpus = new List<GpuInfo>();
            win.SessionContext.NotifyDevicesChanged();
            Dispatcher.UIThread.RunJobs();
            Assert.Same(oc1, bench.Oc);

            // Para a verificação e processa a atualização pendente -> painel passa a sem GPU.
            await oc1.VerifyCommand.ExecuteAsync(null);
            bench.OnTick();
            Assert.False(bench.Oc!.HasNvidia);

            // 4. Reinsere a GPU com novo handle (202): usa gpu2 e nunca reutiliza gpu1 (101).
            win.SessionContext.Gpus = new List<GpuInfo>
            {
                new() { Name = "NVIDIA GeForce RTX 4070", Vendor = "NVIDIA", NvmlHandle = new IntPtr(202) }
            };
            win.SessionContext.NotifyDevicesChanged();
            Dispatcher.UIThread.RunJobs();

            var oc2 = bench.Oc!;
            Assert.NotSame(oc1, oc2);
            Assert.True(oc2.HasNvidia);

            // Aplica perfil na GPU reinserida -> grava em gpu2, não em gpu1.
            await oc2.LoadProfileCommand.ExecuteAsync("1");
            Assert.Equal(300_000u, gpu2.Power);
            Assert.Equal(250_000u, gpu1.Power);

            // Se a GPU for removida antes do evento atualizar a tela, LoadProfile revalida identidade e recusa gravar no handle antigo.
            win.SessionContext.Gpus = new List<GpuInfo>();
            await oc2.LoadProfileCommand.ExecuteAsync("1");
            Assert.Contains("mudou ou foi removida", oc2.ResultText);
        }
        finally
        {
            win.ExitApp();
        }
    }

    private static UpdateInfo L026Info(int major, int minor, int build) =>
        new(new Version(major, minor, build), "https://github.com/x/y/tHgOptimization-Setup.exe", new string('a', 64), 100, "");

    private static MainWindow L027Window(
        AppSettings settings,
        SensorMonitor monitor,
        Func<bool, CancellationToken, Task<UpdateInfo?>> check,
        Func<string, string, string, string?, Task<bool>>? confirm = null,
        Func<string, string, Task>? info = null,
        Func<UpdateInfo, IProgress<double>, CancellationToken, Task<string>>? download = null,
        Action<string, UpdateInfo>? install = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(check);
        services.AddSingleton<Func<string, string, string, string?, Task<bool>>>(_ => confirm ?? ((_, _, _, _) => Task.FromResult(false)));
        services.AddSingleton<Func<string, string, Task>>(_ => info ?? ((_, _) => Task.CompletedTask));
        if (download != null) services.AddSingleton(download);
        if (install != null) services.AddSingleton(install);
        return new MainWindow(settings, monitor, null, services.BuildServiceProvider());
    }

    [AvaloniaFact]
    public async Task L027_consulta_manual_e_automatica_compartilham_consulta_e_dialogo()
    {
        using var monitor = new SensorMonitor();
        var settings = new AppSettings { BetaUpdates = false, AutoCheckUpdates = false };
        var oferta = L026Info(9, 2, 0);
        int consultas = 0, dialogos = 0, downloads = 0, instalacoes = 0;
        var pendente = new TaskCompletionSource<UpdateInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var win = L027Window(settings, monitor,
            (_, _) => { Interlocked.Increment(ref consultas); return pendente.Task; },
            confirm: (_, _, _, _) => { Interlocked.Increment(ref dialogos); return Task.FromResult(false); },
            download: (_, _, _) => { Interlocked.Increment(ref downloads); return Task.FromResult("instalador-falso"); },
            install: (_, _) => Interlocked.Increment(ref instalacoes));
        Task manual = Task.CompletedTask, automatica = Task.CompletedTask;
        try
        {
            manual = win.CheckUpdateAsync(manual: true);
            automatica = win.CheckUpdateAsync(manual: false);
            Assert.Equal(1, Volatile.Read(ref consultas));

            pendente.TrySetResult(oferta);
            await Task.WhenAll(manual, automatica);

            Assert.Equal(1, Volatile.Read(ref consultas));
            Assert.Equal(1, Volatile.Read(ref dialogos));
            Assert.Equal(0, Volatile.Read(ref downloads));
            Assert.Equal(0, Volatile.Read(ref instalacoes));
        }
        finally
        {
            pendente.TrySetResult(null);
            try { await Task.WhenAll(manual, automatica); } catch { }
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public async Task L027_fechar_durante_a_consulta_nao_inicia_dialogo_nem_instalacao()
    {
        using var monitor = new SensorMonitor();
        var settings = new AppSettings { BetaUpdates = false, AutoCheckUpdates = false };
        // SHA inválido: mesmo sem a correção, a instalação é recusada antes de rede ou disco.
        var oferta = new UpdateInfo(new Version(9, 2, 0), "https://github.com/x/y/tHgOptimization-Setup.exe", null, 100, "");
        int consultas = 0, dialogos = 0, downloads = 0, instalacoes = 0, avisos = 0;
        var pendente = new TaskCompletionSource<UpdateInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var win = L027Window(settings, monitor,
            (_, _) => { Interlocked.Increment(ref consultas); return pendente.Task; },
            confirm: (_, _, _, _) => { Interlocked.Increment(ref dialogos); return Task.FromResult(true); },
            info: (_, _) => { Interlocked.Increment(ref avisos); return Task.CompletedTask; },
            download: (_, _, _) => { Interlocked.Increment(ref downloads); return Task.FromResult("instalador-falso"); },
            install: (_, _) => Interlocked.Increment(ref instalacoes));
        var tarefa = Task.CompletedTask;
        try
        {
            tarefa = win.CheckUpdateAsync(manual: true);
            Assert.Equal(1, Volatile.Read(ref consultas));

            win.ExitApp();
            pendente.TrySetResult(oferta);
            await tarefa;

            Assert.Equal(0, Volatile.Read(ref dialogos));
            Assert.Equal(0, Volatile.Read(ref downloads));
            Assert.Equal(0, Volatile.Read(ref instalacoes));
            Assert.Equal(0, Volatile.Read(ref avisos));
        }
        finally
        {
            pendente.TrySetResult(null);
            try { await tarefa; } catch { }
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public async Task L027_fechar_durante_a_decisao_nao_baixa_nem_instala()
    {
        using var monitor = new SensorMonitor();
        var settings = new AppSettings { BetaUpdates = false, AutoCheckUpdates = false };
        var oferta = new UpdateInfo(new Version(9, 2, 0), "https://github.com/x/y/tHgOptimization-Setup.exe", null, 100, "");
        int confirmacoes = 0, downloads = 0, instalacoes = 0, avisos = 0;
        var decisao = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var win = L027Window(settings, monitor,
            (_, _) => Task.FromResult<UpdateInfo?>(oferta),
            confirm: (_, _, _, _) => { Interlocked.Increment(ref confirmacoes); return decisao.Task; },
            info: (_, _) => { Interlocked.Increment(ref avisos); return Task.CompletedTask; },
            download: (_, _, _) => { Interlocked.Increment(ref downloads); return Task.FromResult("instalador-falso"); },
            install: (_, _) => Interlocked.Increment(ref instalacoes));
        var tarefa = Task.CompletedTask;
        try
        {
            tarefa = win.CheckUpdateAsync(manual: true);
            Assert.Equal(1, Volatile.Read(ref confirmacoes));

            win.ExitApp();
            decisao.TrySetResult(true);
            await tarefa;

            Assert.Equal(0, Volatile.Read(ref downloads));
            Assert.Equal(0, Volatile.Read(ref instalacoes));
            Assert.Equal(0, Volatile.Read(ref avisos));
        }
        finally
        {
            decisao.TrySetResult(false);
            try { await tarefa; } catch { }
            win.ExitApp();
        }
    }

    private static MainWindow L026Window(AppSettings settings, SensorMonitor monitor, Func<bool, CancellationToken, Task<UpdateInfo?>> check)
    {
        var services = new ServiceCollection();
        services.AddSingleton(check);
        services.AddSingleton<Func<string, string, string, string?, Task<bool>>>(_ => (_, _, _, _) => Task.FromResult(false));
        services.AddSingleton<Func<string, string, Task>>(_ => (_, _) => Task.CompletedTask);
        return new MainWindow(settings, monitor, null, services.BuildServiceProvider());
    }

    [AvaloniaFact]
    public async Task L026_trocar_de_canal_invalida_a_oferta_e_so_a_estavel_e_ofertada()
    {
        using var monitor = new SensorMonitor();
        var settings = new AppSettings { BetaUpdates = true, AutoCheckUpdates = false };
        var stable = L026Info(9, 1, 0);
        var beta = L026Info(9, 9, 0);
        var pedidos = new List<bool>();
        var win = L026Window(settings, monitor, (isBeta, _) =>
        {
            pedidos.Add(isBeta);
            return Task.FromResult<UpdateInfo?>(isBeta ? beta : stable);
        });
        try
        {
            await win.CheckUpdateAsync(manual: false);
            Assert.Equal(beta.Version, win.SessionContext.AvailableUpdate?.Version);
            Assert.Contains(beta.Version.ToString(), win.FindControl<TextBlock>("TxtSideVersion")!.Text);

            settings.BetaUpdates = false;
            win.SessionContext.UpdateChannelChanged();
            Assert.Null(win.SessionContext.AvailableUpdate);
            Assert.Equal($"v{AppUpdater.Current}", win.FindControl<TextBlock>("TxtSideVersion")!.Text);

            await win.CheckUpdateAsync(manual: false);
            Assert.Equal(stable.Version, win.SessionContext.AvailableUpdate?.Version);
            Assert.Contains(stable.Version.ToString(), win.FindControl<TextBlock>("TxtSideVersion")!.Text);
            Assert.Equal(new[] { true, false }, pedidos);
        }
        finally
        {
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public async Task L026_resposta_atrasada_do_canal_antigo_e_ignorada()
    {
        using var monitor = new SensorMonitor();
        var settings = new AppSettings { BetaUpdates = true, AutoCheckUpdates = false };
        var stable = L026Info(9, 1, 0);
        var beta = L026Info(9, 9, 0);
        var pendente = new TaskCompletionSource<UpdateInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pedidos = new List<bool>();
        var win = L026Window(settings, monitor, (isBeta, _) =>
        {
            pedidos.Add(isBeta);
            return isBeta ? pendente.Task : Task.FromResult<UpdateInfo?>(stable);
        });
        try
        {
            var consulta = win.CheckUpdateAsync(manual: false);
            Assert.Equal(new[] { true }, pedidos);

            settings.BetaUpdates = false;
            win.SessionContext.UpdateChannelChanged();
            pendente.SetResult(beta);
            await consulta;

            Assert.Null(win.SessionContext.AvailableUpdate);
            Assert.Equal($"v{AppUpdater.Current}", win.FindControl<TextBlock>("TxtSideVersion")!.Text);

            await win.CheckUpdateAsync(manual: false);
            Assert.Equal(stable.Version, win.SessionContext.AvailableUpdate?.Version);
            Assert.Equal(new[] { true, false }, pedidos);
        }
        finally
        {
            win.ExitApp();
        }
    }

    [AvaloniaFact]
    public async Task L063_fechar_durante_carregamento_inicial_impede_continuacao_tardia()
    {
        using var inventoryStarted = new ManualResetEventSlim(false);
        using var releaseInventory = new ManualResetEventSlim(false);
        using var monitor = new SensorMonitor();
        var settings = new AppSettings
        {
            CloseToTray = false,
            AutoGameMode = false,
            BoostKeepAfterExit = false,
            UpdateTriedVersion = "99.0.0",
        };
        foreach (var action in Enum.GetValues<HotkeyAction>())
            GlobalHotkeys.Disable(settings, action);
        var win = new MainWindow(settings, monitor, null);
        var dash = Assert.IsType<DashPage>(win.PageHost.Content);
        string initialSubtitle = dash.Dash!.Subtitle;
        win.InventoryHooks = new MainWindow.StartupInventoryHooks
        {
            SystemInfo = () =>
            {
                inventoryStarted.Set();
                releaseInventory.Wait(TimeSpan.FromSeconds(10));
                return new List<InfoNode>();
            },
            Gpus = () => new List<GpuInfo>(),
            CpuName = () =>
            {
                releaseInventory.Wait(TimeSpan.FromSeconds(10));
                return "CPU de teste";
            },
            Sensors = _ => Task.CompletedTask,
        };
        try
        {
            win.Show();
            var enteredDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (!inventoryStarted.IsSet && DateTime.UtcNow < enteredDeadline)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }
            Assert.True(inventoryStarted.IsSet, "O inventário falso deveria ter começado.");
            Dispatcher.UIThread.RunJobs();

            win.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(win.IsVisible);
            Assert.False(win.HasToast);
            Assert.False(win.SessionContext.HardwareReady);
            Assert.Null(win.SessionContext.Intelligence);

            releaseInventory.Set();
            var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(700);
            while (DateTime.UtcNow < deadline)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10);
            }
            Dispatcher.UIThread.RunJobs();

            Assert.False(win.SessionContext.HardwareReady, "Não deveria haver ação automática depois de encerrar.");
            Assert.True(win.SessionContext.Intelligence is null, "Nenhum serviço deveria ser criado depois de encerrar.");
            Assert.Null(win.SessionContext.GameMode);
            Assert.Equal(initialSubtitle, dash.Dash!.Subtitle);
            Assert.False(win.HasToast, "Nenhuma mensagem deveria aparecer depois de encerrar.");
        }
        finally
        {
            releaseInventory.Set();
            win.ExitApp();
        }
    }
}
