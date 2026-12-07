using System.Windows;

namespace ThgOptimization;

/// <summary>Aba MAKER · Drivers seriais: CH340, CP210x, FTDI, Prolific, Arduino e Arduino IDE.</summary>
public partial class MainWindow
{
    private bool _makerInit, _makerBusy;
    private List<SerialDeviceRow> _makerDevices = new();

    private async void InitMakerDrivers()
    {
        if (_makerInit)
        {
            await RefreshMakerDevicesAsync();
            return;
        }
        _makerInit = true;
        BtnMakerScan_Click(this, new RoutedEventArgs());
    }

    private void MakerBusy(bool busy, string? status = null)
    {
        _makerBusy = busy;
        BtnMakerScan.IsEnabled = BtnMakerBundleAll.IsEnabled = BtnMakerIde.IsEnabled = !busy;
        if (status != null) MakerStatus.Text = status;
    }

    private async void BtnMakerScan_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunAsync("maker", async () =>
    {
        if (_makerBusy) return;
        MakerBusy(true, "Verificando placas, conversores e drivers…");
        await RefreshMakerDevicesAsync();
        await RefreshMakerPackagesAsync();
        await RefreshMakerIdeAsync();
        MakerBusy(false);
        int bad = _makerDevices.Count(d => !d.Ok);
        MakerStatus.Text = _makerDevices.Count == 0 ? "Nenhuma placa conectada agora. Os drivers instalados aparecem abaixo."
                         : bad == 0 ? $"{_makerDevices.Count} conectados, todos funcionando."
                         : $"{bad} de {_makerDevices.Count} com problema: veja a orientação em cada um.";
    }, ex => { MakerBusy(false); Toast("MAKER", "Não foi possível concluir: " + Err(ex), ""); });

    private void RefreshMakerDevices() => _ = RefreshMakerDevicesAsync();
    private void RefreshMakerIde() => _ = RefreshMakerIdeAsync();

    private async Task RefreshMakerDevicesAsync()
    {
        try { _makerDevices = await Task.Run(MakerDrivers.ConnectedDevices); }
        catch (Exception ex) { MakerStatus.Text = $"Não foi possível listar os dispositivos: {Err(ex)}"; _makerDevices = new(); }
        MakerDevices.ItemsSource = _makerDevices;
        MakerNoDevices.Visibility = _makerDevices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task RefreshMakerPackagesAsync()
    {
        List<SerialDriverPackage> pkgs;
        try { pkgs = await MakerDrivers.DriverPackagesAsync(_makerDevices); }
        catch (Exception ex) { MakerStatus.Text = $"Não foi possível ler os drivers: {Err(ex)}"; pkgs = new(); }
        MakerPackages.ItemsSource = pkgs;
        MakerNoPackages.Visibility = pkgs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MakerBundled.ItemsSource = MakerDrivers.Bundled(pkgs);
        BtnMakerRestore.IsEnabled = MakerDrivers.HasBackups;
    }

    private async Task RefreshMakerIdeAsync()
    {
        var (v, running, names) = await Task.Run(() =>
        {
            string? ver = MakerDrivers.IdeVersion();
            bool open = MakerDrivers.IdeRunning;
            var holders = MakerDrivers.RunningPortHolders();
            var procNames = holders.Select(p => p.ProcessName).Distinct().ToList();
            foreach (var p in holders) p.Dispose();
            return (ver, open, procNames);
        });
        MakerIde.Text = v != null ? $"Arduino IDE {v} instalada{(running ? " · aberta agora" : "")}." : "Arduino IDE não instalada.";
        BtnMakerIde.Content = v != null ? "ATUALIZAR A IDE" : "INSTALAR A IDE";
        MakerHolders.Text = names.Count == 0 ? "Nenhum programa conhecido prendendo portas COM agora."
                          : "Podem estar prendendo a porta: " + string.Join(", ", names) + ".";
    }

    private async void MakerReinstall_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunAsync("maker", async () =>
    {
        if (sender is not FrameworkElement { Tag: SerialDeviceRow row } || _makerBusy) return;
        if (!RequireAdmin()) return;
        MakerBusy(true, $"Reinstalando {row.Name}…");
        try { MakerStatus.Text = await MakerDrivers.ReinstallAsync(row.Device); }
        catch (Exception ex) { MakerStatus.Text = $"Falhou: {Err(ex)}"; }
        await Task.Delay(1500); // dá tempo do Windows terminar a instalação antes de reler
        await RefreshMakerDevicesAsync();
        MakerBusy(false);
    }, ex => { MakerBusy(false); Toast("MAKER", "Não foi possível concluir: " + Err(ex), ""); });

    private void MakerOfficial_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: SerialChip chip }) return;
        if (Unelevated.OpenUrl(chip.OfficialUrl) is { Started: false } failed) MakerStatus.Text = $"Não foi possível abrir o navegador: {failed.Error}";
    }

    private async void MakerInstallBundled_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunAsync("maker", async () =>
    {
        if (sender is not FrameworkElement { Tag: BundledDriver b } || _makerBusy) return;
        if (!RequireAdmin()) return;
        await InstallBundledAsync(new[] { b.Chip });
    }, ex => { MakerBusy(false); Toast("MAKER", "Não foi possível concluir: " + Err(ex), ""); });

    private async void BtnMakerBundleAll_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunAsync("maker", async () =>
    {
        if (_makerBusy || !RequireAdmin()) return;
        var chips = MakerDrivers.Chips.Where(c => c.Bundle != null).ToList();
        await InstallBundledAsync(chips);
    }, ex => { MakerBusy(false); Toast("MAKER", "Não foi possível concluir: " + Err(ex), ""); });

    private async Task InstallBundledAsync(IReadOnlyList<SerialChip> chips)
    {
        var results = new List<string>();
        foreach (var c in chips)
        {
            MakerBusy(true, $"Instalando o driver do {c.Name}…");
            try { results.Add(await MakerDrivers.InstallBundledAsync(c)); }
            catch (Exception ex) { results.Add($"{c.Name}: falhou ({Err(ex)})"); }
        }
        await Task.Delay(1000);
        await RefreshMakerDevicesAsync();
        await RefreshMakerPackagesAsync();
        MakerBusy(false, string.Join(" ", results.Where(r => !r.Contains("não está incluído"))));
    }

    private async void MakerRemovePackage_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunAsync("maker", async () =>
    {
        if (sender is not FrameworkElement { Tag: SerialDriverPackage p } || _makerBusy) return;
        if (!RequireAdmin()) return;
        var r = ThgDialog.Show($"Remover o driver {p.Title} ({p.PublishedName}) do Windows?\n\n" +
                                (p.InUse ? "Ele está EM USO por uma placa conectada: o Windows troca para outra versão guardada, " +
                                           "ou a placa fica sem driver se esta for a única.\n\n" : "") +
                                "Um backup é feito antes; dá para desfazer em \"Restaurar removidos\".",
                                "MAKER", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;
        MakerBusy(true, $"Removendo {p.Title}…");
        try { MakerStatus.Text = await MakerDrivers.RemovePackageAsync(p); }
        catch (Exception ex) { MakerStatus.Text = $"Falhou: {Err(ex)}"; }
        await Task.Delay(1000);
        await RefreshMakerDevicesAsync();
        await RefreshMakerPackagesAsync();
        MakerBusy(false);
    }, ex => { MakerBusy(false); Toast("MAKER", "Não foi possível concluir: " + Err(ex), ""); });

    private async void BtnMakerRestore_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunAsync("maker", async () =>
    {
        if (_makerBusy || !RequireAdmin()) return;
        var r = ThgDialog.Show("Devolver ao Windows todos os drivers seriais removidos pelo MAKER?", "MAKER",
                                MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;
        MakerBusy(true, "Restaurando drivers…");
        try { MakerStatus.Text = await MakerDrivers.RestoreBackupsAsync(); }
        catch (Exception ex) { MakerStatus.Text = $"Falhou: {Err(ex)}"; }
        await RefreshMakerDevicesAsync();
        await RefreshMakerPackagesAsync();
        MakerBusy(false);
    }, ex => { MakerBusy(false); Toast("MAKER", "Não foi possível concluir: " + Err(ex), ""); });

    private async void BtnMakerIde_Click(object sender, RoutedEventArgs e)
    {
        if (_makerBusy) return;
        if (!AppInstaller.WingetAvailable)
        {
            MakerIdeResult.Text = "O winget não foi encontrado: abra FERRAMENTAS › Instalar apps para ver como resolver, ou baixe a IDE no site.";
            return;
        }
        if (MakerDrivers.IdeRunning)
        {
            MakerIdeResult.Text = "Feche a Arduino IDE antes (salve o sketch) e clique de novo.";
            return;
        }
        bool installed = MakerDrivers.IdeVersion() != null;
        var app = new InstallableApp { Name = "Arduino IDE", WingetId = "ArduinoSA.IDE.stable" };
        MakerBusy(true);
        MakerIdeResult.Text = installed ? "Atualizando a Arduino IDE… (pode levar alguns minutos)" : "Instalando a Arduino IDE… (pode levar alguns minutos)";
        try
        {
            var (ok, msg) = await AppInstaller.InstallAsync(app, CancellationToken.None, upgrade: installed);
            // "upgrade" sem versão nova responde com o código de "nada para atualizar"
            MakerIdeResult.Text = installed && ok && msg != "Instalado." ? "A IDE já está na versão mais recente." : msg;
        }
        catch (Exception ex) { MakerIdeResult.Text = $"Falhou: {Err(ex)}"; }
        await RefreshMakerIdeAsync();
        MakerBusy(false);
    }

    private void BtnMakerHolders_Click(object sender, RoutedEventArgs e)
    {
        var procs = MakerDrivers.RunningPortHolders();
        try { CloseHolders(procs); } finally { foreach (var p in procs) p.Dispose(); }
    }

    private void CloseHolders(List<System.Diagnostics.Process> procs)
    {
        if (procs.Count == 0) { MakerIdeResult.Text = "Nenhum programa conhecido prendendo portas COM."; RefreshMakerIde(); return; }
        var names = procs.Select(p => p.ProcessName).Distinct().ToList();
        var r = ThgDialog.Show("Fechar estes programas? Trabalho não salvo neles pode ser perdido.\n\n" + string.Join("\n", names.Select(n => "  • " + n)),
                                "MAKER", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;
        int closed = 0;
        foreach (var p in procs)
            try { p.Kill(entireProcessTree: true); closed++; } catch { }
        MakerIdeResult.Text = $"{closed} programas fechados. Tente o upload de novo.";
        RefreshMakerIde();
    }

    private void BtnMakerCache_Click(object sender, RoutedEventArgs e)
    {
        if (MakerDrivers.IdeRunning) { MakerIdeResult.Text = "Feche a Arduino IDE antes de limpar o cache."; return; }
        try { MakerIdeResult.Text = MakerDrivers.ClearIdeCache(); }
        catch (Exception ex) { MakerIdeResult.Text = $"Falhou: {Err(ex)}"; }
    }
}
