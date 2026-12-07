using System.Windows;
using System.Windows.Controls;

namespace ThgOptimization;

/// <summary>SHIELD: diagnóstico de segurança do Windows com nota, correção individual e "Blindar" (corrige tudo).</summary>
public partial class MainWindow
{
    private List<GamerCheck> _secChecks = new();
    private string _shieldFilter = "problems";
    private bool _shieldBusy;

    private void InitShield()
    {
        if (_secChecks.Count == 0 && !_shieldBusy) _ = RunShieldAuditAsync();
    }

    private async Task RunShieldAuditAsync()
    {
        if (_shieldBusy) return;
        _shieldBusy = true;
        BtnShield.IsEnabled = BtnShieldScan.IsEnabled = false;
        BtnShieldScan.Content = "VERIFICANDO…";
        ShieldVerdict.Text = "Verificando a segurança…";
        try
        {
            _secChecks = await Task.Run(SecurityAudit.Run);
            UpdateAntiCheatCard(await Task.Run(SecurityAudit.AntiCheat));
        }
        catch (Exception ex)
        {
            ShieldVerdict.Text = "Não foi possível verificar";
            ShieldSummary.Text = Err(ex);
            return;
        }
        finally
        {
            _shieldBusy = false;
            BtnShieldScan.IsEnabled = true;
            BtnShieldScan.Content = "VERIFICAR";
        }
        UpdateShieldView();
    }

    private void UpdateShieldView()
    {
        var score = GamerAudit.Score(_secChecks, security: true);
        ShieldScore.Text = score.Total.ToString();
        ShieldScore.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, score.Total >= 90 ? "Good" : score.Total >= 60 ? "Warn" : "Bad");
        SetNavScore(NavShieldScorePill, NavShieldScore, score.Total);
        UpdateAreaScores();
        if (PageDash.IsVisible) UpdateDashHealth();
        ShieldVerdict.Text = score.Verdict;
        ShieldSummary.Text = score.Problems == 0
            ? "Nenhuma brecha encontrada. Verifique de novo de vez em quando."
            : $"{score.Problems} {(score.Problems == 1 ? "ponto aberto" : "pontos abertos")} · {score.AutoFixable} o tHg fecha sozinho";
        ShieldAreas.ItemsSource = new[] { "PROTEÇÃO", "SISTEMA", "REDE", "CONTAS E JOGOS" }
            .Where(score.ByArea.ContainsKey)
            .Select(a => new MeterItem(a, $"{score.ByArea[a]}", score.ByArea[a] / 100.0))
            .ToList();
        BtnShield.IsEnabled = score.AutoFixable > 0 && !_shieldBusy;
        BtnShield.Content = score.AutoFixable > 0 ? $"BLINDAR: CORRIGIR {score.AutoFixable}" : "BLINDADO";

        var shown = _shieldFilter switch
        {
            "problems" => _secChecks.Where(c => c.IsProblem).ToList(),
            "all" => _secChecks,
            var area => _secChecks.Where(c => c.Area == area).ToList(),
        };
        ShieldList.ItemsSource = shown;
        ShieldEmpty.Text = _shieldFilter == "problems" && _secChecks.Count > 0 ? "Nenhuma brecha encontrada." : "Nenhum item aqui.";
        ShieldEmpty.Visibility = shown.Count == 0 && !_shieldBusy ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Resumo de compatibilidade com anti-cheats de kernel: o que falta para eles abrirem e o estado do VBS/HVCI.</summary>
    private void UpdateAntiCheatCard(SecurityAudit.AntiCheatStatus ac)
    {
        ShieldAcRows.Children.Clear();
        void Row(bool ok, bool required, string title, string value)
        {
            var mark = new TextBlock { Text = ok ? "✓" : required ? "✕" : "•", Width = 22, FontWeight = FontWeights.Bold };
            mark.SetResourceReference(TextBlock.ForegroundProperty, ok ? "Good" : required ? "Bad" : "Warn");
            var label = new TextBlock { TextWrapping = TextWrapping.Wrap };
            label.Inlines.Add(new System.Windows.Documents.Run(title) { FontWeight = FontWeights.SemiBold });
            label.Inlines.Add(new System.Windows.Documents.Run("  " + value) { Foreground = (System.Windows.Media.Brush)FindResource("Muted") });
            var line = new DockPanel { Margin = new Thickness(0, 2, 0, 2) };
            line.Children.Add(mark);
            line.Children.Add(label);
            ShieldAcRows.Children.Add(line);
        }
        Row(ac.SecureBoot, true, "Secure Boot", ac.SecureBoot ? "ligado" : ac.Uefi ? "desligado na BIOS" : "Windows em modo legado (BIOS/CSM)");
        Row(ac.Tpm20, true, "TPM 2.0", !ac.TpmPresent ? "não encontrado (fTPM/PTT desligado na BIOS?)" : $"TPM {ac.TpmSpec}{(ac.TpmEnabled ? "" : " desativado")}");
        Row(ac.VbsStatus == 2, false, "VBS (segurança baseada em virtualização)", ac.VbsStatus switch { 2 => "rodando", 1 => "ligado, mas não está rodando", _ => "desligado" });
        Row(ac.Hvci, false, "Integridade de Memória (HVCI)", ac.Hvci ? "ligada: mais segurança, cerca de 5 a 8% menos FPS em jogos limitados pela CPU" : "desligada: máximo de FPS, menos proteção contra drivers maliciosos");
        ShieldAcVerdict.Text = ac.KernelAcReady
            ? "Pronto para anti-cheats de kernel (Vanguard, Javelin e afins)"
            : "Falta " + string.Join(" e ", new[] { ac.SecureBoot ? null : "Secure Boot", ac.Tpm20 ? null : "TPM 2.0" }.OfType<string>()) + ": jogos como Valorant (Windows 11) e Battlefield 6 não abrem";
        ShieldAcVerdict.SetResourceReference(TextBlock.ForegroundProperty, ac.KernelAcReady ? "Good" : "Bad");
    }

    private void ShieldFilter_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || ShieldList == null) return; // disparado no InitializeComponent
        _shieldFilter = tag;
        UpdateShieldView();
    }

    private async void BtnShieldScan_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunAsync("shield", async () =>
    {
        ShieldResult.Visibility = Visibility.Collapsed;
        await RunShieldAuditAsync();
    }, ex => Toast("SHIELD", "Não foi possível concluir: " + Err(ex), ""));

    private async void BtnShield_Click(object sender, RoutedEventArgs e)
    {
        if (!RequireAdmin()) return;
        var todo = _secChecks.Where(c => c.InTurbo).ToList();
        if (todo.Count == 0) return;
        var manual = _secChecks.Where(c => c.IsProblem && c.Fix is FixKind.Bios or FixKind.Settings or FixKind.Page).ToList();
        string msg = "O SHIELD vai ligar:\n\n" + string.Join("\n", todo.Select(c => $"  • {c.Title}")) +
                     (manual.Count > 0 ? $"\n\nOutros {manual.Count} itens dependem de você (BIOS, Windows Update, contas): veja o guia de cada um." : "") +
                     "\n\nNada é desligado e tudo pode ser desfeito em \"Desfazer\". Continuar?";
        if (!ThgDialog.Confirm("SHIELD", msg, "Blindar", "Agora não")) return;

        BtnShield.IsEnabled = BtnShieldScan.IsEnabled = false;
        BtnShield.Content = "BLINDANDO…";
        ShieldResult.Visibility = Visibility.Visible;
        int ok = 0;
        // Pelo UiGuard: uma falha no meio vira aviso na tela (com quantas já foram ligadas), em vez de derrubar o app.
        await Infrastructure.UiGuard.RunAsync("shield", async () =>
        {
            foreach (var c in todo)
            {
                ShieldResult.Text = $"Aplicando: {c.Title}…";
                if (await ApplyCheckAsync(c)) ok++;
            }
            var failed = todo.Where(c => c.Level != CheckLevel.Ok).ToList();
            bool restart = todo.Any(c => c.NeedsRestart && c.Level == CheckLevel.Ok);
            await RunShieldAuditAsync();
            ShieldResult.Text = $"{ok} de {todo.Count} proteções ligadas." +
                                (failed.Count > 0 ? " Não aplicados: " + string.Join("; ", failed.Select(c => $"{c.Title} ({c.Status})")) + "." : "") +
                                (restart ? " Reinicie o PC para todas valerem." : "");
        }, ex =>
        {
            ShieldResult.Text = $"O SHIELD parou no meio ({ok} de {todo.Count} proteções ligadas): {Err(ex)}. O que foi ligado pode ser desfeito em \"Desfazer\".";
            BtnShieldScan.IsEnabled = true;
            UpdateShieldView(); // devolve o botão BLINDAR ao estado que a última verificação mostrou
        });
        ShieldResult.Visibility = Visibility.Visible;
    }

    private async void BtnShieldUndo_Click(object sender, RoutedEventArgs e)
    {
        if (!_settings.TweakBackup.Keys.Any(k => k.StartsWith("sec.") || k.StartsWith("guardian.")))
        {
            ShieldResult.Text = "Nada para desfazer: o SHIELD ainda não alterou nenhuma configuração."; ShieldResult.Visibility = Visibility.Visible;
            return;
        }
        if (!ThgDialog.Confirm("Desfazer proteções", "As configurações de segurança que o SHIELD alterou voltam para como estavam antes.\n\nIsso pode reabrir brechas (ex.: firewall desligado). Use só se algum programa parou de funcionar.", "Desfazer", "Manter proteções", MessageBoxImage.Warning)) return;
        ShieldResult.Visibility = Visibility.Visible;
        await Infrastructure.UiGuard.RunButtonAsync(sender as UIElement, "restaurar", async () =>
        {
            var failed = await Task.Run(() => SecurityAudit.RestoreAll(_settings));
            await RunShieldAuditAsync();
            ShieldResult.Text = failed.Count > 0 ? WindowsTweaks.DescribeRestoreFailure(failed)
                              : "Configurações de segurança restauradas. Alguns itens só voltam depois de reiniciar.";
        }, ex => ShieldResult.Text = "Não foi possível restaurar: " + Err(ex));
    }

    private async void BtnGuardianScan_Click(object sender, RoutedEventArgs e)
    {
        await Infrastructure.UiGuard.RunButtonAsync(sender as UIElement, "guardian", async () =>
        {
            ShieldGuardianHeadline.Text = "Analisando processos, conexões e integridade…";
            ShieldGuardianHeadline.SetResourceReference(TextBlock.ForegroundProperty, "Fg");
            ShieldGuardianSummary.Text = "Aguarde alguns segundos…";
            ShieldGuardianList.Children.Clear();
            ShieldGuardianList.Visibility = Visibility.Collapsed;

            var report = await Core.Security.NistThreatGuardian.ScanAsync();
            ShieldGuardianHeadline.Text = report.Headline;
            string colorKey = report.OverallLevel switch
            {
                Core.Security.GuardianRiskLevel.Clean => "Good",
                Core.Security.GuardianRiskLevel.Attention => "Warn",
                _ => "Bad",
            };
            ShieldGuardianHeadline.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
            ShieldGuardianSummary.Text = report.Summary;

            if (report.Findings.Count == 0) return;

            ShieldGuardianList.Visibility = Visibility.Visible;
            foreach (var f in report.Findings)
            {
                var stack = new StackPanel();
                var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
                var badge = new TextBlock
                {
                    Text = f.Level == Core.Security.GuardianRiskLevel.Alert ? "ALERTA" : "ATENÇÃO",
                    FontSize = 11,
                    FontWeight = FontWeights.Bold,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                badge.SetResourceReference(TextBlock.ForegroundProperty, f.Level == Core.Security.GuardianRiskLevel.Alert ? "Bad" : "Warn");
                top.Children.Add(badge);

                var nist = new TextBlock
                {
                    Text = f.NistFunction,
                    FontSize = 11,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                nist.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
                DockPanel.SetDock(nist, Dock.Right);
                top.Children.Add(nist);

                top.Children.Add(new TextBlock { Text = f.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                stack.Children.Add(top);

                var exp = new TextBlock { Text = f.PlainExplanation, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
                exp.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
                stack.Children.Add(exp);

                stack.Children.Add(new TextBlock { Text = "Como resolver: " + f.RecommendedAction, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) });

                if (f.Action != Core.Security.GuardianActionKind.None)
                {
                    var btn = new Button
                    {
                        Style = (Style)FindResource("OutlineButton"),
                        Padding = new Thickness(12, 6, 12, 6),
                        FontSize = 11,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(0, 0, 0, 6),
                        Content = f.Action switch
                        {
                            Core.Security.GuardianActionKind.ScanWithDefender => "VERIFICAR COM DEFENDER",
                            Core.Security.GuardianActionKind.BlockOutbound => "BLOQUEAR NA REDE",
                            Core.Security.GuardianActionKind.DisableUserProxy => "DESATIVAR PROXY",
                            _ => "ABRIR SEGURANÇA DO WINDOWS",
                        },
                    };
                    var finding = f;
                    btn.Click += async (_, _) => await RunGuardianFindingActionAsync(btn, finding);
                    stack.Children.Add(btn);
                }

                var details = new Expander
                {
                    Header = "Detalhes técnicos",
                    Style = (Style)FindResource("ThgExpander"),
                    IsExpanded = false,
                    Content = new TextBox
                    {
                        Text = f.TechnicalDetail,
                        IsReadOnly = true,
                        TextWrapping = TextWrapping.Wrap,
                        FontFamily = (System.Windows.Media.FontFamily)FindResource("Mono"),
                        FontSize = 11,
                        BorderThickness = new Thickness(0),
                        Background = System.Windows.Media.Brushes.Transparent,
                    },
                };
                stack.Children.Add(details);

                var card = new Border
                {
                    Margin = new Thickness(0, 0, 0, 8),
                    Padding = new Thickness(14, 12, 14, 12),
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1),
                    Child = stack,
                };
                card.SetResourceReference(Border.BackgroundProperty, "Bg2Brush");
                card.SetResourceReference(Border.BorderBrushProperty, "Line");
                ShieldGuardianList.Children.Add(card);
            }
        }, ex =>
        {
            ShieldGuardianHeadline.Text = "Não foi possível concluir a verificação";
            ShieldGuardianSummary.Text = Err(ex);
        });
    }

    private async Task RunGuardianFindingActionAsync(Button btn, Core.Security.GuardianFinding finding)
    {
        await Infrastructure.UiGuard.RunButtonAsync(btn, "guardian-acao", async () =>
        {
            if (finding.Action == Core.Security.GuardianActionKind.OpenWindowsSecurity)
            {
                Unelevated.OpenLauncherUri(finding.ActionTarget ?? "windowsdefender://threat");
                return;
            }
            if (finding.Action == Core.Security.GuardianActionKind.DisableUserProxy)
            {
                string msg = Core.Security.NistThreatGuardian.DisableUserProxy(_settings);
                ThgDialog.Info("Guardião de Ameaças", msg);
                return;
            }
            if (finding.Action == Core.Security.GuardianActionKind.ScanWithDefender && finding.FilePath != null)
            {
                string msg = await Core.Security.NistThreatGuardian.VerifyWithDefenderAsync(finding.FilePath);
                ThgDialog.Info("Guardião de Ameaças", msg);
                return;
            }
            if (finding.Action == Core.Security.GuardianActionKind.BlockOutbound && finding.FilePath != null)
            {
                if (!ThgDialog.Confirm("Bloquear saída na rede?", $"O Firewall do Windows vai bloquear conexões de saída de:\n{finding.FilePath}\n\nContinuar?", "Bloquear", "Cancelar"))
                    return;
                string msg = await Core.Security.NistThreatGuardian.BlockOutboundFirewallAsync(finding.FilePath, _settings);
                ThgDialog.Info("Guardião de Ameaças", msg);
            }
        }, ex => Toast("Guardião de Ameaças", Err(ex), ""));
    }
}
