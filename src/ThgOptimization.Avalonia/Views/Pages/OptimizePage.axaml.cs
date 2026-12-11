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
    private List<GamerCheck> _lastTurbo = new();
    private List<GamerCheck> _lastShield = new();
    private string _tweakFilter = "rec";
    private bool _turboOnlyIssues = true;
    private bool _shieldOnlyIssues = true;
    private VideoVendor _dduVendor = VideoVendor.Nvidia;
    private bool _dduVendorDetected;

    internal string ActiveTweakFilter => _tweakFilter;
    internal int VisibleTweakCardsCount => TweaksGrid.Children.Count;

    public OptimizePage() => InitializeComponent();

    public OptimizePage(AppSessionContext ctx)
    {
        _ctx = ctx;
        InitializeComponent();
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
        RenderTweaks();        // na hora, com o que já se sabe
        RefreshTweakStates();  // e os estados chegam do fundo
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

    // ---------------- TURBO ----------------

    private void TurboFilter_Click(object? sender, RoutedEventArgs e)
    {
        _turboOnlyIssues = sender == ChipTurboIssues;
        ChipTurboIssues.Classes.Remove("Active");
        ChipTurboAll.Classes.Remove("Active");
        (_turboOnlyIssues ? ChipTurboIssues : ChipTurboAll).Classes.Add("Active");
        if (_lastTurbo.Count > 0) RenderChecks(TurboList, _lastTurbo, _turboOnlyIssues);
    }

    private async void BtnRunTurbo_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        BtnRunTurbo.IsEnabled = false;
        TxtTurboScore.Text = "Auditando hardware, BIOS, Windows e rede…";
        try
        {
            var checks = await Task.Run(() => GamerAudit.Run(new GamerAudit.Context
            {
                Gpus = _ctx.Gpus,
                Tweaks = _ctx.Tweaks,
                CpuName = _ctx.CpuName,
                AutoGameMode = _ctx.Settings.AutoGameMode,
                OverlayActive = _ctx.OverlayActive,
                LastLatency = _ctx.LastLatency,
                HasBackup = id => _ctx.Settings.TweakBackup.ContainsKey(id),
            }));
            _lastTurbo = checks;
            var score = GamerAudit.Score(checks);
            TxtTurboScore.Text = $"Nota TURBO: {score.Total}/100 · {score.Verdict} ({score.Problems} pendência(s))";
            RenderChecks(TurboList, checks, _turboOnlyIssues);
        }
        finally { BtnRunTurbo.IsEnabled = true; }
    }

    private async void BtnFixTurbo_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null || _lastTurbo.Count == 0) return;
        var fixable = _lastTurbo.Where(c => c.InTurbo && c.AutoFix != null).ToList();
        if (fixable.Count == 0)
        {
            _ctx.Toast("TURBO", "Nenhum item pendente com correção automática.");
            return;
        }
        if (!await _ctx.ConfirmAsync("Aplicar correções TURBO?", $"Aplicar {fixable.Count} melhoria(s) segura(s) com backup automático?", "Aplicar", "Cancelar"))
            return;

        int ok = 0;
        await Task.Run(() =>
        {
            foreach (var c in fixable)
                if (string.IsNullOrEmpty(c.AutoFix!(_ctx.Settings))) ok++;
            _ctx.Settings.Save();
        });
        _ctx.Toast("TURBO", $"{ok} de {fixable.Count} correções aplicadas.");
        BtnRunTurbo_Click(null, new RoutedEventArgs());
    }

    // ---------------- Ajustes do Windows ----------------

    internal void SetTweakFilter(string mode)
    {
        _tweakFilter = mode;
        foreach (var (chip, tag) in new[] { (ChipTweakRec, "rec"), (ChipTweakAll, "all"), (ChipTweakOn, "on"), (ChipTweakAdv, "adv") })
        {
            chip.Classes.Remove("Active");
            if (tag == mode) chip.Classes.Add("Active");
        }
        RenderTweaks();
    }

    private void TweakFilter_Click(object? sender, RoutedEventArgs e)
    {
        string mode = sender == ChipTweakAll ? "all"
                    : sender == ChipTweakOn ? "on"
                    : sender == ChipTweakAdv ? "adv"
                    : "rec";
        SetTweakFilter(mode);
    }

    private void TxtTweakSearch_TextChanged(object? sender, TextChangedEventArgs e) => RenderTweaks();
    private void BtnReloadTweaks_Click(object? sender, RoutedEventArgs e) => RefreshTweakStates();

    // Estado de cada ajuste, lido em segundo plano. Ler um ajuste pode rodar bcdedit/powercfg (até 15 s); antes isso era feito
    // na janela, para todos os ajustes, a cada tecla digitada na busca.
    private Dictionary<Tweak, bool?> _tweakStates = new();
    private bool _statesKnown;
    private bool _stateReadRunning, _stateRereadPending;

    /// <summary>Relê todos os estados fora da janela e redesenha. Pedido durante uma leitura: lê de novo quando ela acabar.</summary>
    private async void RefreshTweakStates()
    {
        if (_ctx == null) return;
        if (_stateReadRunning) { _stateRereadPending = true; return; }
        _stateReadRunning = true;
        try
        {
            do
            {
                _stateRereadPending = false;
                var tweaks = _ctx.Tweaks.ToList();
                _tweakStates = await Task.Run(() =>
                {
                    var states = new Dictionary<Tweak, bool?>(tweaks.Count);
                    foreach (var tw in tweaks) states[tw] = ReadState(tw);
                    return states;
                });
                _statesKnown = true;
                RenderTweaks();
            } while (_stateRereadPending);
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("tweaks", ex); }
        finally { _stateReadRunning = false; }
    }

    private static bool? ReadState(Tweak tw)
    {
        try { return tw.Read(); }
        catch (Exception ex) { Infrastructure.AppLog.Debug("tweaks", ex); return null; }
    }

    /// <summary>Só desenha, a partir dos estados já lidos: nunca toca no Windows.</summary>
    private void RenderTweaks()
    {
        if (_ctx == null) return;
        string filter = TxtTweakSearch.Text ?? "";
        TweaksGrid.Children.Clear();

        var evaluated = new List<(Tweak Tweak, bool? State)>(_ctx.Tweaks.Count);
        int appliedTotal = 0, recPending = 0;
        foreach (var tw in _ctx.Tweaks)
        {
            bool? state = _tweakStates.TryGetValue(tw, out var s) ? s : null;
            evaluated.Add((tw, state));
            if (state == true) appliedTotal++;
            else if (tw.Safety == TweakSafety.Safe && tw.Impact != TweakImpact.Situational) recPending++;
        }

        TxtTweaksSummary.Text = _statesKnown
            ? $"{appliedTotal} ativo(s) de {_ctx.Tweaks.Count} · {recPending} recomendado(s) disponível(is) · passe o mouse para detalhes"
            : $"Lendo o estado dos {_ctx.Tweaks.Count} ajustes…";

        var visible = evaluated.Where(x =>
        {
            var tw = x.Tweak;
            if (!string.IsNullOrWhiteSpace(filter))
            {
                bool hit = tw.Title.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        || tw.Description.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        || tw.Effect.Contains(filter, StringComparison.OrdinalIgnoreCase);
                if (!hit) return false;
            }
            return _tweakFilter switch
            {
                "rec" => tw.Safety == TweakSafety.Safe && tw.Impact != TweakImpact.Situational,
                "on" => x.State == true,
                "adv" => tw.Safety != TweakSafety.Safe || tw.Impact == TweakImpact.Situational,
                _ => true,
            };
        });

        foreach (var (tw, state) in visible)
            TweaksGrid.Children.Add(BuildTweakCard(tw, state));

        bool hasCards = TweaksGrid.Children.Count > 0;
        TweaksGrid.IsVisible = hasCards;
        TxtTweaksEmpty.IsVisible = !hasCards;
    }

    private Border BuildTweakCard(Tweak tw, bool? state)
    {
        bool isOn = state == true;
        var toggle = new ToggleSwitch
        {
            Classes = { "Compact" },
            IsChecked = isOn,
            VerticalAlignment = VerticalAlignment.Center,
        };
        toggle.IsCheckedChanged += async (_, _) =>
        {
            if (_ctx == null) return;
            toggle.IsEnabled = false;
            bool next = toggle.IsChecked == true;
            try
            {
                bool? after = await Task.Run(() =>
                {
                    if (next) tw.Write(true, _ctx.Settings);
                    else tw.Restore(_ctx.Settings);
                    _ctx.Settings.Save();
                    return ReadState(tw); // só este ajuste é relido
                });
                _tweakStates = new Dictionary<Tweak, bool?>(_tweakStates) { [tw] = after };
                RenderTweaks();
            }
            catch (Exception ex)
            {
                _ctx.Toast("Ajuste", ex.Message);
                RenderTweaks();
            }
        };

        var pills = new WrapPanel { Orientation = Orientation.Horizontal };
        if (isOn) pills.Children.Add(MakePill("Ativo", "GoodSoft", "Good"));
        pills.Children.Add(tw.Impact switch
        {
            TweakImpact.High => MakePill("Alto impacto", "AccentSoft", "Accent"),
            TweakImpact.Situational => MakePill("Situacional", "WarnSoft", "Warn"),
            _ => MakePill("Médio impacto", "Bg", "Muted"),
        });
        if (tw.NeedsRestart) pills.Children.Add(MakePill("Reiniciar", "WarnSoft", "Warn"));
        if (tw.Safety == TweakSafety.Advanced) pills.Children.Add(MakePill("Avançado", "Bg", "Muted"));

        string shortDesc = !string.IsNullOrWhiteSpace(tw.Effect) ? tw.Effect : tw.Description;
        var card = new Border
        {
            Classes = { "TweakCard" },
            Margin = new Thickness(6),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                        Children =
                        {
                            new TextBlock
                            {
                                Text = tw.Title,
                                FontSize = 13.5,
                                FontWeight = FontWeight.SemiBold,
                                TextTrimming = TextTrimming.CharacterEllipsis,
                                VerticalAlignment = VerticalAlignment.Center,
                                Margin = new Thickness(0, 0, 10, 0),
                            },
                            AssignCol(toggle, 1)
                        }
                    },
                    pills,
                    new TextBlock
                    {
                        Text = shortDesc,
                        Classes = { "Muted" },
                        MaxLines = 2,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        TextWrapping = TextWrapping.Wrap,
                        LineHeight = 18,
                    }
                }
            }
        };
        if (isOn) card.Classes.Add("Applied");
        ToolTip.SetTip(card, $"{tw.Description}{(string.IsNullOrWhiteSpace(tw.Effect) ? "" : $"\n\nEfeito: {tw.Effect}")}");
        return card;
    }

    private async void BtnApplyRecTweaks_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        BtnApplyRecTweaks.IsEnabled = false;
        try
        {
            var all = _ctx.Tweaks.ToList();
            // Lido fora da janela. Entra só o que está comprovadamente desligado: estado desconhecido não é aplicado às cegas.
            var candidates = await Task.Run(() => all.Where(tw =>
                tw.Safety == TweakSafety.Safe && tw.Impact != TweakImpact.Situational && !tw.NeedsRestart
                && ReadState(tw) == false).ToList());

            if (candidates.Count == 0)
            {
                _ctx.Toast("Ajustes", "Todos os ajustes recomendados já estão aplicados.");
                return;
            }
            if (!await _ctx.ConfirmAsync("Aplicar ajustes recomendados?", $"Aplicar {candidates.Count} ajuste(s) seguro(s) com backup automático para restaurar quando quiser?", "Aplicar agora", "Cancelar"))
                return;

            var failed = await Task.Run(() =>
            {
                var errors = new List<string>();
                foreach (var tw in candidates)
                    try { tw.Write(true, _ctx.Settings); }
                    catch (Exception ex) { Infrastructure.AppLog.Warn("tweaks", ex); errors.Add(tw.Title); }
                _ctx.Settings.Save();
                return errors;
            });
            int ok = candidates.Count - failed.Count;
            _ctx.Toast("Ajustes aplicados", failed.Count == 0
                ? $"{ok} melhoria(s) aplicada(s) com backup salvo."
                : $"{ok} de {candidates.Count} aplicada(s). Não foi possível: {string.Join(", ", failed)}.");
            RefreshTweakStates();
        }
        finally { BtnApplyRecTweaks.IsEnabled = true; }
    }

    private async void BtnRestoreTweaks_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        if (!await _ctx.ConfirmAsync("Restaurar padrões originais?", "Desfazer os ajustes salvos no backup e voltar o Windows ao estado anterior?", "Restaurar", "Cancelar"))
            return;

        BtnRestoreTweaks.IsEnabled = false;
        try
        {
            var all = _ctx.Tweaks.ToList();
            var failed = await Task.Run(() =>
            {
                var errors = new List<string>();
                foreach (var tw in all)
                    try { if (tw.Read() == true) tw.Restore(_ctx.Settings); }
                    catch (Exception ex) { Infrastructure.AppLog.Warn("tweaks", ex); errors.Add(tw.Title); }
                _ctx.Settings.Save();
                return errors;
            });
            _ctx.Toast("Ajustes restaurados", failed.Count == 0
                ? "Os ajustes revertíveis voltaram ao padrão."
                : $"Restaurado em parte. Não foi possível desfazer: {string.Join(", ", failed)}.");
            RefreshTweakStates();
        }
        finally { BtnRestoreTweaks.IsEnabled = true; }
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

    // ---------------- SHIELD Gamer ----------------

    private void ShieldFilter_Click(object? sender, RoutedEventArgs e)
    {
        _shieldOnlyIssues = sender == ChipShieldIssues;
        ChipShieldIssues.Classes.Remove("Active");
        ChipShieldAll.Classes.Remove("Active");
        (_shieldOnlyIssues ? ChipShieldIssues : ChipShieldAll).Classes.Add("Active");
        if (_lastShield.Count > 0) RenderChecks(ShieldList, _lastShield, _shieldOnlyIssues);
    }

    private async void BtnRunShield_Click(object? sender, RoutedEventArgs e)
    {
        BtnRunShield.IsEnabled = false;
        TxtShieldScore.Text = "Auditando segurança e cofre criptográfico…";
        try
        {
            var checks = await Task.Run(SecurityAudit.Run);
            _lastShield = checks;
            var score = GamerAudit.Score(checks, security: true);
            TxtShieldScore.Text = $"Nota SHIELD: {score.Total}/100 · {score.Verdict} ({score.Problems} pendência(s))";
            RenderChecks(ShieldList, checks, _shieldOnlyIssues);
        }
        finally { BtnRunShield.IsEnabled = true; }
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

    private void RenderChecks(StackPanel host, List<GamerCheck> checks, bool problemsFirst)
    {
        host.Children.Clear();
        var ordered = checks.OrderByDescending(c => c.IsProblem).ThenByDescending(c => c.Level == CheckLevel.Bad);
        IEnumerable<GamerCheck> items = problemsFirst && checks.Any(c => c.IsProblem)
            ? ordered.Where(c => c.IsProblem)
            : ordered;

        foreach (var c in items)
        {
            (string label, string tone) = c.Level switch
            {
                CheckLevel.Ok => ("OK", "Ok"),
                CheckLevel.Warn => ("Atenção", "Warn"),
                CheckLevel.Bad => ("Crítico", "Bad"),
                _ => ("Info", ""),
            };

            Button? action = null;
            if (c.AutoFix != null && c.IsProblem && _ctx != null)
            {
                action = new Button { Classes = { "Subtle" }, Content = string.IsNullOrEmpty(c.FixLabel) ? "Corrigir" : c.FixLabel, VerticalAlignment = VerticalAlignment.Center };
                var item = c;
                action.Click += async (_, _) =>
                {
                    action.IsEnabled = false;
                    string err = await Task.Run(() => item.AutoFix(_ctx.Settings));
                    _ctx.Settings.Save();
                    action.Content = string.IsNullOrEmpty(err) ? "Aplicado" : "Erro";
                    if (!string.IsNullOrEmpty(err)) _ctx.Toast(item.Title, err);
                };
            }

            var bar = new Border
            {
                Width = 4,
                CornerRadius = new CornerRadius(2),
                Classes = { "ToneBar" },
                Margin = new Thickness(0, 2, 12, 2),
            };
            if (!string.IsNullOrEmpty(tone)) bar.Classes.Add(tone);

            var content = new StackPanel
            {
                Margin = new Thickness(0, 0, 12, 0),
                Spacing = 4,
                Children =
                {
                    new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                        Children =
                        {
                            AssignMargin(UiStyle.MakePill(label, tone, tone), new Thickness(0, 0, 8, 0)),
                            AssignCol(new TextBlock { Text = c.Title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap }, 1)
                        }
                    },
                    new TextBlock
                    {
                        Text = string.IsNullOrWhiteSpace(c.Advice) ? c.Found : $"{c.Found} — {c.Advice}",
                        Classes = { "Muted" },
                        MaxLines = 2,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        TextWrapping = TextWrapping.Wrap,
                    }
                }
            };

            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
            row.Children.Add(bar);
            row.Children.Add(AssignCol(content, 1));
            if (action != null) row.Children.Add(AssignCol(action, 2));

            var card = new Border { Classes = { "TweakCard" }, Child = row };
            ToolTip.SetTip(card, $"{c.Found}\n\n{c.Advice}");
            host.Children.Add(card);
        }
    }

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
