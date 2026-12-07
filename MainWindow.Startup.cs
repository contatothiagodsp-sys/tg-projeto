using System.Windows;
using System.Windows.Controls;

namespace ThgOptimization;

/// <summary>Aba FERRAMENTAS · Inicialização: programas que abrem junto com o Windows.</summary>
public partial class MainWindow
{
    private int _startupScanVer;
    private bool _startupBusy;

    private void ScanStartup() => _ = ScanStartupAsync();

    private async Task ScanStartupAsync()
    {
        int ver = ++_startupScanVer;
        List<StartupEntry> list;
        try { list = await Task.Run(StartupManager.List); }
        catch (Exception ex) { if (ver == _startupScanVer) StartupResult.Text = $"Não foi possível listar: {Err(ex)}"; return; }
        if (ver != _startupScanVer || _closed) return;

        StartupList.ItemsSource = list;
        int on = list.Count(e => e.Enabled);
        StartupSummary.Text = list.Count == 0 ? "NENHUM PROGRAMA NA INICIALIZAÇÃO"
                            : $"{list.Count} PROGRAMAS · {on} ATIVADOS · {list.Count - on} DESATIVADOS";
        BtnStartupRestore.IsEnabled = _settings.StartupRemoved.Count > 0;
        BtnStartupRestore.Content = _settings.StartupRemoved.Count > 0
            ? $"RESTAURAR REMOVIDOS ({_settings.StartupRemoved.Count})" : "RESTAURAR REMOVIDOS";
    }

    private void BtnStartupScan_Click(object sender, RoutedEventArgs e)
    {
        StartupResult.Text = "";
        ScanStartup();
    }

    private async void StartupToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_startupBusy || sender is not CheckBox { Tag: StartupEntry item } box) return;
        bool turnOn = box.IsChecked == true;
        if (item.Machine && !RequireAdmin()) { box.IsChecked = item.Enabled; return; }
        _startupBusy = true;
        try
        {
            await Task.Run(() => StartupManager.SetEnabled(item, turnOn));
            StartupResult.Text = $"{item.Name}: {(turnOn ? "ativado" : "desativado")}. Vale na próxima inicialização do Windows.";
        }
        catch (Exception ex) { StartupResult.Text = $"{item.Name}: falhou ({Err(ex)})."; }
        finally { _startupBusy = false; }
        await ScanStartupAsync();
    }

    private async void StartupRemove_Click(object sender, RoutedEventArgs e)
    {
        if (_startupBusy || sender is not FrameworkElement { Tag: StartupEntry item }) return;
        if (item.Machine && !RequireAdmin()) return;
        var r = ThgDialog.Show($"Remover \"{item.Name}\" da inicialização do Windows?\n\n{item.Command}\n\n" +
                                "O programa continua instalado, só deixa de abrir sozinho. " +
                                "Dá para desfazer em \"Restaurar removidos\".\n\n" +
                                "Se só quiser testar, prefira desligar o interruptor.",
                                "Inicialização", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;
        _startupBusy = true;
        try
        {
            var removed = await Task.Run(() => StartupManager.Remove(item));
            _settings.Mutate(() => _settings.StartupRemoved.Add(removed));
            _settings.Save();
            StartupResult.Text = $"{item.Name} removido da inicialização.";
        }
        catch (Exception ex) { StartupResult.Text = $"{item.Name}: não foi possível remover ({Err(ex)})."; }
        finally { _startupBusy = false; }
        await ScanStartupAsync();
    }

    private async void BtnStartupRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_startupBusy) return;
        var removed = _settings.StartupRemoved;
        if (removed.Count == 0) return;
        if (removed.Any(b => b.Machine) && !RequireAdmin()) return;
        string names = string.Join("\n", removed.Take(12).Select(b => $"  • {b.Name}"))
                       + (removed.Count > 12 ? $"\n  … e mais {removed.Count - 12}" : "");
        var r = ThgDialog.Show($"Devolver {removed.Count} programas à inicialização do Windows?\n\n{names}",
                                "Inicialização", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (r != MessageBoxResult.Yes) return;

        _startupBusy = true;
        BtnStartupRestore.IsEnabled = false;
        try
        {
            var snapshot = removed.ToList();
            var (okItems, failed) = await Task.Run(() =>
            {
                var ok = new List<StartupBackup>();
                var fail = new List<string>();
                foreach (var b in snapshot)
                {
                    try { StartupManager.Restore(b); ok.Add(b); }
                    catch (Exception ex) { fail.Add($"{b.Name} ({Err(ex)})"); }
                }
                return (ok, fail);
            });
            if (okItems.Count > 0) _settings.Mutate(() => { foreach (var b in okItems) removed.Remove(b); });
            _settings.Save();
            StartupResult.Text = failed.Count == 0 ? "Programas restaurados." : $"Não restaurados: {string.Join("; ", failed)}";
        }
        finally { _startupBusy = false; }
        await ScanStartupAsync();
    }
}
