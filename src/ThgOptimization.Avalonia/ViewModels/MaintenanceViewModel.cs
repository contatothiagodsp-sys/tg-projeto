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
    internal string Key { get; init; } = "";
    public bool HasBadge => Badge.Length > 0;
    public bool BadgeAccent { get; }
    public bool BadgeOk { get; }
    public bool IsToggle { get; }
    public bool HasButton => !IsToggle && _act != null;

    [ObservableProperty] private string _actionText;
    [ObservableProperty] private bool _enabled = true;
    [ObservableProperty] private bool _on;

    internal void SyncOn(bool value)
    {
        _syncing = true;
        try { On = value; }
        finally { _syncing = false; }
    }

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
    private List<StartupEntry> _startupAll = new();
    private List<DriverRow> _driverAll = new();
    private List<InstallableApp> _appAll = new();
    private int _startupLoadVersion;
    private int _listLoadVersion;

    public MaintenanceViewModel(MaintenanceServices services) => _svc = services;

    public ObservableCollection<CardItem> Clean { get; } = new();
    public ObservableCollection<CardItem> Startup { get; } = new();
    public ObservableCollection<CardItem> Apps { get; } = new();

    [ObservableProperty] private bool _measuring;
    [ObservableProperty] private string _startupSearch = "";
    [ObservableProperty] private string _driverSearch = "";
    [ObservableProperty] private bool _showingDrivers;
    [ObservableProperty] private int _startupTotalCount;
    [ObservableProperty] private string _startupCountText = "0 itens";
    [ObservableProperty] private int _driverTotalCount;
    [ObservableProperty] private string _driverCountText = "0 drivers";

    partial void OnStartupSearchChanged(string value) => RenderStartup();
    partial void OnDriverSearchChanged(string value)
    {
        if (ShowingDrivers) RenderAppsList();
    }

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
        int version = Interlocked.Increment(ref _startupLoadVersion);
        try
        {
            var list = await Task.Run(_svc.Startup);
            if (version != Volatile.Read(ref _startupLoadVersion)) return;
            _startupAll = list;
            RenderStartup();
        }
        catch (Exception ex)
        {
            if (version != Volatile.Read(ref _startupLoadVersion)) return;
            _startupAll = new();
            RenderStartup();
            Infrastructure.AppLog.Warn("inicialização", ex);
            _svc.Toast("Inicialização", Infrastructure.FriendlyError.Of(ex));
        }
    }

    private static string StartupKey(StartupEntry entry) => $"{entry.Name}\u001f{entry.Command}\u001f{entry.Source}";

    private CardItem NewStartupCard(StartupEntry entry) =>
        new(entry.Name, entry.Command, entry.Source, "", toggled: entry.Enabled, toggle: async (_, on) =>
        {
            await Task.Run(() => _svc.SetStartup(entry, on));
            await LoadStartup(); // a lista relida mostra o estado real, inclusive se o Windows recusou
        })
        { Key = StartupKey(entry) };

    private static bool MatchesStartup(StartupEntry entry, string query) =>
        entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Command.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Source.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Detail.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static string CountText(int visible, int total, string singular, string plural)
    {
        if (visible == total) return total == 1 ? $"1 {singular}" : $"{total} {plural}";
        return $"{visible} de {total} {plural}";
    }

    private void RenderStartup()
    {
        string query = StartupSearch.Trim();
        var visible = query.Length == 0
            ? _startupAll
            : _startupAll.Where(e => MatchesStartup(e, query)).ToList();
        StartupTotalCount = _startupAll.Count;
        StartupCountText = CountText(visible.Count, StartupTotalCount, "item", "itens");

        var existing = new Dictionary<string, Queue<CardItem>>();
        foreach (var card in Startup)
        {
            if (!existing.TryGetValue(card.Key, out var queue))
                existing[card.Key] = queue = new Queue<CardItem>();
            queue.Enqueue(card);
        }
        var desired = new List<CardItem>(visible.Count);
        foreach (var entry in visible)
        {
            string key = StartupKey(entry);
            if (existing.TryGetValue(key, out var queue) && queue.Count > 0)
            {
                var card = queue.Dequeue();
                card.SyncOn(entry.Enabled);
                desired.Add(card);
            }
            else
            {
                desired.Add(NewStartupCard(entry));
            }
        }
        if (desired.SequenceEqual(Startup)) return;
        Startup.Clear();
        foreach (var card in desired) Startup.Add(card);
    }

    [RelayCommand]
    private async Task LoadApps()
    {
        int version = Interlocked.Increment(ref _listLoadVersion);
        try
        {
            var apps = await Task.Run(_svc.Apps);
            if (version != Volatile.Read(ref _listLoadVersion)) return;
            _appAll = apps;
            ShowingDrivers = false;
            RenderAppsList();
        }
        catch (Exception ex)
        {
            if (version != Volatile.Read(ref _listLoadVersion)) return;
            _appAll = new();
            Apps.Clear();
            Infrastructure.AppLog.Warn("apps", ex);
            _svc.Toast("Apps", Infrastructure.FriendlyError.Of(ex));
        }
    }

    private CardItem NewAppCard(InstallableApp app)
    {
        if (app.Installed) return new CardItem(app.Name, app.Description, "Instalado", "ok");
        var item = app;
        return new CardItem(app.Name, app.Description, "", "", "Instalar", async card =>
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
        });
    }

    [RelayCommand]
    private async Task LoadDrivers()
    {
        int version = Interlocked.Increment(ref _listLoadVersion);
        try
        {
            var rows = await Task.Run(_svc.Drivers);
            if (version != Volatile.Read(ref _listLoadVersion)) return;
            _driverAll = rows;
            ShowingDrivers = true;
            RenderAppsList();
        }
        catch (Exception ex)
        {
            if (version != Volatile.Read(ref _listLoadVersion)) return;
            _driverAll = new();
            Apps.Clear();
            DriverTotalCount = 0;
            DriverCountText = "0 drivers";
            Infrastructure.AppLog.Warn("drivers", ex);
            _svc.Toast("Drivers", Infrastructure.FriendlyError.Of(ex));
        }
    }

    private static bool MatchesDriver(DriverRow row, string query) =>
        row.Device.Contains(query, StringComparison.OrdinalIgnoreCase)
        || row.Vendor.Contains(query, StringComparison.OrdinalIgnoreCase)
        || row.Class.Contains(query, StringComparison.OrdinalIgnoreCase)
        || row.Version.Contains(query, StringComparison.OrdinalIgnoreCase)
        || row.Date.Contains(query, StringComparison.OrdinalIgnoreCase)
        || row.SignedText.Contains(query, StringComparison.OrdinalIgnoreCase);

    private void RenderAppsList()
    {
        Apps.Clear();
        if (ShowingDrivers)
        {
            string query = DriverSearch.Trim();
            var rows = query.Length == 0
                ? _driverAll
                : _driverAll.Where(d => MatchesDriver(d, query)).ToList();
            DriverTotalCount = _driverAll.Count;
            DriverCountText = CountText(rows.Count, DriverTotalCount, "driver", "drivers");
            foreach (var d in rows)
                Apps.Add(new CardItem($"{d.Device} ({d.Vendor})", $"{d.Class} · v{d.Version} · {d.Date}", d.SignedText, "accent"));
            return;
        }
        foreach (var app in _appAll) Apps.Add(NewAppCard(app));
    }
}
