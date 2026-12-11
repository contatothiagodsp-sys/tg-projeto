using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ThgOptimization.ViewModels;

/// <summary>O que as abas Limpeza, Inicialização e Apps usam do sistema. Os testes trocam cada peça.</summary>
public sealed record MaintenanceServices(
    Func<List<CleanTarget>> CleanTargets,
    Func<CleanTarget, long> Measure,
    Func<CleanTarget, long> Clean,
    Func<List<StartupEntry>> Startup,
    Action<StartupEntry, bool> SetStartup,
    Func<List<InstallableApp>> Apps,
    Func<InstallableApp, CancellationToken, Task<(bool Ok, string Message)>> Install,
    Func<List<DriverRow>> Drivers,
    Action<string, string> Toast);

/// <summary>
/// Um cartão: título, linha de detalhe, etiqueta opcional e, à direita, um botão ou um interruptor. O que a ação faz
/// fica com quem criou o cartão; o cartão só desliga o controle enquanto ela roda.
/// </summary>
public sealed partial class CardItem : ObservableObject
{
    private readonly Func<CardItem, Task>? _act;
    private readonly Func<CardItem, bool, Task>? _toggle;
    private bool _syncing;

    internal CardItem(string title, string subtitle, string badge = "", string badgeTone = "",
                      string action = "", Func<CardItem, Task>? act = null, bool? toggled = null, Func<CardItem, bool, Task>? toggle = null)
    {
        Title = title;
        Subtitle = subtitle;
        Badge = badge;
        BadgeAccent = badgeTone == "accent";
        BadgeOk = badgeTone == "ok";
        _actionText = action;
        _act = act;
        _toggle = toggle;
        IsToggle = toggled != null;
        _syncing = true;
        _on = toggled == true;
        _syncing = false;
    }

    public string Title { get; }
    public string Subtitle { get; }
    public string Tip => $"{Title}\n{Subtitle}";
    public string Badge { get; }
    public bool HasBadge => Badge.Length > 0;
    public bool BadgeAccent { get; }
    public bool BadgeOk { get; }
    public bool IsToggle { get; }
    public bool HasButton => !IsToggle && _act != null;

    [ObservableProperty] private string _actionText;
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private bool _on;

    partial void OnOnChanged(bool value)
    {
        if (!_syncing && _toggle != null) _ = RunToggle(value);
    }

    private async Task RunToggle(bool value)
    {
        Enabled = false;
        try { await _toggle!(this, value); }
        finally { Enabled = true; }
    }

    [RelayCommand]
    private async Task Act()
    {
        if (_act == null) return;
        Enabled = false;
        await _act(this);
    }
}

/// <summary>
/// Limpeza (medir e limpar cada alvo), inicialização (ligar e desligar) e apps (instalar pelo winget, listar drivers) do
/// `Otimizar`. Sem Avalonia: roda nos testes.
/// </summary>
public sealed partial class MaintenanceViewModel : ObservableObject
{
    private readonly MaintenanceServices _svc;

    public MaintenanceViewModel(MaintenanceServices services) => _svc = services;

    public ObservableCollection<CardItem> Clean { get; } = new();
    public ObservableCollection<CardItem> Startup { get; } = new();
    public ObservableCollection<CardItem> Apps { get; } = new();

    [ObservableProperty] private bool _measuring;

    [RelayCommand]
    private async Task MeasureClean()
    {
        Measuring = true;
        Clean.Clear();
        try
        {
            var items = await Task.Run(() => _svc.CleanTargets().Select(t => (Target: t, Bytes: _svc.Measure(t))).ToList());
            foreach (var (t, bytes) in items)
            {
                var target = t;
                Clean.Add(new CardItem(t.Title, t.Detail, WindowsCleanup.Size(bytes), "accent", "Limpar", async card =>
                {
                    long freed = await Task.Run(() => _svc.Clean(target));
                    _svc.Toast("Limpeza", $"{target.Title}: {WindowsCleanup.Size(freed)} liberados.");
                    card.ActionText = "Limpo";
                }));
            }
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("limpeza", ex); _svc.Toast("Limpeza", Infrastructure.FriendlyError.Of(ex)); }
        finally { Measuring = false; }
    }

    [RelayCommand]
    public async Task LoadStartup()
    {
        Startup.Clear();
        try
        {
            var list = await Task.Run(_svc.Startup);
            foreach (var item in list.Take(40))
            {
                var entry = item;
                Startup.Add(new CardItem(entry.Name, entry.Command, entry.Source, "", toggled: entry.Enabled, toggle: async (_, on) =>
                {
                    await Task.Run(() => _svc.SetStartup(entry, on));
                    await LoadStartup(); // a lista relida mostra o estado real, inclusive se o Windows recusou
                }));
            }
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("inicialização", ex); _svc.Toast("Inicialização", Infrastructure.FriendlyError.Of(ex)); }
    }

    [RelayCommand]
    private async Task LoadApps()
    {
        Apps.Clear();
        try
        {
            var apps = await Task.Run(_svc.Apps);
            foreach (var app in apps)
            {
                var item = app;
                Apps.Add(app.Installed
                    ? new CardItem(app.Name, app.Description, "Instalado", "ok")
                    : new CardItem(app.Name, app.Description, "", "", "Instalar", async card =>
                    {
                        card.ActionText = "Instalando…";
                        try
                        {
                            var (ok, msg) = await _svc.Install(item, CancellationToken.None);
                            card.ActionText = ok ? "Instalado" : "Falhou";
                            if (!ok) card.Enabled = true;
                            _svc.Toast("Instalar App", msg);
                        }
                        catch (Exception ex)
                        {
                            Infrastructure.AppLog.Error("apps", ex);
                            card.ActionText = "Falhou";
                            card.Enabled = true;
                            _svc.Toast("Instalar App", Infrastructure.FriendlyError.Of(ex));
                        }
                    }));
            }
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("apps", ex); _svc.Toast("Apps", Infrastructure.FriendlyError.Of(ex)); }
    }

    [RelayCommand]
    private async Task LoadDrivers()
    {
        Apps.Clear();
        try
        {
            var rows = await Task.Run(_svc.Drivers);
            foreach (var d in rows.Take(40))
                Apps.Add(new CardItem($"{d.Device} ({d.Vendor})", $"{d.Class} · v{d.Version} · {d.Date}", d.SignedText, "accent"));
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("drivers", ex); _svc.Toast("Drivers", Infrastructure.FriendlyError.Of(ex)); }
    }
}
