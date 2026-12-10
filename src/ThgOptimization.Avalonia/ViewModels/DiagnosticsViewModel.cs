using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThgOptimization.Core.Benchmark;
using ThgOptimization.Core.Diagnostics;
using ThgOptimization.Core.Intelligence;

namespace ThgOptimization.ViewModels;

/// <summary>O que a aba Diagnóstico usa do sistema. Os testes trocam cada peça.</summary>
public sealed record DiagnosticsServices(
    Func<IReadOnlyList<PcChange>, CrashReport> Crash,
    Func<QuickValidationSnapshot> Validate,
    Func<string?> CurrentDriver,
    Func<IEnumerable<ActionRecord>> Journal,
    Func<string> SystemReport,
    Func<string, CancellationToken, Task<string>> Bundle,
    Action<string> Open);

/// <summary>
/// Aba Diagnóstico: "Por que meu PC travou?", verificação depois de atualizar o driver de vídeo, relatório do sistema em HTML
/// e pacote de diagnóstico (ZIP) para mandar ao suporte.
/// </summary>
public partial class DiagnosticsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly DiagnosticsServices _svc;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Idle))] private bool _busy;
    [ObservableProperty] private string _crashText = "Clique em Analisar para ler os últimos 30 dias do registro do Windows.";
    [ObservableProperty] private string _driverStatusText = "";
    [ObservableProperty] private string _driverResultText = "";
    [ObservableProperty] private string _reportText = "";
    [ObservableProperty] private string _bundleDescription = "";
    [ObservableProperty] private string _bundleText = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasLastFile))] private string? _lastFile;

    public bool Idle => !Busy;
    public bool HasLastFile => LastFile != null;

    public DiagnosticsViewModel(AppSettings settings, Action save, DiagnosticsServices services)
    {
        _settings = settings;
        _save = save;
        _svc = services;
        RefreshDriverStatus();
    }

    public void RefreshDriverStatus()
    {
        string? current = SafeDriver();
        var (driver, snap) = _settings.Read(s => (s.DriverBaseline, s.DriverBaselineSnapshot));
        DriverStatusText = DriverCheck.Status(driver, current, snap);
    }

    /// <summary>A versão nova do driver chegou: a tela inicial pode avisar.</summary>
    public bool DriverChanged => DriverCheck.Changed(_settings.Read(s => s.DriverBaseline), SafeDriver());

    private string? SafeDriver()
    {
        try { return _svc.CurrentDriver(); }
        catch (Exception ex) { Infrastructure.AppLog.Debug("diagnóstico", ex); return null; }
    }

    private async Task RunBusy(Func<Task> work)
    {
        if (Busy) return;
        Busy = true;
        try { await work(); }
        finally { Busy = false; }
    }

    [RelayCommand]
    private Task AnalyzeCrashes() => RunBusy(async () =>
    {
        CrashText = "Lendo o registro de eventos e os minidumps…";
        var sessions = _settings.CopyList(s => s.GameSessions);
        var changes = DriverCheck.KnownChanges(sessions, SafeJournal());
        var report = await Task.Run(() => _svc.Crash(changes));
        CrashText = report.Text;
    });

    private IReadOnlyList<ActionRecord> SafeJournal()
    {
        try { return _svc.Journal().ToList(); }
        catch (Exception ex) { Infrastructure.AppLog.Debug("diagnóstico", ex); return Array.Empty<ActionRecord>(); }
    }

    [RelayCommand]
    private Task MeasureDriver() => RunBusy(async () =>
    {
        DriverResultText = "Medindo CPU, agendador e memória (cerca de 6 s)…";
        try
        {
            string? current = SafeDriver();
            var (oldDriver, baseline) = _settings.Read(s => (s.DriverBaseline, s.DriverBaselineSnapshot));
            var now = await Task.Run(_svc.Validate);
            bool changed = DriverCheck.Changed(oldDriver, current);
            var games = changed ? DriverCheck.GameDeltas(_settings.CopyList(s => s.GameSessions), oldDriver, current) : Array.Empty<UpdateRegression.Finding>();
            // Mesma versão: compara com a referência e não a troca. Driver novo (ou sem referência): a medição nova vira a referência.
            DriverResultText = DriverCheck.Report(baseline, now, games);
            if (baseline == null || changed || string.IsNullOrEmpty(oldDriver))
            {
                _settings.Mutate(() => { _settings.DriverBaseline = current; _settings.DriverBaselineSnapshot = now; });
                _save();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            DriverResultText = "Falhou: " + Infrastructure.FriendlyError.Of(ex);
        }
        RefreshDriverStatus();
    });

    [RelayCommand]
    private Task SaveReport() => RunBusy(async () =>
    {
        ReportText = "Gerando o relatório…";
        try
        {
            LastFile = await Task.Run(_svc.SystemReport);
            ReportText = $"Relatório salvo em {LastFile}. Números de série ficam de fora.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReportText = "Não consegui salvar: " + ex.Message;
        }
    });

    [RelayCommand]
    private Task BuildBundle() => RunBusy(async () =>
    {
        BundleText = "Juntando sistema, sensores, drivers, eventos e registros…";
        try
        {
            LastFile = await _svc.Bundle(BundleDescription.Trim(), CancellationToken.None);
            BundleText = $"Pacote salvo em {LastFile}. Nome de usuário e do PC foram trocados por marcadores. Confira antes de enviar.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            BundleText = "Não consegui montar o pacote: " + ex.Message;
        }
    });

    [RelayCommand]
    private void OpenLast()
    {
        if (LastFile != null) _svc.Open(LastFile);
    }
}
