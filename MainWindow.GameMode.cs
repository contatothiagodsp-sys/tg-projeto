using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;

namespace ThgOptimization;

/// <summary>Linha da lista de sessões (texto à esquerda e números à direita).</summary>
public sealed record SessionRow(string Item1, string Item2);

/// <summary>Linha da lista de perfis do driver.</summary>
public sealed class ProRow : INotifyPropertyChanged
{
    public GamePreset Preset { get; init; } = null!;
    public string Name => Preset.Name;
    public string Kind => Preset.Kind;
    public bool Installed { get; init; }
    private string _recipe = "";
    public string Recipe { get => _recipe; set { _recipe = value; Changed(nameof(Recipe)); } }
    private string _state = "";
    public string State { get => _state; set { _state = value; Changed(nameof(State)); } }
    private bool _selected;
    public bool Selected { get => _selected; set { _selected = value; Changed(nameof(Selected)); } }
    private void Changed(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>GAME · Modo Jogo: automático, perfis pro no driver, cache de shaders e antes/depois do TURBO.</summary>
public partial class MainWindow
{
    private GameModeEngine? _gm;
    private DispatcherTimer? _gmTimer;
    private List<ProRow> _proRows = new();
    private bool _gmPageInit;

    /// <summary>Liga o motor do Modo Jogo (sempre recupera pendências de crash anterior fora da UI, mesmo com AutoGameMode desligado).</summary>
    private void StartGameModeEngineIfEnabled()
    {
        // GAME BOOST: sem "manter ligado", o Boost não sobrevive ao fechamento. Se o app caiu com ele ligado, desfaz aqui.
        bool keep = _settings.BoostKeepAfterExit;
        if (!keep && _settings.AutoGameMode) { _settings.AutoGameMode = false; _settings.Save(); }
        var tweaks = _tweaks;
        _ = Task.Run(() =>
        {
            Notifications.Restore(_settings);
            ProcessPause.ResumeAll(_settings);
            GameServices.Restart(_settings);
            if (!keep && Core.Performance.GameBoostSession.HasPendingSession(_settings))
            {
                var (n, notes) = Core.Performance.GameBoostSession.Revert(_settings, tweaks);
                Infrastructure.AppLog.Info("boost", $"sessão anterior desfeita na abertura: {n} ajuste(s)" + (notes.Count > 0 ? " · " + string.Join("; ", notes) : ""));
            }
        });
        if (_settings.AutoGameMode && _gm == null)
            StartGameModeEngine();
    }

    /// <summary>Liga o motor do Modo Jogo na abertura do app (depois que o hardware e a biblioteca foram lidos).</summary>
    private async void StartGameModeEngine() =>
        await Infrastructure.UiGuard.RunAsync("gamemode", StartGameModeEngineAsync, ex => Toast("Modo Jogo", "Não foi possível iniciar: " + Err(ex), ""));

    private async Task StartGameModeEngineAsync()
    {
        if (_gm != null) return;
        _gm = new GameModeEngine(_settings) { CpuName = _cpuName };
        // O aviso de "jogo detectado" fica só na lista de eventos: aparecer na tela bem quando o jogo abre atrapalha.
        _gm.Notify += (title, text) => Dispatcher.BeginInvoke(() => Toast(title, text, "", quietInGame: !title.StartsWith("Modo Jogo encerrado", StringComparison.Ordinal)));
        _gm.TimerMeasurementOffered += (game, key) => Dispatcher.BeginInvoke(() => OfferTimerMeasurement(game, key));
        try { _gm.SetLibrary(await Task.Run(() => GameLibrary.Scan(_settings.CopyList(s => s.CustomGames)))); }
        catch (Exception ex) { Infrastructure.AppLog.Warn("gamemode", ex); }
        _gmTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        // Fora da thread da janela: ao abrir o jogo o Modo Jogo chama powercfg e sc.exe, que travariam a janela, o overlay e as telas LCD.
        bool ticking = false;
        _gmTimer.Tick += async (_, _) =>
        {
            if (ticking) return;
            ticking = true;
            // A cada 3 s: uma falha fica só no registro de depuração, sem derrubar o app nem encher o registro normal.
            try { await Task.Run(() => _gm.Tick(_frames)); }
            catch (Exception ex) { Infrastructure.AppLog.Debug("gamemode", ex); }
            finally { ticking = false; }
            try
            {
                ManageFrameMonitor(); // o jogo pode ter acabado de abrir: a medição começa já, mesmo com o timer da janela devagar na bandeja
                if (PageGameMode.IsVisible) UpdateGameModeStatus();
                if (PageOverlay.IsVisible) UpdateOverlayGameCard();
            }
            catch (Exception ex) { Infrastructure.AppLog.Debug("gamemode", ex); }
        };
        _gmTimer.Start();
        CheckDriverChangedForShaders();
    }

    /// <summary>Uma pergunta por jogo, com o jogo já fechado. Se outro jogo abriu nesse meio-tempo, fica para a próxima sessão.</summary>
    private void OfferTimerMeasurement(string game, string key)
    {
        if (_gm?.Active == true) return;
        Core.Performance.TimerMeasurement.MarkOffered(_settings, key);
        bool measure = ThgDialog.Confirm("Medir o timer de 0,5 ms",
            $"Quer medir o efeito do timer de 0,5 ms em {game}? Rode uma sessão sem ele e o tHg compara com as anteriores, neste PC.",
            "Medir na próxima sessão", "Agora não", MessageBoxImage.Question);
        if (measure) _settings.PendingTimerMeasurement = Core.Performance.TimerMeasurement.Arm(game, DateTime.Now);
        try { _settings.Save(); }
        catch (Exception ex) { Infrastructure.AppLog.Warn("modo jogo", ex); }
    }

    private void InitGameMode()
    {
        SyncGameModeControls();
        UpdateGameModeStatus();
        UpdateSessions();
        _ = UpdateShaderSizeAsync();
        if (!_gmPageInit) { _gmPageInit = true; _ = InitDriverProfilesAsync(); }
    }

    private void SyncGameModeControls()
    {
        if (GmCleanRam == null) return;
        GmCleanRam.IsChecked = _settings.GameModeCleanRam;
        GmBoostKeep.IsChecked = _settings.BoostKeepAfterExit;
        GmBoostLight.IsChecked = _settings.BoostLightAgent;
        if (DashBoostKeep != null) DashBoostKeep.IsChecked = _settings.BoostKeepAfterExit;
        GmPower.IsChecked = _settings.GameModePowerPlan;
        GmAffinity.IsChecked = _settings.GameModeAffinity;
        GmCloseApps.IsChecked = _settings.GameModeCloseApps;
        GmTimer.IsChecked = _settings.GameModeTimer;
        GmQuiet.IsChecked = _settings.GameModeQuiet;
        GmMaxHz.IsChecked = _settings.GameModeMaxRefresh;
        GmSuspend.IsChecked = _settings.GameModeSuspend;
        GmSuspendList.Text = _settings.GameModeSuspendList;
        GmServices.IsChecked = _settings.GameModeServices;
        GmEcoQos.IsChecked = _settings.GameModeEcoQos;
        GmBgCores.IsChecked = _settings.GameModeBgCores;
        GmAvoidCpu0.IsChecked = _settings.GameModeAvoidCpu0;
        var cpuPlan = Infrastructure.CpuSetPlanner.Plan(Infrastructure.CpuTopologySnapshot.Current, new Infrastructure.CpuPlanOptions(false, false, true));
        bool noBackground = cpuPlan.BackgroundCpuSets.Count == 0;
        GmBgCores.IsEnabled = !noBackground || _settings.GameModeBgCores;
        GmBgCoresText.Text = noBackground
            ? "Separar os programas de fundo do jogo (sem efeito nesta CPU: não há como separar com segurança)"
            : $"Separar os programas de fundo do jogo ({cpuPlan.BackgroundCpuSets.Count} threads, sem prendê-los: o Windows ainda usa os outros se precisar)";
        UpdateDisplayButtons();
        GmProBalance.IsChecked = _settings.GameModeProBalance;
        ProDlss.IsChecked = _settings.NvDlssLatest;
        UpdateCaptures();
        ProVrr.IsChecked = _settings.HasVrr;
        var mask = CpuTopology.GameCoresMask(out string what);
        GmAffinityText.Text = Infrastructure.CpuTopologySnapshot.Current.HasAsymmetricCache
                                  ? $"Núcleos mais rápidos para jogos: {what}. Em CPU com dois CCDs, a preferência pelo V-Cache vale mesmo com esta opção desligada"
                              : mask != null ? $"Prender o jogo nos núcleos mais rápidos para jogos: {what}"
                                           : "Prender o jogo nos núcleos mais rápidos (sem efeito nesta CPU: todos os núcleos são iguais)";
        GmAffinity.IsEnabled = mask != null;
    }

    private void UpdateGameModeStatus()
    {
        GmStatus.Text = _gm?.Status ?? (_settings.AutoGameMode ? "Iniciando…" : "Desligado");
        BtnGameMode.Content = _settings.AutoGameMode ? "DESLIGAR BOOST" : "GAME BOOST";
        UpdateProfileBadges();
        UpdateGamerBoostVisuals();
    }

    private bool _boostBusy;
    private string _lastBoostPillKey = "";

    private void UpdateGamerBoostVisuals()
    {
        bool on = _settings.AutoGameMode;
        bool busy = _boostBusy;

        if (BtnDashGamerBoost != null)
        {
            BtnDashGamerBoost.IsEnabled = !busy;
            BtnDashGamerBoost.Content = busy ? "AGUARDE…" : on ? "DESLIGAR BOOST" : "GAME BOOST";
        }
        if (BtnGameMode != null)
        {
            BtnGameMode.IsEnabled = !busy;
            BtnGameMode.Content = busy ? "AGUARDE…" : on ? "DESLIGAR BOOST" : "GAME BOOST";
        }
        if (BtnValBoost != null)
        {
            BtnValBoost.IsEnabled = !busy;
            BtnValBoost.Content = busy ? "AGUARDE…" : on ? "2. REAPLICAR GAME BOOST" : "2. LIGAR GAME BOOST";
        }
        if (DashBoostPillText != null && DashBoostPill != null)
        {
            DashBoostPillText.Text = on ? "ATIVO" : "DESLIGADO";
            DashBoostPillText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, on ? "Good" : "Muted");
            DashBoostPill.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, on ? "GoodSoft" : "Hover");
        }
        if (DashBoostHeadline != null)
        {
            DashBoostHeadline.Text = on
                ? (_gm?.Active == true ? $"GAME BOOST em ação · {_gm.ActiveGameName}" : "GAME BOOST ligado: pode abrir o jogo")
                : "Vai jogar? Um clique liga tudo";
        }
        if (DashBoostStatus != null && !busy && !on)
        {
            DashBoostStatus.Text = "Liga todas as camadas de uma vez: ajustes do Windows, energia, Wi-Fi, notificações, prioridade e núcleos do jogo, programas de fundo e o tHg em modo leve. Ao desligar ou fechar o tHg, tudo volta ao que era.";
        }

        int onTweaks = _tweaks.Count(t => t.IsOn);
        bool prep = CompetitiveProfiles.IsPrepared("cs2.exe") || CompetitiveProfiles.IsPrepared(CompetitiveProfiles.ValorantExe);
        bool hasNv = _gpus.Any(g => g.Vendor == "NVIDIA");
        bool x3d = WindowsTweaks.IsDualCcdX3D(_cpuName) || Infrastructure.CpuTopologySnapshot.Current.HasAsymmetricCache;
        string key = $"{on}|{onTweaks}|{_settings.GameModeCleanRam}|{_settings.GameModeProBalance}|{_settings.GameModeMaxRefresh}|{prep}|{hasNv}|{x3d}|{_settings.BoostLightAgent}";
        if (key == _lastBoostPillKey) return;
        _lastBoostPillKey = key;

        var items = new List<(string Label, bool Active)>
        {
            (onTweaks > 0 ? $"Windows ({onTweaks} ajustes)" : "Ajustes Windows", on && onTweaks > 0),
            ("Wi-Fi Boost", on),
            ("ProBalance + EcoQoS", on && (_settings.GameModeProBalance || _settings.GameModeEcoQos)),
            ("RAM Standby", on && _settings.GameModeCleanRam),
            ("Max Hz + Notificações", on && _settings.GameModeMaxRefresh),
            ("Perfis IFEO", on && prep),
            ("tHg em modo leve", on && _settings.BoostLightAgent),
        };
        if (hasNv) items.Add(("Shader Cache NVIDIA", on));
        if (x3d) items.Add(("Ryzen X3D seguro", on));

        void Populate(System.Windows.Controls.WrapPanel? panel)
        {
            if (panel == null) return;
            panel.Children.Clear();
            foreach (var (lbl, active) in items)
            {
                var txt = new System.Windows.Controls.TextBlock
                {
                    Text = (active ? "✓ " : "• ") + lbl,
                    FontSize = 11,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                };
                txt.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, active ? "Good" : "Muted");
                var pill = new System.Windows.Controls.Border
                {
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(9, 3, 9, 3),
                    Margin = new Thickness(0, 0, 6, 6),
                    Child = txt,
                };
                pill.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, active ? "GoodSoft" : "Hover");
                panel.Children.Add(pill);
            }
        }

        Populate(DashBoostPills);
        Populate(GmAutoPills);
    }

    private async Task ActivateGamerBoostAsync()
    {
        if (_boostBusy) return;
        _boostBusy = true;
        UpdateGamerBoostVisuals();
        try
        {
            bool isLaptop = await Task.Run(() => GamerAudit.Power().HasBattery);
            bool hasNv = _gpus.Any(g => g.Vendor == "NVIDIA");
            bool elevated = SensorMonitor.IsElevated;
            var report = await Task.Run(() => Core.Performance.GamerBoostOrchestrator.Execute(
                _settings,
                _tweaks,
                _cpuName,
                isLaptop,
                hasNv,
                elevated,
                msg => Dispatcher.BeginInvoke(() =>
                {
                    if (DashBoostStatus != null) DashBoostStatus.Text = msg;
                    if (GmBoostSummary != null) { GmBoostSummary.Text = msg; GmBoostSummary.Visibility = Visibility.Visible; }
                })));

            // Duas GPUs (notebook com integrada + dedicada): os jogos da biblioteca abrem na dedicada enquanto o Boost estiver ligado.
            string extra = "";
            if (_gpus.Count >= 2)
            {
                var custom = _settings.CopyList(s => s.CustomGames);
                int marked = await Task.Run(() =>
                {
                    try { return Core.Performance.GameBoostSession.ApplyGpuPreference(_settings, GameLibrary.Scan(custom).Select(g => g.ExePath).OfType<string>()); }
                    catch (Exception ex) { Infrastructure.AppLog.Warn("boost", ex); return 0; }
                });
                if (marked > 0) extra = $" {marked} jogo(s) marcados para abrir na GPU dedicada.";
            }

            if (_gm == null) await StartGameModeEngineAsync();
            SyncGameModeControls();
            await RefreshTweakStatesAsync();
            await RunTurboAuditAsync();

            if (DashBoostStatus != null) DashBoostStatus.Text = report.Summary + extra;
            if (GmBoostSummary != null)
            {
                GmBoostSummary.Text = report.Summary + extra + (report.Notes.Count > 0 ? " (" + string.Join("; ", report.Notes) + ")" : "");
                GmBoostSummary.Visibility = Visibility.Visible;
            }
            UpdateGameModeStatus();
            UpdateQuickValidatorView();
            Toast("GAME BOOST ligado", report.Summary + extra, "");
        }
        finally
        {
            _boostBusy = false;
            UpdateGamerBoostVisuals();
        }
    }

    private async Task DeactivateGamerBoostAsync()
    {
        if (_boostBusy) return;
        _boostBusy = true;
        UpdateGamerBoostVisuals();
        try
        {
            _settings.AutoGameMode = false;
            _settings.Save();
            _gmTimer?.Stop();
            _gmTimer = null;
            var oldGm = _gm;
            _gm = null;
            if (oldGm != null) await Task.Run(oldGm.Dispose);
            var tweaks = _tweaks;
            var (reverted, notes) = await Task.Run(() => Core.Performance.GameBoostSession.Revert(_settings, tweaks));
            ExitLightAgent();
            if (GmBoostSummary != null) GmBoostSummary.Visibility = Visibility.Collapsed;
            await RefreshTweakStatesAsync();
            UpdateGameModeStatus();
            UpdateSideStatus();
            Toast("GAME BOOST desligado",
                (reverted > 0 ? $"{reverted} ajuste(s) do Windows voltaram ao que eram antes." : "O Windows já estava como antes.") +
                (notes.Count > 0 ? " Não voltaram: " + string.Join("; ", notes) : ""), "");
        }
        finally
        {
            _boostBusy = false;
            UpdateGamerBoostVisuals();
        }
    }

    private AutoProfile? _lastBadgeActive = (AutoProfile)(-1);
    private bool? _lastBadgeAuto, _lastBadgeCs2, _lastBadgeVal;

    /// <summary>Selos dos perfis automáticos: só reconstroi controles quando algo realmente mudou.</summary>
    private void UpdateProfileBadges()
    {
        var active = _gm?.ActiveProfile;
        bool autoOn = _settings.AutoGameMode;
        bool cs2Prep = CompetitiveProfiles.IsPrepared("cs2.exe");
        bool valPrep = CompetitiveProfiles.IsPrepared(CompetitiveProfiles.ValorantExe);
        if (active == _lastBadgeActive && autoOn == _lastBadgeAuto && cs2Prep == _lastBadgeCs2 && valPrep == _lastBadgeVal)
            return;
        _lastBadgeActive = active; _lastBadgeAuto = autoOn; _lastBadgeCs2 = cs2Prep; _lastBadgeVal = valPrep;

        GmProfileBadges.Children.Clear();
        foreach (var p in new[] { AutoProfile.Cs2, AutoProfile.Valorant, AutoProfile.Lol, AutoProfile.Universal })
        {
            string state = p == active ? "ATIVO"
                : p switch
                {
                    AutoProfile.Cs2 => cs2Prep ? "pronto" : "pronto · registro na 1ª partida",
                    AutoProfile.Valorant => valPrep ? "pronto" : "pronto · registro na 1ª partida",
                    _ => "pronto",
                };
            var text = new System.Windows.Controls.TextBlock { Text = $"{CompetitiveProfiles.Label(p)} · {state}", FontSize = 12, FontWeight = p == active ? FontWeights.Bold : FontWeights.SemiBold };
            var badge = new System.Windows.Controls.Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 8), Child = text };
            badge.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, p == active ? "GoodSoft" : "Hover");
            text.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, p == active ? "Good" : "Fg");
            badge.ToolTip = CompetitiveProfiles.Description(p);
            GmProfileBadges.Children.Add(badge);
        }
        GmProfileText.Text = active is AutoProfile a
            ? $"Ativo agora: {CompetitiveProfiles.Label(a)}. {CompetitiveProfiles.Description(a)}"
            : autoOn ? "Nenhum jogo aberto. Passe o mouse num perfil para ver o que ele faz."
                     : "Ligue o Modo Jogo automático para os perfis entrarem sozinhos quando o jogo abrir.";
    }

    private async void BtnProfPrepare_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireAdmin()) return;
        BtnProfPrepare.IsEnabled = false;
        try
        {
            var done = await Task.Run(() => CompetitiveProfiles.Prepare(_settings));
            Toast("Perfis automáticos", done.Count > 0 ? string.Join(" · ", done) + ". Vale na próxima vez que o jogo abrir." : "CS2 e Valorant já estavam preparados.", "");
        }
        catch (Exception ex) { Toast("Perfis automáticos", "Não foi possível gravar: " + Err(ex), ""); }
        finally { BtnProfPrepare.IsEnabled = true; UpdateProfileBadges(); }
    }

    private async void BtnProfRestore_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireAdmin()) return;
        await Infrastructure.UiGuard.RunButtonAsync(sender as UIElement, "gamemode", async () =>
        {
            int n = await Task.Run(() => CompetitiveProfiles.RestoreAll(_settings));
            Toast("Perfis automáticos", n > 0 ? $"{n} valor(es) do registro voltaram ao que eram antes." : "Os perfis não tinham nada gravado no registro.", "");
            UpdateProfileBadges();
        }, ex => Toast("Perfis automáticos", "Não foi possível restaurar: " + Err(ex), ""));
    }

    private async void BtnGamerBoost_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunAsync("gamemode", async () =>
    {
        // Na etapa 2 do Validador, reexecuta a ativação/reforço se o usuário clicar para garantir tudo aplicado antes de medir depois.
        if (_settings.AutoGameMode && !ReferenceEquals(sender, BtnValBoost))
            await DeactivateGamerBoostAsync();
        else
            await ActivateGamerBoostAsync();
    }, ex => Toast("GAME BOOST", "Não foi possível concluir: " + Err(ex), ""));

    private async void BtnGameMode_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunAsync("gamemode", async () =>
    {
        if (_settings.AutoGameMode) await DeactivateGamerBoostAsync();
        else await ActivateGamerBoostAsync();
    }, ex => Toast("GAME BOOST", "Não foi possível concluir: " + Err(ex), ""));

    private void GmOption_Click(object sender, RoutedEventArgs e)
    {
        _settings.GameModeCleanRam = GmCleanRam.IsChecked == true;
        _settings.GameModePowerPlan = GmPower.IsChecked == true;
        _settings.GameModeAffinity = GmAffinity.IsChecked == true;
        _settings.GameModeCloseApps = GmCloseApps.IsChecked == true;
        _settings.GameModeTimer = GmTimer.IsChecked == true;
        _settings.GameModeQuiet = GmQuiet.IsChecked == true;
        _settings.GameModeMaxRefresh = GmMaxHz.IsChecked == true;
        _settings.GameModeSuspend = GmSuspend.IsChecked == true;
        _settings.GameModeSuspendList = GmSuspendList.Text.Trim();
        _settings.GameModeServices = GmServices.IsChecked == true;
        _settings.GameModeEcoQos = GmEcoQos.IsChecked == true;
        _settings.GameModeBgCores = GmBgCores.IsChecked == true;
        _settings.GameModeAvoidCpu0 = GmAvoidCpu0.IsChecked == true;
        _settings.GameModeProBalance = GmProBalance.IsChecked == true;
        _settings.Save();
    }

    // ---------------- perfis do driver ----------------

    private int PrimaryHz() { try { return DisplayTuner.List().FirstOrDefault()?.CurrentHz ?? 60; } catch { return 60; } }

    private async Task InitDriverProfilesAsync()
    {
        string vendor = _gpus.FirstOrDefault(g => g.Vendor is "NVIDIA" or "AMD")?.Vendor
                     ?? _gpus.FirstOrDefault()?.Vendor ?? "";
        if (vendor == "AMD")
        {
            ProTitle.Text = "AJUSTES PRO NO AMD SOFTWARE: ADRENALIN EDITION";
            ProIntro.Text = AmdGuide(_settings.HasVrr, PrimaryHz());
            ProList.Visibility = BtnProApply.Visibility = BtnProRestore.Visibility = ProDlss.Visibility = Visibility.Collapsed;
            AmdSnapPanel.Visibility = Visibility.Visible;
            return;
        }
        if (vendor != "NVIDIA")
        {
            ProTitle.Text = vendor == "Intel" ? "AJUSTES PRO NO INTEL GRAPHICS SOFTWARE (ARC)" : "PERFIS DO DRIVER DE VÍDEO";
            ProIntro.Text = _gpus.Count == 0
                ? "Placa de vídeo ainda sendo detectada. Abra esta página de novo em alguns segundos."
                : vendor == "Intel"
                    ? IntelGuide(_settings.HasVrr, PrimaryHz())
                    : "Perfis automáticos disponíveis para placas NVIDIA. Para AMD/Intel, esta página mostra as recomendações no painel oficial.";
            ProList.Visibility = BtnProApply.Visibility = BtnProRestore.Visibility = ProDlss.Visibility = Visibility.Collapsed;
            _gmPageInit = _gpus.Count > 0;
            return;
        }

        ProIntro.Text = "Grava no driver NVIDIA (o mesmo do Painel de Controle NVIDIA) a configuração que os profissionais usam, " +
                        "separada por jogo: o driver aplica sozinho quando o jogo abre. Os jogos encontrados no PC já vêm marcados.";
        HashSet<GamePreset> installed;
        try
        {
            var lib = await Task.Run(() => GameLibrary.Scan(_settings.CopyList(s => s.CustomGames)));
            installed = await Task.Run(() => NvDriverProfiles.DetectInstalled(lib));
        }
        catch { installed = new(); }
        _proRows = NvDriverProfiles.Catalog
            .Select(p => new ProRow { Preset = p, Installed = installed.Contains(p), Selected = installed.Contains(p) })
            .OrderByDescending(r => r.Installed).ThenByDescending(r => r.Preset.Competitive).ToList();
        ProList.ItemsSource = _proRows;
        await RefreshDriverStatesAsync();
    }

    private async Task RefreshDriverStatesAsync()
    {
        NvDriverProfiles.ForceLatestDlss = _settings.NvDlssLatest && _gpus.Any(g => g.Name.Contains("RTX", StringComparison.OrdinalIgnoreCase));
        ProDlss.IsEnabled = _gpus.Any(g => g.Name.Contains("RTX", StringComparison.OrdinalIgnoreCase));
        bool vrr = _settings.HasVrr; int hz = PrimaryHz();
        ProVrrText.Text = $"Meu monitor tem G-SYNC / FreeSync e está ligado (monitor a {hz} Hz{(vrr ? $": trava em {NvDriverProfiles.VrrCap(hz)} FPS" : "")})";
        foreach (var r in _proRows) r.Recipe = NvDriverProfiles.Describe(r.Preset, vrr, hz);
        var states = await Task.Run(() => NvDriverProfiles.AreApplied(_proRows.Select(r => r.Preset), vrr, hz));
        for (int i = 0; i < _proRows.Count; i++)
            _proRows[i].State = states[i] == true ? "PERFIL PRO ATIVO" : _proRows[i].Installed ? "INSTALADO" : "";
        if (NvDriverProfiles.Init() is string err) ProResult.Text = err;
    }

    private async void ProVrr_Click(object sender, RoutedEventArgs e)
    {
        await Infrastructure.UiGuard.RunAsync("gamemode", async () =>
        {
            _settings.HasVrr = ProVrr.IsChecked == true;
            _settings.NvDlssLatest = ProDlss.IsChecked == true;
            NvDriverProfiles.ForceLatestDlss = _settings.NvDlssLatest && _gpus.Any(g => g.Name.Contains("RTX", StringComparison.OrdinalIgnoreCase));
            _settings.Save();
            if (_proRows.Count > 0) await RefreshDriverStatesAsync();
            else if (ProList.Visibility != Visibility.Visible)
            {
                string vendor = _gpus.FirstOrDefault(g => g.Vendor is "NVIDIA" or "AMD")?.Vendor ?? _gpus.FirstOrDefault()?.Vendor ?? "";
                ProIntro.Text = vendor == "Intel" ? IntelGuide(_settings.HasVrr, PrimaryHz()) : AmdGuide(_settings.HasVrr, PrimaryHz());
            }
        }, ex => ProResult.Text = "Não foi possível atualizar: " + Err(ex));
    }

    private async void BtnProApply_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireAdmin()) return;
        var sel = _proRows.Where(r => r.Selected).Select(r => r.Preset).ToList();
        if (sel.Count == 0) { ProResult.Text = "Marque pelo menos um jogo."; return; }
        bool vrr = _settings.HasVrr; int hz = PrimaryHz();
        ProResult.Text = "Gravando no driver…";
        await Infrastructure.UiGuard.RunButtonAsync(BtnProApply, "gamemode", async () =>
        {
            var (ok, errors) = await Task.Run(() => NvDriverProfiles.Apply(sel, vrr, hz, _settings));
            await RefreshDriverStatesAsync();
            ProResult.Text = $"Perfis pro gravados em {ok} jogo(s). Vale a partir da próxima vez que o jogo abrir." +
                             (sel.Any(p => p.Reflex) ? " Nos jogos com NVIDIA Reflex, deixe o Reflex em \"Ligado + Boost\" nas opções de vídeo do jogo." : "") +
                             (errors.Count > 0 ? " Falhas: " + string.Join("; ", errors) : "");
        }, ex => ProResult.Text = "Não foi possível gravar: " + Err(ex));
    }

    private async void BtnProRestore_Click(object sender, RoutedEventArgs e)
    {
        if (!_settings.TweakBackup.Keys.Any(k => k.StartsWith("nv."))) { ProResult.Text = "O tHg ainda não alterou o driver."; return; }
        if (!ThgDialog.Confirm("Restaurar driver", "Os perfis dos jogos no driver NVIDIA voltam para como estavam antes do tHg.", "Restaurar driver", "Cancelar")) return;
        await Infrastructure.UiGuard.RunButtonAsync(BtnProRestore, "gamemode", async () =>
        {
            string err = await Task.Run(() => NvDriverProfiles.RestoreAll(_settings));
            await RefreshDriverStatesAsync();
            ProResult.Text = err.Length == 0 ? "Driver restaurado." : $"Restaurado com avisos: {err}";
        }, ex => ProResult.Text = "Não foi possível restaurar: " + Err(ex));
    }

    /// <summary>Gera, a partir do instantâneo exportado pelo AMD Software, uma cópia com os ajustes para jogos.</summary>
    private void BtnAmdSnap_Click(object sender, RoutedEventArgs e)
    {
        string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = "Escolha o arquivo exportado pelo AMD Software",
            Filter = "Instantâneo do AMD Software (*.zip)|*.zip|Todos os arquivos|*.*",
            InitialDirectory = desktop,
        };
        if (dlg.ShowDialog(this) != true) return;
        string output = System.IO.Path.Combine(desktop, "tHg - AMD jogos.zip");
        if (string.Equals(dlg.FileName, output, StringComparison.OrdinalIgnoreCase))
            output = System.IO.Path.Combine(desktop, $"tHg - AMD jogos {DateTime.Now:HHmmss}.zip");
        try
        {
            var changes = AmdSnapshot.Generate(dlg.FileName, output);
            var custom = AmdSnapshot.CustomizedGames(dlg.FileName);
            string text = changes.Count == 0
                ? "Suas configurações globais já estavam como recomendado; a cópia foi criada igual."
                : "Criado \"tHg - AMD jogos.zip\" na Área de Trabalho com:\n• " + string.Join("\n• ", changes) +
                  "\n\nAgora, no AMD Software: Configurações → Sistema → Importar, escolha esse arquivo e confirme em até 15 segundos.";
            if (custom.Count > 0)
                text += $"\n\nAtenção: {string.Join(", ", custom)} tem perfil próprio no AMD Software, que ignora o global. Em Jogos → " +
                        $"{custom[0]}, use \"Redefinir\" (ou desligue Chill, Boost, Fluid Motion Frames e Enhanced Sync nele).";
            AmdSnapResult.Text = text;
            var exp = Unelevated.TryStart(Unelevated.ExplorerPath, $"/select,\"{output}\"", null);
            exp.Process?.Dispose();
        }
        catch (Exception ex)
        {
            AmdSnapResult.Text = "Não foi possível gerar: " + Err(ex);
        }
    }

    private static string AmdGuide(bool vrr, int hz) =>
        "A AMD não oferece uma forma pública e segura de gravar essas opções por outro programa, então aqui vai a receita para aplicar " +
        "no AMD Software (botão direito na Área de Trabalho → AMD Software → Jogos → Gráficos, em Global ou no perfil de cada jogo):\n\n" +
        "COMPETITIVO (CS2, Valorant, LoL, Fortnite, Apex…)\n" +
        "  • Radeon Anti-Lag: Ligado (Anti-Lag 2 nos jogos que suportam, como o CS2)\n" +
        "  • Radeon Boost: Desligado · Radeon Chill: Desligado · Enhanced Sync: Desligado\n" +
        "  • Qualidade da filtragem de textura: Desempenho · Otimização do formato de superfície: Ligado\n" +
        (vrr
            ? $"  • AMD FreeSync: Ligado · Esperar pela atualização vertical: Sempre ligado · Radeon Chill/FRTC travado em {NvDriverProfiles.VrrCap(hz)} FPS\n"
            : "  • Esperar pela atualização vertical (V-Sync): Sempre desligado · sem limite de FPS\n") +
        "  • Radeon Image Sharpening: opcional, 50–80% ajuda a enxergar inimigos ao longe\n\n" +
        "ALTA FIDELIDADE (Cyberpunk, RDR2, GTA V…)\n" +
        "  • Anti-Lag: Ligado · Qualidade da filtragem de textura: Padrão\n" +
        (vrr ? $"  • FreeSync ligado com V-Sync e FPS travado em {NvDriverProfiles.VrrCap(hz)}\n" : "  • V-Sync: como o jogo pedir\n") +
        "  • FSR / HYPR-RX: use pelo menu do jogo quando ele tiver FSR 3/4 (fica melhor que forçar pelo driver)";

    private static string IntelGuide(bool vrr, int hz) =>
        "A Intel não expõe API de perfis por jogo para terceiros, então configure diretamente no Intel Graphics Software / Arc Control:\n\n" +
        "COMPETITIVO (CS2, Valorant, Fortnite, Apex…)\n" +
        "  • Low Latency Mode: Ligado + Boost (quando disponível no driver/jogo)\n" +
        (vrr
            ? $"  • Adaptive Sync / VRR: Ligado com limite de {NvDriverProfiles.VrrCap(hz)} FPS (Adaptive Sync Plus)\n"
            : "  • Sync Mode / V-Sync: Desligado · priorize menor latência no jogo\n") +
        "  • Tessellation / Texture Filtering: Desempenho (Equilibrado para nitidez)\n\n" +
        "ALTA FIDELIDADE (Cyberpunk, Alan Wake 2…)\n" +
        "  • XeSS / XeSS Frame Generation: ative dentro do menu gráfico do jogo sempre que disponível\n" +
        "  • Resizable BAR na BIOS: essencial nas placas Intel Arc para evitar perda severa de desempenho";

    // ---------------- cache de shaders ----------------

    private async Task UpdateShaderSizeAsync()
    {
        long size = await Task.Run(ShaderCache.Size);
        ShaderSize.Text = $"{size / 1048576.0:N0} MB";
    }

    private async void BtnShaderClean_Click(object sender, RoutedEventArgs e)
    {
        if (_gm?.Active == true) { ShaderResult.Text = "Feche o jogo antes de limpar o cache."; return; }
        await Infrastructure.UiGuard.RunButtonAsync(BtnShaderClean, "gamemode", async () =>
        {
            long freed = await Task.Run(ShaderCache.Clean);
            ShaderResult.Text = $"{freed / 1048576.0:N0} MB liberados. As primeiras partidas de cada jogo vão recompilar os shaders.";
            await UpdateShaderSizeAsync();
        }, ex => ShaderResult.Text = "Não foi possível limpar: " + Err(ex));
    }

    /// <summary>Driver de vídeo mudou desde a última abertura: avisa para limpar o cache de shaders.</summary>
    private void CheckDriverChangedForShaders()
    {
        string? ver = _gpus.SelectMany(g => g.Sections).Where(s => s.Header == "DRIVER E BIOS")
                           .SelectMany(s => s.Children).FirstOrDefault(n => n.Header == "Versão do driver")?.Value;
        if (ver == null) return;
        if (string.Equals(_settings.LastGpuDriver, ver, StringComparison.OrdinalIgnoreCase)) return;
        if (_settings.LastGpuDriver != null)
        {
            ShaderHint.Text = "O driver de vídeo foi atualizado desde a última vez: limpar o cache agora evita engasgos nas primeiras partidas.";
            Toast("Driver de vídeo atualizado", "Limpe o cache de shaders em GAME › Modo Jogo para evitar engasgos.", "");
        }
        _settings.LastGpuDriver = ver;
        _settings.Save();
    }

    // ---------------- antes e depois ----------------

    private void UpdateSessions()
    {
        var all = _settings.CopyList(s => s.GameSessions); // o Modo Jogo grava de uma tarefa de fundo
        GmSessions.ItemsSource = all.Take(8)
            .Select(s => new SessionRow($"{s.Title} · {s.Minutes:0} min",
                                       $"{s.AvgFps:0} FPS · 1% {s.Low1Fps:0}" + (s.Low01Fps > 0 ? $" · 0,1% {s.Low01Fps:0}" : "")))
            .ToList();
        if (_settings.TurboAppliedAt is not DateTime t)
        {
            GmCompareIntro.Text = "Jogue com o Modo Jogo ligado, depois aplique o TURBO: as sessões de antes e de depois aparecem comparadas aqui, jogo a jogo.";
            GmCompare.ItemsSource = null;
            return;
        }
        var rows = all.GroupBy(s => s.Game)
            .Select(g => (Game: g.Key, Before: g.Where(s => !s.AfterTurbo).ToList(), After: g.Where(s => s.AfterTurbo).ToList()))
            .Where(x => x.Before.Count > 0 && x.After.Count > 0)
            .Select(x =>
            {
                double b = x.Before.Average(s => s.AvgFps), a = x.After.Average(s => s.AvgFps);
                double bl = x.Before.Average(s => s.Low1Fps), al = x.After.Average(s => s.Low1Fps);
                string delta = b > 0 ? $"{(a / b - 1) * 100:+0;-0}%" : "";
                return new MeterItem(x.Game, $"{b:0} → {a:0} FPS ({delta}) · 1% low {bl:0} → {al:0}", Math.Min(1, b > 0 ? a / (Math.Max(a, b) * 1.0) : 0));
            }).ToList();
        GmCompareIntro.Text = rows.Count == 0
            ? $"TURBO aplicado em {t:dd/MM/yyyy}. Assim que um mesmo jogo tiver sessões antes e depois dessa data, a comparação aparece aqui."
            : $"Média das sessões de cada jogo antes e depois do TURBO ({t:dd/MM/yyyy}). Mesma resolução e mesmos gráficos deixam a comparação justa.";
        GmCompare.ItemsSource = rows;
    }

    // ---------------- tela: HDR e OLED ----------------

    private void UpdateDisplayButtons()
    {
        try
        {
            var hdr = DisplayExtras.HdrDisplays().Where(d => d.Supported).ToList();
            BtnHdr.IsEnabled = hdr.Count > 0;
            BtnHdr.Content = hdr.Count == 0 ? "HDR: SEM MONITOR COMPATÍVEL" : hdr.Any(d => d.Enabled) ? "DESLIGAR O HDR" : "LIGAR O HDR";
            BtnOledBar.Content = DisplayExtras.TaskbarAutoHide ? "MOSTRAR A BARRA DE TAREFAS" : "ESCONDER A BARRA DE TAREFAS";
        }
        catch { }
    }

    private void BtnHdr_Click(object sender, RoutedEventArgs e)
    {
        bool on = !DisplayExtras.HdrDisplays().Any(d => d.Supported && d.Enabled);
        int n = DisplayExtras.SetHdr(on);
        DisplayStatus.Text = n > 0 ? $"HDR {(on ? "ligado" : "desligado")} em {n} monitor(es)." : "O Windows não aceitou a mudança do HDR.";
        UpdateDisplayButtons();
    }

    private void BtnOledBar_Click(object sender, RoutedEventArgs e)
    {
        DisplayExtras.SetTaskbarAutoHide(!DisplayExtras.TaskbarAutoHide, _settings);
        _settings.Save();
        UpdateDisplayButtons();
    }

    private void BtnOledOff_Click(object sender, RoutedEventArgs e)
    {
        DisplayExtras.SetScreenOff(5, _settings);
        _settings.Save();
        DisplayStatus.Text = "A tela desliga depois de 5 minutos sem uso (na tomada). \"Desfazer\" volta ao tempo anterior.";
    }

    private void BtnOledRestore_Click(object sender, RoutedEventArgs e)
    {
        DisplayExtras.RestoreOled(_settings);
        DisplayStatus.Text = "Barra de tarefas e desligamento da tela voltaram como estavam.";
        UpdateDisplayButtons();
    }
}
