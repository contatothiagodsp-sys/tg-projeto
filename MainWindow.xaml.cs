using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using LibreHardwareMonitor.Hardware;
using ThgOptimization.UI.Services;
using ThgOptimization.UI.ViewModels;

namespace ThgOptimization;

public partial class MainWindow : Window
{
    private readonly SensorMonitor _monitor;
    private readonly DispatcherTimer _timer;

    // Placa de vídeo
    private List<GpuInfo> _gpus = new();
    private GpuInfo? _gpu;

    // Stress test
    private readonly StressTester _stress = new();
    private readonly List<double> _tempHistory = new();
    private const int HistoryLength = 300; // 5 min a 1 amostra/s
    private DateTime _stressStart;
    private TimeSpan _stressDuration;
    private double _tempLimit = 90;
    private float _stressMaxTemp;

    // Jogos
    private readonly AppSettings _settings;
    private readonly HowManyFpsClient _fpsApi = new();
    private List<GameRow> _gameRows = new();
    private ListCollectionView? _gameView;
    private CancellationTokenSource? _gameFetch;
    private string _cpuName = "", _gpuName = "";
    private double _cpuIdx = 80, _gpuIdx = 50;

    // Gargalo + overlay
    public sealed record MeterItem(string Label, string Value, double Fraction);
    private readonly FrameMonitor _frames = new();
    private BottleneckSession? _bnSession;
    private double _balanceRatio = 1;
    private OverlayWindow? _overlay;
    private DispatcherTimer? _overlayTimer;
    private bool _overlayReady;
    private const int HotkeyId = 0x5245; // "RE"

    // BENCH (alocação preguiçosa: só cria o buffer de render quando a página Benchmark ou OC usar)
    private BenchRenderer? _bench;
    private System.Windows.Media.Imaging.WriteableBitmap? _benchBitmap;
    private CancellationTokenSource? _benchCts;
    private DispatcherTimer? _benchTimer;
    private DateTime _benchStart;
    private string _benchPhase = "";
    private DateTime _benchPhaseStart;

    // OTIMIZA
    private List<BackgroundApp> _apps = new();
    private readonly List<Tweak> _tweaks; // só as definições; o estado é lido ao abrir a página
    private bool _optInit;
    /// <summary>Leitura dos ajustes em andamento, por página: um pedido novo cancela o anterior da mesma página.</summary>
    private readonly Dictionary<string, CancellationTokenSource> _tweakReads = new();

    // Stress de GPU (estilo FurMark)
    private readonly GpuBurn _burn = new();
    private bool _gpuBurnOn;
    private double _gpuTempLimit = 85;
    private float _gpuMaxTemp;
    private readonly List<double> _gpuTempHistory = new();

    private Brush Fg => (Brush)FindResource("Fg");
    private Brush Muted => (Brush)FindResource("Muted");

    private readonly CpuViewModel _cpuVm;

    /// <summary>Criada pelo contêiner de serviços (App.Services): configurações, sensores e ViewModels chegam prontos.</summary>
    public MainWindow(AppSettings settings, SensorMonitor monitor, NavigationService nav, CpuViewModel cpuVm)
    {
        _settings = settings;
        _monitor = monitor;
        _cpuVm = cpuVm;
        // Quem pede a página Bench por um atalho (ex.: botão na página da CPU) quer o benchmark, que agora fica recolhido.
        nav.Attach(page =>
        {
            if (page == "PageBench") BenchIndividual.IsExpanded = true;
            NavigateTo(page);
        });
        InitializeComponent();
        // Depois da montagem da janela: as consultas do WMI dos ajustes MSI (App.PrewarmDeviceKeys) rodaram em paralelo com ela.
        _tweaks = WindowsTweaks.All();
        UI.Services.UiFeedback.Register();
        PageCpu.DataContext = _cpuVm;
        ThemeManager.Changed += OnThemeChanged;
        if (ThemeManager.Mode != _settings.ThemeMode) ThemeManager.SetMode(_settings.ThemeMode);
        else OnThemeChanged();
        ShowPage("PageDash");

        // Sensores: a página começa vazia e é preenchida quando a detecção do hardware termina (LoadHardwareAsync).
        InitSensorsPage();
        SystemSub.Text = "Lendo informações do sistema…";

        InitWhatsNew();
        InitBenchLab();
        InitQuickValidator();
        InitNavExtras();
        InitAreas();
        ApplyHardwareVisibility(); // resultado salvo do último scan; o novo roda em segundo plano
        _ = RunHardwareScanAsync(manual: false);
        InitTray();
        InitScreenFit();
        InitCopyCard();
        Dispatcher.BeginInvoke(() => { SnapshotUsb(); RefreshDrives(); }, DispatcherPriority.ApplicationIdle);
        TitlePage.Text = "Visão geral";
        DashHero.DataContext = _dashVm;
        InitWelcomeCard();
        UpdateDashboard();
        UpdateSideStatus();

        // A janela aparece já; as coletas pesadas (WMI, sensores, GPU) rodam em paralelo fora da thread da janela.
        Loaded += async (_, _) =>
        {
            Infrastructure.StartupLog.Mark("MainWindow.Loaded");
            Infrastructure.StartupLog.Flush(); // a pasta protegida já foi conferida na abertura
            await LoadHardwareAsync();
        };
        ContentRendered += (_, _) => Infrastructure.StartupLog.Mark("Primeira pintura");

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        // Cada etapa do tique é isolada: uma que falha fica no registro (e avisa se não parar de falhar) e as outras seguem.
        _tick = new Infrastructure.TickGuard("tique", (step, _) =>
            Toast("tHg Optimization", $"Uma atualização da janela ({step}) está falhando sem parar. O resto continua funcionando; " +
                                      "o motivo está no registro (Configurações › Diagnóstico).", ""));
        _timer.Tick += async (_, _) => await _tick.StepAsync("tique", MainTickAsync);
        _timer.Start();
        RegisterTimers();
        // Voltou da bandeja: o ritmo normal vale já, sem esperar a batida lenta.
        IsVisibleChanged += (_, _) => { if (IsVisible) ApplyVisualActivity(idle: false); };
        // O painel ficou sem desenhar enquanto o jogo tinha o foco (ver UiThrottle.SkipDashDraw).
        Activated += (_, _) => { if (_gm?.Active == true && PageDash.IsVisible) UpdateDashboard(full: true); };

        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) ApplyVisualActivity(idle: false);
            // Sem borda nativa, a janela maximizada vaza ~7 px para fora da tela.
            bool max = WindowState == WindowState.Maximized;
            Root.Margin = max ? new Thickness(7) : new Thickness(0);
            BtnMax.Content = max ? "" : "";
        };
        Closed += (_, _) =>
        {
            _closed = true;
            ThemeManager.Changed -= OnThemeChanged;
            // Primeiro os timers: nenhum tique pode cair num subsistema já desligado abaixo.
            _timer.Stop(); _overlayTimer?.Stop(); _gmTimer?.Stop(); _drvWatch?.Stop(); _aulaTimer?.Stop(); _benchTimer?.Stop();
            _lcdTimer?.Stop(); _lcdLoopTimer?.Stop(); _usbDebounce?.Stop(); _lightTimer?.Stop(); _timerPanelTimer?.Stop();
            UnregisterTimers();
            _intel?.Dispose(); // antes do Modo Jogo: restaura o que o Intelligence deixou temporário e espera a análise em andamento
            _gm?.Dispose();
            EndBoostOnExit(); // GAME BOOST: devolve o Windows ao que era (a menos que o usuário peça para manter)
            _fanEngine?.Stop(TimeSpan.FromSeconds(1)); // antes do _monitor.Dispose, que devolve as fans à BIOS
            // Só cancela: quem criou cada um o descarta ao terminar, no finally da própria operação.
            _stress.Stop(); _burn.Stop(); _gpuBench?.Cancel(); _benchCts?.Cancel(); _gameBenchCts?.Cancel(); _ocCts?.Cancel(); _netCts?.Cancel(); _labStop?.Cancel(); _gameFetch?.Cancel();
            _drvCts?.Cancel(); _drvInstallAllCts?.Cancel();
            _overlay?.Close();
            _toast?.Close();
            _frames.Dispose();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                UnregisterHotKey(hwnd, HotkeyId);
                System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.RemoveHook(HotkeyHook);
            }
            UnregisterLabHotkey();
            ShutdownInteg();
            _tlHub?.Dispose();
            CloseLcdSerialSessions();
            foreach (var s in _lcdScreens) s.Tl?.Dispose();
            _lcdScreens.Clear();
            if (GpuLive.ItemsSource is ListCollectionView gpuView) gpuView.DetachFromSourceCollection();
            _launchCts?.Cancel();
            foreach (var cts in _tweakReads.Values) cts.Cancel();
            _monitor.Dispose();
        };
    }

    /// <summary>Na bandeja, sem ninguém usando os sensores, o timer da janela bate devagar. Nada é destruído: a tela volta como estava.</summary>
    private void ApplyVisualActivity(bool idle)
    {
        var interval = UiThrottle.MainTimerInterval(idle);
        if (_timer.Interval != interval) _timer.Interval = interval;
    }

    private bool _hardwareLoadStarted;
    private DateTime? _hiddenSince, _lastMemoryTrim;

    /// <summary>Janela escondida há um tempo, sem jogo nem teste: enxuga o heap do .NET. As páginas físicas ficam com o Windows.</summary>
    private void TrimMemoryIfIdle(bool hidden, bool busy)
    {
        var now = DateTime.Now;
        if (!hidden) { _hiddenSince = null; return; }
        _hiddenSince ??= now;
        if (!Infrastructure.MemoryTrimPolicy.ShouldTrim(now, _hiddenSince, _lastMemoryTrim, busy)) return;
        _lastMemoryTrim = now;
        _ = Task.Run(() =>
        {
            long before = Infrastructure.MemorySnapshot.Read().GcHeapMb;
            MemoryRelease.Trim();
            Infrastructure.AppLog.Info("memória", $"Heap .NET compactado: {before} MB → {Infrastructure.MemorySnapshot.Read().GcHeapMb} MB");
        });
    }

    /// <summary>Coletas lentas da abertura, em paralelo e fora da thread da janela; cada parte preenche a tela quando fica pronta.</summary>
    private async Task LoadHardwareAsync()
    {
        // Uma vez só: rodar de novo duplicaria os chips de GPU e de categoria e reiniciaria os motores de fundo.
        if (_hardwareLoadStarted) return;
        _hardwareLoadStarted = true;
        Infrastructure.StartupLog.Mark("LoadHardwareAsync início");

        async Task LoadInfo()
        {
            try
            {
                var info = await Task.Run(SystemInfoCollector.Collect);
                InfoCategories.ItemsSource = info;
                InfoCategories.SelectedIndex = 0;
                SystemSub.Text = $"{Environment.MachineName} · {info.Count} categorias";
            }
            catch (Exception ex) { SystemSub.Text = $"Não foi possível ler as informações do sistema: {Err(ex)}"; }
        }

        async Task LoadSensors()
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await _monitor.OpenAsync();
                Infrastructure.AppLog.Info("sensores", $"OpenAsync: {sw.ElapsedMilliseconds} ms, IsOpen={_monitor.IsOpen}");
                await _monitor.RefreshAsync(light: false);
                Infrastructure.AppLog.Info("sensores",
                    $"Refresh completo: {_monitor.Rows.Count} linhas, " +
                    $"CpuTemp={_monitor.CpuTemperature?.ToString("0.#") ?? "—"}, " +
                    $"CpuLoad={_monitor.CpuLoad?.ToString("0.#") ?? "—"}, " +
                    $"GpuTemp={_monitor.GpuTemperature?.ToString("0.#") ?? "—"}, " +
                    $"GpuLoad={_monitor.GpuCoreLoad?.ToString("0.#") ?? "—"}, " +
                    $"PawnIO={SensorMonitor.IsPawnIOInstalled}/{_monitor.IsPawnIoAvailable}");
            }
            catch (Exception ex)
            {
                Infrastructure.AppLog.Error("sensores", ex);
                _sensorOpenError = $"Sensores indisponíveis: {Err(ex)}";
                RefreshSensorsPage();
                return;
            }
            // Curvas salvas assumem as fans na abertura: o hub já fica pronto antes do primeiro jogo. Sem curvas, nem fala com ele.
            if (_settings.Read(s => s.Fans.Channels.Any(c => c.Preset != "bios"))) _ = EnsureTlHubAsync();
            RefreshSensorsPage();
            UpdateCpuSensorWarning();
            UpdateDashboard();
        }

        async Task LoadGpu()
        {
            try { _gpus = await Task.Run(GpuInfoCollector.Collect); }
            catch (Exception ex) { Infrastructure.AppLog.Warn("gpu", ex); _gpus = new(); }
            for (int i = 0; i < _gpus.Count && _gpus.Count > 1; i++)
            {
                var g = _gpus[i];
                var chip = new RadioButton { Content = g.Name, GroupName = "Gpu", Style = (Style)FindResource("Chip"), IsChecked = i == 0 };
                chip.Checked += (_, _) => ShowGpu(g);
                GpuChips.Children.Add(chip);
            }
            if (_gpus.Count > 0) ShowGpu(_gpus[0]);
            else GpuName.Text = "Nenhuma placa de vídeo identificada";
            GpuSkeleton.Visibility = Visibility.Collapsed;
            DashHeroSkeleton.Visibility = Visibility.Collapsed;

            // Dependem do nome da GPU/CPU
            if (_cpuName.Length == 0) _cpuName = await Task.Run(ReadCpuName); // WMI: fora da janela
            InitGames();
            InitBottleneckAndOverlay();
            InitOc();
            try { AutoApplyOcProfile(); } catch (Exception ex) { Infrastructure.AppLog.Warn("oc", ex); }
            UpdateDashboard();
            if (PageTurbo.IsVisible) _ = RunTurboAuditAsync(); // a GPU chegou depois do diagnóstico: refaz com ela
            StartGameModeEngineIfEnabled();
            StartAulaAuto();
            StartBackgroundAudits();
            StartUpdateCheck();
            StartDriverWatch();
            EnsureAgentRunningAsync();
        }

        // Uma parte que falha fica registrada e não impede as outras: sem isto, a exceção subiria pelo Loaded até o tratador global.
        static async Task Guarded(Task part, string area)
        {
            try { await part; }
            catch (Exception ex) { Infrastructure.AppLog.Error(area, ex); }
        }
        await Task.WhenAll(Guarded(LoadInfo(), "sistema"), Guarded(LoadSensors(), "sensores"), Guarded(LoadGpu(), "gpu"));
        Infrastructure.StartupLog.Mark("LoadHardwareAsync fim");
    }

    // ---------------- Sensores da CPU (PawnIO) ----------------

    /// <summary>Mostra o aviso no menu quando temperatura/consumo da CPU não respondem, com o motivo provável.</summary>
    private void UpdateCpuSensorWarning()
    {
        if (!_monitor.IsOpen) return; // ainda detectando: não acusar falta de sensor antes da hora
        var p = _monitor.DiagnoseCpuSensors();
        CpuSensorWarn.Visibility = p == SensorMonitor.CpuSensorProblem.None ? Visibility.Collapsed : Visibility.Visible;
        CpuSensorWarnText.Text = p switch
        {
            SensorMonitor.CpuSensorProblem.NotElevated => "Sem permissão de administrador.",
            SensorMonitor.CpuSensorProblem.PawnIOMissing => "Falta o driver PawnIO.",
            SensorMonitor.CpuSensorProblem.ReadFailed => "O driver não respondeu.",
            _ => ""
        };
        ShowSensorBanner(_monitor.DiagnosticBanner);
    }

    /// <summary>Instala o PawnIO em segundo plano (winget, sem janela) e oferece reabrir o app para ler os sensores.</summary>
    private async void BtnFixCpuSensors_Click(object sender, RoutedEventArgs e)
    {
        var p = _monitor.DiagnoseCpuSensors();
        string why = SensorMonitor.Explain(p);
        if (p != SensorMonitor.CpuSensorProblem.PawnIOMissing)
        {
            ThgDialog.Info("Sensores da CPU", why);
            return;
        }
        if (!System.IO.File.Exists(AppInstaller.WingetPath))
        {
            ThgDialog.Info("Sensores da CPU", why + "\n\nO instalador de pacotes do Windows (winget) não está neste PC. Atualize o " +
                           "\"Instalador de Aplicativo\" pela Microsoft Store e clique em CORRIGIR de novo.", MessageBoxImage.Warning);
            return;
        }
        if (!ThgDialog.Confirm("Driver de sensores",
                               why + "\n\nO tHg instala o PawnIO em segundo plano: é o driver oficial e assinado que lê temperatura e consumo " +
                               "da CPU. Leva menos de um minuto.", "Instalar", "Agora não")) return;

        var btn = sender as Button;
        if (btn != null) { btn.IsEnabled = false; btn.Content = "INSTALANDO…"; }
        CpuSensorWarnText.Text = "Instalando o driver de sensores…";
        (bool ok, string msg) r;
        try { r = await AppInstaller.InstallAsync(new InstallableApp { Name = "PawnIO", WingetId = "namazso.PawnIO" }, CancellationToken.None); }
        catch (Exception ex) { r = (false, Err(ex)); }
        if (btn != null) { btn.IsEnabled = true; btn.Content = "CORRIGIR"; }

        if (!r.ok)
        {
            CpuSensorWarnText.Text = "A instalação não terminou.";
            ThgDialog.Info("Driver de sensores", $"Não foi possível instalar o PawnIO: {r.msg}", MessageBoxImage.Warning);
            return;
        }
        CpuSensorWarnText.Text = "Driver instalado. Reabra o tHg para ativar.";
        if (ThgDialog.Confirm("Driver instalado", "Pronto. O tHg precisa ser reaberto para começar a ler a temperatura e o consumo da CPU.",
                              "Reabrir agora", "Depois", MessageBoxImage.Information))
            App.Restart();
    }

    // ---------------- Janela / navegação ----------------

    private void Min_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Max_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_tray != null && _settings.CloseToTray) HideToTray();
        else ExitApp();
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (PageSystem == null) return; // disparado durante InitializeComponent
        var item = (FrameworkElement)sender;
        string page = (string)item.Tag;
        ShowPage(page);

        // Abre a categoria da página (ex.: quando o painel pula direto para o Benchmark)
        // e mostra "CATEGORIA · página" na barra de título.
        string name = item is ContentControl { Content: Panel panel }
            ? (panel.Children.OfType<TextBlock>().LastOrDefault()
               ?? panel.Children.OfType<StackPanel>().FirstOrDefault()?.Children.OfType<TextBlock>().LastOrDefault())?.Text ?? "" : "";
        if (item.Parent is FrameworkElement { Name: var items } && items.EndsWith("Items")
            && FindName(items[..^5]) is System.Windows.Controls.Primitives.ToggleButton group)
        {
            group.IsChecked = true;
            name = $"{group.Content} · {name}";
        }
        TitlePage.Text = name;
        SyncArea(page); // área e abas da página aberta (MainWindow.Areas.cs)

        // Algumas páginas carregam dados só quando abertas.
        switch (page)
        {
            case "PageDash": UpdateDashboard(); break;
            case "PageDisks": RefreshDiskHealth(); break;
            case "PageEnergy": RefreshEnergy(); break;
            case "PageNet": UpdateQosStatus(); break;
            case "PageOc": UpdateOcGpuState(); UpdateRecentErrors(); break;
            case "PageInteg": InitInteg(); break;
            case "PageLauncher": InitLauncher(); break;
            case "PageDriver": InitDriver(); break;
            case "PageStartup": ScanStartup(); break;
            case "PageApps": InitApps(); break;
            case "PageMakerPorts": ScanUsb(); break;
            case "PageMakerDrv": InitMakerDrivers(); break;
            case "PageOptimize": InitOptimize(); break;
            case "PageTurbo": InitTurbo(); break;
            case "PageShield": InitShield(); break;
            case "PageSettings": InitSettings(); break;
            case "PageComp": InitComp(); break;
            case "PageGameMode": InitGameMode(); break;
            case "PageDdu": InitDdu(); break;
            case "PageLatency": ShowLatency(_settings.LastLatency); break;
            case "PageClean": InitClean(); break;
            case "PageFans": InitFans(); break;
            case "PageUsb": _ = ScanUsbDevicesAsync(); break;
            case "PageLcd": InitLcd(); break;
            case "PageCpu": _cpuVm.LoadCommand.Execute(null); break;
            case "PageSensors": RefreshSensorsPage(); break;
            case "PageHistory": InitHistory(); break;
            case "PageOverlay": UpdateOverlayGameCard(); break;
            case "PageIntel": IntelSafe(InitIntel); break;
            case "PageIntelGames": InitIntelGames(); break;
            case "PageIntelPc": IntelSafe(InitIntelPc); break;
        }
    }

    private void ShowPage(string name)
    {
        if (name == "PageBench") EnsureBenchInitialized();
        foreach (var p in new FrameworkElement[] { PageDash, PageTurbo, PageShield, PageSettings, PageComp, PageGameMode, PageHistory, PageDdu, PageLatency, PageClean, PageFans, PageLcd, PageUsb, PageSystem, PageSensors, PageCpu, PageGpu, PageGames, PageBottleneck, PageOverlay, PageBench, PageOptimize, PageOc, PageInteg, PageLauncher, PageDriver, PageStartup, PageApps, PageMakerPorts, PageMakerDrv, PageDisks, PageEnergy, PageNet, PageStress, PageIntel, PageIntelGames, PageIntelPc })
            p.Visibility = p.Name == name ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---------------- Sistema ----------------

    private void InfoCategories_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (InfoCategories.SelectedItem is not InfoNode node) return;
        InfoTitle.Text = node.Header;
        InfoDetails.ItemsSource = node.Children;
        bool storage = node.Header == "Armazenamento";
        DrivesPanel.Visibility = storage ? Visibility.Visible : Visibility.Collapsed;
        if (storage) RefreshDrives();
    }

    // ---------------- Unidades e dispositivos conectados ----------------

    private List<DriveCard> _drives = new();
    private Dictionary<string, UsbDevice> _usbPresent = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastVolumeEvent = DateTime.MinValue;
    private DispatcherTimer? _usbDebounce;
    private ToastWindow? _toast;

    private Infrastructure.TickGuard _tick = null!;

    private bool _mainTickBusy;

    /// <summary>O tique de 1 s da janela. Roda dentro do TickGuard: nenhuma exceção daqui chega ao Dispatcher.</summary>
    private async Task MainTickAsync()
    {
        if (_closed || _mainTickBusy) return;
        _mainTickBusy = true;
        try
        {
            // Durante a cena de GPU as leituras de sensores (NVML/driver) ficam pausadas: cada consulta trava o driver
            // por um instante e aparecia como engasgo no 1% low do benchmark.
            _tick.Step("fans", FanUiTick); // as curvas rodam sozinhas no FanEngine; aqui só o que é da tela
            if (GpuBenchActive) return;
            _tick.Step("sessão de jogo", () => _gm?.SampleSession(_monitor, _frames)); // antes dos retornos do modo leve: a linha do tempo é por segundo
            _tick.Step("modo leve", LightAgentTick);
            _tick.Step("intelligence", IntelTick); // máquina de estados da sessão e consumo do próprio tHg; nada pesado roda aqui
            if (PageDash.IsVisible) _tick.Step("painel: sessão", UpdateDashSession);
            // Modo leve (janela escondida/minimizada ou jogo rodando): só CPU, GPU e memória, a cada 2 s.
            // Testes de stress e a página de sensores sempre leem tudo.
            bool busyTest = _stress.Running || _gpuBurnOn;
            // Outro programa em foco (um jogo, mesmo fora da biblioteca) também conta: nada de ler discos e placa-mãe
            // enquanto você joga com o tHg aberto no segundo monitor.
            bool hidden = !IsVisible || WindowState == WindowState.Minimized;
            _tick.Step("memória", () => TrimMemoryIfIdle(hidden, busyTest || TestRunning || AnyBenchRunning || _gm?.Active == true));
            bool light = !busyTest && (_gm?.Active == true || (!PageSensors.IsVisible && !PageCpu.IsVisible && (hidden || !IsActive)));
            _lightTick++;
            _tick.Step("medição de quadros", ManageFrameMonitor);
            // Na bandeja sem ninguém usando os sensores (overlay, telas LCD, curvas de fan, RGB por temperatura): 1 leitura a cada 10 s.
            bool idle = hidden && !busyTest && SensorsIdle();
            _tick.Step("ritmo da janela", () => ApplyVisualActivity(idle));
            if (light && _lightTick % UiThrottle.SensorReadEvery(idle) != 0) return;
            // Leitura do hardware em segundo plano: a janela, o overlay e as telas LCD não param a cada segundo.
            // Se a leitura falhar, as telas abaixo ainda desenham com a última leitura boa.
            await _tick.StepAsync("sensores", () => _monitor.RefreshAsync(light));
            if (_closed || !IsLoaded) return; // janela fechou durante a leitura
            var primary = _gpus.FirstOrDefault();
            bool pollNvml = _gm?.Active != true || (_overlay?.IsVisible == true) || (_lightTick % 4 == 0);
            var rowsSnap = _monitor.RowsSnapshot();
            _gpuSnap = await Task.Run(() => Core.Hardware.GpuTelemetryBridge.Read(rowsSnap, primary, pollNvml: pollNvml));
            if (_closed || !IsLoaded) return;
            // Nada da janela para desenhar: o overlay e o Modo Jogo têm os próprios timers.
            if (light && UiThrottle.SkipWindowDraw(hidden, _gm?.Active == true, IsActive, PageBottleneck.IsVisible || _bnSession != null)) return;
            if (PageSensors.IsVisible) _tick.Step("página de sensores", RefreshSensorsPage);
            _tick.Step("painel de stress", UpdateStressPanel);
            _tick.Step("GPU ao vivo", UpdateGpuLive);
            if (PageCpu.IsVisible) _ = _tick.StepAsync("página da CPU", _cpuVm.RefreshAsync); // o ao vivo sai já; a energia termina sozinha, sem segurar o tique
            _tick.Step("aviso de sensores da CPU", UpdateCpuSensorWarning);
            _tick.Step("painel: amostra", CollectDashSample);
            _tick.Step("gargalo", UpdateBottleneck);
            if (PageBench.IsVisible) _tick.Step("benchmark ao vivo", UpdateBenchLive);
            if (PageOptimize.IsVisible) _tick.Step("memória em uso", UpdateRamStatus);
        }
        finally { _mainTickBusy = false; }
    }

    /// <summary>A janela fechou: tiques que já estavam na fila não tocam em subsistemas desligados.</summary>
    private bool _closed;

    private async void RefreshDrives() =>
        await Infrastructure.UiGuard.RunAsync("janela", async () =>
    {
        _drives = await Task.Run(DriveMap.Read);
        DriveCards.ItemsSource = _drives;
        long total = _drives.Sum(d => d.Total), free = _drives.Sum(d => d.Free);
        DrivesSummary.Text = $"{_drives.Count} unidades · {DriveCard.Fmt(free)} livres de {DriveCard.Fmt(total)}";
    }, ex => Toast("tHg Optimization", "Não foi possível concluir: " + Err(ex), ""));

    private void Toast(string title, string text, string icon) => Toast(title, text, icon, quietInGame: false);

    /// <summary>Aviso com DESFAZER por 5 s. Só onde há como voltar de verdade: apagar arquivo, por exemplo, não tem volta e não usa isto.</summary>
    private void ToastWithUndo(string title, string text, Action undo)
    {
        AddEvent("", title, text.Split('\n')[0], "");
        try { if (SHQueryUserNotificationState(out int st) == 0 && st is 2 or 3 or 4) return; } catch (System.ComponentModel.Win32Exception ex) { Infrastructure.AppLog.Debug("janela", ex); }
        _toast ??= new ToastWindow();
        _toast.Notify(title, text, "", undo);
    }

    /// <summary>
    /// Aviso no canto da tela. Nunca aparece por cima de jogo em tela cheia (uma janela surgindo na frente pode fazer o jogo
    /// minimizar, como no LoL); nesse caso fica só na lista de eventos. quietInGame: também se cala com o Modo Jogo ativo.
    /// </summary>
    private void Toast(string title, string text, string icon, bool quietInGame)
    {
        AddEvent(icon, title, text.Split('\n')[0], "");
        if (quietInGame && _gm?.Active == true) return;
        try { if (SHQueryUserNotificationState(out int st) == 0 && st is 2 or 3 or 4) return; } catch { } // ocupado, D3D em tela cheia, apresentação
        _toast ??= new ToastWindow();
        _toast.Notify(title, text, icon);
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);

    /// <summary>Erro em frase para o usuário, com o que fazer (o texto técnico do .NET só no caso desconhecido).</summary>
    private static string Err(Exception ex) => Infrastructure.FriendlyError.Of(ex);

    private async void SnapshotUsb()
    {
        try
        {
            var list = await Task.Run(UsbCleaner.List);
            _usbPresent = list.Where(d => d.Present).GroupBy(d => d.InstanceId).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        }
        catch { }
    }

    /// <summary>WM_DEVICECHANGE: unidades (pendrive, HD externo) e qualquer dispositivo USB.</summary>
    private void OnDeviceChange(int ev, IntPtr lParam)
    {
        const int DBT_DEVNODES_CHANGED = 0x0007, DBT_DEVICEARRIVAL = 0x8000, DBT_DEVICEREMOVECOMPLETE = 0x8004, DBT_DEVTYP_VOLUME = 2;
        if ((ev == DBT_DEVICEARRIVAL || ev == DBT_DEVICEREMOVECOMPLETE) && lParam != IntPtr.Zero &&
            Marshal.ReadInt32(lParam, 4) == DBT_DEVTYP_VOLUME)
        {
            int mask = Marshal.ReadInt32(lParam, 12); // DEV_BROADCAST_VOLUME.dbcv_unitmask: bit 0 = A:
            var letters = Enumerable.Range(0, 26).Where(i => (mask & (1 << i)) != 0).Select(i => $"{(char)('A' + i)}:").ToList();
            _lastVolumeEvent = DateTime.Now;
            OnVolumes(letters, ev == DBT_DEVICEARRIVAL);
        }
        else if (ev == DBT_DEVNODES_CHANGED)
        {
            WindowsTweaks.InvalidateDeviceCache(); // placa de rede/USB/vídeo nova: os ajustes MSI releem a lista
            // Chega várias vezes seguidas por dispositivo: espera assentar e compara com a lista anterior.
            _usbDebounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(1500), DispatcherPriority.Normal, (_, _) =>
            {
                _usbDebounce!.Stop();
                DiffUsb();
            }, Dispatcher);
            _usbDebounce.Stop();
            _usbDebounce.Start();
        }
    }

    private async void OnVolumes(List<string> letters, bool arrived) =>
        await Infrastructure.UiGuard.RunAsync("janela", async () =>
    {
        if (arrived) await Task.Delay(800); // o sistema de arquivos leva um instante para montar
        var before = _drives;
        var now = await Task.Run(DriveMap.Read);
        foreach (var l in letters)
        {
            if (arrived && now.FirstOrDefault(d => d.Letter.Equals(l, StringComparison.OrdinalIgnoreCase)) is { } d)
                Toast(d.Removable ? "Pendrive conectado" : "Unidade conectada",
                      $"{d.Title} · {DriveCard.Fmt(d.Free)} livres de {DriveCard.Fmt(d.Total)}" + (d.Disk.Length > 0 ? $"\n{d.Disk}" : ""), "");
            else if (!arrived)
            {
                var old = before.FirstOrDefault(d => d.Letter.Equals(l, StringComparison.OrdinalIgnoreCase));
                Toast("Unidade removida", old != null ? $"{old.Title} pode ser desconectada." : $"{l} removida.", "");
            }
        }
        _drives = now;

        // Discos físicos (lista abaixo dos cartões) também mudam com pendrive/HD externo.
        if (InfoCategories.ItemsSource is IEnumerable<InfoNode> cats && cats.FirstOrDefault(c => c.Header == "Armazenamento") is { } storage)
        {
            await Task.Run(() => SystemInfoCollector.RefreshDisks(storage));
            if (InfoCategories.SelectedItem == storage) { InfoDetails.ItemsSource = null; InfoDetails.ItemsSource = storage.Children; }
        }
        if (DrivesPanel.IsVisible) RefreshDrives();
    }, ex => Toast("tHg Optimization", "Não foi possível concluir: " + Err(ex), ""));

    private async void DiffUsb()
    {
        List<UsbDevice> list;
        try { list = await Task.Run(UsbCleaner.List); } catch { return; }
        var present = list.Where(d => d.Present).GroupBy(d => d.InstanceId)
                          .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var added = present.Values.Where(d => !_usbPresent.ContainsKey(d.InstanceId)).ToList();
        var removed = _usbPresent.Values.Where(d => !present.ContainsKey(d.InstanceId)).ToList();
        _usbPresent = present;
        if (PageMakerPorts.IsVisible) ScanUsb();
        if (PageMakerDrv.IsVisible) RefreshMakerDevices(); // placa plugada/removida: atualiza o diagnóstico

        // Pendrives já geram aviso de unidade: não repete com o nome genérico "armazenamento em massa".
        bool volumeJustNow = (DateTime.Now - _lastVolumeEvent).TotalSeconds < 4;
        static bool Storage(UsbDevice d) => d.Name.Contains("Mass Storage", StringComparison.OrdinalIgnoreCase) ||
                                            d.Name.Contains("Armazenamento", StringComparison.OrdinalIgnoreCase);
        // Um dispositivo composto (ex.: Arduino Leonardo) gera vários registros: anuncia o mais descritivo.
        static UsbDevice? Best(List<UsbDevice> l) =>
            l.FirstOrDefault(d => d.Port != null) ?? l.FirstOrDefault(d => d.Maker != null) ??
            l.FirstOrDefault(d => !d.Name.Contains("Composite", StringComparison.OrdinalIgnoreCase) &&
                                  !d.Name.Contains("Hub", StringComparison.OrdinalIgnoreCase)) ?? l.FirstOrDefault();

        added = added.Where(d => !Storage(d)).ToList();
        removed = removed.Where(d => !Storage(d)).ToList();
        if (!volumeJustNow && Best(added) is { } a)
            Toast("Dispositivo USB conectado", a.Name + (a.Maker != null && !a.Name.Contains(a.Maker) ? $" · {a.Maker}" : ""), "");
        else if (!volumeJustNow && Best(removed) is { } r)
            Toast("Dispositivo USB desconectado", r.Name, "");
    }

    // ---------------- Placa de vídeo ----------------

    private void ShowGpu(GpuInfo g)
    {
        _gpu = g;
        GpuName.Text = g.Name;
        GpuSubtitle.Text = g.Subtitle;
        GpuVendor.Text = g.Vendor;
        GpuSections.ItemsSource = g.Sections;

        // Sensores do LibreHardwareMonitor deste hardware, em ordem fixa (clock, temperatura, carga...).
        if (GpuLive.ItemsSource is ListCollectionView prevView)
            prevView.DetachFromSourceCollection();
        string targetNorm = Core.Hardware.GpuTelemetryBridge.NormalizeGpuName(g.Name);
        var live = new ListCollectionView(_monitor.Rows)
        {
            Filter = o => Core.Hardware.GpuTelemetryBridge.MatchesGpu(((SensorRow)o).Hardware, targetNorm)
        };
        live.SortDescriptions.Add(new SortDescription(nameof(SensorRow.Order), ListSortDirection.Ascending));
        live.SortDescriptions.Add(new SortDescription(nameof(SensorRow.Name), ListSortDirection.Ascending));
        GpuLive.ItemsSource = live;
        GpuExtras.ItemsSource = g.LiveExtras();
    }

    private volatile Core.Hardware.GpuTelemetrySnapshot _gpuSnap = Core.Hardware.GpuTelemetrySnapshot.Empty;

    internal Core.Hardware.GpuTelemetrySnapshot CurrentGpuSnapshot() => _gpuSnap;

    private void UpdateGpuLive()
    {
        // Barra lateral: GPU principal (dedicada = primeira da lista).
        if (_gpus.Count > 0)
        {
            var snap = _gpuSnap;
            SideGpuTemp.Text = (snap.CoreTemp ?? MainGpuTemp()) is float t ? $"{t:0.#} °C" : "—";
            SideGpuLoad.Text = (snap.LoadPercent ?? MainGpuLoad()) is float l ? $"{l:0} %" : "—";
        }
        if (_gpu != null && PageGpu.IsVisible)
            GpuExtras.ItemsSource = _gpu.NvmlHandle != IntPtr.Zero ? _gpu.LiveExtras() : _gpu.LiveExtrasFromSnapshot(_gpuSnap);
        if (!UiThrottle.SkipTrayTip(PageSensors.IsVisible, PageDash.IsVisible))
            _tray?.SetTip($"tHg Optimization · CPU {SideTemp.Text} · GPU {SideGpuTemp.Text}" + (_gm?.Active == true ? " · Modo Jogo ativo" : ""));
    }

    // ---------------- Jogos ----------------

    private static string ReadCpuName()
    {
        if (Infrastructure.NativeSystemInfo.ReadCpuName() is { Length: > 0 } regName) return regName;
        try
        {
            using var s = new System.Management.ManagementObjectSearcher("SELECT Name FROM Win32_Processor");
            using var all = s.Get();
            foreach (System.Management.ManagementObject mo in all) using (mo) return mo["Name"]?.ToString()?.Trim() ?? "";
        }
        catch { }
        return "";
    }

    private void InitGames()
    {
        _gpuName = _gpus.Count > 0 ? _gpus[0].Name : "";
        _gpuIdx = GameCatalog.GpuPerf(_gpuName) ?? 50;
        _cpuIdx = GameCatalog.CpuPerf(_cpuName) ?? 80;
        GamesSub.Text = $"FPS esperado no seu PC · {GameCatalog.ShortGpuName(_gpuName)} · {GameCatalog.ShortCpuName(_cpuName)}";

        _fpsApi.ApiKey = _settings.HowManyFpsKey;
        if (_fpsApi.Configured) ApiKeyBox.Password = _settings.HowManyFpsKey;

        _gameRows = GameCatalog.Games.Select(g => new GameRow(g)).ToList();
        _gameView = new ListCollectionView(_gameRows);
        GameList.ItemsSource = _gameView;
        RefreshGames();
    }

    private void GameOption_Changed(object sender, RoutedEventArgs e)
    {
        if (_gameView != null) RefreshGames(); // também dispara durante InitializeComponent
    }

    private void GameSearch_Changed(object sender, TextChangedEventArgs e)
    {
        if (_gameView == null) return;
        string q = GameSearch.Text.Trim();
        _gameView.Filter = q.Length == 0 ? null : o => ((GameRow)o).Name.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    private void ApiKeyBox_Changed(object sender, RoutedEventArgs e)
        => ApiKeyHint.Visibility = ApiKeyBox.Password.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void BtnApiKey_Click(object sender, RoutedEventArgs e)
    {
        _settings.HowManyFpsKey = ApiKeyBox.Password;
        _settings.Save();
        _fpsApi.ApiKey = _settings.HowManyFpsKey;
        RefreshGames();
    }

    /// <summary>Recalcula a estimativa local de todos os jogos e, com chave configurada, busca os dados reais na API.</summary>
    private void RefreshGames()
    {
        string res = CheckedTag(GameResPanel) ?? "1920x1080";
        string preset = CheckedTag(GamePresetPanel) ?? "Alto";
        string up = CheckedTag(GameUpscalePanel) ?? "Native";

        foreach (var row in _gameRows)
        {
            var est = GameCatalog.Estimate(row.Game, _gpuIdx, _cpuIdx, res, preset, up);
            string limiter = est.Limiter switch
            {
                Bottleneck.Cpu => "gargalo: CPU",
                Bottleneck.Gpu => "gargalo: GPU",
                Bottleneck.Engine => $"trava do jogo em {row.Game.EngineCap:0} FPS",
                _ => ""
            };
            row.Set(est.Avg, 0, "ESTIMATIVA", limiter);
        }

        _gameFetch?.Cancel();
        DisposeCts(ref _gameFetch);
        if (_fpsApi.Configured)
        {
            GameSourceTitle.Text = "Fonte: HowManyFPS (dados reais)";
            GameSourceText.Text = "FPS médio e 1% low medidos em sessões reais de jogo. Respostas ficam em cache por 7 dias. " +
                                  "A API usa as configurações gráficas dela; \"Gráficos\" vale só para a estimativa.";
            BtnApiKey.Content = "ATUALIZAR CHAVE";
            _gameFetch = new CancellationTokenSource();
            _ = FetchGamesAsync(res, up, _gameFetch.Token);
        }
        else
        {
            GameSourceTitle.Text = "Fonte: estimativa local (aproximada)";
            GameSourceText.Text = "Calculada a partir do desempenho relativo da sua GPU e CPU. Para FPS medido em jogo, " +
                                  "peça uma chave da API em info@howmanyfps.com e cole ao lado.";
            BtnApiKey.Content = "SALVAR CHAVE";
        }
    }

    private async Task FetchGamesAsync(string res, string up, CancellationToken ct)
    {
        string cpu = GameCatalog.ShortCpuName(_cpuName), gpu = GameCatalog.ShortGpuName(_gpuName);
        int ok = 0;
        foreach (var row in _gameRows)
        {
            if (ct.IsCancellationRequested) return;
            try
            {
                var r = await _fpsApi.GetAsync(cpu, gpu, row.Name, res, up, ct);
                row.Set(r.AvgFps, r.Min1Fps, "HOWMANYFPS", "");
                ok++;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                row.Set(row.Fps, 0, "ESTIMATIVA", $"API: {Err(ex)}");
                if (ex.Message.Contains("chave") || ex.Message.Contains("cota"))
                {
                    GameSourceText.Text = $"A API recusou a consulta ({Err(ex)}). Mostrando a estimativa local.";
                    return; // não adianta insistir nos outros jogos
                }
            }
        }
        if (!ct.IsCancellationRequested)
            GameSourceText.Text = $"{ok} de {_gameRows.Count} jogos com dados da HowManyFPS; os demais usam a estimativa local.";
    }

    // ---------------- Gargalo ----------------

    private int _lightTick;

    /// <summary>Nada fora da janela depende das leituras agora (o Modo Jogo e os testes já entram no modo leve por outro caminho). O FanEngine lê as próprias temperaturas.</summary>
    private bool SensorsIdle() =>
        _gm?.Active != true && _overlay is not { IsVisible: true } && _lcdLoopTimer?.IsEnabled != true
        && !(_lightTimer?.IsEnabled == true && _effect is "cpu" or "gpu" or "load");
    private DateTime _framesIdleSince = DateTime.MaxValue;

    /// <summary>
    /// O medidor de FPS (sessão ETW) só fica ligado quando alguém usa: overlay, Modo Jogo, página Gargalo, sessão de
    /// análise ou gravação. Sem uso por 30 s, desliga.
    /// </summary>
    private void ManageFrameMonitor()
    {
        bool needed = UiThrottle.FrameMonitorNeeded(ChkOverlay.IsChecked == true, _gm?.Active == true, PageBottleneck.IsVisible, _bnSession != null, _capturing);
        if (needed)
        {
            _framesIdleSince = DateTime.MaxValue;
            if (!_frames.Running) _frames.Start();
        }
        else if (_frames.Running)
        {
            if (_framesIdleSince == DateTime.MaxValue) _framesIdleSince = DateTime.Now;
            else if ((DateTime.Now - _framesIdleSince).TotalSeconds > 30) { _frames.Stop(); _framesIdleSince = DateTime.MaxValue; }
        }
    }

    private void InitBottleneckAndOverlay()
    {

        var (ratio, text) = BottleneckAnalyzer.Balance(_gpuIdx, _cpuIdx);
        _balanceRatio = ratio;
        BnCpuName.Text = $"CPU · {GameCatalog.ShortCpuName(_cpuName)}";
        BnGpuName.Text = $"GPU · {GameCatalog.ShortGpuName(_gpuName)}";
        BnBalanceText.Text = text;

        // Preferências do overlay
        foreach (var rb in OvCornerPanel.Children.OfType<RadioButton>())
            rb.IsChecked = (string)rb.Tag == _settings.OverlayCorner;
        foreach (var rb in OvScalePanel.Children.OfType<RadioButton>())
            rb.IsChecked = Math.Abs(double.Parse((string)rb.Tag, CultureInfo.InvariantCulture) - _settings.OverlayScale) < 0.01;
        foreach (var rb in OvLayoutPanel.Children.OfType<RadioButton>())
            rb.IsChecked = (string)rb.Tag == _settings.OverlayLayout;
        BuildOverlayPicker();
        SyncOverlayProfile();
        _overlayReady = true;
        UpdateOverlayStatus(null);
    }

    /// <summary>Posição do marcador: escala logarítmica da razão GPU/CPU (0,4× … 2,5×), centro = equilibrado.</summary>
    private void BnBalanceCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = BnBalanceCanvas.ActualWidth;
        double t = Math.Clamp((Math.Log(_balanceRatio) - Math.Log(0.4)) / (Math.Log(2.5) - Math.Log(0.4)), 0, 1);
        Canvas.SetLeft(BnBalanceDot, t * (w - BnBalanceDot.Width));
    }

    private static MeterItem Meter(string label, double? pct, string? suffix = null)
        => new(label, pct == null ? "—" : $"{pct:0} %{suffix}", Math.Clamp((pct ?? 0) / 100, 0, 1));

    private void UpdateBottleneck()
    {
        // Roda a cada leitura dos sensores: sem a página aberta e sem sessão, ninguém usa a amostra.
        if (!PageBottleneck.IsVisible && _bnSession == null) return;
        var frames = _frames.GetForegroundStats();
        var s = BottleneckAnalyzer.Sample(_monitor, _gpus.FirstOrDefault(), frames, CurrentGpuSnapshot());
        var lim = s.Classify();

        if (PageBottleneck.IsVisible || _bnSession != null)
        {
            BnLiveTitle.Text = BottleneckAnalyzer.Title(lim);
            BnLiveAdvice.Text = BottleneckAnalyzer.Advice(lim);
            BnLiveGame.Text = frames != null
                ? $"{frames.ProcessName} · {frames.Fps:0} FPS · 1% low {frames.Low1Fps:0}"
                : "Nenhum jogo em primeiro plano (o FPS aparece quando o jogo estiver na tela)";
            SetCardAlert(BnLiveCard, BnLiveLed, lim is Limiter.Cpu or Limiter.Vram or Limiter.Ram or Limiter.Thermal);

            BnMeters.ItemsSource = new[]
            {
                Meter("Carga da GPU", s.GpuLoad),
                Meter("Carga total da CPU", s.CpuTotal),
                Meter(s.BusiestCore != null ? $"Núcleo mais ocupado ({s.BusiestCore})" : "Núcleo mais ocupado", s.CpuMaxCore),
                Meter("VRAM em uso", s.VramPct),
                Meter("RAM em uso", s.RamPct),
                new MeterItem("Temperaturas (GPU / CPU)",
                              $"{(s.GpuTemp is float g ? $"{g:0} °C" : "—")} / {(s.CpuTemp is float c ? $"{c:0} °C" : "—")}",
                              Math.Clamp(Math.Max(s.GpuTemp ?? 0, s.CpuTemp ?? 0) / 100.0, 0, 1)),
            };
        }

        if (_bnSession != null)
        {
            _bnSession.Add(s);
            var el = DateTime.Now - _bnSession.Start;
            BnSessionStatus.Text = $"Coletando… {el:m\\:ss} de {_bnSession.Duration:m\\:ss} · {_bnSession.Count} amostras · " +
                                   (frames != null ? $"jogo detectado: {frames.ProcessName}" : "abra o jogo agora");
            if (_bnSession.Done) FinishBottleneckSession();
        }
    }

    private void BtnBnSession_Click(object sender, RoutedEventArgs e)
    {
        if (_bnSession != null)
        {
            _bnSession = null;
            BtnBnSession.Content = "INICIAR ANÁLISE";
            BtnBnSession.Style = (Style)FindResource("PrimaryButton");
            BnSessionStatus.Text = "Análise cancelada.";
            return;
        }
        int minutes = int.Parse(CheckedTag(BnDurationPanel) ?? "1");
        _bnSession = new BottleneckSession { Duration = TimeSpan.FromMinutes(minutes) };
        BnResult.Visibility = Visibility.Collapsed;
        BtnBnSession.Content = "CANCELAR";
        BtnBnSession.Style = (Style)FindResource("OutlineButton");
        BnSessionStatus.Text = "Coletando… abra o jogo agora.";
    }

    private void FinishBottleneckSession()
    {
        var sess = _bnSession!;
        _bnSession = null;
        BtnBnSession.Content = "INICIAR ANÁLISE";
        BtnBnSession.Style = (Style)FindResource("PrimaryButton");
        BnSessionStatus.Text = $"Análise concluída às {DateTime.Now:HH:mm} ({sess.Count} amostras).";

        var main = sess.Main ?? Limiter.Capped;
        BnResultTitle.Text = $"Resultado: {BottleneckAnalyzer.Title(main)}";
        var parts = new List<string>();
        if (sess.AvgFps is double fps) parts.Add($"FPS médio {fps:0}");
        if (sess.Avg(x => x.GpuLoad) is double g) parts.Add($"GPU média {g:0} %");
        if (sess.Avg(x => x.CpuTotal) is double c) parts.Add($"CPU média {c:0} %");
        if (sess.Avg(x => x.CpuMaxCore) is double k) parts.Add($"núcleo mais ocupado {k:0} %");
        if (sess.Max(x => x.VramPct) is double v) parts.Add($"VRAM máx. {v:0} %");
        if (sess.Max(x => x.GpuTemp) is double gt) parts.Add($"GPU máx. {gt:0} °C");
        BnResultSummary.Text = string.Join(" · ", parts);
        BnDistribution.ItemsSource = sess.Distribution()
            .Select(d => new MeterItem($"{BottleneckAnalyzer.Title(d.Limiter)} — % do tempo", $"{d.Pct:0} %", d.Pct / 100)).ToList();
        BnResultAdvice.Text = BottleneckAnalyzer.Advice(main);
        BnResult.Visibility = Visibility.Visible;
    }

    // ---------------- BENCH ----------------

    private BenchRenderer EnsureBenchRenderer() => _bench ??= new BenchRenderer();

    private void EnsureBenchInitialized()
    {
        EnsureBenchRenderer();
        if (_benchBitmap != null) return;
        _benchBitmap = new System.Windows.Media.Imaging.WriteableBitmap(BenchRenderer.Width, BenchRenderer.Height, 96, 96,
                                                                       PixelFormats.Bgra32, null);
        BenchImage.Source = _benchBitmap;
        UpdateBenchHistory();
        UpdateBenchLive();
    }

    private bool BenchRunning => _benchCts != null;

    private async void BtnBench_Click(object sender, RoutedEventArgs e)
    {
        EnsureBenchInitialized();
        if (BenchRunning) { _benchCts!.Cancel(); return; }
        if (TestRunning || _gameBenchRunning) { BenchHint.Text = "Pare o outro teste antes de rodar o benchmark."; return; }

        string mode = CheckedTag(BenchModePanel) ?? "both";
        bool sustained = CheckedTag(BenchDurationPanel) == "10";
        var minDuration = sustained ? TimeSpan.FromMinutes(10) : TimeSpan.Zero;
        int threads = Environment.ProcessorCount;

        _benchCts = new CancellationTokenSource();
        var ct = _benchCts.Token;
        BtnBench.Content = "PARAR";
        BtnBench.Style = (Style)FindResource("OutlineButton");
        BenchModePanel.IsEnabled = BenchDurationPanel.IsEnabled = BenchTestPanel.IsEnabled = false;
        BenchHint.Text = "";
        BenchIdle.Visibility = Visibility.Collapsed;
        BenchMt.Text = BenchSt.Text = "—";
        BenchRatio.Text = "";
        _benchStart = DateTime.Now;
        _benchTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Render, (_, _) => UpdateBenchView(), Dispatcher);
        _benchTimer.Start();

        double? mt = null, st = null;
        string? benchError = null;
        PrepareBenchMemory();
        try
        {
            if (mode is "mt" or "both")
            {
                _benchPhase = $"Multi-core · {threads} threads";
                _benchPhaseStart = DateTime.Now;
                var r = await Task.Run(() => _bench!.Run(threads, minDuration, ct), ct);
                if (!ct.IsCancellationRequested) { mt = r.Score; BenchMt.Text = $"{r.Score:N0}"; }
            }
            if (!ct.IsCancellationRequested && mode is "st" or "both")
            {
                _benchPhase = "Single-core · 1 thread";
                _benchPhaseStart = DateTime.Now;
                var r = await Task.Run(() => _bench!.Run(1, minDuration, ct), ct);
                if (!ct.IsCancellationRequested) { st = r.Score; BenchSt.Text = $"{r.Score:N0}"; }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Error("bench", ex);
            benchError = Err(ex);
        }
        finally
        {
            _benchTimer.Stop();
            UpdateBenchView();
            DisposeCts(ref _benchCts);
            BtnBench.Content = "INICIAR";
            BtnBench.Style = (Style)FindResource("PrimaryButton");
            BenchModePanel.IsEnabled = BenchDurationPanel.IsEnabled = BenchTestPanel.IsEnabled = true;
            BenchBuckets.Children.Clear();
        }
        if (benchError != null)
        {
            BenchStatus.Text = "O teste parou: " + benchError;
            return;
        }
        bool cancelled = ct.IsCancellationRequested;

        var total = DateTime.Now - _benchStart;
        if (cancelled)
        {
            BenchStatus.Text = "Cancelado";
            return;
        }
        BenchStatus.Text = $"Concluído em {total:m\\:ss}";
        if (mt is double m && st is double s)
            BenchRatio.Text = $"Multi ÷ single: {m / s:0.0}x com {threads} threads " +
                              $"({Environment.ProcessorCount / 2} núcleos com SMT costumam render 8–12x).";

        var run = new BenchRun(DateTime.Now, mt, st, sustained, GameCatalog.ShortCpuName(_cpuName));
        _settings.Mutate(() =>
        {
            _settings.BenchRuns.Insert(0, run);
            if (_settings.BenchRuns.Count > 10) _settings.BenchRuns.RemoveRange(10, _settings.BenchRuns.Count - 10);
        });
        AddEvent("", "BENCH", "Render de CPU", mt is double mte ? $"{mte:N0} pts" : st is double ste ? $"{ste:N0} pts" : "");
        _settings.Save();
        UpdateBenchHistory();
    }

    /// <summary>Copia a imagem parcial e desenha o contorno dos blocos que cada thread está renderizando.</summary>
    private void UpdateBenchView()
    {
        if (_bench == null || _benchBitmap == null) return;
        _benchBitmap.WritePixels(new Int32Rect(0, 0, BenchRenderer.Width, BenchRenderer.Height),
                                 _bench.Pixels, BenchRenderer.Width * 4, 0);

        BenchBuckets.Children.Clear();
        var active = _bench.Active;
        foreach (int b in active)
        {
            if (b < 0) continue;
            var (x, y, w, h) = _bench.Buckets[b];
            var rect = new Rectangle { Width = w, Height = h, Stroke = Brushes.White, StrokeThickness = 1.5 };
            Canvas.SetLeft(rect, x); Canvas.SetTop(rect, y);
            BenchBuckets.Children.Add(rect);
        }

        if (BenchRunning)
        {
            double frac = _bench.BucketsTotal > 0 ? (double)_bench.BucketsDone / _bench.BucketsTotal : 0;
            BenchProgress.ScaleX = frac;
            // Tempo restante da passada atual, pela velocidade até agora (só depois de 3% para não oscilar).
            var phaseElapsed = DateTime.Now - _benchPhaseStart;
            string eta = frac >= 0.03 ? $" · faltam ~{TimeSpan.FromSeconds(phaseElapsed.TotalSeconds * (1 - frac) / frac):m\\:ss}" : "";
            BenchStatus.Text = $"{_benchPhase} · {frac:P0}{eta}";
            BenchElapsed.Text = (DateTime.Now - _benchStart).ToString(@"mm\:ss");
        }
        else BenchProgress.ScaleX = 0;
    }

    /// <summary>Temperatura, clock médio dos núcleos e consumo da CPU (atualizado junto com os sensores).</summary>
    private void UpdateBenchLive()
    {
        var clocks = _monitor.Rows.Where(r => r.HardwareType == HardwareType.Cpu && r.Type == SensorType.Clock &&
                                              r.Name.StartsWith("Core #") && r.RawValue > 0).Select(r => r.RawValue!.Value).ToList();
        BenchLive.ItemsSource = new[]
        {
            new KeyValuePair<string, string>("CPU", GameCatalog.ShortCpuName(_cpuName)),
            new KeyValuePair<string, string>("Threads", $"{Environment.ProcessorCount}"),
            new KeyValuePair<string, string>("Temperatura", _monitor.CpuTemperature is float t ? $"{t:0.#} °C" : "—"),
            new KeyValuePair<string, string>("Clock médio", clocks.Count > 0 ? $"{clocks.Average():0} MHz" : "—"),
            new KeyValuePair<string, string>("Consumo", _monitor.CpuPower is float p ? $"{p:0.#} W" : "—"),
            new KeyValuePair<string, string>("Carga", _monitor.CpuLoad is float l ? $"{l:0} %" : "—"),
        };
    }

    private void UpdateBenchHistory()
    {
        var runs = _settings.CopyList(s => s.BenchRuns);
        BenchHistoryEmpty.Visibility = runs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        double bestMt = runs.Max(r => r.Multi) ?? 1, bestSt = runs.Max(r => r.Single) ?? 1;
        BenchHistory.ItemsSource = runs.Select(r =>
        {
            string label = $"{r.Date:dd/MM HH:mm}{(r.Sustained ? " · 10 min" : "")}";
            string value = $"{(r.Multi is double m ? $"{m:N0}" : "—")} / {(r.Single is double s ? $"{s:N0}" : "—")}";
            double frac = r.Multi is double mm ? mm / bestMt : r.Single is double ss ? ss / bestSt : 0;
            return new MeterItem(label, value, frac);
        }).ToList();
    }

    // ---------------- OTIMIZA ----------------

    /// <summary>Carrega a página OTIMIZA quando ela é aberta (os ajustes do Windows só na primeira vez).</summary>
    private async void InitOptimize() =>
        await Infrastructure.UiGuard.RunAsync("janela", async () =>
    {
        Task? read = null;
        if (!_optInit)
        {
            _optInit = true;
            // A lista aparece já; os interruptores ficam travados até o estado real chegar (clique sobre estado errado inverteria o ajuste).
            OptTweaks.ItemsSource = _tweaks;
            WatchAppliedCount(_tweaks, OptTweaksSummary);
            OptTweaks.IsEnabled = false;
            read = RefreshTweaksAsync("optimize", _tweaks);
        }
        RefreshApps();
        UpdateRamStatus();
        if (read != null) { await read; OptTweaks.IsEnabled = true; }
    }, ex => Toast("tHg Optimization", "Não foi possível concluir: " + Err(ex), ""));

    /// <summary>
    /// Lê o estado dos ajustes fora da thread da janela (powercfg, bcdedit, WMI) e aplica tudo de uma vez.
    /// errorPrefix null: falha de leitura não muda o Status.
    /// </summary>
    private async Task RefreshTweaksAsync(string page, IReadOnlyList<Tweak> tweaks, string? errorPrefix = "Não foi possível ler: ")
    {
        if (_tweakReads.TryGetValue(page, out var old)) old.Cancel();
        var cts = _tweakReads[page] = new CancellationTokenSource();
        try
        {
            var states = await TweakStates.ReadAsync(tweaks, cts.Token);
            if (!cts.IsCancellationRequested) TweakStates.Apply(tweaks, states, errorPrefix);
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (_tweakReads.TryGetValue(page, out var cur) && cur == cts) _tweakReads.Remove(page);
            cts.Dispose();
        }
    }

    /// <summary>"N de M aplicados" acima da lista, sempre em dia com os interruptores.</summary>
    private static void WatchAppliedCount(IReadOnlyList<Tweak> tweaks, TextBlock summary)
    {
        void Update() => summary.Text = $"{tweaks.Count(t => t.IsOn)} de {tweaks.Count} aplicados";
        foreach (var t in tweaks)
            t.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Tweak.IsOn)) Update(); };
        Update();
    }

    private void UpdateRamStatus()
    {
        var (total, avail) = Optimizer.MemoryStatus();
        if (total == 0) return;
        double used = total - avail;
        OptRamText.Text = $"{used / 1073741824.0:0.0} de {total / 1073741824.0:0.0} GB · {used / total:P0}";
        OptRamBar.ScaleX = used / total;
    }

    private int _optAppsGen;

    /// <summary>
    /// Lista de programas: percorrer os processos e ler a descrição de cada .exe leva centenas de ms, fora da janela.
    /// Só a leitura mais recente vale (ex.: a do fim do OTIMIZA chega depois da que abriu a página).
    /// </summary>
    private async void RefreshApps()
    {
        int gen = ++_optAppsGen;
        List<BackgroundApp> apps;
        try { apps = await Task.Run(Optimizer.ListApps); } catch { return; }
        if (gen != _optAppsGen) return;
        _apps = apps;
        OptApps.ItemsSource = _apps;
    }

    private void BtnRefreshApps_Click(object sender, RoutedEventArgs e) => RefreshApps();

    private async void BtnOptimize_Click(object sender, RoutedEventArgs e)
    {
        var toClose = _apps.Where(a => a.Selected).ToList();
        string list = toClose.Count == 0 ? "nenhum programa marcado"
                                         : string.Join("\n", toClose.Select(a => $"  • {a.Title}"));
        var r = ThgDialog.Show("O OTIMIZA vai:\n\n" +
                                "1. Limpar a memória em espera (a RAM dos programas abertos não é tocada).\n" +
                                $"2. Fechar os programas marcados:\n{list}\n\n" +
                                "Salve o que estiver aberto nesses programas antes. Continuar?",
                                "OTIMIZA", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;

        BtnOptimize.Content = "OTIMIZANDO…";
        OptResult.Text = "";
        // Pelo UiGuard: uma falha vira aviso na tela e o botão sempre volta, em vez de derrubar o app com o botão desligado.
        await Infrastructure.UiGuard.RunButtonAsync(BtnOptimize, "otimiza", async () =>
        {
            var closeResult = await Task.Run(() => Optimizer.CloseApps(toClose));
            var mem = await Task.Run(() => Optimizer.CleanMemory()); // depois de fechar, para contar a memória liberada por eles também

            var parts = new List<string> { $"Memória liberada: {mem.FreedBytes / 1048576.0:N0} MB" };
            parts.Add(mem.StandbyPurged ? "memória em espera limpa" : $"memória em espera não limpa ({mem.StandbyError})");
            if (closeResult.Closed.Count > 0) parts.Add($"fechados: {string.Join(", ", closeResult.Closed)}");
            if (closeResult.NotClosed.Count > 0)
                parts.Add($"não fecharam (podem ter algo não salvo ou pedir confirmação): {string.Join(", ", closeResult.NotClosed)}");
            OptResult.Text = string.Join(" · ", parts) + ".";
        }, ex => OptResult.Text = "O OTIMIZA não terminou: " + Err(ex));
        BtnOptimize.Content = "OTIMIZA";
        RefreshApps();
        UpdateRamStatus();
    }

    private async void BtnApplyAllTweaks_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireAdmin()) return;
        await Infrastructure.UiGuard.RunButtonAsync(BtnApplyAllTweaks, "otimiza", async () =>
        {
            bool isLaptop = await Task.Run(() => GamerAudit.Power().HasBattery);
            var list = Core.Performance.GamerBoostOrchestrator.SelectRecommendedWindowsTweaks(_tweaks, _cpuName, isLaptop);
            int applied = 0, already = 0, failed = 0;
            bool restart = false;
            await Task.Run(() =>
            {
                foreach (var t in list)
                {
                    try
                    {
                        if (t.Read() == true) { already++; continue; }
                        t.Write(true, _settings);
                        if (t.Read() == true) { applied++; restart |= t.NeedsRestart; }
                        else failed++;
                    }
                    catch { failed++; }
                }
            });
            if (applied > 0) _settings.TurboAppliedAt ??= DateTime.Now;
            _settings.Save();
            await RefreshTweaksAsync("optimize", _tweaks, errorPrefix: null);
            await RunTurboAuditAsync();
            UpdateGamerBoostVisuals();
            UpdateQuickValidatorView();
            string msg = applied > 0
                ? $"{applied} ajuste(s) aplicados" + (already > 0 ? $" · {already} já estavam ativos" : "") + (restart ? " (reinicie para valer)" : "") + "."
                : $"Todos os {already} ajustes recomendados já estavam ativos.";
            if (failed > 0) msg += $" {failed} não foram aceitos pelo Windows.";
            Toast("Ajustes do Windows", msg, "");
        }, ex => Toast("Ajustes do Windows", "Não foi possível aplicar: " + Err(ex), ""));
    }

    private async void Tweak_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { Tag: Tweak t } box) return;
        bool turnOn = box.IsChecked == true;
        // Gravar e reler (registro, powercfg) fora da janela; o interruptor fica travado até o estado real voltar.
        box.IsEnabled = false;
        try
        {
            await Task.Run(() => t.Write(turnOn, _settings));
            _settings.Save();
            t.IsOn = await Task.Run(() => t.Read() ?? false);
            t.Status = t.IsOn == turnOn
                ? (turnOn ? "Aplicado." : "Desligado.") + (t.NeedsRestart ? " Reinicie o PC para valer." : "")
                : "O Windows não aceitou a mudança (pode exigir administrador).";
        }
        catch (Exception ex)
        {
            try { t.IsOn = await Task.Run(() => t.Read() ?? false); } catch { }
            t.Status = $"Falhou: {Err(ex)}";
            Infrastructure.AppLog.Error("ajuste " + t.Id, ex);
        }
        finally { box.IsEnabled = true; }
        box.IsChecked = t.IsOn; // o binding é só leitura: volta ao estado real
    }

    // ----- USB e portas COM -----

    private List<UsbDevice> _usb = new();
    private int _usbScanVer;

    private async void ScanUsb()
    {
        int ver = ++_usbScanVer;
        bool showAll = UsbShowAll.IsChecked == true;
        try
        {
            var (list, comResult, comErr) = await Task.Run(() =>
            {
                var devices = UsbCleaner.List();
                (List<int> Reserved, List<int> InUse)? com = null;
                string? err = null;
                try { com = UsbCleaner.ComStatus(); }
                catch (Exception ex) { err = Err(ex); }
                return (devices, com, err);
            });
            if (ver != _usbScanVer || _closed) return;
            _usb = list;

            static bool Relevant(UsbDevice d) => d.Port != null || d.Maker != null;
            var connected = _usb.Where(d => d.Present && Relevant(d)).ToList();
            UsbConnected.Text = connected.Count == 0 ? "Nenhuma placa ou porta serial conectada."
                              : string.Join("\n", connected.Select(d => $"{d.Port ?? "—"} · {d.Name}"));

            var shown = _usb.Where(d => !d.Present && (showAll || Relevant(d))).ToList();
            UsbList.ItemsSource = shown;
            int ghosts = _usb.Count(d => !d.Present);
            UsbSummary.Text = shown.Count == 0
                ? "Nenhum registro antigo encontrado."
                : $"{shown.Count} registros antigos na lista ({ghosts} dispositivos ausentes no total).";

            if (comResult is { } cr)
            {
                string R(IEnumerable<int> l) => l.Any() ? string.Join(", ", l.Select(n => $"COM{n}")) : "nenhum";
                UsbComDb.Text = $"{cr.Reserved.Count} reservados: {R(cr.Reserved)}\nEm uso agora: {R(cr.InUse)}";
            }
            else if (comErr != null)
            {
                UsbComDb.Text = comErr;
            }
            BtnComDbRestore.IsEnabled = _settings.ComDbBackup != null;
        }
        catch (Exception ex) { if (ver == _usbScanVer && !_closed) UsbResult.Text = $"Não foi possível listar os dispositivos: {Err(ex)}"; }
    }

    private void BtnUsbScan_Click(object sender, RoutedEventArgs e) => ScanUsb();
    private void UsbShowAll_Changed(object sender, RoutedEventArgs e) { if (UsbList != null) ScanUsb(); }

    private bool RequireAdmin()
    {
        if (SensorMonitor.IsElevated) return true;
        ThgDialog.Show("Esta ação precisa do tHg Optimization aberto como administrador.", "tHg Optimization",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private async void BtnUsbRemove_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunAsync("janela", async () =>
    {
        var sel = _usb.Where(d => d.Selected && !d.Present).ToList();
        if (sel.Count == 0) { UsbResult.Text = "Nenhum registro selecionado."; return; }
        if (!RequireAdmin()) return;
        string names = string.Join("\n", sel.Take(12).Select(d => $"  • {d.Name}{(d.Port != null ? "" : $" ({d.Class})")}"))
                       + (sel.Count > 12 ? $"\n  … e mais {sel.Count - 12}" : "");
        var r = ThgDialog.Show($"Remover {sel.Count} registros de dispositivos que não estão conectados?\n\n{names}\n\n" +
                                "Se plugar algum deles de novo, o Windows reinstala automaticamente.",
                                "MAKER", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;

        BtnUsbRemove.IsEnabled = false;
        UsbResult.Text = "Removendo…";
        var (removed, failed) = await Task.Run(() => UsbCleaner.Remove(sel.Select(d => d.InstanceId)));
        BtnUsbRemove.IsEnabled = true;
        UsbResult.Text = $"{removed} registros removidos." +
                         (failed.Count > 0 ? $" Não removidos: {string.Join("; ", failed.Take(5))}" : "") +
                         " Para liberar os números COM que eles prendiam, use \"Liberar números COM presos\".";
        ScanUsb();
    }, ex => { BtnUsbRemove.IsEnabled = true; UsbResult.Text = "A remoção não terminou."; Toast("tHg Optimization", "Não foi possível concluir: " + Err(ex), ""); });

    private void BtnComDb_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireAdmin()) return;
        var (reserved, inUse) = UsbCleaner.ComStatus();
        var freed = reserved.Except(inUse).ToList();
        if (freed.Count == 0) { UsbResult.Text = "Nenhum número COM preso: todos os reservados estão em uso."; return; }
        var r = ThgDialog.Show($"Liberar {freed.Count} números COM presos por dispositivos que não estão conectados?\n\n" +
                                $"Liberados: {string.Join(", ", freed.Select(n => $"COM{n}"))}\n" +
                                $"Mantidos (em uso): {(inUse.Count > 0 ? string.Join(", ", inUse.Select(n => $"COM{n}")) : "nenhum")}\n\n" +
                                "A próxima placa plugada vai receber um número baixo (COM3, COM4…). " +
                                "O valor atual fica guardado para \"Desfazer liberação\".",
                                "MAKER", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;
        try
        {
            var old = UsbCleaner.RebuildComDb();
            _settings.ComDbBackup ??= old; // guarda o original da primeira vez
            _settings.Save();
            UsbResult.Text = $"Liberados: {string.Join(", ", freed.Select(n => $"COM{n}"))}. Plugue a placa de novo para ela pegar um número baixo.";
        }
        catch (Exception ex) { UsbResult.Text = $"Falhou: {Err(ex)}"; }
        ScanUsb();
    }

    private void BtnComDbRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.ComDbBackup == null || !RequireAdmin()) return;
        try
        {
            UsbCleaner.RestoreComDb(_settings.ComDbBackup);
            _settings.ComDbBackup = null;
            _settings.Save();
            UsbResult.Text = "Reservas de números COM restauradas para como estavam.";
        }
        catch (Exception ex) { UsbResult.Text = $"Falhou: {Err(ex)}"; }
        ScanUsb();
    }

    private async void BtnRestoreTweaks_Click(object sender, RoutedEventArgs e)
    {
        if (!_settings.TweakBackup.Keys.Any(k => !WindowsTweaks.IsOtherPageKey(k)))
        {
            Toast("OTIMIZA", "Nenhum ajuste foi alterado pelo tHg Optimization ainda.", "");
            return;
        }
        var r = ThgDialog.Show("Voltar todos os ajustes do Windows para como estavam antes do tHg Optimization alterá-los?",
                                "OTIMIZA", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;
        bool restart = _tweaks.Any(t => t.NeedsRestart && _settings.TweakBackup.Keys.Any(k => k == t.Id || k.StartsWith(t.Id + ".")));
        await Infrastructure.UiGuard.RunButtonAsync(sender as UIElement, "restaurar", async () =>
        {
            var failed = await Task.Run(() => WindowsTweaks.RestoreAll(_tweaks, _settings));
            await RefreshTweaksAsync("optimize", _tweaks, errorPrefix: null);
            if (failed.Count > 0) { Toast("OTIMIZA", WindowsTweaks.DescribeRestoreFailure(failed), ""); return; }
            foreach (var t in _tweaks) t.Status = "Restaurado.";
            Toast("OTIMIZA", restart ? "Ajustes restaurados. Alguns só voltam ao original depois de reiniciar o PC." : "Ajustes restaurados.", "");
        }, ex => Toast("OTIMIZA", "Não foi possível restaurar: " + Err(ex), ""));
    }

    // ---------------- BENCH: benchmarks de jogo ----------------

    public sealed record MemRow(string Label, string Value, string Hint);
    private bool _gameBenchRunning;
    private GpuGameBench? _gpuBench;
    private bool _gpuBenchActive;

    /// <summary>
    /// Cena de GPU, disco ou OC rodando: sensores e overlay pausados (consultas ao driver geram engasgos no frametime).
    /// Ligar também isola o teste: coleta de lixo antes, GC sem pausas longas durante e timers secundários parados.
    /// </summary>
    private bool GpuBenchActive
    {
        get => _gpuBenchActive;
        set
        {
            if (_gpuBenchActive == value) return;
            _gpuBenchActive = value;
            if (value) BeginBenchIsolation(); else EndBenchIsolation();
        }
    }

    private System.Runtime.GCLatencyMode _benchGcMode;
    private bool _benchPausedLcd, _benchPausedLight, _benchPausedAula;

    private void BeginBenchIsolation()
    {
        PrepareBenchMemory();
        _benchGcMode = System.Runtime.GCSettings.LatencyMode;
        try { System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency; } catch { }
        // Telas LCD, efeitos RGB e troca de perfil do teclado param durante a medição e voltam no fim.
        static bool Pause(DispatcherTimer? t) { if (t?.IsEnabled != true) return false; t.Stop(); return true; }
        _benchPausedLcd = Pause(_lcdLoopTimer);
        _benchPausedLight = Pause(_lightTimer);
        _benchPausedAula = Pause(_aulaTimer);
    }

    private void EndBenchIsolation()
    {
        try { System.Runtime.GCSettings.LatencyMode = _benchGcMode; } catch { }
        if (_benchPausedLcd) _lcdLoopTimer?.Start();
        if (_benchPausedLight) _lightTimer?.Start();
        if (_benchPausedAula) _aulaTimer?.Start();
        _benchPausedLcd = _benchPausedLight = _benchPausedAula = false;
    }

    /// <summary>Recolhe o lixo de antes do teste: uma coleta completa no meio da medição derrubaria o 1% low.</summary>
    private static void PrepareBenchMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
    private CancellationTokenSource? _gameBenchCts;

    /// <summary>Descarta e limpa o campo: um clique depois do fim encontra null, não um Cancel em objeto descartado. O token já entregue continua legível.</summary>
    private static void DisposeCts(ref CancellationTokenSource? cts)
    {
        cts?.Dispose();
        cts = null;
    }

    private System.Windows.Media.Imaging.WriteableBitmap? _simBitmap;
    private int[] _simPixels = Array.Empty<int>();
    private const int SimView = 440;

    private bool AnyBenchRunning => BenchRunning || _gameBenchRunning;

    private void BenchTest_Checked(object sender, RoutedEventArgs e)
    {
        if (BenchPanelRender == null) return; // durante InitializeComponent
        string test = (string)((FrameworkElement)sender).Tag;
        BenchPanelRender.Visibility = test == "render" ? Visibility.Visible : Visibility.Collapsed;
        BenchPanelGpu.Visibility = test == "gpu" ? Visibility.Visible : Visibility.Collapsed;
        BenchPanelRt.Visibility = test == "rt" ? Visibility.Visible : Visibility.Collapsed;
        BenchPanelSim.Visibility = test == "sim" ? Visibility.Visible : Visibility.Collapsed;
        BenchPanelMem.Visibility = test == "mem" ? Visibility.Visible : Visibility.Collapsed;
        BenchPanelDisk.Visibility = test == "disk" ? Visibility.Visible : Visibility.Collapsed;
        if (test == "disk") InitDiskBench();
        BenchSub.Text = test switch
        {
            "gpu" => "Cena de jogo em Direct3D 11 para medir a placa de vídeo, no estilo 3DMark / Unigine",
            "rt" => "Ray tracing por hardware (DXR 1.1, Direct3D 12): usa os núcleos de RT da placa, com 3 passadas e nota pela mediana",
            "sim" => "Quanto FPS a CPU aguenta numa simulação de jogo com milhares de unidades",
            "mem" => "Latência e banda da RAM e velocidade de carregamento do disco",
            "disk" => "Velocidade de leitura e escrita do disco: sequencial e acessos aleatórios de 4 KB, no estilo CrystalDiskMark",
            _ => "Benchmark de CPU por renderização 3D (path tracing), no mesmo princípio do Cinebench",
        };
        UpdateGameBenchHistory();
    }

    private void SaveBenchRecord(string test, double score, string summary)
    {
        AddEvent("", "Benchmark concluído", summary, "");
        var record = new BenchRecord(DateTime.Now, test, score, summary);
        _settings.Mutate(() =>
        {
            _settings.BenchRecords.Insert(0, record);
            // Mantém os 10 mais recentes de cada teste.
            _settings.BenchRecords = _settings.BenchRecords.GroupBy(r => r.Test).SelectMany(g => g.Take(10))
                                              .OrderByDescending(r => r.Date).ToList();
        });
        _settings.Save();
        UpdateGameBenchHistory();
        ConcludeMeasurement(test, score);
    }

    private void UpdateGameBenchHistory()
    {
        List<MeterItem> For(string test)
        {
            var list = _settings.CopyList(s => s.BenchRecords.Where(r => r.Test == test));
            double best = list.Count > 0 ? list.Max(r => r.Score) : 1;
            return list.Select(r => new MeterItem($"{r.Date:dd/MM HH:mm}", r.Summary, best > 0 ? r.Score / best : 0)).ToList();
        }
        GbHistory.ItemsSource = For("gpu");
        RtHistory.ItemsSource = RtHistoryItems();
        SimHistory.ItemsSource = For("sim");
        MemHistory.ItemsSource = For("mem");
        DiskHistory.ItemsSource = For("disk");
    }

    private void SetGameBenchRunning(Button btn, bool running)
    {
        _gameBenchRunning = running;
        btn.Content = running ? "CANCELAR" : "INICIAR";
        btn.Style = (Style)FindResource(running ? "OutlineButton" : "PrimaryButton");
        BenchTestPanel.IsEnabled = !running;
    }

    // ----- Cena de jogo (GPU) -----

    private async void BtnGpuBench_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunAsync("janela", async () =>
    {
        if (_gameBenchRunning) { _gpuBench?.Cancel(); return; }
        if (AnyBenchRunning || TestRunning) { GbStatus.Text = "Termine o outro teste antes."; return; }

        var size = (CheckedTag(GbResPanel) ?? "1920x1080").Split('x').Select(int.Parse).ToArray();
        int secs = int.Parse(CheckedTag(GbDurPanel) ?? "60");
        _gpuBench = new GpuGameBench
        {
            Width = size[0], Height = size[1], Duration = TimeSpan.FromSeconds(secs),
            AdapterName = _gpus.Count > 0 ? _gpus[0].Name : ""
        };
        SetGameBenchRunning(BtnGpuBench, true);
        GbResult.ItemsSource = null;
        var bench = _gpuBench;
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal, (_, _) =>
        {
            GbFpsNow.Text = bench.CurrentFps > 0 ? $"{bench.CurrentFps:0}" : "—";
            GbProgress.ScaleX = bench.Progress;
            GbStatus.Text = $"Rodando · {size[0]}x{size[1]} · {bench.Progress:P0}";
        }, Dispatcher);
        timer.Start();
        Infrastructure.TimerRegistry.Track("Cena de jogo: progresso", "Bench", timer);
        GpuBenchActive = true;
        GbGpuNow.Text = "sensores pausados";
        bool overlayWasOn = ChkOverlay.IsChecked == true;
        if (overlayWasOn) ChkOverlay.IsChecked = false; // o overlay também consulta a GPU

        // Thread dedicada: a cena roda num loop próprio com prioridade alta.
        // Se a cena cair (driver de vídeo reiniciado, por exemplo), o timer e a pausa dos sensores não podem ficar presos.
        var run = Task.Factory.StartNew(bench.Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        string? fail = null;
        try { await run; }
        catch (Exception ex) { fail = Err(ex); }
        finally
        {
            timer.Stop();
            Infrastructure.TimerRegistry.Unregister("Cena de jogo: progresso");
            GpuBenchActive = false;
            if (overlayWasOn) ChkOverlay.IsChecked = true;
            GbGpuNow.Text = "—";
            SetGameBenchRunning(BtnGpuBench, false);
        }
        if (fail != null) { GbProgress.ScaleX = 0; GbStatus.Text = $"O teste parou: {fail}"; return; }
        var r = await run;
        GbProgress.ScaleX = 0;
        GbFpsNow.Text = "—";

        if (r == null)
        {
            GbStatus.Text = bench.Cancelled ? "Cancelado" : $"Falhou: {bench.Error}";
            return;
        }
        GbStatus.Text = $"Concluído · {r.Adapter}";
        GbResult.ItemsSource = new[]
        {
            new KeyValuePair<string, string>("Nota", $"{r.Score:N0} pts"),
            new KeyValuePair<string, string>("FPS médio", $"{r.AvgFps:0.0}"),
            new KeyValuePair<string, string>("1% low", $"{r.Low1Fps:0.0}"),
            new KeyValuePair<string, string>("Resolução", $"{r.Width}x{r.Height}"),
            new KeyValuePair<string, string>("Frames", $"{r.Frames:N0}"),
        };
        SaveBenchRecord("gpu", r.Score, $"{r.Score:N0} pts · {r.AvgFps:0} FPS · {r.Height}p");
        ShowBenchReference(GbReference, BtnGbShare, Core.Benchmark.ReferenceBenchmarks.Load()?.FindGpu(r.Adapter, "game", $"{r.Height}p", r.Score));
    }, ex => Toast("tHg Optimization", "Não foi possível concluir: " + Err(ex), ""));

    // ----- Simulação de jogo (CPU) -----

    private async void BtnSimBench_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunAsync("janela", async () =>
    {
        if (_gameBenchRunning) { _gameBenchCts?.Cancel(); return; }
        if (AnyBenchRunning || TestRunning) { SimStatus.Text = "Termine o outro teste antes."; return; }

        int secs = int.Parse(CheckedTag(SimDurPanel) ?? "20");
        _simBitmap ??= new System.Windows.Media.Imaging.WriteableBitmap(SimView, SimView, 96, 96, PixelFormats.Bgra32, null);
        if (_simPixels.Length == 0) _simPixels = new int[SimView * SimView];
        SimImage.Source = _simBitmap;
        SimIdle.Visibility = Visibility.Collapsed;

        var sim = new GameSimBench();
        _gameBenchCts = new CancellationTokenSource();
        var ct = _gameBenchCts.Token;
        SetGameBenchRunning(BtnSimBench, true);
        SimResult.ItemsSource = null;
        SimStatus.Text = "Aquecendo (2 s)…";
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Render, (_, _) =>
        {
            DrawSim(sim);
            SimProgress.ScaleX = sim.Progress;
            if (sim.FramesDone > 0) SimStatus.Text = $"Simulando · {sim.Progress:P0}";
            SimFpsNow.Text = sim.CurrentFps > 0 ? $"{sim.CurrentFps:0} FPS" : "";
        }, Dispatcher);
        timer.Start();
        Infrastructure.TimerRegistry.Track("Simulação de jogo: progresso", "Bench", timer);

        PrepareBenchMemory();
        var run = Task.Run(() => sim.Run(TimeSpan.FromSeconds(secs), ct));
        string? fail = null;
        try { await run; }
        catch (Exception ex) when (ex is not OperationCanceledException) { fail = Err(ex); }
        catch (OperationCanceledException) { }
        finally
        {
            timer.Stop();
            Infrastructure.TimerRegistry.Unregister("Simulação de jogo: progresso");
            SetGameBenchRunning(BtnSimBench, false);
            DisposeCts(ref _gameBenchCts);
        }
        bool cancelled = ct.IsCancellationRequested;
        if (fail != null) { SimProgress.ScaleX = 0; SimStatus.Text = $"O teste parou: {fail}"; return; }
        if (cancelled && !run.IsCompletedSuccessfully) { SimProgress.ScaleX = 0; SimStatus.Text = "Cancelado"; return; }
        var r = await run;
        SimProgress.ScaleX = 0;
        SimFpsNow.Text = "";
        if (cancelled) { SimStatus.Text = "Cancelado"; return; }

        SimStatus.Text = $"Concluído · {r.Frames:N0} frames em {r.Seconds:0} s";
        SimResult.ItemsSource = new[]
        {
            new KeyValuePair<string, string>("FPS médio (nota)", $"{r.AvgFps:0}"),
            new KeyValuePair<string, string>("1% low", $"{r.Low1Fps:0}"),
            new KeyValuePair<string, string>("Thread principal", $"{r.MainThreadMs:0.00} ms/frame"),
            new KeyValuePair<string, string>("Física + IA (paralelo)", $"{r.ParallelMs:0.00} ms/frame"),
            new KeyValuePair<string, string>("Unidades", $"{GameSimBench.Entities:N0}"),
        };
        SaveBenchRecord("sim", r.Score, $"{r.AvgFps:0} FPS · 1% low {r.Low1Fps:0}");
    }, ex => Toast("tHg Optimization", "Não foi possível concluir: " + Err(ex), ""));

    /// <summary>Vista de cima da batalha: time A em branco, time B em cinza.</summary>
    private void DrawSim(GameSimBench sim)
    {
        Array.Fill(_simPixels, unchecked((int)0xFF050505));
        float[] xs = sim.ViewX, ys = sim.ViewY; byte[] team = sim.ViewTeam;
        float k = SimView / GameSimBench.World;
        for (int i = 0; i < GameSimBench.Entities; i++)
        {
            int px = (int)(xs[i] * k), py = (int)(ys[i] * k);
            if ((uint)px < SimView && (uint)py < SimView)
                _simPixels[py * SimView + px] = team[i] == 0 ? unchecked((int)0xFFF5F5F5) : unchecked((int)0xFF5A5A5A);
        }
        _simBitmap!.WritePixels(new Int32Rect(0, 0, SimView, SimView), _simPixels, SimView * 4, 0);
    }

    // ----- Memória e carregamento -----

    private async void BtnMemBench_Click(object sender, RoutedEventArgs e)
    {
        if (_gameBenchRunning) { _gameBenchCts?.Cancel(); return; }
        if (AnyBenchRunning || TestRunning) { MemStatus.Text = "Termine o outro teste antes."; return; }

        _gameBenchCts = new CancellationTokenSource();
        var ct = _gameBenchCts.Token;
        SetGameBenchRunning(BtnMemBench, true);
        var rows = new List<MemRow>();
        void Show() => MemResult.ItemsSource = rows.ToList();
        (string Phase, double Frac) progress = ("", 0);
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(150), DispatcherPriority.Normal, (_, _) =>
        {
            MemStatus.Text = progress.Phase;
            MemProgress.ScaleX = progress.Frac;
        }, Dispatcher);
        timer.Start();
        Infrastructure.TimerRegistry.Track("Memória: progresso", "Bench", timer);

        try
        {
            progress = ("Medindo latência da RAM…", 0.05);
            PrepareBenchMemory();
            double lat = await Task.Run(() => MemoryBench.MeasureLatencyNs(ct));
            ct.ThrowIfCancellationRequested();
            rows.Add(new MemRow("Latência da RAM", $"{lat:0.0} ns", "Acesso aleatório. Menor é melhor; pesa muito em jogos competitivos."));
            Show();

            progress = ("Medindo banda da RAM…", 0.2);
            var bw = await Task.Run(() => MemoryBench.MeasureBandwidth(ct));
            ct.ThrowIfCancellationRequested();
            rows.Add(new MemRow("Banda de leitura da RAM", $"{bw.Read:0.0} GB/s", "Todas as threads lendo em sequência."));
            rows.Add(new MemRow("Banda de cópia da RAM", $"{bw.Copy:0.0} GB/s", "Leitura + escrita."));
            Show();

            var load = await Task.Run(() => MemoryBench.MeasureLoading((phase, f) => progress = (phase, 0.35 + f * 0.6), ct));
            rows.Add(new MemRow($"SSD {load.Drive} · leitura sequencial", $"{load.SeqReadMBs:N0} MB/s", "Pacote de 512 MB, sem cache do Windows."));
            rows.Add(new MemRow("Assets pequenos", $"{load.FilesPerSec:N0} arq/s",
                                $"Mil arquivos de 64 KB com 8 threads ({load.SmallFilesMBs:N0} MB/s), como engines modernas."));
            rows.Add(new MemRow("Carregamento do mapa", $"{load.MapLoadSeconds:0.00} s", "Pacote + assets: quanto menor, mais rápido o jogo carrega."));
            Show();

            MemStatus.Text = "Concluído · arquivos de teste apagados";
            // Nota para a barra do histórico: mais rápido = maior (inverso da latência × velocidade de carga).
            SaveBenchRecord("mem", 1000 / lat + 10 / load.MapLoadSeconds,
                            $"{lat:0} ns · {bw.Read:0} GB/s · mapa {load.MapLoadSeconds:0.00} s");
        }
        catch (OperationCanceledException) { MemStatus.Text = "Cancelado (arquivos de teste apagados)"; }
        catch (Exception ex) { MemStatus.Text = $"Falhou: {Err(ex)}"; }
        finally
        {
            timer.Stop();
            Infrastructure.TimerRegistry.Unregister("Memória: progresso");
            MemProgress.ScaleX = 0;
            SetGameBenchRunning(BtnMemBench, false);
            DisposeCts(ref _gameBenchCts);
            _ = Task.Run(MemoryRelease.Trim); // devolve ao Windows o que os testes usaram
        }
    }

    // ---------------- Overlay ----------------

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        System.Windows.Interop.HwndSource.FromHwnd(hwnd)?.AddHook(HotkeyHook);
        UI.Services.WindowEffects.Apply(this, ThemeManager.IsLight);
        // Atalho do overlay (padrão Ctrl + Shift + O), configurável na página Overlay.
        RegisterOverlayHotkey();
        RegisterLabHotkey();
    }

    private IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312 && wParam.ToInt32() == HotkeyId) // WM_HOTKEY
        {
            ChkOverlay.IsChecked = ChkOverlay.IsChecked != true;
            handled = true;
        }
        else if (msg == 0x0312 && wParam.ToInt32() == LabHotkeyId)
        {
            OnLabHotkey();
            handled = true;
        }
        else if (msg == 0x0219) // WM_DEVICECHANGE
            OnDeviceChange(wParam.ToInt32(), lParam);
        return IntPtr.Zero;
    }

    private void ChkOverlay_Changed(object sender, RoutedEventArgs e)
    {
        if (ChkOverlay.IsChecked == true)
        {
            _overlay ??= new OverlayWindow();
            ApplyOverlayOptions();
            _overlay.Show();
            // Prioridade de fundo: o overlay nunca passa na frente da entrada e da renderização da própria janela.
            _overlayTimer ??= new DispatcherTimer(MonitorProfiles.Interval(Profile), DispatcherPriority.Background,
                                                  (_, _) => UpdateOverlay(), Dispatcher);
            _overlayTimer.Interval = MonitorProfiles.Interval(Profile);
            _overlayTimer.Start();
            ManageFrameMonitor();
            UpdateOverlay();
        }
        else
        {
            _overlayTimer?.Stop();
            _overlay?.Hide();
            ManageFrameMonitor();
        }
    }

    private void OvOption_Changed(object sender, RoutedEventArgs e)
    {
        if (!_overlayReady) return;
        _settings.OverlayCorner = CheckedTag(OvCornerPanel) ?? "TL";
        _settings.OverlayScale = double.Parse(CheckedTag(OvScalePanel) ?? "1", CultureInfo.InvariantCulture);
        _settings.OverlayLayout = CheckedTag(OvLayoutPanel) ?? "card";
        _settings.Save();
        ApplyOverlayOptions();
    }

    private void ApplyOverlayOptions()
    {
        if (_overlay == null) return;
        _overlay.Corner = Core.Performance.OverlayPerGame.Corner(_settings.OverlayCorner, OvGameProfile);
        _overlay.LayoutMode = _settings.OverlayLayout;
        _overlay.SetScale(_settings.OverlayScale);
        _overlay.Reposition();
    }

    private void UpdateOverlay()
    {
        SyncOverlayGame();
        var f = _frames.GetForegroundStats();
        if (_overlay != null && _overlay.IsVisible && !OverlayWindow.IsFullscreenExclusive())
        {
            var show = OvEffective;
            _overlay.Update(f, BuildOverlayLines(f), show, show.Contains("clock") ? DateTime.Now.ToString("HH:mm") : null);
            _overlay.KeepOnTop(); // o jogo pode ter passado na frente (janela sem borda "sempre no topo")
        }
        UpdateOverlayStatus(f);
    }


    private string? _lastOvStatus;

    private void UpdateOverlayStatus(FrameStats? f)
    {
        // Página fechada com jogo medindo: nem monta o texto. O timer do overlay preenche assim que a página abrir.
        if (f != null && !OvStatus.IsVisible) return;
        string status = _frames.Error != null ? $"Detecção de FPS indisponível: {_frames.Error}"
                      : f != null ? $"Ativa · {f.ProcessName}: {f.Fps:0} FPS ({f.FrameTimeMs:0.0} ms) · 1% low {f.Low1Fps:0}"
                      : "Ativa · aguardando um jogo em primeiro plano";
        if (status == _lastOvStatus) return;
        _lastOvStatus = status;
        OvStatus.Text = status;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    // ---------------- Stress test ----------------

    private bool TestRunning => _stress.Running || _gpuBurnOn;

    private void BtnStress_Click(object sender, RoutedEventArgs e)
    {
        if (TestRunning) StopStress("Parado pelo usuário");
        else StartStress();
    }

    /// <summary>VALIDAR EXPO/XMP: o resultado sai em frase ao terminar, em vez de só uma contagem no registro do teste.</summary>
    private bool _ramValidation;

    private void BtnStressRam_Click(object sender, RoutedEventArgs e)
    {
        if (TestRunning) return;
        ChkCpu.IsChecked = false;
        ChkGpu.IsChecked = false;
        ChkRam.IsChecked = true;
        ChkRam_Click(ChkRam, e);
        ChkGpu_Click(ChkGpu, e);
        SelectTagged(RamFractionPanel, tag => tag == "0.8");
        TxtDuration.Text = "15";
        StartStress();
        _ramValidation = TestRunning;
    }

    private void ChkRam_Click(object sender, RoutedEventArgs e)
    {
        if (RamFractionPanel != null) RamFractionPanel.IsEnabled = ChkRam.IsChecked == true;
    }

    private void ChkGpu_Click(object sender, RoutedEventArgs e)
    {
        if (GpuOptions != null) GpuOptions.IsEnabled = GpuTempLimit.IsEnabled = ChkGpu.IsChecked == true;
        if (PageStress != null) DrawChart(); // mostra/oculta a linha de limite da GPU
    }

    private static string? CheckedTag(Panel panel)
        => panel.Children.OfType<RadioButton>().FirstOrDefault(r => r.IsChecked == true)?.Tag as string;

    private void StartStress()
    {
        StressHint.Text = "";
        bool cpu = ChkCpu.IsChecked == true, ram = ChkRam.IsChecked == true, gpu = ChkGpu.IsChecked == true;
        if (!cpu && !ram && !gpu) { StressHint.Text = "Ative CPU, RAM ou GPU."; return; }

        if (!double.TryParse(TempLimit.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out _tempLimit)
            || _tempLimit < 40 || _tempLimit > 110)
        {
            StressHint.Text = "Limite da CPU deve estar entre 40 e 110 °C.";
            return;
        }
        if (gpu && (!double.TryParse(GpuTempLimit.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out _gpuTempLimit)
                    || _gpuTempLimit < 40 || _gpuTempLimit > 100))
        {
            StressHint.Text = "Limite da GPU deve estar entre 40 e 100 °C.";
            return;
        }
        if (!double.TryParse(TxtDuration.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double minutes) || minutes < 0)
        {
            StressHint.Text = "Duração inválida.";
            return;
        }
        if ((cpu || ram) && _monitor.CpuTemperature == null)
        {
            string why = SensorMonitor.IsPawnIOInstalled
                ? ""
                : "\n\nCausa provável: o driver PawnIO não está instalado. Instale com:\n" +
                  "winget install namazso.PawnIO\ne reabra o tHg Optimization.";
            var r = ThgDialog.Show("Nenhum sensor de temperatura da CPU foi encontrado, então o corte automático " +
                                    "por temperatura da CPU NÃO funcionará. Continuar mesmo assim?" + why,
                                    "tHg Optimization", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r != MessageBoxResult.Yes) return;
        }
        if (gpu && MainGpuTemp() == null)
        {
            var r = ThgDialog.Show("Nenhum sensor de temperatura da GPU foi encontrado, então o corte automático " +
                                    "por temperatura da GPU NÃO funcionará. Continuar mesmo assim?",
                                    "tHg Optimization", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (r != MessageBoxResult.Yes) return;
        }

        double fraction = double.Parse(CheckedTag(RamFractionPanel) ?? "0.6", CultureInfo.InvariantCulture);

        _stressDuration = TimeSpan.FromMinutes(minutes);
        _stressStart = DateTime.Now;
        _stressMaxTemp = 0;
        _gpuMaxTemp = 0;
        _tempHistory.Clear();
        _gpuTempHistory.Clear();

        if (cpu || ram) _stress.Start(cpu, ram, fraction);

        string gpuDesc = "não";
        if (gpu)
        {
            string res = CheckedTag(GpuResPanel) ?? "1920x1080";
            int msaa = int.Parse(CheckedTag(GpuMsaaPanel) ?? "4");
            var intensity = (CheckedTag(GpuIntensityPanel) ?? "128,48").Split(',').Select(int.Parse).ToArray();
            bool full = res == "full";
            var size = full ? new[] { 0, 0 } : res.Split('x').Select(int.Parse).ToArray();
            _burn.Start(new GpuBurnSettings
            {
                Fullscreen = full, Width = size[0], Height = size[1], Msaa = msaa,
                Shells = intensity[0], Iterations = intensity[1],
                AdapterName = _gpus.Count > 0 ? _gpus[0].Name : ""
            });
            _gpuBurnOn = true;
            gpuDesc = $"sim ({(full ? "tela cheia" : res)}, {(msaa > 1 ? $"MSAA {msaa}x" : "sem MSAA")}, " +
                      $"{GpuIntensityPanel.Children.OfType<RadioButton>().First(r => r.IsChecked == true).Content}, limite {_gpuTempLimit:0} °C)";
        }

        SetStressControls(running: true);
        SetStatus("Rodando", alert: false);
        Log($"Iniciado · CPU {(cpu ? $"sim (limite {_tempLimit:0} °C)" : "não")} · RAM {(ram ? $"sim ({fraction:P0} da livre)" : "não")} · " +
            $"GPU {gpuDesc} · {(minutes > 0 ? $"{minutes:0.##} min" : "sem limite de tempo")}");
    }

    private void StopStress(string reason)
    {
        if (TestRunning) AddEvent("", "Stress test", reason, reason.StartsWith("ABORTADO") ? "abortado" : "ok");
        if (!TestRunning) return;
        var errors = _stress.MemoryErrors;
        var passes = _stress.MemoryPasses;
        bool hadRam = _stress.MemoryAllocatedBytes > 0;
        bool hadCpu = _stress.Running;
        _stress.Stop();

        string gpuSummary = "";
        if (_gpuBurnOn)
        {
            _burn.Stop();
            _gpuBurnOn = false;
            // "Pontuação" no estilo FurMark: frames renderizados e FPS médio.
            gpuSummary = $" · GPU: {_burn.Frames:N0} frames, média {_burn.AverageFps:0} FPS, temp. máx. {_gpuMaxTemp:0.#} °C";
        }
        SetStressControls(running: false);

        bool aborted = reason.StartsWith("ABORTADO");
        SetStatus(aborted ? "Abortado" : "Parado", alert: aborted);
        Log($"{reason} · duração {DateTime.Now - _stressStart:hh\\:mm\\:ss}" +
            (hadCpu ? $" · CPU temp. máx. {_stressMaxTemp:0.#} °C" : "") +
            (hadRam ? $" · RAM {passes} passes, {errors} erros" : "") + gpuSummary);
        if (_ramValidation)
        {
            _ramValidation = false;
            StressHint.Text = Core.Performance.RamTuningGuide.ValidationMessage(errors, passes, DateTime.Now - _stressStart, reason == "Parado pelo usuário");
        }
    }

    private void SetStressControls(bool running)
    {
        BtnStress.Content = running ? "PARAR" : "INICIAR";
        BtnStress.Style = (Style)FindResource(running ? "OutlineButton" : "PrimaryButton");
        ChkCpu.IsEnabled = ChkRam.IsEnabled = ChkGpu.IsEnabled = !running;
        RamFractionPanel.IsEnabled = !running && ChkRam.IsChecked == true;
        GpuOptions.IsEnabled = GpuTempLimit.IsEnabled = !running && ChkGpu.IsChecked == true;
        TempLimit.IsEnabled = TxtDuration.IsEnabled = !running;
        UpdateSideStatus();
    }

    private void UpdateSideStatus()
    {
        if (TestRunning || _stress.Running || _gpuBurnOn) SideStress.Text = "rodando";
        else if (_gm?.Active == true) SideStress.Text = "em jogo";
        else SideStress.Text = "parado";
    }

    private void SetStatus(string text, bool alert)
    {
        StStatus.Text = text;
        SetCardAlert(StatusCard, StatusLed, alert);
    }

    /// <summary>Temperatura do núcleo da GPU principal (dedicada).</summary>
    private float? MainGpuTemp()
    {
        if (_gpus.Count == 0) return null;
        if (_gpuSnap.CoreTemp is float t) return t;
        string norm = Core.Hardware.GpuTelemetryBridge.NormalizeGpuName(_gpus[0].Name);
        float? first = null;
        foreach (var r in _monitor.Rows)
        {
            if (r.Type != SensorType.Temperature || r.RawValue is not float v) continue;
            if (!Core.Hardware.GpuTelemetryBridge.MatchesGpu(r.Hardware, norm)) continue;
            if (r.Name == "GPU Core") return v;
            first ??= v;
        }
        return first;
    }

    /// <summary>Consumo da GPU principal: snapshot unificado (NVML ou LibreHardwareMonitor).</summary>
    private float? MainGpuPower()
    {
        if (_gpus.Count == 0) return null;
        if (_gpuSnap.PowerWatts is float pw) return pw;
        string norm = Core.Hardware.GpuTelemetryBridge.NormalizeGpuName(_gpus[0].Name);
        foreach (var r in _monitor.Rows)
            if (r.Type == SensorType.Power && r.RawValue is float v && Core.Hardware.GpuTelemetryBridge.MatchesGpu(r.Hardware, norm))
                return v;
        return null;
    }

    private string MainGpuPerfCap() => _gpus.Count == 0 ? "" : _gpuSnap.PerfCapText;

    private void UpdateStressPanel()
    {
        float? temp = _monitor.CpuTemperature;
        float? load = _monitor.CpuLoad;
        SideTemp.Text = temp == null ? "—" : $"{temp:0.#} °C";
        SideLoad.Text = load == null ? "—" : $"{load:0} %";
        UpdateSideStatus();
        if (!PageStress.IsVisible && !TestRunning) return;

        float? power = _monitor.CpuPower;
        float? gTemp = MainGpuTemp();
        float? gPower = MainGpuPower();

        if (temp is float t)
        {
            _tempHistory.Add(t);
            if (_tempHistory.Count > HistoryLength) _tempHistory.RemoveAt(0);
            if (_stress.Running && t > _stressMaxTemp) _stressMaxTemp = t;
        }
        if (gTemp is float gt)
        {
            _gpuTempHistory.Add(gt);
            if (_gpuTempHistory.Count > HistoryLength) _gpuTempHistory.RemoveAt(0);
            if (_gpuBurnOn && gt > _gpuMaxTemp) _gpuMaxTemp = gt;
        }

        StTemp.Text = SideTemp.Text;
        StTempMax.Text = _stressMaxTemp > 0 ? $"máx. {_stressMaxTemp:0.#} °C" : "máx. —";
        StLoad.Text = load == null ? "carga —" : $"carga {load:0} %";
        StPower.Text = power == null ? "—" : $"{power:0.#} W";

        StGpuTemp.Text = gTemp == null ? "—" : $"{gTemp:0.#} °C";
        StGpuTempMax.Text = _gpuMaxTemp > 0 ? $"máx. {_gpuMaxTemp:0.#} °C" : "máx. —";
        StGpuPower.Text = gPower == null ? "—" : $"{gPower:0.#} W";
        string cap = MainGpuPerfCap();
        StGpuCap.Text = cap.Length > 0 ? $"limitador: {cap}" : "—";
        StFps.Text = _gpuBurnOn && _burn.Fps > 0 ? $"{_burn.Fps:0}" : "—";
        StFpsAvg.Text = _gpuBurnOn && _burn.AverageFps > 0 ? $"média {_burn.AverageFps:0}" : "média —";

        if (TestRunning)
        {
            var elapsed = DateTime.Now - _stressStart;
            StElapsed.Text = elapsed.ToString(@"hh\:mm\:ss");
            StRam.Text = _stress.MemoryAllocatedBytes > 0
                ? $"{_stress.MemoryPasses} / {_stress.MemoryErrors}"
                : "—";

            if (_stress.Running && temp >= _tempLimit)
                StopStress($"ABORTADO: CPU a {temp:0.#} °C atingiu o limite de {_tempLimit:0} °C");
            else if (_gpuBurnOn && gTemp >= _gpuTempLimit)
                StopStress($"ABORTADO: GPU a {gTemp:0.#} °C atingiu o limite de {_gpuTempLimit:0} °C");
            else if (_stress.MemoryErrors > 0)
                StopStress($"ABORTADO: {_stress.MemoryErrors} erros de memória detectados");
            else if (_gpuBurnOn && !_burn.Running)
                StopStress(_burn.Error != null ? $"ABORTADO: falha na GPU ({_burn.Error})"
                                               : "Janela da GPU fechada pelo usuário");
            else if (_stressDuration > TimeSpan.Zero && elapsed >= _stressDuration)
                StopStress("Concluído (tempo esgotado)");
        }

        if (PageStress.IsVisible) DrawChart();
    }

    private void Log(string msg)
    {
        StressLog.Items.Add($"{DateTime.Now:HH:mm:ss}  {msg}");
        StressLog.ScrollIntoView(StressLog.Items[^1]);
    }

    private static readonly DoubleCollection LimitDash = Views.DashChartView.FrozenDash(4, 3);

    private void TempChart_SizeChanged(object sender, SizeChangedEventArgs e) => DrawChart();

    /// <summary>Desenha o histórico de temperatura da CPU (branco) e da GPU (cinza) com as linhas de limite.</summary>
    private void DrawChart()
    {
        TempChart.Children.Clear();
        double w = TempChart.ActualWidth, h = TempChart.ActualHeight;
        if (w < 50 || h < 40) return;

        const double left = 36, top = 6, bottom = 6;
        double plotW = w - left, plotH = h - top - bottom;
        double yMin = 20, yMax = Math.Max(110, Math.Max(_tempLimit, _gpuTempLimit) + 10);
        double Y(double v) => top + plotH * (1 - (Math.Clamp(v, yMin, yMax) - yMin) / (yMax - yMin));

        var gridBrush = (Brush)FindResource("Line");
        for (double v = yMin; v <= yMax; v += 20)
        {
            TempChart.Children.Add(new Line { X1 = left, X2 = w, Y1 = Y(v), Y2 = Y(v), Stroke = gridBrush });
            var lbl = new TextBlock { Text = $"{v:0}°", FontSize = 10, Foreground = (Brush)FindResource("Faint"),
                                      FontFamily = (FontFamily)FindResource("Mono") };
            Canvas.SetLeft(lbl, 0); Canvas.SetTop(lbl, Y(v) - 7);
            TempChart.Children.Add(lbl);
        }

        void LimitLine(double v, Brush b) => TempChart.Children.Add(new Line
        {
            X1 = left, X2 = w, Y1 = Y(v), Y2 = Y(v),
            Stroke = b, StrokeThickness = 1, StrokeDashArray = LimitDash
        });
        LimitLine(_tempLimit, Muted);
        if (ChkGpu.IsChecked == true) LimitLine(_gpuTempLimit, (Brush)FindResource("Faint"));

        double step = plotW / (HistoryLength - 1);
        void Series(List<double> data, Brush stroke, bool fill)
        {
            if (data.Count < 2) return;
            int offset = HistoryLength - data.Count; // alinha à direita
            var line = new Polyline { Stroke = stroke, StrokeThickness = 1.6, StrokeLineJoin = PenLineJoin.Round };
            for (int i = 0; i < data.Count; i++)
                line.Points.Add(new Point(left + (offset + i) * step, Y(data[i])));
            if (fill)
            {
                var area = new Polygon { Fill = new SolidColorBrush(Color.FromArgb(0x16, ((SolidColorBrush)FindResource("Fg")).Color.R, ((SolidColorBrush)FindResource("Fg")).Color.G, ((SolidColorBrush)FindResource("Fg")).Color.B)).Frozen() };
                foreach (var p in line.Points) area.Points.Add(p);
                area.Points.Add(new Point(line.Points[^1].X, top + plotH));
                area.Points.Add(new Point(line.Points[0].X, top + plotH));
                TempChart.Children.Add(area);
            }
            TempChart.Children.Add(line);
        }
        Series(_gpuTempHistory, Muted, fill: false);
        Series(_tempHistory, Fg, fill: true);
    }
}
