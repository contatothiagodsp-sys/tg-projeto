using System.Diagnostics;
using System.Windows;

namespace ThgOptimization;

/// <summary>Aba FERRAMENTAS · Instalar apps: essenciais pós-formatação pelo winget.</summary>
public partial class MainWindow
{
    private List<InstallableApp>? _installApps;
    private bool _appsBusy, _appsStop, _appsInitBusy;

    private async void InitApps()
    {
        if (_appsBusy || _appsInitBusy) return;
        _appsInitBusy = true;
        try
        {
            bool first = _installApps == null;
            var list = _installApps ?? await Task.Run(AppInstaller.Catalog);
            if (_closed) return;
            if (first)
            {
                _installApps = list;
                AppsList.ItemsSource = list;
            }
            var (winget, names) = await Task.Run(() => (AppInstaller.WingetAvailable, AppInstaller.InstalledNames()));
            if (_closed) return;
            foreach (var a in list)
            {
                a.Installed = names.Any(n => string.Equals(n, a.DisplayPrefix, StringComparison.OrdinalIgnoreCase)
                                          || n.StartsWith(a.DisplayPrefix + " ", StringComparison.OrdinalIgnoreCase));
                if (first) a.Selected = a.PreSelect && !a.Installed;
                else if (a.Installed) a.Selected = false;
            }
            BtnAppsStore.Visibility = winget ? Visibility.Collapsed : Visibility.Visible;
            BtnAppsInstall.IsEnabled = winget;
            int installed = list.Count(a => a.Installed);
            AppsStatus.Text = winget
                ? $"{installed} de {list.Count} já instalados. Marque o que quer e clique em INSTALAR SELECIONADOS."
                : "O winget não foi encontrado. Em PC recém-formatado ele aparece depois que a Microsoft Store atualiza o " +
                  "\"Instalador de Aplicativo\": use o botão abaixo, espere atualizar e abra esta página de novo.";
        }
        finally { _appsInitBusy = false; }
    }

    private void BtnAppsAll_Click(object sender, RoutedEventArgs e)
    {
        if (_installApps == null || _appsBusy) return;
        foreach (var a in _installApps) a.Selected = !a.Installed;
    }

    private void BtnAppsNone_Click(object sender, RoutedEventArgs e)
    {
        if (_installApps == null || _appsBusy) return;
        foreach (var a in _installApps) a.Selected = false;
    }

    private void BtnAppsStore_Click(object sender, RoutedEventArgs e)
    {
        // Página do "Instalador de Aplicativo" (App Installer), que traz o winget.
        var res = Unelevated.OpenLauncherUri("ms-windows-store://pdp/?productid=9NBLGGH4NNS1");
        if (!res.Started) AppsStatus.Text = $"Não foi possível abrir a Microsoft Store: {res.Error}";
    }

    private async void BtnAppsInstall_Click(object sender, RoutedEventArgs e)
    {
        if (_installApps == null) return;
        if (_appsBusy) { _appsStop = true; BtnAppsInstall.IsEnabled = false; AppsStatus.Text = "Parando depois do app atual…"; return; }

        var sel = _installApps.Where(a => a.Selected && !a.Installed).ToList();
        if (sel.Count == 0) { AppsStatus.Text = "Nenhum app selecionado."; return; }
        if (sel.Any(a => a.WingetId == "RARLab.WinRAR") && sel.Any(a => a.WingetId == "7zip.7zip"))
        {
            var r = ThgDialog.Show("WinRAR e 7-Zip fazem a mesma coisa. Instalar os dois mesmo assim?", "Instalar apps",
                                    MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (r != MessageBoxResult.Yes) return;
        }

        _appsBusy = true; _appsStop = false;
        BtnAppsInstall.Content = "PARAR";
        foreach (var a in sel) a.Status = "Na fila.";
        int ok = 0, done = 0;
        var failed = new List<string>();
        AppsProgress.ScaleX = 0;

        foreach (var app in sel)
        {
            if (_appsStop) { app.Status = "Não instalado (parado)."; continue; }
            AppsStatus.Text = $"Instalando {app.Name} ({done + 1} de {sel.Count})… baixando do site oficial, pode levar alguns minutos.";
            app.Status = "Instalando…";
            try
            {
                var (success, msg) = await AppInstaller.InstallAsync(app, CancellationToken.None);
                app.Status = msg;
                if (success) { ok++; app.Selected = false; }
                else failed.Add(app.Name);
            }
            catch (Exception ex) { app.Status = $"Falhou: {Err(ex)}"; failed.Add(app.Name); }
            done++;
            AppsProgress.ScaleX = (double)done / sel.Count;
        }

        await Task.Run(() => AppInstaller.RefreshInstalled(_installApps));
        _appsBusy = false;
        BtnAppsInstall.Content = "INSTALAR SELECIONADOS";
        BtnAppsInstall.IsEnabled = true;
        AppsStatus.Text = $"{ok} de {sel.Count} instalados." +
                          (failed.Count > 0 ? $" Falharam: {string.Join(", ", failed)} (veja o motivo na lista)." : "") +
                          (_appsStop ? " Instalação interrompida." : "");
    }
}
