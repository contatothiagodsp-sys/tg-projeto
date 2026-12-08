using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using ThgOptimization.Core.Security;
using ThgOptimization.Services;

namespace ThgOptimization.Views.Pages;

public partial class OptimizePage : UserControl, ILazyPage
{
    private readonly AppSessionContext? _ctx;
    private List<GamerCheck> _lastTurbo = new();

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
        RenderTweaks("");
    }

    public void OnTick() { }

    private void Tab_Click(object? sender, RoutedEventArgs e)
    {
        PanelTurbo.IsVisible = sender == TabTurbo;
        PanelTweaks.IsVisible = sender == TabTweaks;
        PanelShield.IsVisible = sender == TabShield;
        PanelClean.IsVisible = sender == TabClean;
        PanelStartup.IsVisible = sender == TabStartup;
        PanelApps.IsVisible = sender == TabApps;

        foreach (var b in new[] { TabTurbo, TabTweaks, TabShield, TabClean, TabStartup, TabApps })
        {
            b.Classes.Remove("Active");
            if (b == sender) b.Classes.Add("Active");
        }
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
            RenderChecks(TurboList, checks);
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

    private void TxtTweakSearch_TextChanged(object? sender, TextChangedEventArgs e) =>
        RenderTweaks(TxtTweakSearch.Text ?? "");

    private void BtnReloadTweaks_Click(object? sender, RoutedEventArgs e) =>
        RenderTweaks(TxtTweakSearch.Text ?? "");

    private void RenderTweaks(string filter)
    {
        if (_ctx == null) return;
        TweaksList.Children.Clear();
        var items = _ctx.Tweaks
            .Where(t => string.IsNullOrWhiteSpace(filter) || t.Title.Contains(filter, StringComparison.OrdinalIgnoreCase) || t.Description.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Take(50);

        foreach (var t in items)
        {
            bool? state = null;
            try { state = t.Read(); } catch { }
            var btn = new Button
            {
                Classes = { "Subtle" },
                Content = state == true ? "Desfazer" : "Aplicar",
                MinWidth = 90,
            };
            var tw = t;
            btn.Click += async (_, _) =>
            {
                btn.IsEnabled = false;
                try
                {
                    await Task.Run(() =>
                    {
                        if (state == true) tw.Restore(_ctx.Settings);
                        else tw.Write(true, _ctx.Settings);
                        _ctx.Settings.Save();
                    });
                    RenderTweaks(TxtTweakSearch.Text ?? "");
                }
                catch (Exception ex) { _ctx.Toast("Ajuste", ex.Message); btn.IsEnabled = true; }
            };

            TweaksList.Children.Add(new Border
            {
                Background = Application.Current?.FindResource("Hover") as IBrush,
                CornerRadius = new Avalonia.CornerRadius(8),
                Padding = new Avalonia.Thickness(12, 8),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Children =
                    {
                        new StackPanel
                        {
                            Margin = new Thickness(0, 0, 12, 0),
                            Spacing = 2,
                            Children =
                            {
                                new TextBlock { Text = $"{tw.Title} · {tw.EvidenceBadge}", FontWeight = FontWeight.SemiBold },
                                new TextBlock { Text = $"{tw.Description} (Estado: {(state == true ? "Aplicado" : state == false ? "Padrão" : "N/D")})", Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap }
                            }
                        },
                        AssignCol(btn, 1)
                    }
                }
            });
        }
    }

    private async void BtnRunShield_Click(object? sender, RoutedEventArgs e)
    {
        BtnRunShield.IsEnabled = false;
        TxtShieldScore.Text = "Auditando segurança e cofre criptográfico…";
        try
        {
            var checks = await Task.Run(SecurityAudit.Run);
            var score = GamerAudit.Score(checks, security: true);
            TxtShieldScore.Text = $"Nota SHIELD: {score.Total}/100 · {score.Verdict}";
            RenderChecks(ShieldList, checks);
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
                    Background = Application.Current?.FindResource("Hover") as IBrush,
                    CornerRadius = new Avalonia.CornerRadius(8),
                    Padding = new Avalonia.Thickness(12, 8),
                    Child = new StackPanel
                    {
                        Spacing = 2,
                        Children =
                        {
                            new TextBlock { Text = $"[{f.NistFunction}] {f.Title}", FontWeight = FontWeight.SemiBold },
                            new TextBlock { Text = f.PlainExplanation, Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap },
                        }
                    }
                });
            }
        }
        finally { BtnRunNist.IsEnabled = true; }
    }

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
                var btn = new Button { Classes = { "Subtle" }, Content = "Limpar" };
                btn.Click += async (_, _) =>
                {
                    btn.IsEnabled = false;
                    long freed = await Task.Run(() => WindowsCleanup.Clean(t, _ => { }));
                    _ctx.Toast("Limpeza", $"{t.Title}: {WindowsCleanup.Size(freed)} liberados.");
                    btn.Content = "Limpo";
                };
                CleanList.Children.Add(MakeRow(t.Title, $"{t.Detail} · {WindowsCleanup.Size(bytes)}", btn));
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
            var btn = new Button { Classes = { "Subtle" }, Content = item.Enabled ? "Desativar" : "Ativar" };
            var entry = item;
            btn.Click += async (_, _) =>
            {
                await Task.Run(() => StartupManager.SetEnabled(entry, !entry.Enabled));
                BtnLoadStartup_Click(null, new RoutedEventArgs());
            };
            StartupList.Children.Add(MakeRow($"{entry.Name} ({entry.Source})", entry.Command, btn));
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
            var btn = new Button { Classes = { "Subtle" }, Content = app.Installed ? "Instalado" : "Instalar", IsEnabled = !app.Installed };
            var item = app;
            btn.Click += async (_, _) =>
            {
                btn.IsEnabled = false;
                btn.Content = "Instalando…";
                var (ok, msg) = await AppInstaller.InstallAsync(item, CancellationToken.None);
                btn.Content = ok ? "Instalado" : "Falhou";
                _ctx.Toast("Instalar App", msg);
            };
            AppsList.Children.Add(MakeRow(app.Name, app.Description, btn));
        }
    }

    private async void BtnLoadDrivers_Click(object? sender, RoutedEventArgs e)
    {
        AppsList.Children.Clear();
        var rows = await Task.Run(DriverManager.Inventory);
        foreach (var d in rows.Take(40))
            AppsList.Children.Add(MakeRow($"{d.Device} ({d.Vendor})", $"{d.Class} · {d.Version} · {d.Date} · {d.SignedText}", null));
    }

    private void RenderChecks(StackPanel host, List<GamerCheck> checks)
    {
        host.Children.Clear();
        foreach (var c in checks)
        {
            string colorKey = c.Level switch
            {
                CheckLevel.Ok => "Good",
                CheckLevel.Warn => "Warn",
                CheckLevel.Bad => "Bad",
                _ => "Muted",
            };
            Button? action = null;
            if (c.AutoFix != null && c.IsProblem && _ctx != null)
            {
                action = new Button { Classes = { "Subtle" }, Content = string.IsNullOrEmpty(c.FixLabel) ? "Corrigir" : c.FixLabel };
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
            host.Children.Add(new Border
            {
                Background = Application.Current?.FindResource("Hover") as IBrush,
                CornerRadius = new Avalonia.CornerRadius(8),
                Padding = new Avalonia.Thickness(12, 8),
                Child = new Grid
                {
                    ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                    Children =
                    {
                        new StackPanel
                        {
                            Margin = new Thickness(0, 0, 12, 0),
                            Spacing = 2,
                            Children =
                            {
                                new TextBlock
                                {
                                    Text = $"[{c.LevelText}] {c.Title} — {c.Found}",
                                    FontWeight = FontWeight.SemiBold,
                                    Foreground = Application.Current?.FindResource(colorKey) as IBrush,
                                    TextWrapping = TextWrapping.Wrap,
                                },
                                new TextBlock { Text = c.Advice, Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap }
                            }
                        },
                        action != null ? AssignCol(action, 1) : new TextBlock { [Grid.ColumnProperty] = 1 }
                    }
                }
            });
        }
    }

    private static Border MakeRow(string title, string sub, Control? trailing) => new()
    {
        Background = Application.Current?.FindResource("Hover") as IBrush,
        CornerRadius = new Avalonia.CornerRadius(8),
        Padding = new Avalonia.Thickness(12, 8),
        Child = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Children =
            {
                new StackPanel
                {
                    Margin = new Thickness(0, 0, 10, 0),
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = title, FontWeight = FontWeight.SemiBold },
                        new TextBlock { Text = sub, Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap }
                    }
                },
                trailing != null ? AssignCol(trailing, 1) : new TextBlock { [Grid.ColumnProperty] = 1 }
            }
        }
    };

    private static Control AssignCol(Control c, int col) { c[Grid.ColumnProperty] = col; return c; }
}
