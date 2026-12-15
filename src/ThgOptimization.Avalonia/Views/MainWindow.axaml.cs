using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using ThgOptimization.Core.Intelligence;
using ThgOptimization.Core.Performance;
using ThgOptimization.Infrastructure;
using ThgOptimization.Infrastructure.Intelligence;
using ThgOptimization.Services;
using ThgOptimization.ViewModels;
using ThgOptimization.Views.Pages;

namespace ThgOptimization.Views;

public partial class MainWindow : Window
{
    private static readonly (string Area, string Title, string Keywords)[] SearchCatalog =
    {
        ("Dash", "Início · Visão geral e GAME BOOST", "inicio painel resumo game boost ram overlay agente"),
        ("Games", "Jogos · GAME BOOST, Biblioteca, PresentMon e Intelligence", "jogos steam epic xbox riot gog presentmon gargalo ia sessoes historico"),
        ("Optimize", "Otimizar · TURBO, Ajustes Permanentes, Sessão e Apps", "turbo tweaks ajustes permanentes seguranca limpeza startup drivers apps winget"),
        ("Optimize:Ddu", "DDU · Limpeza cirúrgica de driver de vídeo (NVIDIA, AMD, Intel)", "ddu driver video nvidia amd intel modo seguranca shader cache remover"),
        ("Optimize:Recovery", "Restaurar · Central de Restauração (desfazer o que o tHg mudou)", "restaurar desfazer reverter voltar original backup recuperar recovery"),
        ("Optimize:Shield", "SHIELD · Segurança Amigável para Gamer & Cofre AES-256-GCM", "shield seguranca antivirus defender cofre criptografia anti-cheat"),
        ("Hardware", "Meu PC · Sensores ao vivo, Fans, GPU, Discos NVMe S.M.A.R.T. e Rede", "sensores temperatura clock sistema placa video gpu disco nvme smart fan curva rede ping"),
        ("Bench", "Testes · Validador Antes × Depois, RAM, Stress, Disco e Latência", "benchmark validador antes depois ram simd stress dpc latencia disco"),
        ("Peripherals", "Periféricos · RGB, LCD Studio, USB, Fantasmas e Portas COM", "usb fantasmas com rgb openrgb lian li lcd studio tela turzx turing"),
        ("Settings", "Configurações · Tema, Atalhos, Atualizações (beta), Cofre, Agente e Autoteste", "tema claro escuro obsidian atualizacao beta cofre memoria log agente atalho atalhos teclado hotkey autoteste"),
    };

    private static readonly Geometry MaxIconGeometry = Geometry.Parse("M 0,0 H 10 V 10 H 0 V 0 Z M 1,1 V 9 H 9 V 1 H 1 Z");
    private static readonly Geometry RestoreIconGeometry = Geometry.Parse("M 2,0 H 10 V 8 H 8 V 10 H 0 V 2 H 2 V 0 Z M 3,1 V 2 H 8 V 7 H 9 V 1 H 3 Z M 1,3 V 9 H 7 V 3 H 1 Z");

    private readonly AppSettings _settings;
    private readonly SensorMonitor _monitor;
    private readonly IClassicDesktopStyleApplicationLifetime? _desktop;
    private readonly FrameMonitor _frames;
    private readonly AppSessionContext _ctx;
    private readonly MainViewModel _vm;
    private readonly BoostTransitionCoordinator _boost;
    private readonly Dictionary<string, Control> _pageCache = new();
    private readonly DispatcherTimer _tickTimer;
    private readonly TickGuard _tickGuard = new("janela");
    private bool _tickRunning;
    private bool? _topBoostDrawn;

    private readonly Func<bool, CancellationToken, Task<UpdateInfo?>> _updateCheck;
    private readonly bool _updateCheckInjected;
    private readonly AppUpdater.UpdateCheckSession _updates;
    private readonly Func<UpdateInfo, IProgress<double>, CancellationToken, Task<string>> _downloadUpdate;
    private readonly Action<string, UpdateInfo> _runInstaller;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _updateLock = new();
    private Task _updateOperation = Task.CompletedTask;
    private bool _updateBusy;
    private UpdateOperationState _updateState;
    private TrayIcon? _tray;
    private NativeMenuItem? _trayStartupItem;
    private int _startupStateGeneration;
    private bool _startupToggleInProgress;
    private bool _lastStartWithWindowsState;
    private ToastWindow? _toast;
    private OverlayWindow? _overlay;
    private volatile bool _exiting;
    private Task _startupTask = Task.CompletedTask;
    private bool _shutdownFinished;
    private bool _hardwareLoadStarted;
    private bool _agentStartAttempted;
    private bool _usingRustOverlay;
    private int _overlayPushInFlight;
    private DateTime? _hiddenSince, _lastMemoryTrim;
    private long _lastHotplugTick;
    private IntPtr _hwnd, _prevWndProc;
    private WndProcDelegate? _wndProcDelegate;

    internal sealed class StartupInventoryHooks
    {
        public required Func<List<InfoNode>> SystemInfo { get; init; }
        public required Func<List<GpuInfo>> Gpus { get; init; }
        public required Func<string> CpuName { get; init; }
        public required Func<CancellationToken, Task> Sensors { get; init; }
    }

    internal IReadOnlyCollection<string> InstantiatedPages => _pageCache.Keys;
    internal string CurrentArea { get; private set; } = "";
    internal AppSessionContext SessionContext => _ctx;
    internal StartupInventoryHooks? InventoryHooks { get; set; }
    internal bool HasToast => _toast != null;

    public MainWindow() : this(new AppSettings(), new SensorMonitor(), null, null) { }

    public MainWindow(AppSettings settings, SensorMonitor monitor, IClassicDesktopStyleApplicationLifetime? desktop)
        : this(settings, monitor, desktop, null) { }

    public MainWindow(AppSettings settings, SensorMonitor monitor, IClassicDesktopStyleApplicationLifetime? desktop, IServiceProvider? services)
        : this(settings, monitor, desktop, services, null) { }

    public MainWindow(AppSettings settings, SensorMonitor monitor, IClassicDesktopStyleApplicationLifetime? desktop, IServiceProvider? services,
        IStartWithWindowsBackend? startWithWindows, Func<bool>? agentActive = null, Func<Task<bool>>? stopAgent = null)
    {
        _settings = settings;
        _monitor = monitor;
        _desktop = desktop;
        _frames = services?.GetService<FrameMonitor>() ?? new FrameMonitor();
        var rgb = services?.GetService<RgbEngine>() ?? new RgbEngine();
        var updateCheck = services?.GetService<Func<bool, CancellationToken, Task<UpdateInfo?>>>();
        _updateCheck = updateCheck ?? ((beta, ct) => AppUpdater.CheckAsync(ct, beta));
        _updateCheckInjected = updateCheck != null;
        _updates = new AppUpdater.UpdateCheckSession(_updateCheck);
        var updateDownload = services?.GetService<Func<UpdateInfo, IProgress<double>, CancellationToken, Task<string>>>();
        _downloadUpdate = updateDownload ?? ((u, progress, ct) => AppUpdater.DownloadAsync(u, progress, ct));
        var updateInstall = services?.GetService<Action<string, UpdateInfo>>();
        _runInstaller = updateInstall ?? ((file, u) => AppUpdater.RunInstaller(file, u));
        var confirm = services?.GetService<Func<string, string, string, string?, Task<bool>>>();
        var info = services?.GetService<Func<string, string, Task>>();

        _ctx = new AppSessionContext
        {
            Settings = settings,
            Monitor = monitor,
            Frames = _frames,
            Rgb = rgb,
            StartWithWindowsBackend = startWithWindows ?? WindowsStartupBackend.Instance,
            AgentActive = agentActive ?? (() => AgentClient.IsPipePresent()),
            StopAgentAsync = stopAgent ?? (async () => (await AgentClient.ShutdownAsync(timeoutMs: 1000).ConfigureAwait(false))?.Ok == true),
            AppExePath = Environment.ProcessPath ?? "",
            StartWithWindowsChanged = enabled => Dispatcher.UIThread.Post(() =>
            {
                _startupStateGeneration++;
                _lastStartWithWindowsState = enabled;
                if (_trayStartupItem != null) _trayStartupItem.IsChecked = enabled;
            }),
            ConfirmAsync = confirm ?? ((title, msg, yes, no) => DialogWindow.ConfirmAsync(this, title, msg, yes, no)),
            InfoAsync = info ?? ((title, msg) => DialogWindow.InfoAsync(this, title, msg)),
            UpdateChannelChanged = InvalidateUpdateOffer,
            Toast = (title, msg) => Dispatcher.UIThread.Post(() => ShowToast(title, msg)),
            NavigateTo = area => Dispatcher.UIThread.Post(() => NavigateTo(area)),
            RefreshDashboard = () => Dispatcher.UIThread.Post(() => { if (_pageCache.TryGetValue("Dash", out var d) && d is ILazyPage lp) lp.OnActivated(); }),
            CheckUpdateManualAsync = () => CheckUpdateAsync(manual: true),
            ToggleOverlay = () => Dispatcher.UIThread.Post(ToggleOverlayFromTray),
            ToggleBoostAsync = ToggleBoostAsync,
            HotkeyActive = IsHotkeyActive,
            TryRebindHotkey = TryRebindHotkey,
            ResetHotkey = ResetHotkey,
            DisableHotkey = DisableHotkey,
            SuspendHotkeys = suspend => { if (suspend) UnregisterAllHotkeys(); else RegisterAllHotkeys(); },
            CollectGpus = services?.GetService<Func<List<GpuInfo>>>(),
            TimeProvider = services?.GetService<TimeProvider>() ?? TimeProvider.System,
            OcServicesFactory = services?.GetService<Func<AppSessionContext, GpuInfo?, StressSensors, OcServices>>(),
        };
        _ctx.Fans = new FanService(settings, monitor, (t, m) => ShowToast(t, m));
        _ctx.Lcd = new LcdService(settings, monitor, () => _ctx.GameMode?.Active == true, () => IsActive);
        _boost = new BoostTransitionCoordinator(() => _settings.AutoGameMode, ApplyBoostAsync, RevertBoostAsync);
        _vm = new MainViewModel(_ctx);
        DataContext = _vm;

        InitializeComponent();
        AddHandler(KeyDownEvent, MainWindow_KeyDown, RoutingStrategies.Tunnel);

        TxtSideVersion.Text = $"v{AppUpdater.Current}";
        NavigateTo("Dash");
        RefreshTopBoostPill();

        _tickTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tickTimer.Tick += async (_, _) =>
        {
            // Um tique por vez: com sensores lentos (ou o PC carregado) o próximo chegava antes do anterior terminar.
            if (_tickRunning || _exiting) return;
            _tickRunning = true;
            try { await _tickGuard.StepAsync("tique", MainTickAsync); }
            finally { _tickRunning = false; }
        };
        _tickTimer.Start();

        ThemeManager.Changed += ApplyDwmThemeAttributes;
        Opened += (_, _) => _startupTask = RunStartupAsync(_lifetime.Token);
        Activated += (_, _) => { if (ThemeManager.Mode == ThemeManager.System) ThemeManager.SetMode(ThemeManager.System); };
        Closing += OnWindowClosing;
        // O catálogo já nasce com os descritores puros; a disponibilidade (WMI de PCI) termina em segundo plano sem segurar a janela.
        _ = _ctx.EnsureTweaksReadyAsync();
    }

    private async Task RunStartupAsync(CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            StartupLog.Mark("MainWindow.Opened");
            StartupLog.Flush();
            // O segundo quadro só é pedido depois que o primeiro foi desenhado: a marca fica logo após a primeira pintura.
            // O medir.yml lê esta linha e compara com a meta de 1,5 s.
            RequestAnimationFrame(_ => RequestAnimationFrame(_ => StartupLog.Mark("Primeira pintura")));
            // Retrato da memória com o app parado (o medir.yml mede aos 60 s): quanto é do .NET e o que foi carregado.
            _ = LogMemoryLaterAsync(ct);
            ApplyDwmThemeAttributes();
            InstallDeviceChangeHook();
            RegisterAllHotkeys();
            await ClaimOverlayHotkeyOwnershipAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (_exiting) return;
            await LoadHardwareAsync(ct);
            ct.ThrowIfCancellationRequested();
            if (_exiting) return;
            if (FirstRunAssistant.ShouldRun(_settings) && IsVisible)
            {
                try
                {
                    await new FirstRunAssistant(
                        (t, m, yes, no) => { ct.ThrowIfCancellationRequested(); return DialogWindow.ConfirmAsync(this, t, m, yes, no); },
                        area => { ct.ThrowIfCancellationRequested(); NavigateTo(area); },
                        () => { ct.ThrowIfCancellationRequested(); _settings.RequestSave(); },
                        SetStartWithWindows).RunAsync(_settings);
                    ct.ThrowIfCancellationRequested();
                    if (!_exiting && PageHost.Content is ILazyPage lp) lp.OnActivated();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (Exception ex) { if (!ct.IsCancellationRequested && !_exiting) AppLog.Warn("primeira abertura", ex); }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested && !_exiting) AppLog.Warn("abertura", ex); }
    }

    private static async Task LogMemoryLaterAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(55), ct);
            AppLog.Info("memória", DescribeMemoryWithSkia());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (RootFrame == null) return;
        if (change.Property == WindowStateProperty || change.Property == OffScreenMarginProperty)
        {
            bool max = WindowState == WindowState.Maximized;
            // Avalonia 12 corrigiu a janela estendida maximizada no Windows: só compensa o que ela mesma informar
            // como fora da tela (o 7 px fixo do Avalonia 11 deixaria uma faixa vazia).
            RootFrame.Padding = max ? OffScreenMargin : new Thickness(0);
            if (change.Property == WindowStateProperty)
            {
                IconWinMax.Data = max ? RestoreIconGeometry : MaxIconGeometry;
                ToolTip.SetTip(BtnWinMax, max ? "Restaurar tamanho" : "Maximizar");
                AutomationProperties.SetName(BtnWinMax, max ? "Restaurar tamanho" : "Maximizar");
            }
        }
    }

    internal bool IsExiting => _exiting;
    internal bool TrayAvailable => _tray is { IsVisible: true };
    internal void AttachTray(TrayIcon tray) => _tray = tray;

    private static string DescribeMemoryWithSkia()
    {
        string baseDesc = MemorySnapshot.Describe();
        try
        {
            const double Mb = 1024.0 * 1024.0;
            long resUsed = SkiaSharp.SKGraphics.GetResourceCacheTotalBytesUsed();
            long resLimit = SkiaSharp.SKGraphics.GetResourceCacheTotalByteLimit();
            long fontUsed = SkiaSharp.SKGraphics.GetFontCacheUsed();
            return $"{baseDesc}, cache Skia={resUsed / Mb:0.0}/{resLimit / Mb:0.0} MB, fontes Skia={fontUsed / Mb:0.0} MB";
        }
        catch (Exception ex)
        {
            AppLog.Debug("memória", ex);
            return baseDesc;
        }
    }

    // ---------------- Barra de título Fluent & Estado GAME BOOST ----------------

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2)
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        else
            BeginMoveDrag(e);
    }

    private void BtnWinMin_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void BtnWinMax_Click(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void BtnWinClose_Click(object? sender, RoutedEventArgs e) => Close();

    private async void BtnTopBoost_Click(object? sender, RoutedEventArgs e)
    {
        BtnTopBoost.IsEnabled = false;
        try { await ToggleBoostAsync(); }
        finally { BtnTopBoost.IsEnabled = true; RefreshTopBoostPill(); }
    }

    internal void RefreshTopBoostPill()
    {
        bool on = _ctx.BoostActive;
        _vm.RefreshBoostState();
        if (_topBoostDrawn == on) return;
        _topBoostDrawn = on;
        DrawTopBoost(on);
    }

    private void DrawTopBoost(bool on)
    {
        UiStyle.SetClass(BtnTopBoost, "Active", on);
        UiStyle.SetTone(DotTopBoost, on ? "Ok" : null);
        UiStyle.SetTone(TxtTopBoost, on ? "Ok" : null);
        TxtTopBoost.Text = on ? "GAME BOOST ATIVO" : "GAME BOOST OFF";
    }

    // ---------------- Navegação Lazy ----------------

    internal void NavigateTo(string target)
    {
        string area = target;
        string? sub = null;
        int colon = target.IndexOf(':');
        if (colon > 0)
        {
            area = target[..colon];
            sub = target[(colon + 1)..];
        }
        if (string.IsNullOrWhiteSpace(area)) area = "Dash";
        CurrentArea = area;

        if (!_pageCache.TryGetValue(area, out var page))
        {
            page = CreatePage(area);
            _pageCache[area] = page;
        }
        else if (page is ILazyPage lp)
        {
            lp.OnActivated();
        }

        if (page is OptimizePage opt && !string.IsNullOrEmpty(sub))
            opt.SelectTab(sub);

        PageHost.Content = page;

        TxtTopArea.Text = area switch
        {
            "Games" => "Jogos · GAME BOOST, Biblioteca & PresentMon",
            "Optimize" => sub switch
            {
                "Ddu" => "Otimizar e Proteger · DDU (Limpeza de Driver de Vídeo)",
                "Shield" => "Otimizar e Proteger · SHIELD & Cofre",
                "Turbo" => "Otimizar e Proteger · Auditoria TURBO",
                "Recovery" => "Otimizar e Proteger · Central de Restauração",
                _ => "Otimizar e Proteger",
            },
            "Hardware" => "Meu PC · Sensores, Fans, GPU & Discos",
            "Bench" => "Testes · Validação Antes × Depois",
            "Peripherals" => "Periféricos · RGB, LCD Studio & USB",
            "Settings" => "Configurações",
            _ => "Início · Visão geral",
        };

        foreach (var btn in new[] { NavDash, NavGames, NavOptimize, NavHardware, NavBench, NavPeripherals, NavSettings })
        {
            btn.Classes.Remove("Active");
            if (Equals(btn.Tag, area)) btn.Classes.Add("Active");
        }
    }

    private Control CreatePage(string area) => area switch
    {
        "Games" => new GamesPage(_ctx),
        "Optimize" => new OptimizePage(_ctx),
        "Hardware" => new HardwarePage(_ctx),
        "Bench" => new BenchPage(_ctx),
        "Peripherals" => new PeripheralsPage(_ctx),
        "Settings" => new SettingsPage(_ctx),
        _ => new DashPage(_ctx),
    };

    private void Nav_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string area }) NavigateTo(area);
    }

    // ---------------- Busca Rápida Ctrl+K ----------------

    internal void OpenSearchPalette()
    {
        SearchOverlay.IsVisible = true;
        PopulateSearchResults("");
        TxtGlobalSearch.Text = "";
        TxtGlobalSearch.Focus();
    }

    internal IReadOnlyList<string> FilterSearch(string query)
    {
        return SearchCatalog
            .Where(x => string.IsNullOrWhiteSpace(query)
                     || x.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                     || x.Keywords.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Area)
            .ToList();
    }

    private void PopulateSearchResults(string query)
    {
        SearchResults.Children.Clear();
        foreach (var item in SearchCatalog.Where(x =>
                     string.IsNullOrWhiteSpace(query)
                     || x.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
                     || x.Keywords.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            var btn = new Button
            {
                Classes = { "NavItem" },
                Content = item.Title,
            };
            string target = item.Area;
            btn.Click += (_, _) =>
            {
                SearchOverlay.IsVisible = false;
                NavigateTo(target);
            };
            SearchResults.Children.Add(btn);
        }
    }

    private void MainWindow_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_ctx.CapturingHotkey) return; // Configurações está gravando um atalho: a tecla é dela.
        if (e.Key == Key.K && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            if (SearchOverlay.IsVisible) SearchOverlay.IsVisible = false;
            else OpenSearchPalette();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && SearchOverlay.IsVisible)
        {
            SearchOverlay.IsVisible = false;
            e.Handled = true;
        }
        else if (!SearchOverlay.IsVisible && AreaForShortcut(e.Key, e.KeyModifiers) is { } area)
        {
            NavigateTo(area);
            e.Handled = true;
        }
    }

    private void BtnOpenSearch_Click(object? sender, RoutedEventArgs e) => OpenSearchPalette();
    private void TxtGlobalSearch_TextChanged(object? sender, TextChangedEventArgs e) => PopulateSearchResults(TxtGlobalSearch.Text ?? "");
    private void SearchBackdrop_PointerPressed(object? sender, PointerPressedEventArgs e) => SearchOverlay.IsVisible = false;
    private void SearchCard_PointerPressed(object? sender, PointerPressedEventArgs e) => e.Handled = true;

    // ---------------- Hardware, Agente e Game Boost ----------------

    private async Task LoadHardwareAsync(CancellationToken ct)
    {
        if (_hardwareLoadStarted) return;
        _hardwareLoadStarted = true;
        ct.ThrowIfCancellationRequested();
        if (_exiting) return;

        var hooks = InventoryHooks;
        var infoTask = Task.Run(() =>
        {
            try
            {
                var info = hooks is not null ? hooks.SystemInfo() : SystemInfoCollector.Collect();
                if (!ct.IsCancellationRequested && !_exiting) _ctx.SystemInfo = info;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) { if (!ct.IsCancellationRequested && !_exiting) AppLog.Warn("sistema", ex); }
        });

        // Abrir os sensores é lento e vai para o fundo. A primeira leitura é chamada daqui, da janela: o RefreshAsync já lê
        // o hardware em segundo plano e só aplica nas linhas (Rows, PropertyChanged) de volta na janela. Chamá-lo de dentro
        // do Task.Run fazia a lista mudar numa thread do pool enquanto a janela a percorria.
        var sensorTask = hooks is not null ? hooks.Sensors(ct) : SensorStartupAsync(ct);
        async Task SensorStartupAsync(CancellationToken token)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                await _monitor.OpenAsync();
                token.ThrowIfCancellationRequested();
                await _monitor.RefreshAsync(light: false);
                token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested && !_exiting) AppLog.Error("sensores", ex); }
        }

        async Task AutoApplyOcProfileAsync(CancellationToken token)
        {
            // Perfil 1 de energia/teto da GPU NVIDIA, se o usuário pediu. Cancelado sozinho se o PC travou ou o driver caiu depois do último ajuste.
            if (token.IsCancellationRequested || _exiting) return;
            if (_settings.OcAutoProfile < 0 || !SensorMonitor.IsElevated) return;
            var gpu = _ctx.Gpus?.FirstOrDefault(g => g.Vendor == "NVIDIA" && g.NvmlHandle != IntPtr.Zero);
            if (gpu == null) return;
            try
            {
                string? msg = await Task.Run(() => ViewModels.OcViewModel.AutoApply(_settings, new Core.Oc.NvmlGpuTuningDevice(gpu.NvmlHandle),
                    Core.Oc.OcRisk.HardwareId(gpu.Vendor, gpu.Name), Core.Oc.OcWatchdog.BlockReason, Core.Oc.OcWatchdog.Arm, Core.Oc.OcWatchdog.Disarm));
                token.ThrowIfCancellationRequested();
                if (_exiting) return;
                _settings.Save();
                if (msg != null) { AppLog.Info("oc", msg); ShowToast("Perfil de overclock", msg); }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested && !_exiting) AppLog.Error("oc", ex); }
        }

        var gpuTask = Task.Run(() =>
        {
            try
            {
                var gpus = hooks is not null ? hooks.Gpus() : GpuInfoCollector.Collect();
                if (!ct.IsCancellationRequested && !_exiting) _ctx.Gpus = gpus;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception ex) { if (!ct.IsCancellationRequested && !_exiting) AppLog.Warn("gpu", ex); }
        });

        var cpuTask = Task.Run(() =>
        {
            try
            {
                string cpu = hooks is not null ? hooks.CpuName() : NativeSystemInfo.ReadCpuName() ?? "";
                if (!ct.IsCancellationRequested && !_exiting) _ctx.CpuName = cpu;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        });

        await Task.WhenAll(infoTask, sensorTask, gpuTask, cpuTask);
        ct.ThrowIfCancellationRequested();
        if (_exiting) return;
        await AutoApplyOcProfileAsync(ct);
        ct.ThrowIfCancellationRequested();
        if (_exiting) return;
        _ctx.NotifyHardwareReady();
        ct.ThrowIfCancellationRequested();
        if (_exiting) return;

        try
        {
            _ctx.Intelligence = new IntelligenceService(_settings);
            if (_settings.AutoGameMode)
                await StartGameModeEngineAsync(ct);
            else if (GameBoostSession.HasPendingSession(_settings))
                await ResumePendingBoostAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested && !_exiting) AppLog.Warn("intelligence", ex); }

        ct.ThrowIfCancellationRequested();
        if (_exiting) return;
        EnsureAgentRunningAsync();
        _ = StartUpdateCheckAsync();
        _ctx.RefreshDashboard();
        RefreshTopBoostPill();
        if (PageHost.Content is ILazyPage lp) lp.OnActivated();
    }

    private async Task StartGameModeEngineAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (_exiting) return;
        if (_ctx.GameMode != null) return;
        var gm = new GameModeEngine(_settings);
        gm.CpuName = _ctx.CpuName;
        gm.Notify += (title, msg) => _ctx.Toast(title, msg);
        _ctx.GameMode = gm;
        // A varredura das lojas lê disco e registro: fora da thread da janela. O motor já vale com a lista de perfis do driver.
        var custom = _settings.CopyList(x => x.CustomGames);
        try
        {
            var library = await Task.Run(() => GameLibrary.ScanCached(custom));
            ct.ThrowIfCancellationRequested();
            if (!_exiting && ReferenceEquals(_ctx.GameMode, gm)) gm.SetLibrary(library);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested && !_exiting) AppLog.Warn("modo jogo", ex); }
    }

    private async Task ResumePendingBoostAsync(CancellationToken ct)
    {
        try
        {
            await _ctx.EnsureTweaksReadyAsync();
            ct.ThrowIfCancellationRequested();
            if (_exiting || _settings.AutoGameMode || !GameBoostSession.HasPendingSession(_settings)) return;
            var pendingRes = await Task.Run(() => GameBoostSession.ResumePendingOnStartup(_settings, _ctx.Tweaks));
            ct.ThrowIfCancellationRequested();
            if (_exiting || pendingRes is null) return;
            _ctx.LastBoostRevert = pendingRes;
            ShowToast(
                pendingRes.PendingCount == 0 && pendingRes.Notes.Count == 0 ? "GAME BOOST restaurado" : "Pendências do GAME BOOST",
                GameBoostSession.FormatRevertSummary(pendingRes));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested && !_exiting) AppLog.Warn("boost", ex); }
    }

    private async Task ApplyBoostAsync()
    {
        await _ctx.EnsureTweaksReadyAsync();
        bool laptop = GamerAudit.Power().HasBattery;
        bool hasNv = _ctx.Gpus.Any(g => g.Vendor == "NVIDIA");
        var report = await Task.Run(() => GamerBoostOrchestrator.Execute(
            _settings, _ctx.Tweaks, _ctx.CpuName, laptop, hasNv, SensorMonitor.IsElevated));
        _settings.Save();
        await StartGameModeEngineAsync();
        ShowToast("GAME BOOST ligado", report.Summary);
    }

    private async Task RevertBoostAsync()
    {
        await _ctx.EnsureTweaksReadyAsync();
        var res = await Task.Run(() => GameBoostSession.RevertDetailed(_settings, _ctx.Tweaks));
        _ctx.LastBoostRevert = res;
        _settings.AutoGameMode = false;
        _settings.Save();
        _ctx.GameMode?.Dispose();
        _ctx.GameMode = null;
        ShowToast(
            res.PendingCount == 0 && res.Notes.Count == 0 ? "GAME BOOST desligado" : "GAME BOOST desligado (com pendências)",
            GameBoostSession.FormatRevertSummary(res));
    }

    public async Task ToggleBoostAsync()
    {
        await _boost.ToggleAsync();
        if (AgentClient.IsPipePresent())
            _ = Task.Run(() => AgentClient.SetGameBoostAsync(_settings.AutoGameMode));
        _ctx.RefreshDashboard();
        RefreshTopBoostPill();
        if (PageHost.Content is ILazyPage lp) lp.OnActivated();
    }

    public Task ToggleBoostFromTrayAsync() => ToggleBoostAsync();

    public void ToggleOverlayFromTray()
    {
        _ctx.OverlayActive = !_ctx.OverlayActive;
        if (_ctx.OverlayActive)
        {
            _frames.Start();
            if (AgentClient.IsPipePresent())
            {
                _ = Task.Run(async () =>
                {
                    var resp = await AgentClient.SetOverlayVisibleAsync(true).ConfigureAwait(false);
                    if (resp is { Ok: true })
                    {
                        _usingRustOverlay = true;
                        Dispatcher.UIThread.Post(() => _overlay?.Hide());
                        await PushOverlayMetricsToAgentAsync().ConfigureAwait(false);
                        return;
                    }
                    Dispatcher.UIThread.Post(ShowFallbackAvaloniaOverlay);
                });
            }
            else
            {
                ShowFallbackAvaloniaOverlay();
            }
        }
        else
        {
            bool wasRust = _usingRustOverlay;
            _usingRustOverlay = false;
            _overlay?.Hide();
            if (!_settings.AutoGameMode) _frames.Stop();
            if (wasRust && AgentClient.IsPipePresent())
                _ = Task.Run(() => AgentClient.SetOverlayVisibleAsync(false));
        }
        _ctx.RefreshDashboard();
        RefreshTopBoostPill();
        if (PageHost.Content is ILazyPage lp) lp.OnActivated();
    }

    private void ShowFallbackAvaloniaOverlay()
    {
        if (!_ctx.OverlayActive) return;
        _usingRustOverlay = false;
        _overlay ??= new OverlayWindow();
        _overlay.Show();
        _overlay.UpdateMetrics(_frames.GetForegroundStats(), _monitor, _settings.OverlayLayout);
    }

    private async Task PushOverlayMetricsToAgentAsync()
    {
        if (!_ctx.OverlayActive || !_usingRustOverlay) return;
        if (Interlocked.CompareExchange(ref _overlayPushInFlight, 1, 0) != 0) return;
        try
        {
            var stats = _frames.GetForegroundStats();
            await AgentClient.UpdateOverlayMetricsAsync(
                stats?.Fps ?? 0,
                stats?.Low1Fps ?? 0,
                stats?.FrameTimeMs ?? 0,
                _monitor.GpuTemperature,
                _monitor.CpuTemperature,
                stats?.ProcessName).ConfigureAwait(false);
        }
        catch (Exception ex) { AppLog.Debug("overlay-ipc", ex); }
        finally { Interlocked.Exchange(ref _overlayPushInFlight, 0); }
    }

    public void PurgeRamFromTray()
    {
        _ = Task.Run(async () =>
        {
            if (AgentClient.IsPipePresent())
            {
                var agent = await AgentClient.PurgeStandbyRamAsync().ConfigureAwait(false);
                if (agent is { Ok: true })
                {
                    _ctx.Toast("Memória RAM", $"Memória em espera limpa pelo agente: {agent.FreedBytes / 1048576.0:N0} MB liberados.");
                    return;
                }
            }
            var (ok, freed, err) = Optimizer.PurgeMemoryLists();
            _ctx.Toast("Memória RAM", ok
                ? $"Memória limpa: {freed / 1048576.0:N0} MB liberados."
                : $"Sem privilégio para limpar standby list ({err}). Ative o agente em Configurações.");
        });
    }

    private void EnsureAgentRunningAsync()
    {
        if (_agentStartAttempted) return;
        _agentStartAttempted = true;
        _ = Task.Run(async () =>
        {
            try
            {
                if (_exiting) return;
                var resultado = await AgentIpc.EnsureAgentRunningResultAsync(elevate: false, parentPid: Environment.ProcessId).ConfigureAwait(false);
                if (_exiting) return;
                if (resultado != AgentIpcOutcome.Ok)
                {
                    AppLog.Info("agente", $"ThgAgent indisponível ({AgentIpc.Code(resultado)}).");
                    return;
                }
                if (await AgentClient.GetStatusAsync().ConfigureAwait(false) is { Ok: true, Status: { } st } && !_exiting)
                    AppLog.Info("agente", $"ThgAgent ativo (PID {st.Pid}, {st.PrivateMb} MB privados).");
            }
            catch (Exception ex) { if (!_exiting) AppLog.Warn("agente", ex); }
        });
    }

    /// <summary>
    /// Ao sair, a UI não desliga o agente: o elevado (tarefa agendada) precisa continuar vivo para a próxima abertura, e o que
    /// a própria UI iniciou recebeu --parent-pid e sai sozinho quando ela fecha. Só some com o overlay e encerra o boost dele.
    /// </summary>
    private static void ReleaseAgentBestEffort(bool stopBoost)
    {
        if (!AgentClient.IsPipePresent()) return;
        try
        {
            Task.Run(async () =>
            {
                await AgentClient.SetOverlayVisibleAsync(false, timeoutMs: 250).ConfigureAwait(false);
                if (stopBoost) await AgentClient.SetGameBoostAsync(false, timeoutMs: 250).ConfigureAwait(false);
            }).Wait(TimeSpan.FromMilliseconds(700));
        }
        catch (Exception ex) { AppLog.Debug("agente", ex); }
    }

    // ---------------- Ciclo 1s / 5s ----------------

    internal bool AlertsEnabled => _settings.AlertsEnabled;

    internal void OpenAreaFromTray(string area)
    {
        ShowFromTray();
        NavigateTo(area);
    }

    internal bool ToggleAlertsFromTray()
    {
        _settings.AlertsEnabled = !_settings.AlertsEnabled;
        _settings.RequestSave();
        if (PageHost.Content is SettingsPage sp) sp.OnActivated();
        return _settings.AlertsEnabled;
    }

    internal Task<bool> ReadStartWithWindowsEnabledAsync() =>
        Task.Run(() => StartWithWindows.IsEnabled(_ctx.StartWithWindowsBackend));

    internal StartWithWindowsResult SetStartWithWindows(bool enabled) =>
        StartWithWindows.SetEnabled(_ctx.StartWithWindowsBackend, enabled, _ctx.AppExePath);

    internal void AttachTrayStartupItem(NativeMenuItem item)
    {
        _trayStartupItem = item;
        bool fromRun = StartWithWindows.IsEnabledFromRun(_ctx.StartWithWindowsBackend);
        _lastStartWithWindowsState = fromRun;
        item.IsChecked = fromRun;
        int generation = ++_startupStateGeneration;
        _ = Task.Run(() =>
        {
            bool enabled;
            try { enabled = StartWithWindows.IsEnabled(_ctx.StartWithWindowsBackend); }
            catch (Exception ex)
            {
                AppLog.Debug("inicializacao", ex);
                return;
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (generation != _startupStateGeneration) return;
                _lastStartWithWindowsState = enabled;
                if (ReferenceEquals(_trayStartupItem, item)) item.IsChecked = enabled;
            });
        });
    }

    internal Task<StartWithWindowsResult> ToggleStartWithWindowsFromTrayAsync()
    {
        if (_startupToggleInProgress)
            return Task.FromResult(StartWithWindowsResult.Failure(_lastStartWithWindowsState, ""));
        _startupToggleInProgress = true;
        int generation = ++_startupStateGeneration;
        var tcs = new TaskCompletionSource<StartWithWindowsResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = Task.Run(() =>
        {
            StartWithWindowsResult result;
            try
            {
                bool current = StartWithWindows.IsEnabled(_ctx.StartWithWindowsBackend);
                result = SetStartWithWindows(!current);
            }
            catch (Exception ex)
            {
                AppLog.Warn("inicializacao", ex);
                result = StartWithWindowsResult.Failure(_lastStartWithWindowsState,
                    "Não foi possível alterar a opção \"Iniciar com o Windows\".");
            }
            Dispatcher.UIThread.Post(() =>
            {
                _startupToggleInProgress = false;
                _lastStartWithWindowsState = result.Enabled;
                if (generation == _startupStateGeneration && _trayStartupItem != null)
                    _trayStartupItem.IsChecked = result.Enabled;
                if (PageHost.Content is SettingsPage sp) sp.OnActivated();
                tcs.TrySetResult(result);
            });
        });
        return tcs.Task;
    }

    internal bool IsAgentActive => _ctx.AgentActive();

    internal async Task ExitAndStopAgentAsync()
    {
        try { await _ctx.StopAgentAsync().ConfigureAwait(true); }
        catch (Exception ex) { AppLog.Debug("agente", ex); }
        ExitApp();
    }

    private readonly BackgroundAlerts _alerts = new();
    private DateTime _nextHealthCheck = DateTime.Now.AddMinutes(2);
    private bool _healthRunning;

    /// <summary>Temperatura a cada tique; disco e bateria a cada 6 h, em segundo plano. Desligável em Configurações.</summary>
    private void CheckAlerts()
    {
        if (!_settings.AlertsEnabled) return;
        if (_alerts.Temperature(_monitor.CpuTemperature, _monitor.GpuTemperature, DateTime.Now) is AppAlert a)
        {
            AppLog.Info("alertas", a.Title + ": " + a.Text);
            ShowToast(a.Title, a.Text);
        }
        if (DateTime.Now < _nextHealthCheck || _healthRunning) return;
        _nextHealthCheck = DateTime.Now.AddHours(6);
        _healthRunning = true;
        var rows = _monitor.RowsSnapshot();
        _ = Task.Run(() =>
        {
            try
            {
                var cards = DiskHealth.Read(rows);
                cards.AddRange(BatteryInfo.Read(rows));
                var (alerts, known) = BackgroundAlerts.HealthChanges(cards, _settings.CopyList(s => s.AlertHealthStates));
                _settings.Mutate(() => _settings.AlertHealthStates = known);
                _settings.RequestSave();
                foreach (var h in alerts)
                {
                    AppLog.Info("alertas", h.Title + ": " + h.Text);
                    Dispatcher.UIThread.Post(() => ShowToast(h.Title, h.Text));
                }
            }
            catch (Exception ex) { AppLog.Debug("alertas", ex); }
            finally { _healthRunning = false; }
        });
    }

    private async Task MainTickAsync()
    {
        bool hidden = !IsVisible || WindowState == WindowState.Minimized;
        bool busy = _ctx.GameMode?.Active == true || _ctx.StressActive;
        var interval = UiThrottle.MainTimerInterval(hidden && !_ctx.OverlayActive && !busy);
        if (_tickTimer.Interval != interval) _tickTimer.Interval = interval;

        try { await _monitor.RefreshAsync(light: hidden || busy); }
        catch (Exception ex) { AppLog.Debug("sensores", ex); }

        // Cópia local: o boost pode ser desligado (GameMode = null) enquanto o Tick roda em segundo plano.
        var gameMode = _ctx.GameMode;
        if (gameMode != null)
        {
            try { await Task.Run(() => gameMode.Tick(_frames)); }
            catch (Exception ex) { AppLog.Debug("modo jogo", ex); }
        }
        _ctx.Intelligence?.Observe(_ctx.GameMode, capturing: false);
        _ctx.Fans?.Tick(!hidden && PageHost.Content is HardwarePage { FansVisible: true });
        CheckAlerts();
        if (_tray != null)
        {
            bool stale = _monitor.IsOpen && _monitor.SampleAge > TimeSpan.FromSeconds(15);
            string tip = TrayMenu.Tooltip(stale ? null : _monitor.CpuTemperature, stale ? null : _monitor.GpuTemperature, _ctx.GameMode?.Active == true);
            if (_tray.ToolTipText != tip) _tray.ToolTipText = tip;
        }

        if (_ctx.OverlayActive)
        {
            if (_usingRustOverlay)
                _ = PushOverlayMetricsToAgentAsync();
            else if (_overlay != null)
                _overlay.UpdateMetrics(_frames.GetForegroundStats(), _monitor, _settings.OverlayLayout);
        }

        if (!hidden)
        {
            TxtSideStatus.Text =
                $"CPU {_monitor.CpuTemperature?.ToString("0") ?? "—"}°C · {_monitor.CpuLoad?.ToString("0") ?? "—"}%\n" +
                $"GPU {_monitor.GpuTemperature?.ToString("0") ?? "—"}°C · {_monitor.GpuCoreLoad?.ToString("0") ?? "—"}%";
        }

        RefreshTopBoostPill();
        if (!hidden && PageHost.Content is ILazyPage page)
            page.OnTick();

        var now = DateTime.Now;
        if (!hidden) _hiddenSince = null;
        else
        {
            _hiddenSince ??= now;
            if (MemoryTrimPolicy.ShouldTrim(now, _hiddenSince, _lastMemoryTrim, busy))
            {
                _lastMemoryTrim = now;
                _ = Task.Run(MemoryRelease.Trim);
            }
        }
    }

    // ---------------- Atualização Automática ----------------

    private enum UpdateOperationState { Idle, Checking, AwaitingDecision, Downloading }

    private void SetUpdateState(UpdateOperationState state)
    {
        lock (_updateLock) _updateState = state;
    }

    private async Task StartUpdateCheckAsync()
    {
        if (AppUpdater.Repo == null || _exiting) return;
        var ct = _lifetime.Token;
        if (Version.TryParse(_settings.UpdateTriedVersion, out var tried))
        {
            if (AppUpdater.Current >= tried)
            {
                _settings.UpdateTriedVersion = null;
                try { _settings.Save(); } catch (Exception ex) { AppLog.Warn("settings", ex); }
            }
            else
            {
                string? logPath = null;
                try { logPath = Path.Combine(SecureFolder.Get("update"), "instalacao.log"); } catch (Exception ex) { AppLog.Warn("secure-folder", ex); }
                AppLog.Info("atualização", $"a {tried} não foi instalada; continua na {AppUpdater.Current}" + (logPath != null ? $" (registro: {logPath})" : ""));
                ShowToast("Atualização não concluída", $"A {tried} não foi instalada e o tHg continua na {AppUpdater.Current}.");
            }
        }
        try { await Task.Delay(12_000, ct); }
        catch (OperationCanceledException) { return; }
        if (_settings.AutoCheckUpdates && !_exiting && !ct.IsCancellationRequested)
            await CheckUpdateAsync(manual: false);
    }

    public Task CheckUpdateAsync(bool manual)
    {
        TaskCompletionSource<bool> conclusao;
        lock (_updateLock)
        {
            if (_updateBusy) return _updateOperation;
            if (_exiting || _lifetime.IsCancellationRequested) return Task.CompletedTask;
            conclusao = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _updateOperation = conclusao.Task;
            _updateBusy = true;
            _updateState = UpdateOperationState.Checking;
        }
        _ = RunUpdateOperationAsync(manual, conclusao, _lifetime.Token);
        return conclusao.Task;
    }

    private async Task RunUpdateOperationAsync(bool manual, TaskCompletionSource<bool> conclusao, CancellationToken ct)
    {
        try
        {
            await CheckUpdateCoreAsync(manual, ct);
            conclusao.TrySetResult(true);
        }
        catch (OperationCanceledException)
        {
            conclusao.TrySetResult(true);
        }
        catch (Exception ex)
        {
            conclusao.TrySetException(ex);
        }
        finally
        {
            lock (_updateLock)
            {
                _updateBusy = false;
                _updateState = UpdateOperationState.Idle;
            }
        }
    }

    private async Task CheckUpdateCoreAsync(bool manual, CancellationToken ct)
    {
        if (_exiting || ct.IsCancellationRequested) return;
        bool beta = _settings.BetaUpdates;
        _updates.SetChannel(beta);
        if (_updates.CompatibleOffer(beta) is { } cached)
        {
            await InstallUpdateAsync(cached.Info, ask: true, ct);
            return;
        }
        if (AppUpdater.Repo == null && !_updateCheckInjected)
        {
            if (manual && !_exiting && !ct.IsCancellationRequested)
                await _ctx.InfoAsync("Atualizações", $"Você está na versão {AppUpdater.Current} (build local).");
            return;
        }
        if (manual) TxtSideVersion.Text = "Procurando…";
        AppUpdater.UpdateCheckResult result;
        try
        {
            result = await _updates.RefreshAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            if (_exiting || ct.IsCancellationRequested) return;
            TxtSideVersion.Text = $"v{AppUpdater.Current}";
            UiStyle.SetTone(TxtSideVersion, null);
            if (manual) await _ctx.InfoAsync("Atualizações", $"Não foi possível consultar o GitHub: {ex.Message}");
            return;
        }
        if (_exiting || ct.IsCancellationRequested) return;
        if (result.Superseded) return;

        _settings.LastUpdateCheck = DateTime.Now;
        _settings.Save();

        if (result.Offer is not { } offer)
        {
            _ctx.AvailableUpdate = null;
            TxtSideVersion.Text = $"v{AppUpdater.Current}";
            UiStyle.SetTone(TxtSideVersion, null);
            if (manual && !_exiting && !ct.IsCancellationRequested)
                await _ctx.InfoAsync("Atualizações", $"Você já está na versão mais nova ({AppUpdater.Current}).");
            return;
        }

        _ctx.AvailableUpdate = offer.Info;
        TxtSideVersion.Text = $"Atualizar para {offer.Info.Version} · clique";
        UiStyle.SetTone(TxtSideVersion, "AccentText");
        if (manual) await InstallUpdateAsync(offer.Info, ask: true, ct);
        else if (!_exiting && !ct.IsCancellationRequested)
            ShowToast("Nova versão do tHg", AppUpdater.AvailableMessage(offer.Info.Version));
    }

    private async Task InstallUpdateAsync(UpdateInfo u, bool ask, CancellationToken ct)
    {
        if (_exiting || ct.IsCancellationRequested) return;
        if (ask)
        {
            SetUpdateState(UpdateOperationState.AwaitingDecision);
            bool confirmado = await _ctx.ConfirmAsync(AppUpdater.ActionLabel(u.Version),
                $"Você está na {AppUpdater.Current}. O tHg baixa a atualização ({u.Size / 1048576.0:0} MB), instala e reabre sozinho.",
                "Atualizar", "Agora não");
            if (!confirmado || _exiting || ct.IsCancellationRequested) return;
        }
        if (_exiting || ct.IsCancellationRequested) return;
        SetUpdateState(UpdateOperationState.Downloading);
        try
        {
            var progress = new Progress<double>(p =>
            {
                if (_exiting || ct.IsCancellationRequested) return;
                Dispatcher.UIThread.Post(() =>
                {
                    if (_exiting || ct.IsCancellationRequested) return;
                    TxtSideVersion.Text = $"Baixando… {p:P0}";
                });
            });
            string file = await _downloadUpdate(u, progress, ct);
            if (_exiting || ct.IsCancellationRequested) return;
            TxtSideVersion.Text = "Instalando…";
            _settings.ResumeInTray = !IsVisible;
            _settings.UpdateTriedVersion = u.Version.ToString();
            _settings.Save();
            _runInstaller(file, u);
            await Task.Delay(150, ct);
            ExitApp();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            if (_exiting || ct.IsCancellationRequested) return;
            TxtSideVersion.Text = $"Atualizar para {u.Version}";
            if (ask) await _ctx.InfoAsync("Atualizações", $"A atualização não foi concluída: {ex.Message}");
        }
    }

    private void BtnSideVersion_Click(object? sender, RoutedEventArgs e) => _ = CheckUpdateAsync(manual: true);

    /// <summary>Ao trocar de canal, a oferta antiga deixa de valer: some o texto e o atalho de instalação.</summary>
    private void InvalidateUpdateOffer()
    {
        _updates.SetChannel(_settings.BetaUpdates);
        _ctx.AvailableUpdate = null;
        TxtSideVersion.Text = $"v{AppUpdater.Current}";
        UiStyle.SetTone(TxtSideVersion, null);
    }

    // ---------------- Bandeja, Toast e Ciclo de Vida ----------------

    public void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    public void StartInTray()
    {
        Show();
        if (TrayAvailable) Hide();
    }

    public void AnnounceUpdated()
    {
        if (_settings.ResumeInTray)
        {
            _settings.ResumeInTray = false;
            _settings.Save();
            StartInTray();
        }
        else Show();

        ShowToast("tHg Optimization atualizado", $"Agora na versão {AppUpdater.Current}.");
        string cur = AppUpdater.Current.ToString();
        if (WhatsNew.ShouldShow(_settings.LastSeenVersion, cur))
        {
            _settings.LastSeenVersion = WhatsNew.VersionKey(cur);
            _settings.Save();
            _ = DialogWindow.InfoAsync(this, $"O que há de novo na {_settings.LastSeenVersion}", WhatsNew.NotesFor(cur) ?? "");
        }
    }

    internal void ShowToast(string title, string message)
    {
        _toast ??= new ToastWindow();
        _toast.Notify(title, message);
    }

    private void OnWindowClosing(object? sender, CancelEventArgs e)
    {
        if (_exiting) return;
        if (_settings.CloseToTray)
        {
            e.Cancel = true;
            if (TrayAvailable)
            {
                Hide();
                return;
            }
            WindowState = WindowState.Minimized;
            return;
        }
        // Quando CloseToTray == false, encerrar de verdade sob ShutdownMode.OnExplicitShutdown (evita processo zumbi).
        e.Cancel = true;
        ExitApp();
    }

    public void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        try { _lifetime.Cancel(); } catch (ObjectDisposedException) { /* a janela já foi liberada */ }
        _tickTimer.Stop();
        ThemeManager.Changed -= ApplyDwmThemeAttributes;
        UnregisterAllHotkeys();
        ReleaseOverlayHotkeyOwnershipBestEffort();
        RemoveDeviceChangeHook();

        try { _tray?.Dispose(); _tray = null; } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
        try { Close(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }

        if (_startupTask.IsCompleted)
            FinishExit();
        else
            _ = FinishExitAfterStartupAsync(_startupTask);
    }

    private async Task FinishExitAfterStartupAsync(Task startup)
    {
        try { await startup; }
        catch (Exception ex) { AppLog.Debug("saida", ex); }
        FinishExit();
    }

    private void FinishExit()
    {
        if (_shutdownFinished) return;
        _shutdownFinished = true;

        try { _ctx.Intelligence?.Dispose(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
        try { _ctx.GameMode?.Dispose(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
        if (!_settings.BoostKeepAfterExit)
        {
            if (_settings.AutoGameMode || GameBoostSession.HasPendingSession(_settings))
                try { GameBoostSession.RevertDetailed(_settings, _ctx.Tweaks); } catch (Exception ex) { AppLog.Warn("boost", ex); }
            _settings.AutoGameMode = false;
        }
        if (!_settings.IncompleteLoad || _settings.TweakBackup.Count > 0)
            try { _settings.Save(); } catch (Exception ex) { AppLog.Warn("saida", ex); }
        try { _ctx.Rgb?.Dispose(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
        foreach (var cached in _pageCache.Values)
            if (cached is IDisposable disposable)
                try { disposable.Dispose(); } catch (Exception ex) { AppLog.Warn("saida", ex); }
        try { _overlay?.Close(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
        try { _toast?.Close(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
        try { _frames.Dispose(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
        try { _ctx.Lcd?.Dispose(); } catch (Exception ex) { AppLog.Warn("lcd", ex); }
        try { _ctx.Fans?.Dispose(); } catch (Exception ex) { AppLog.Warn("fans", ex); } // antes do monitor, que devolve as fans à BIOS
        try { _monitor.Dispose(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
        try { _settings.FlushSave(); } catch (Exception ex) { AppLog.Warn("settings", ex); }

        ReleaseAgentBestEffort(stopBoost: !_settings.BoostKeepAfterExit);

        _desktop?.Shutdown();
    }

    // ---------------- Win11 DWM & Hotplug WM_DEVICECHANGE ----------------

    private void ApplyDwmThemeAttributes()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            IntPtr h = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (h == IntPtr.Zero) return;
            int dark = ThemeManager.IsLight ? 0 : 1;
            int round = 2; // DWMWCP_ROUND
            DwmSetWindowAttribute(h, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
            DwmSetWindowAttribute(h, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
        }
        catch (Exception ex) { AppLog.Debug("dwm", ex); }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    private void InstallDeviceChangeHook()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            IntPtr h = TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
            if (h == IntPtr.Zero || _prevWndProc != IntPtr.Zero) return;
            _hwnd = h;
            _wndProcDelegate = WindowProc;
            IntPtr procPtr = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate);
            _prevWndProc = SetWindowLongPtr(_hwnd, -4 /* GWLP_WNDPROC */, procPtr);
        }
        catch (Exception ex) { AppLog.Debug("hotplug", ex); }
    }

    private void RemoveDeviceChangeHook()
    {
        if (!OperatingSystem.IsWindows() || _hwnd == IntPtr.Zero || _prevWndProc == IntPtr.Zero) return;
        try { SetWindowLongPtr(_hwnd, -4, _prevWndProc); } catch { /* restauração do WndProc no fechamento: melhor esforço */ }
        _prevWndProc = IntPtr.Zero;
        _hwnd = IntPtr.Zero;
    }

    private IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        const uint WM_DEVICECHANGE = 0x0219;
        if (msg == GlobalHotkeys.WmHotkey && GlobalHotkeys.FromId((int)wParam) is { } action)
        {
            // Fora do WndProc: o que o atalho faz pode abrir janela ou mexer em sensores.
            Dispatcher.UIThread.Post(() => OnHotkey(action));
            return IntPtr.Zero;
        }
        if (msg == WM_DEVICECHANGE && (int)wParam is 0x8000 or 0x8004 or 0x0007)
        {
            long now = Environment.TickCount64;
            if (now - _lastHotplugTick > 1000)
            {
                _lastHotplugTick = now;
                Dispatcher.UIThread.Post(() => _ = RefreshDevicesOnHotplugAsync());
            }
        }
        return _prevWndProc != IntPtr.Zero ? CallWindowProc(_prevWndProc, hWnd, msg, wParam, lParam) : IntPtr.Zero;
    }

    private async Task RefreshDevicesOnHotplugAsync()
    {
        try
        {
            var gpus = await Task.Run(() => _ctx.CollectGpus?.Invoke() ?? GpuInfoCollector.Collect());
            _ctx.Gpus = gpus;
        }
        catch (Exception ex) { AppLog.Warn("hotplug", ex); }
        _ctx.NotifyDevicesChanged();
    }

    [DllImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
