using System.Windows;
using ThgOptimization.Core.Benchmark;

namespace ThgOptimization;

public sealed record ValidatorRowVm(string Metric, string Before, string After, string DeltaText, string DeltaTone);

/// <summary>Validador Rápido (Antes × Depois) na página Bench para comprovar mudanças reais do Modo Gamer.</summary>
public partial class MainWindow
{
    private void InitQuickValidator() => UpdateQuickValidatorView();

    private void UpdateQuickValidatorView()
    {
        if (ValStatus == null) return;
        var before = _settings.QuickValidationBefore;
        var after = _settings.QuickValidationAfter;

        BtnValClear.Visibility = before != null || after != null ? Visibility.Visible : Visibility.Collapsed;
        BtnValAfter.IsEnabled = before != null;

        if (before != null && after != null)
        {
            var cmp = QuickSystemValidator.Compare(before, after);
            ValStatus.Text = $"Medido: Antes às {before.Timestamp:HH:mm:ss} · Depois às {after.Timestamp:HH:mm:ss}";
            ValHeadline.Text = cmp.Headline;
            ValHeadline.Visibility = Visibility.Visible;
            ValSummary.Text = cmp.Summary;
            ValSummary.Visibility = Visibility.Visible;
            ValRows.ItemsSource = cmp.Rows.Select(r => new ValidatorRowVm(
                r.Metric,
                r.Before,
                r.After,
                r.DeltaText,
                r.Goodness > 0 ? "Good" : r.Goodness < 0 ? "Bad" : "Neutral")).ToList();
            ValRows.Visibility = Visibility.Visible;
            return;
        }

        ValHeadline.Visibility = Visibility.Collapsed;
        ValSummary.Visibility = Visibility.Collapsed;
        ValRows.Visibility = Visibility.Collapsed;
        ValRows.ItemsSource = null;

        if (before != null)
        {
            ValStatus.Text = $"Baseline \"Antes\" gravada às {before.Timestamp:HH:mm:ss} " +
                             $"(CPU {before.CpuResponseScore:N0} pts · Jitter p99 {before.SchedulerWakeP99Us:N0} µs · RAM {before.RamBandwidthGBs:0.0} GB/s · " +
                             $"Ajustes {before.TweaksActive}/{before.TweaksTotal}). Agora clique em 2. ATIVAR MODO GAMER e depois em 3. MEDIR DEPOIS E COMPARAR.";
        }
        else
        {
            ValStatus.Text = "Pronto. Passo 1: meça agora; Passo 2: ative o Modo Gamer em 1 clique; Passo 3: meça de novo para ver a diferença lado a lado.";
        }
    }

    private async Task<QuickValidationSnapshot> CaptureValidationSnapshotAsync(string label, CancellationToken ct)
    {
        int total = _tweaks.Count;
        int active = await Task.Run(() => _tweaks.Count(t => { try { return t.Read() == true; } catch { return false; } }), ct);
        int turbo = _checks.Count > 0 ? GamerAudit.Score(_checks).Total : 0;
        bool gmOn = _settings.AutoGameMode;
        return await Task.Run(() => QuickSystemValidator.Run(
            label,
            gmOn,
            active,
            total,
            turbo,
            msg => Dispatcher.BeginInvoke(() => ValStatus.Text = msg),
            ct), ct);
    }

    private async void BtnValBefore_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunButtonAsync(BtnValBefore, "validador", async () =>
    {
        ValHeadline.Visibility = ValSummary.Visibility = ValRows.Visibility = Visibility.Collapsed;
        ValStatus.Text = "Iniciando medição \"Antes\"…";
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var snap = await CaptureValidationSnapshotAsync("Antes", cts.Token);
        _settings.QuickValidationBefore = snap;
        _settings.QuickValidationAfter = null;
        _settings.Save();
        UpdateQuickValidatorView();
        Toast("Validador Rápido", "Linha de base \"Antes\" salva. Ative o Modo Gamer e clique em Medir Depois.", "");
    }, ex => ValStatus.Text = "Não foi possível medir: " + Err(ex));

    private async void BtnValAfter_Click(object sender, RoutedEventArgs e) =>
        await Infrastructure.UiGuard.RunButtonAsync(BtnValAfter, "validador", async () =>
    {
        if (_settings.QuickValidationBefore == null)
        {
            ValStatus.Text = "Faça primeiro o passo 1 (MEDIR ANTES).";
            return;
        }
        ValStatus.Text = "Iniciando medição \"Depois\"…";
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        var snap = await CaptureValidationSnapshotAsync("Depois", cts.Token);
        _settings.QuickValidationAfter = snap;
        _settings.Save();
        UpdateQuickValidatorView();
        if (_settings.QuickValidationBefore is { } b && _settings.QuickValidationAfter is { } a)
            Toast("Validador Rápido", QuickSystemValidator.Compare(b, a).Headline, "");
    }, ex => ValStatus.Text = "Não foi possível medir: " + Err(ex));

    private void BtnValClear_Click(object sender, RoutedEventArgs e)
    {
        _settings.QuickValidationBefore = null;
        _settings.QuickValidationAfter = null;
        _settings.Save();
        UpdateQuickValidatorView();
    }

    private void BtnValInGame_Click(object sender, RoutedEventArgs e) => LabCard?.BringIntoView();

    private void BtnGoValidator_Click(object sender, RoutedEventArgs e)
    {
        NavigateTo("PageBench");
        BenchScroll?.ScrollToTop();
        QuickValCard?.BringIntoView();
    }
}
