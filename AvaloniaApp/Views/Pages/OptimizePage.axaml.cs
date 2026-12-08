using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ThgOptimization.Core.Security;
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
        OnActivated();
    }

    public void OnActivated()
    {
        if (_ctx == null) return;
        DetectDefaultDduVendor();
        RefreshDduBanner();
        RenderTweaks();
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

        foreach (var b in new[] { TabTurbo, TabTweaks, TabDdu, TabShield, TabClean, TabStartup, TabApps })
        {
            b.Classes.Remove("Active");
            if (b == sender) b.Classes.Add("Active");
        }

        if (sender == TabDdu)
        {
            DetectDefaultDduVendor();
            RefreshDduBanner();
        }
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
    private void BtnReloadTweaks_Click(object? sender, RoutedEventArgs e) => RenderTweaks();

    private void RenderTweaks()
    {
        if (_ctx == null) return;
        string filter = TxtTweakSearch.Text ?? "";
        TweaksGrid.Children.Clear();

        var evaluated = new List<(Tweak Tweak, bool? State)>(_ctx.Tweaks.Count);
        int appliedTotal = 0, recPending = 0;
        foreach (var tw in _ctx.Tweaks)
        {
            bool? state = null;
            try { state = tw.Read(); } catch { }
            evaluated.Add((tw, state));
            if (state == true) appliedTotal++;
            else if (tw.Safety == TweakSafety.Safe && tw.Impact != TweakImpact.Situational) recPending++;
        }

        TxtTweaksSummary.Text = $"{appliedTotal} ativo(s) de {_ctx.Tweaks.Count} · {recPending} recomendado(s) disponível(is) · passe o mouse para detalhes";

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

        if (TweaksGrid.Children.Count == 0)
            TweaksGrid.Children.Add(new TextBlock
            {
                Text = "Nenhum ajuste encontrado para este filtro.",
                Classes = { "Muted" },
                Margin = new Thickness(6),
            });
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
                await Task.Run(() =>
                {
                    if (next) tw.Write(true, _ctx.Settings);
                    else tw.Restore(_ctx.Settings);
                    _ctx.Settings.Save();
                });
                RenderTweaks();
            }
            catch (Exception ex)
            {
                _ctx.Toast("Ajuste", ex.Message);
                toggle.IsEnabled = true;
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
        var candidates = _ctx.Tweaks.Where(tw =>
        {
            if (tw.Safety != TweakSafety.Safe || tw.Impact == TweakImpact.Situational || tw.NeedsRestart) return false;
            try { return tw.Read() != true; } catch { return false; }
        }).ToList();

        if (candidates.Count == 0)
        {
            _ctx.Toast("Ajustes", "Todos os ajustes recomendados já estão aplicados.");
            return;
        }
        if (!await _ctx.ConfirmAsync("Aplicar ajustes recomendados?", $"Aplicar {candidates.Count} ajuste(s) seguro(s) com backup automático para restaurar quando quiser?", "Aplicar agora", "Cancelar"))
            return;

        BtnApplyRecTweaks.IsEnabled = false;
        try
        {
            await Task.Run(() =>
            {
                foreach (var tw in candidates)
                    try { tw.Write(true, _ctx.Settings); } catch { }
                _ctx.Settings.Save();
            });
            _ctx.Toast("Ajustes aplicados", $"{candidates.Count} melhoria(s) aplicada(s) com backup salvo.");
            RenderTweaks();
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
            await Task.Run(() =>
            {
                foreach (var tw in _ctx.Tweaks)
                    try { if (tw.Read() == true) tw.Restore(_ctx.Settings); } catch { }
                _ctx.Settings.Save();
            });
            _ctx.Toast("Ajustes restaurados", "Os ajustes revertíveis voltaram ao padrão.");
            RenderTweaks();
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
        TxtDduSafeMode.Foreground = Application.Current?.FindResource(safe ? "Good" : "Muted") as IBrush;
        BadgeDduMode.Background = Application.Current?.FindResource(safe ? "GoodSoft" : "Hover") as IBrush;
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
        Leftovers: ChkDduShader.IsChecked == true,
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
                                    new TextBlock { Text = p.Original, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                                    AssignCol(MakePill(p.Oem, "AccentSoft", "Accent"), 1)
                                }
                            },
                            new TextBlock { Text = $"{p.Provider} · {p.Class} · {p.Version}", Classes = { "Muted" }, FontSize = 11.5 }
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
            await Task.Run(() =>
            {
                using var proc = DduCleaner.StartWorker(_dduVendor, ReadDduOptions(DduFinish.None), finish: false);
                proc.WaitForExit(120_000);
            });
            TxtDduStatus.Text = $"Limpeza concluída para {DduCleaner.Name(_dduVendor)}. Veja o registro em {DduCleaner.LogPath}.";
            RefreshDduBanner();
        }
        catch (Exception ex) { TxtDduStatus.Text = $"Falha ao iniciar DDU: {ex.Message}"; }
        finally { BtnDduNow.IsEnabled = true; }
    }

    private void BtnDduUnblockWu_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        DduCleaner.UnblockWindowsUpdate(_ctx.Settings);
        RefreshDduBanner();
        _ctx.Toast("DDU", "Windows Update liberado novamente para baixar drivers.");
    }

    // ---------------- SHIELD & NIST ----------------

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

    private async void BtnRunNist_Click(object? sender, RoutedEventArgs e)
    {
        BtnRunNist.IsEnabled = false;
        TxtShieldScore.Text = "Executando varredura NIST CSF 2.0…";
        try
        {
            var rep = await NistThreatGuardian.ScanAsync();
            TxtShieldScore.Text = $"Guardião NIST: {rep.Headline} (Risco: {rep.RiskScore}/100 · {rep.AuditedProcesses} processos)";
            ShieldList.Children.Clear();
            foreach (var f in rep.Findings)
            {
                ShieldList.Children.Add(new Border
                {
                    Classes = { "TweakCard" },
                    Padding = new Thickness(14, 10),
                    Child = new StackPanel
                    {
                        Spacing = 4,
                        Children =
                        {
                            new StackPanel
                            {
                                Orientation = Orientation.Horizontal,
                                Spacing = 8,
                                Children =
                                {
                                    MakePill(f.NistFunction.ToString(), "AccentSoft", "Accent"),
                                    new TextBlock { Text = f.Title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }
                                }
                            },
                            new TextBlock { Text = f.PlainExplanation, Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap }
                        }
                    }
                });
            }
        }
        finally { BtnRunNist.IsEnabled = true; }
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
                    var (ok, msg) = await AppInstaller.InstallAsync(item, CancellationToken.None);
                    btn.Content = ok ? "Instalado" : "Falhou";
                    _ctx.Toast("Instalar App", msg);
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
            (string label, string bgKey, string fgKey) = c.Level switch
            {
                CheckLevel.Ok => ("OK", "GoodSoft", "Good"),
                CheckLevel.Warn => ("Atenção", "WarnSoft", "Warn"),
                CheckLevel.Bad => ("Crítico", "BadSoft", "Bad"),
                _ => ("Info", "Bg", "Muted"),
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
                Background = Application.Current?.FindResource(fgKey) as IBrush,
                Margin = new Thickness(0, 2, 12, 2),
            };

            var content = new StackPanel
            {
                Margin = new Thickness(0, 0, 12, 0),
                Spacing = 4,
                Children =
                {
                    new WrapPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Children =
                        {
                            AssignMargin(MakePill(label, bgKey, fgKey), new Thickness(0, 0, 8, 2)),
                            new TextBlock { Text = c.Title, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }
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
        var header = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center } }
        };
        if (badge != null) header.Children.Add(badge);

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

    private static Border MakePill(string text, string bgKey, string fgKey) => new()
    {
        Classes = { "Pill" },
        Background = Application.Current?.FindResource(bgKey) as IBrush,
        Margin = new Thickness(0, 0, 6, 4),
        Child = new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Application.Current?.FindResource(fgKey) as IBrush,
        }
    };

    private static Control AssignCol(Control c, int col) { c[Grid.ColumnProperty] = col; return c; }
    private static Control AssignMargin(Control c, Thickness margin) { c.Margin = margin; return c; }
}
