using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LibreHardwareMonitor.Hardware;
using ThgOptimization.Services;

namespace ThgOptimization.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly AppSessionContext _ctx;

    [ObservableProperty] private string _currentArea = "Dash";
    [ObservableProperty] private string _topAreaTitle = "Início · Visão geral";
    [ObservableProperty] private string _sideStatusText = "Lendo sensores…";
    [ObservableProperty] private string _versionText = $"v{AppUpdater.Current}";
    [ObservableProperty] private bool _boostActive;
    [ObservableProperty] private string _boostPillText = "GAME BOOST OFF";

    public MainViewModel(AppSessionContext ctx)
    {
        _ctx = ctx;
        _boostActive = ctx.BoostActive;
        _boostPillText = _boostActive ? "GAME BOOST ATIVO" : "GAME BOOST OFF";
    }

    public void RefreshBoostState()
    {
        BoostActive = _ctx.BoostActive;
        BoostPillText = BoostActive ? "GAME BOOST ATIVO" : "GAME BOOST OFF";
    }

    public void UpdateTelemetrySummary(float? cpuTemp, float? cpuLoad, float? gpuTemp, float? gpuLoad)
    {
        SideStatusText =
            $"CPU {cpuTemp?.ToString("0") ?? "—"}°C · {cpuLoad?.ToString("0") ?? "—"}%\n" +
            $"GPU {gpuTemp?.ToString("0") ?? "—"}°C · {gpuLoad?.ToString("0") ?? "—"}%";
    }
}

public partial class HardwareViewModel : ObservableObject
{
    private readonly AppSessionContext _ctx;
    private int _lastSourceCount = -1;
    private string _appliedFilter = "";
    private SensorType? _appliedCategory;

    [ObservableProperty] private string _searchText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAll), nameof(IsTemp), nameof(IsClock), nameof(IsLoad), nameof(IsPower), nameof(IsFan))]
    private SensorType? _selectedCategory;

    public bool IsAll => SelectedCategory == null;
    public bool IsTemp => SelectedCategory == SensorType.Temperature;
    public bool IsClock => SelectedCategory == SensorType.Clock;
    public bool IsLoad => SelectedCategory == SensorType.Load;
    public bool IsPower => SelectedCategory == SensorType.Power;
    public bool IsFan => SelectedCategory == SensorType.Fan;
    [ObservableProperty] private int _totalSensorsCount;
    [ObservableProperty] private string _sensorCountText = "0 sensores visíveis";
    [ObservableProperty] private string _fanCurveText = "30:25, 50:40, 65:60, 75:80, 85:100";
    [ObservableProperty] private double? _liveFanTempC;

    public ObservableCollection<SensorRow> FilteredSensors { get; } = new();

    public HardwareViewModel(AppSessionContext ctx)
    {
        _ctx = ctx;
    }

    partial void OnSearchTextChanged(string value) => SyncSensors(force: true);
    partial void OnSelectedCategoryChanged(SensorType? value) => SyncSensors(force: true);

    public void SyncSensors(bool force = false)
    {
        var all = _ctx.Monitor.Rows;
        string filter = SearchText.Trim();
        if (!force && all.Count == _lastSourceCount && filter == _appliedFilter && SelectedCategory == _appliedCategory)
        {
            LiveFanTempC = _ctx.Monitor.CpuTemperature;
            return;
        }

        _lastSourceCount = all.Count;
        _appliedFilter = filter;
        _appliedCategory = SelectedCategory;

        FilteredSensors.Clear();
        for (int i = 0; i < all.Count; i++)
        {
            var r = all[i];
            if (SelectedCategory != null && r.Type != SelectedCategory) continue;
            if (filter.Length > 0
                && !r.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                && !r.Hardware.Contains(filter, StringComparison.OrdinalIgnoreCase))
                continue;
            FilteredSensors.Add(r);
        }
        TotalSensorsCount = FilteredSensors.Count;
        SensorCountText = FilteredSensors.Count == 1 ? "1 sensor visível" : $"{FilteredSensors.Count} sensores visíveis";
        LiveFanTempC = _ctx.Monitor.CpuTemperature;
    }

    [RelayCommand]
    private void SelectCategory(string? category)
    {
        SelectedCategory = category switch
        {
            "Temperature" => SensorType.Temperature,
            "Clock" => SensorType.Clock,
            "Load" => SensorType.Load,
            "Power" => SensorType.Power,
            "Fan" => SensorType.Fan,
            _ => null,
        };
    }
}
