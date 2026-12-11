using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ThgOptimization.Services;

namespace ThgOptimization.Views.Pages;

public partial class OptimizePage : UserControl, ILazyPage
{
    private readonly AppSessionContext? _ctx;
    private readonly ViewModels.TweaksViewModel? _tweaks;
    private VideoVendor _dduVendor = VideoVendor.Nvidia;
    private bool _dduVendorDetected;

    internal string ActiveTweakFilter => _tweaks?.Filter ?? "rec";
    internal int VisibleTweakCardsCount => _tweaks?.VisibleCount ?? 0;
    internal ViewModels.TweaksViewModel? Tweaks => _tweaks;

    internal static ViewModels.TweaksServices TweaksFor(AppSessionContext ctx) => new(
        () => ctx.Tweaks.ToList(),
        ctx.Settings,
        ctx.Settings.Save,
        ctx.ConfirmAsync,
        ctx.Toast);

    internal ViewModels.AuditViewModel? Turbo { get; }
    internal ViewModels.AuditViewModel? Shield { get; }

    internal static ViewModels.AuditServices AuditFor(AppSessionContext ctx, Func<List<GamerCheck>> run) =>
        new(run, ctx.Settings, ctx.Settings.Save, ctx.ConfirmAsync, ctx.Toast);

    private static GamerAudit.Context TurboContext(AppSessionContext ctx) => new()
    {
        Gpus = ctx.Gpus,
        Tweaks = ctx.Tweaks,
        CpuName = ctx.CpuName,
        AutoGameMode = ctx.Settings.AutoGameMode,
        OverlayActive = ctx.OverlayActive,
        LastLatency = ctx.LastLatency,
        HasBackup = id => ctx.Settings.TweakBackup.ContainsKey(id),
    };

    public OptimizePage() => InitializeComponent();

    public OptimizePage(AppSessionContext ctx)
    {
        _ctx = ctx;
        InitializeComponent();
        _tweaks = new ViewModels.TweaksViewModel(TweaksFor(ctx));
        PanelTweaks.DataContext = _tweaks;
        Turbo = new ViewModels.AuditViewModel(AuditFor(ctx, () => GamerAudit.Run(TurboContext(ctx))), "TURBO", "Auditoria TURBO",
            "Auditando hardware, BIOS, Windows e rede…", security: false, canFix: true);
        PanelTurbo.DataContext = Turbo;
        Shield = new ViewModels.AuditViewModel(AuditFor(ctx, SecurityAudit.Run), "SHIELD", "SHIELD — Segurança para Gamer",
            "Auditando segurança e cofre criptográfico…", security: true, canFix: true);
        PanelShield.DataContext = Shield;
        _turboExtras = new ViewModels.TurboExtrasViewModel(ctx.Settings, TurboExtrasFor(ctx));
        PanelTurboExtras.DataContext = _turboExtras;
        _ = _turboExtras.LoadAsync();
        OnActivated();
    }

    private readonly ViewModels.TurboExtrasViewModel? _turboExtras;
    internal ViewModels.TurboExtrasViewModel? TurboExtras => _turboExtras;

    internal static ViewModels.TurboExtrasServices TurboExtrasFor(AppSessionContext ctx) => new(
        DisplayTuner.List,
        d => VrrDetector.Detect(d),
        DisplayExtras.HdrDisplays,
        DisplayExtras.SetHdr,
        (d, confirm) => DisplayTuner.ApplyWithConfirmAsync(d.Device, d.MaxHz, d.CurrentHz, ctx.Settings, confirm),
        seconds => ctx.ConfirmAsync("Manter a nova taxa?", $"O monitor está na taxa máxima. A imagem está normal? Sem resposta em {seconds} s, volta à taxa anterior.", "Manter", "Voltar"),
        () => Core.Performance.X3dGuardian.Check(ctx.CpuName),
        () => Core.Performance.HagsAdvisor.Evaluate(ctx.Tweaks.FirstOrDefault(t => t.Id == "hags")?.Read() ?? false,
                                                    ctx.Gpus.FirstOrDefault(g => g.Vendor is "NVIDIA" or "AMD") ?? ctx.Gpus.FirstOrDefault(), ctx.CpuName),
        () => ctx.Tweaks.FirstOrDefault(t => t.Id == "hags")?.Read(),
        () => GamerAudit.RamGuide(ctx.CpuName),
        () =>
        {
            var (maker, model) = OcCheck.Motherboard();
            return Core.Oc.OcBiosGuide.Text(maker, model, ctx.CpuName);
        },
        () => SensorMonitor.IsElevated);

    public void OnActivated()
    {
        if (_ctx == null) return;
        DetectDefaultDduVendor();
        RefreshDduBanner();
        _ = _tweaks?.RefreshAsync(); // os estados chegam do fundo; a lista já aparece com o que se sabe
    }

    public void OnTick() { }

    internal void SelectTab(string key)
    {
        Button target = key switch
        {
            "Tweaks" => TabTweaks,
            "Ddu" => TabDdu,
            "Shield" => TabShield,
            "Clean" => TabClean,
            "Startup" => TabStartup,
            "Apps" => TabApps,
            "Recovery" => TabRecovery,
            _ => TabTurbo,
        };
        Tab_Click(target, new RoutedEventArgs());
    }

    private void Tab_Click(object? sender, RoutedEventArgs e)
    {
        PanelTurbo.IsVisible = sender == TabTurbo;
        PanelTweaks.IsVisible = sender == TabTweaks;
        PanelDdu.IsVisible = sender == TabDdu;
        PanelShield.IsVisible = sender == TabShield;
        PanelClean.IsVisible = sender == TabClean;
        PanelStartup.IsVisible = sender == TabStartup;
        PanelApps.IsVisible = sender == TabApps;
        PanelRecovery.IsVisible = sender == TabRecovery;

        foreach (var b in new[] { TabTurbo, TabTweaks, TabDdu, TabShield, TabClean, TabStartup, TabApps, TabRecovery })
        {
            b.Classes.Remove("Active");
            if (b == sender) b.Classes.Add("Active");
        }

        if (sender == TabDdu)
        {
            DetectDefaultDduVendor();
            RefreshDduBanner();
        }
        if (sender == TabRecovery) RenderRecovery();
        PageScroll.Offset = Vector.Zero;
    }

    // ---------------- Ajustes do Windows ----------------

    internal void SetTweakFilter(string mode)
    {
        if (_tweaks == null) return;
        _tweaks.Filter = mode;
        foreach (var (chip, tag) in new[] { (ChipTweakRec, "rec"), (ChipTweakAll, "all"), (ChipTweakOn, "on"), (ChipTweakAdv, "adv") })
        {
            chip.Classes.Remove("Active");
            if (tag == mode) chip.Classes.Add("Active");
        }
    }

    private void TweakFilter_Click(object? sender, RoutedEventArgs e)
    {
        string mode = sender == ChipTweakAll ? "all"
                    : sender == ChipTweakOn ? "on"
                    : sender == ChipTweakAdv ? "adv"
                    : "rec";
        SetTweakFilter(mode);
    }


    // ---------------- DDU (Drivers de Vídeo & Áudio) ----------------

    private void DetectDefaultDduVendor()
    {
        if (_dduVendorDetected || _ctx == null || _ctx.Gpus.Count == 0) return;
        _dduVendorDetected = true;
        string v = _ctx.Gpus[0].Vendor;
        if (v.Contains("AMD", StringComparison.OrdinalIgnoreCase)) SelectDduVendor(VideoVendor.Amd);
        else if (v.Contains("Intel", StringComparison.OrdinalIgnoreCase)) SelectDduVendor(VideoVendor.Intel);
        else SelectDduVendor(VideoVendor.Nvidia);
    }

    private void RefreshDduBanner()
    {
        bool safe = DduCleaner.InSafeMode;
        TxtDduSafeMode.Text = safe ? "Modo de Segurança ATIVO" : "Modo normal do Windows";
        UiStyle.SetTone(TxtDduSafeMode, safe ? "Ok" : null);
        UiStyle.SetTone(BadgeDduMode, safe ? "Ok" : null);
        if (_ctx != null)
            BtnDduUnblockWu.IsVisible = DduCleaner.WindowsUpdateBlocked(_ctx.Settings);
    }

    private void SelectDduVendor(VideoVendor v)
    {
        _dduVendor = v;
        foreach (var (btn, target) in new[]
        {
            (DduVendorNvidia, VideoVendor.Nvidia),
            (DduVendorAmd, VideoVendor.Amd),
            (DduVendorIntel, VideoVendor.Intel),
            (DduVendorAllVideo, VideoVendor.AllVideo),
            (DduVendorRealtek, VideoVendor.Realtek),
        })
        {
            btn.Classes.Remove("Active");
            if (target == v) btn.Classes.Add("Active");
        }
    }

    private void DduVendor_Click(object? sender, RoutedEventArgs e)
    {
        VideoVendor v = sender == DduVendorAmd ? VideoVendor.Amd
                      : sender == DduVendorIntel ? VideoVendor.Intel
                      : sender == DduVendorAllVideo ? VideoVendor.AllVideo
                      : sender == DduVendorRealtek ? VideoVendor.Realtek
                      : VideoVendor.Nvidia;
        SelectDduVendor(v);
    }

    private DduOptions ReadDduOptions(DduFinish finish) => new(
        Backup: ChkDduBackup.IsChecked == true,
        BlockWindowsUpdate: ChkDduBlockWu.IsChecked == true,
        ShaderCache: ChkDduShader.IsChecked == true,
        Leftovers: ChkDduLeftovers.IsChecked == true,
        Monitors: true,
        StoreApps: true,
        RestorePoint: ChkDduRestorePoint.IsChecked == true,
        InstallerPath: null,
        Finish: finish);

    private async void BtnDduScan_Click(object? sender, RoutedEventArgs e)
    {
        BtnDduScan.IsEnabled = false;
        DduPackagesGrid.Children.Clear();
        TxtDduStatus.Text = $"Consultando pacotes {DduCleaner.Name(_dduVendor)} no Driver Store…";
        try
        {
            var pkgs = await Task.Run(() => DduCleaner.Packages(_dduVendor));
            TxtDduStatus.Text = pkgs.Count > 0
                ? $"{pkgs.Count} pacote(s) encontrado(s) para {DduCleaner.Name(_dduVendor)}."
                : $"Nenhum pacote de terceiros encontrado para {DduCleaner.Name(_dduVendor)}.";
            foreach (var p in pkgs)
            {
                var oemPill = MakePill(p.Oem, "AccentSoft", "Accent");
                oemPill.Margin = new Thickness(0);
                DduPackagesGrid.Children.Add(new Border
                {
                    Classes = { "TweakCard" },
                    Margin = new Thickness(6),
                    Padding = new Thickness(14, 10),
                    Child = new StackPanel
                    {
                        Spacing = 4,
                        Children =
                        {
                            new Grid
                            {
                                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                                Children =
                                {
                                    new TextBlock { Text = p.Original, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) },
                                    AssignCol(oemPill, 1)
                                }
                            },
                            new TextBlock { Text = $"{p.Provider} · {p.Class} · {p.Version}", Classes = { "Muted" }, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis }
                        }
                    }
                });
            }
        }
        finally { BtnDduScan.IsEnabled = true; }
    }

    private async void BtnDduSafeMode_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        var ready = await Task.Run(DduCleaner.CheckSafeModeReadiness);
        if (ready.BitLockerActive && !string.IsNullOrEmpty(ready.BitLockerDrive))
        {
            bool suspend = await _ctx.ConfirmAsync(
                "BitLocker detectado",
                $"O drive {ready.BitLockerDrive} está protegido por BitLocker.\nSuspender a proteção apenas para o ciclo de ida e volta ao Modo de Segurança?",
                "Suspender e continuar",
                "Cancelar");
            if (!suspend) return;
            if (!await Task.Run(() => DduCleaner.SuspendBitLockerOneReboot(ready.BitLockerDrive)))
            {
                _ctx.Toast("DDU", "Não foi possível suspender o BitLocker automaticamente.");
                return;
            }
        }
        else if (!string.IsNullOrEmpty(ready.WarningMessage))
        {
            if (!await _ctx.ConfirmAsync("Aviso antes do Modo de Segurança", ready.WarningMessage, "Entendi, agendar", "Cancelar"))
                return;
        }

        bool ok = await _ctx.ConfirmAsync(
            $"Limpar {DduCleaner.What(_dduVendor)} no Modo de Segurança?",
            "O Windows reiniciará em 5 segundos no Modo de Segurança, executará a limpeza completa e voltará automaticamente ao Windows normal.",
            "Reiniciar e limpar",
            "Cancelar");
        if (!ok) return;

        string err = await Task.Run(() => DduCleaner.ScheduleSafeMode(_dduVendor, ReadDduOptions(DduFinish.Restart), _ctx.Settings));
        if (!string.IsNullOrEmpty(err))
            _ctx.Toast("DDU", err);
    }

    private async void BtnDduNow_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        if (!await _ctx.ConfirmAsync($"Limpar {DduCleaner.What(_dduVendor)} agora?", "A tela pode piscar temporariamente enquanto o driver é removido. Deseja iniciar a limpeza em processo isolado?", "Iniciar limpeza", "Cancelar"))
            return;

        BtnDduNow.IsEnabled = false;
        TxtDduStatus.Text = $"Iniciando remoção de {DduCleaner.What(_dduVendor)}…";
        try
        {
            var options = ReadDduOptions(DduFinish.None);
            var vendor = _dduVendor;
            // Backup, ponto de restauração e pnputil podem passar de 2 minutos: espera até 15 antes de desistir de acompanhar.
            int? code = await Task.Run(() =>
            {
                using var proc = DduCleaner.StartWorker(vendor, options, finish: false);
                return proc.WaitForExit(15 * 60_000) ? proc.ExitCode : (int?)null;
            });
            TxtDduStatus.Text = DduResultText(vendor, code);
            RefreshDduBanner();
        }
        catch (Exception ex) { TxtDduStatus.Text = $"Falha ao iniciar DDU: {ex.Message}"; }
        finally { BtnDduNow.IsEnabled = true; }
    }

    internal static string DduResultText(VideoVendor vendor, int? exitCode) => exitCode switch
    {
        null => $"A limpeza de {DduCleaner.Name(vendor)} ainda está rodando em segundo plano. Acompanhe pelo registro em {DduCleaner.LogPath}.",
        DduCleaner.ExitAborted => $"Nada foi removido: o backup dos drivers ou o ponto de restauração pedidos falharam. Veja o registro em {DduCleaner.LogPath}.",
        DduCleaner.ExitError => $"A limpeza de {DduCleaner.Name(vendor)} parou com erro. Veja o registro em {DduCleaner.LogPath}.",
        0 => $"Nada de {DduCleaner.Name(vendor)} foi removido. Veja o registro em {DduCleaner.LogPath}.",
        int n when n > 0 && n <= 250 => $"Limpeza concluída para {DduCleaner.Name(vendor)}: {n}{(n == 250 ? "+" : "")} item(ns) removido(s). Veja o registro em {DduCleaner.LogPath}.",
        int n => $"A limpeza terminou com o código {n}. Veja o registro em {DduCleaner.LogPath}.",
    };

    private void BtnDduUnblockWu_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        DduCleaner.UnblockWindowsUpdate(_ctx.Settings);
        RefreshDduBanner();
        _ctx.Toast("DDU", "Windows Update liberado novamente para baixar drivers.");
    }

    // ---------------- Limpeza, Inicialização e Apps ----------------

    private async void BtnMeasureClean_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        BtnMeasureClean.IsEnabled = false;
        CleanList.Children.Clear();
        try
        {
            var items = await Task.Run(() => WindowsCleanup.Targets().Select(t => (Target: t, Bytes: WindowsCleanup.Measure(t))).ToList());
            foreach (var (t, bytes) in items)
            {
                var btn = new Button { Classes = { "Subtle" }, Content = "Limpar", VerticalAlignment = VerticalAlignment.Center };
                btn.Click += async (_, _) =>
                {
                    btn.IsEnabled = false;
                    long freed = await Task.Run(() => WindowsCleanup.Clean(t, _ => { }));
                    _ctx.Toast("Limpeza", $"{t.Title}: {WindowsCleanup.Size(freed)} liberados.");
                    btn.Content = "Limpo";
                };
                CleanList.Children.Add(MakeCardRow(t.Title, t.Detail, MakePill(WindowsCleanup.Size(bytes), "AccentSoft", "Accent"), btn));
            }
        }
        finally { BtnMeasureClean.IsEnabled = true; }
    }

    private async void BtnLoadStartup_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        StartupList.Children.Clear();
        var list = await Task.Run(StartupManager.List);
        foreach (var item in list.Take(40))
        {
            var toggle = new ToggleSwitch { Classes = { "Compact" }, IsChecked = item.Enabled, VerticalAlignment = VerticalAlignment.Center };
            var entry = item;
            toggle.IsCheckedChanged += async (_, _) =>
            {
                toggle.IsEnabled = false;
                await Task.Run(() => StartupManager.SetEnabled(entry, toggle.IsChecked == true));
                BtnLoadStartup_Click(null, new RoutedEventArgs());
            };
            StartupList.Children.Add(MakeCardRow(entry.Name, entry.Command, MakePill(entry.Source, "Bg", "Muted"), toggle));
        }
    }

    private async void BtnLoadApps_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        AppsList.Children.Clear();
        var apps = await Task.Run(() =>
        {
            var cat = AppInstaller.Catalog();
            AppInstaller.RefreshInstalled(cat);
            return cat;
        });
        foreach (var app in apps)
        {
            Control trailing = app.Installed
                ? MakePill("Instalado", "GoodSoft", "Good")
                : new Button { Classes = { "Subtle" }, Content = "Instalar" };
            if (trailing is Button btn)
            {
                var item = app;
                btn.Click += async (_, _) =>
                {
                    btn.IsEnabled = false;
                    btn.Content = "Instalando…";
                    try
                    {
                        var (ok, msg) = await AppInstaller.InstallAsync(item, CancellationToken.None);
                        btn.Content = ok ? "Instalado" : "Falhou";
                        if (!ok) btn.IsEnabled = true;
                        _ctx.Toast("Instalar App", msg);
                    }
                    catch (Exception ex)
                    {
                        Infrastructure.AppLog.Error("apps", ex);
                        btn.Content = "Falhou";
                        btn.IsEnabled = true;
                        _ctx.Toast("Instalar App", Infrastructure.FriendlyError.Of(ex));
                    }
                };
            }
            AppsList.Children.Add(MakeCardRow(app.Name, app.Description, null, trailing));
        }
    }

    private async void BtnLoadDrivers_Click(object? sender, RoutedEventArgs e)
    {
        AppsList.Children.Clear();
        var rows = await Task.Run(DriverManager.Inventory);
        foreach (var d in rows.Take(40))
        {
            var pill = MakePill(d.SignedText, "AccentSoft", "Accent");
            AppsList.Children.Add(MakeCardRow($"{d.Device} ({d.Vendor})", $"{d.Class} · v{d.Version} · {d.Date}", pill, null));
        }
    }

    // ---------------- Helpers Visuais ----------------

    private static Border MakeCardRow(string title, string sub, Border? badge, Control? trailing)
    {
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children =
            {
                new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }
            }
        };
        if (badge != null)
        {
            badge.Margin = new Thickness(8, 0, 0, 0);
            badge.VerticalAlignment = VerticalAlignment.Center;
            header.Children.Add(AssignCol(badge, 1));
        }

        var left = new StackPanel
        {
            Margin = new Thickness(0, 0, 12, 0),
            Spacing = 4,
            Children =
            {
                header,
                new TextBlock
                {
                    Text = sub,
                    Classes = { "Muted" },
                    MaxLines = 2,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.Wrap,
                }
            }
        };

        var card = new Border
        {
            Classes = { "TweakCard" },
            Margin = new Thickness(6),
            Child = new Grid
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                Children =
                {
                    left,
                    trailing != null ? AssignCol(trailing, 1) : new Border { [Grid.ColumnProperty] = 1 }
                }
            }
        };
        ToolTip.SetTip(card, $"{title}\n{sub}");
        return card;
    }

    private static Border MakePill(string text, string bgKey, string fgKey)
    {
        string tone = bgKey switch
        {
            "GoodSoft" => "Ok",
            "WarnSoft" => "Warn",
            "BadSoft" => "Bad",
            "AccentSoft" => "AccentPill",
            _ => "",
        };
        string fgTone = fgKey switch
        {
            "Good" => "Ok",
            "Warn" => "Warn",
            "Bad" => "Bad",
            "Accent" => "AccentText",
            _ => "",
        };
        return UiStyle.MakePill(text, tone, fgTone);
    }

    private static Control AssignCol(Control c, int col) { c[Grid.ColumnProperty] = col; return c; }
    private static Control AssignMargin(Control c, Thickness margin) { c.Margin = margin; return c; }
}
