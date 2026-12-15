using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThgOptimization.Core.Diagnostics;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.ViewModels;

/// <summary>O que a seção Configurações › Autoteste usa de fora. Os testes trocam tudo por falsos.</summary>
public sealed record SelfTestUiServices(
    Func<SelfTestReport> RunRead,
    Func<SelfTestReport> RunRoundTrip,
    Func<string> ReportFolder,
    Func<string, string?> OpenFolder,
    Func<string, string, string, string?, Task<bool>> Confirm);

/// <summary>Uma verificação pronta para a lista da tela.</summary>
public sealed record SelfTestCheckRow(
    string Id,
    string Area,
    string Title,
    SelfTestStatus Status,
    string Result,
    string Detail,
    long DurationMs)
{
    public string DurationText => $"{DurationMs} ms";
    public bool IsOk => Status == SelfTestStatus.Ok;
    public bool IsFailed => Status == SelfTestStatus.Failed;
    public bool IsUnavailable => Status == SelfTestStatus.Unavailable;
    public bool IsSkipped => Status == SelfTestStatus.Skipped;

    public static SelfTestCheckRow From(SelfTestCheck check) =>
        new(check.Id, check.Area, check.Title, check.Status, check.Result, check.Detail, check.DurationMs);
}

/// <summary>
/// Configurações › Autoteste: roda o SelfTest do Core (leitura por padrão e ida e volta só com confirmação explícita),
/// mostra progresso e resumo, guarda autoteste.json/autoteste.txt na pasta do app e abre essa pasta. Sem Avalonia: roda nos testes.
/// </summary>
public sealed partial class SelfTestViewModel : ObservableObject
{
    private readonly SelfTestUiServices _svc;

    public SelfTestViewModel(SelfTestUiServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _svc = services;
    }

    public ObservableCollection<SelfTestCheckRow> Checks { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRun))]
    private bool _isRunning;

    [ObservableProperty] private double _progressPercent;
    [ObservableProperty] private string _progressText = "O modo leitura não altera nada no PC. Escolha uma opção para começar.";
    [ObservableProperty] private string _summaryText = "Nenhum autoteste executado ainda.";
    [ObservableProperty] private string _resultText = "";
    [ObservableProperty] private string _savedText = "";

    public bool CanRun => !IsRunning;

    [RelayCommand]
    private Task RunRead() => RunAsync(roundTrip: false);

    [RelayCommand]
    private Task RunRoundTrip() => RunAsync(roundTrip: true);

    private async Task RunAsync(bool roundTrip)
    {
        if (IsRunning) return;
        if (roundTrip)
        {
            bool confirmed;
            try
            {
                confirmed = await _svc.Confirm(
                    "Autoteste: ida e volta",
                    "O modo ida e volta aplica e desfaz apenas os ajustes sem reinício e com segurança Safe, relendo o valor original. " +
                    "Para na primeira divergência e deixa a pendência na Central de Restauração. Os demais ajustes ficam de fora. Deseja continuar?",
                    "Executar ida e volta",
                    "Cancelar");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ProgressText = "Não foi possível pedir a confirmação: " + FriendlyError.Of(ex);
                return;
            }
            if (!confirmed)
            {
                ProgressText = "Ida e volta cancelada: nada foi alterado.";
                return;
            }
        }

        IsRunning = true;
        ProgressPercent = 0;
        ProgressText = roundTrip ? "Executando o autoteste (modo ida e volta)…" : "Executando o autoteste (modo leitura)…";
        Checks.Clear();
        SummaryText = "";
        ResultText = "";
        SavedText = "";
        try
        {
            SelfTestReport report = await Task.Run(() => roundTrip ? _svc.RunRoundTrip() : _svc.RunRead());
            ApplyReport(report);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ProgressPercent = 0;
            ProgressText = "O autoteste não pôde ser executado: " + FriendlyError.Of(ex);
            SummaryText = "Nenhum resultado disponível.";
            ResultText = "";
        }
        finally
        {
            IsRunning = false;
        }
    }

    private void ApplyReport(SelfTestReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        Checks.Clear();
        foreach (SelfTestCheck check in report.Checks)
            Checks.Add(SelfTestCheckRow.From(check));
        ProgressPercent = 100;
        ProgressText = "Autoteste concluído.";
        SummaryText = $"{report.ModeTitle}: {report.Total} verificações · {report.OkCount} ok · {report.FailedCount} falhou · " +
                      $"{report.UnavailableCount} indisponível · {report.SkippedCount} ignorado";
        ResultText = report.Passed ? "Resultado: sem falhas." : $"Resultado: {report.FailedCount} falha(s).";
        try
        {
            string folder = _svc.ReportFolder();
            report.SaveJson(Path.Combine(folder, SelfTestReport.FileName));
            report.SaveText(Path.Combine(folder, SelfTestReport.TextFileName));
            SavedText = $"Salvo na pasta do app: {SelfTestReport.FileName} e {SelfTestReport.TextFileName}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SavedText = "Não foi possível gravar o arquivo do autoteste na pasta do app.";
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        try
        {
            string folder = _svc.ReportFolder();
            string? error = _svc.OpenFolder(folder);
            if (!string.IsNullOrWhiteSpace(error)) SavedText = error;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SavedText = "Não foi possível abrir a pasta do app.";
        }
    }
}
