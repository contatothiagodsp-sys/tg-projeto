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

    internal string ActiveTweakFilter => _tweaks?.Filter ?? "rec";
    internal int VisibleTweakCardsCount => _tweaks?.VisibleCount ?? 0;
    internal ViewModels.TweaksViewModel? Tweaks => _tweaks;

    internal static ViewModels.TweaksServices TweaksFor(AppSessionContext ctx) => new(
        () => ctx.Tweaks.ToList(),
        ctx.Settings,
        ctx.Settings.Save,
        ctx.ConfirmAsync,
        ctx.Toast,
        () => Core.Performance.TweakEligibilityContext.Create(
            ctx.CpuName,
            GamerAudit.Power().HasBattery,
            Infrastructure.CpuTopologySnapshot.Current.IsHybrid,
            Infrastructure.CpuTopologySnapshot.Current.HasAsymmetricCache),
        ctx.EnsureTweaksReadyAsync,
        () => ctx.TweaksReady);

    internal ViewModels.AuditViewModel? Turbo { get; }
    internal ViewModels.AuditViewModel? Shield { get; }
    internal ViewModels.MaintenanceViewModel? Maintenance { get; }
    internal ViewModels.DduViewModel? Ddu { get; }
    internal ViewModels.RecoveryViewModel? Recovery { get; }

    internal static ViewModels.DduServices DduFor(AppSessionContext ctx) => new(
        () => ctx.Gpus,
        DduCleaner.Packages,
        DduCleaner.CheckSafeModeReadiness,
        DduCleaner.SuspendBitLockerOneReboot,
        (v, o) => DduCleaner.ScheduleSafeMode(v, o, ctx.Settings),
        (v, o) =>
        {
            // Backup, ponto de restauração e pnputil podem passar de 2 minutos: espera até 15 antes de desistir de acompanhar.
            using var proc = DduCleaner.StartWorker(v, o, finish: false);
            return proc.WaitForExit(15 * 60_000) ? proc.ExitCode : null;
        },
        () => DduCleaner.InSafeMode,
        () => DduCleaner.WindowsUpdateBlocked(ctx.Settings),
        () => DduCleaner.UnblockWindowsUpdate(ctx.Settings),
        ctx.ConfirmAsync,
        ctx.Toast,
        DduCleaner.ResumeBitLocker);

    internal static ViewModels.MaintenanceServices MaintenanceFor(AppSessionContext ctx) => new(
        WindowsCleanup.Targets,
        WindowsCleanup.Measure,
        t => WindowsCleanup.Clean(t, _ => { }),
        StartupManager.List,
        (entry, on) => StartupManager.SetEnabled(entry, on, ctx.Settings),
        () =>
        {
            var cat = AppInstaller.Catalog();
            AppInstaller.RefreshInstalled(cat);
            return cat;
        },
        (app, ct) => AppInstaller.InstallAsync(app, ct),
        DriverManager.Inventory,
        ctx.Toast);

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
        ctx.TweaksChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_tweaks is not { CatalogReady: true }) return;
            _tweaks.ReloadCatalog();
            _ = _tweaks.RefreshAsync();
        });
        Turbo = new ViewModels.AuditViewModel(AuditFor(ctx, () =>
        {
            ctx.EnsureTweaksReadyAsync().GetAwaiter().GetResult();
            return GamerAudit.Run(TurboContext(ctx));
        }), "TURBO", "Auditoria TURBO",
            "Auditando hardware, BIOS, Windows e rede…", security: false, canFix: true);
        PanelTurbo.DataContext = Turbo;
        Shield = new ViewModels.AuditViewModel(AuditFor(ctx, SecurityAudit.Run), "SHIELD", "SHIELD — Segurança para Gamer",
            "Auditando segurança e cofre criptográfico…", security: true, canFix: true);
        PanelShield.DataContext = Shield;
        Maintenance = new ViewModels.MaintenanceViewModel(MaintenanceFor(ctx));
        PanelClean.DataContext = PanelStartup.DataContext = PanelApps.DataContext = Maintenance;
        Ddu = new ViewModels.DduViewModel(DduFor(ctx));
        PanelDdu.DataContext = Ddu;
        Recovery = new ViewModels.RecoveryViewModel(RecoveryFor(ctx, () => _ = _tweaks?.RefreshAsync()));
        PanelRecovery.DataContext = Recovery;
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
        Ddu?.DetectVendor();
        Ddu?.RefreshBanner();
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
            Ddu?.DetectVendor();
            Ddu?.RefreshBanner();
        }
        if (sender == TabRecovery) Recovery?.Refresh();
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

}
