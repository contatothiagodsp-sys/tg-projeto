using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThgOptimization.Core.Performance;

namespace ThgOptimization.ViewModels;

/// <summary>O que a lista de ajustes usa de fora. Os testes passam ajustes falsos e um "salvar" que não grava.</summary>
public sealed record TweaksServices(
    Func<IReadOnlyList<Tweak>> Tweaks,
    AppSettings Settings,
    Action Save,
    Func<string, string, string, string, Task<bool>> Confirm,
    Action<string, string> Toast,
    Func<TweakEligibilityContext>? Context = null,
    Func<Task>? EnsureCatalogAsync = null,
    Func<bool>? CatalogReady = null);

/// <summary>Um cartão da lista. Mexer no interruptor aplica ou desfaz o ajuste pelo ViewModel.</summary>
public sealed partial class TweakRow : ObservableObject
{
    private readonly TweaksViewModel _owner;
    private bool _syncing;

    internal TweakRow(Tweak tweak, TweaksViewModel owner)
    {
        Tweak = tweak;
        _owner = owner;
    }

    internal Tweak Tweak { get; }
    public string Title => Tweak.Title;
    public string ShortDescription => !string.IsNullOrWhiteSpace(Tweak.Effect) ? Tweak.Effect : Tweak.Description;
    public string Tip => $"{Tweak.Description}{(string.IsNullOrWhiteSpace(Tweak.Effect) ? "" : $"\n\nEfeito: {Tweak.Effect}")}";
    public bool HighImpact => Tweak.Impact == TweakImpact.High;
    public bool Situational => Tweak.Impact == TweakImpact.Situational;
    public bool MediumImpact => Tweak.Impact is not (TweakImpact.High or TweakImpact.Situational);
    public bool NeedsRestart => Tweak.NeedsRestart;
    public bool Advanced => Tweak.Safety == TweakSafety.Advanced;
    internal bool Recommended => TweakEligibility.IsRecommendedForDisplay(Tweak, _owner.EligibilityContext);
    public bool HasPendingBackup => _owner.HasPendingBackup(Tweak.Id);

    /// <summary>Estado lido do Windows: null = ainda não lido ou não deu para ler.</summary>
    [ObservableProperty] private bool? _state;
    [ObservableProperty] private bool _isOn;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanToggle))]
    private bool _busy;

    public bool CanToggle => !Busy && _owner.CatalogReady;
    internal void NotifyCanToggle() => OnPropertyChanged(nameof(CanToggle));

    partial void OnIsOnChanged(bool value)
    {
        if (!_syncing) _ = _owner.ToggleAsync(this, value);
    }

    /// <summary>Atualiza o cartão com o que foi lido, sem disparar a aplicação.</summary>
    internal void SetState(bool? state)
    {
        _syncing = true;
        try
        {
            State = state;
            IsOn = state == true;
        }
        finally { _syncing = false; }
        OnPropertyChanged(nameof(HasPendingBackup));
    }
}

/// <summary>
/// Ajustes do Windows (`Otimizar › Ajustes`): estado de cada um lido em segundo plano (ler pode rodar bcdedit/powercfg),
/// filtro por categoria e busca só sobre o que já foi lido, aplicar os recomendados e restaurar. Sem Avalonia: roda nos testes.
/// </summary>
public sealed partial class TweaksViewModel : ObservableObject
{
    private readonly TweaksServices _svc;
    private readonly List<TweakRow> _all;
    private TweakEligibilityContext _context = TweakEligibilityContext.Unknown;
    private bool _statesKnown, _readRunning, _rereadPending;
    private int _catalogVersion;

    internal TweakEligibilityContext EligibilityContext => _context;
    internal RecoveryResult? LastRestoreResult { get; private set; }

    internal bool HasPendingBackup(string tweakId) =>
        _svc.Settings.Read(s => s.TweakBackup.Keys.Any(k =>
            RecoveryCenter.GroupOf(k) == RecoveryCenter.Windows && WindowsTweaks.BackupMatchesTweak(k, tweakId)));

    public TweaksViewModel(TweaksServices services)
    {
        _svc = services;
        _all = services.Tweaks().Select(t => new TweakRow(t, this)).ToList();
        _catalogReady = services.CatalogReady?.Invoke() ?? true;
        Render();
    }

    public ObservableCollection<TweakRow> Visible { get; } = new();

    /// <summary>rec | all | on | adv.</summary>
    [ObservableProperty] private string _filter = "rec";
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private int _visibleCount;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartActions))]
    private bool _working;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanStartActions))]
    private bool _catalogReady = true;

    public bool IsEmpty => VisibleCount == 0;
    public bool CanStartActions => CatalogReady && !Working;

    private bool CanRunCatalogAction() => CanStartActions;

    partial void OnFilterChanged(string value) => Render();
    partial void OnSearchChanged(string value) => Render();

    partial void OnCatalogReadyChanged(bool value)
    {
        foreach (var row in _all) row.NotifyCanToggle();
        ApplyRecommendedCommand.NotifyCanExecuteChanged();
        RestoreAllCommand.NotifyCanExecuteChanged();
    }

    partial void OnWorkingChanged(bool value)
    {
        ApplyRecommendedCommand.NotifyCanExecuteChanged();
        RestoreAllCommand.NotifyCanExecuteChanged();
    }

    private static bool? ReadState(Tweak tw)
    {
        try { return tw.Read(); }
        catch (Exception ex) { Infrastructure.AppLog.Debug("tweaks", ex); return null; }
    }

    /// <summary>Relê todos os estados fora da janela. Pedido durante uma leitura: lê de novo quando ela acabar.</summary>
    public async Task RefreshAsync()
    {
        if (_readRunning) { _rereadPending = true; return; }
        _readRunning = true;
        try
        {
            if (!CatalogReady)
            {
                if (_svc.EnsureCatalogAsync != null) await _svc.EnsureCatalogAsync();
                bool ready = _svc.CatalogReady?.Invoke() ?? (_svc.EnsureCatalogAsync == null);
                if (!ready) return;
                RebuildRowsFromCatalog();
                CatalogReady = true;
                Render();
            }
            do
            {
                _rereadPending = false;
                int version = Volatile.Read(ref _catalogVersion);
                var tweaks = _all.Select(r => r.Tweak).ToList();
                var (ctx, states) = await Task.Run(() =>
                {
                    var c = _svc.Context?.Invoke() ?? TweakEligibilityContext.Unknown;
                    return (c, tweaks.Select(ReadState).ToList());
                });
                if (version != Volatile.Read(ref _catalogVersion))
                {
                    _rereadPending = true;
                    continue;
                }
                _context = ctx;
                for (int i = 0; i < _all.Count && i < states.Count; i++) _all[i].SetState(states[i]);
                _statesKnown = true;
                Render();
            } while (_rereadPending);
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("tweaks", ex); }
        finally { _readRunning = false; }
    }

    /// <summary>Troca as linhas pelo catálogo atual (hotplug) e relê os estados sem reutilizar linhas antigas.</summary>
    internal void ReloadCatalog()
    {
        RebuildRowsFromCatalog();
        CatalogReady = true;
        Render();
    }

    private void RebuildRowsFromCatalog()
    {
        Interlocked.Increment(ref _catalogVersion);
        _all.Clear();
        _all.AddRange(_svc.Tweaks().Select(t => new TweakRow(t, this)));
        _statesKnown = false;
    }

    /// <summary>Só filtra o que já foi lido: nunca toca no Windows.</summary>
    private void Render()
    {
        int applied = _all.Count(r => r.State == true);
        int partial = _all.Count(r => r.State != true && r.HasPendingBackup);
        int recPending = _all.Count(r => r.State != true && r.Recommended);
        string partialNote = partial > 0 ? $" · {partial} parcial(is) com backup" : "";
        Summary = !CatalogReady
            ? "Carregando o catálogo de ajustes…"
            : _statesKnown
                ? $"{applied} ativo(s) de {_all.Count}{partialNote} · {recPending} recomendado(s) disponível(is) · passe o mouse para detalhes"
                : $"Lendo o estado dos {_all.Count} ajustes…";

        string q = Search ?? "";
        var rows = _all.Where(r =>
        {
            var tw = r.Tweak;
            if (!string.IsNullOrWhiteSpace(q)
                && !tw.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !tw.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
                && !tw.Effect.Contains(q, StringComparison.OrdinalIgnoreCase))
                return false;
            return Filter switch
            {
                "rec" => r.Recommended,
                "on" => r.State == true || r.HasPendingBackup,
                "adv" => !r.Recommended,
                _ => true,
            };
        }).ToList();

        if (!rows.SequenceEqual(Visible))
        {
            Visible.Clear();
            foreach (var r in rows) Visible.Add(r);
        }
        VisibleCount = Visible.Count;
    }

    internal async Task ToggleAsync(TweakRow row, bool on)
    {
        if (!CatalogReady) { row.SetState(row.State); return; }
        row.Busy = true;
        try
        {
            bool? after = await Task.Run(() =>
            {
                if (on) row.Tweak.Write(true, _svc.Settings);
                else row.Tweak.Restore(_svc.Settings);
                _svc.Save();
                return ReadState(row.Tweak); // só este ajuste é relido
            });
            row.SetState(after);
        }
        catch (Exception ex)
        {
            _svc.Toast("Ajuste", ex.Message);
            row.SetState(row.State);
        }
        finally
        {
            row.Busy = false;
            Render();
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunCatalogAction))]
    private async Task ApplyRecommended()
    {
        if (!CatalogReady) return;
        Working = true;
        try
        {
            var all = _all.Select(r => r.Tweak).ToList();
            // Entra só o que é elegível pela regra única e está comprovadamente desligado: estado desconhecido não é aplicado às cegas.
            var (ctx, candidates) = await Task.Run(() =>
            {
                var c = _svc.Context?.Invoke() ?? TweakEligibilityContext.Unknown;
                if (!c.IsCpuKnown) return (c, new List<Tweak>());
                var list = all.Where(tw =>
                    TweakEligibility.Evaluate(tw, c, TweakEligibilityMode.Recommended).Eligible
                    && ReadState(tw) == false).ToList();
                return (c, list);
            });
            _context = ctx;
            if (!ctx.IsCpuKnown)
            {
                _svc.Toast("Ajustes", "Aguardando leitura do processador para selecionar ajustes recomendados com segurança.");
                return;
            }
            if (candidates.Count == 0)
            {
                _svc.Toast("Ajustes", "Todos os ajustes recomendados já estão aplicados.");
                return;
            }
            if (!await _svc.Confirm("Aplicar ajustes recomendados?",
                    $"Aplicar {candidates.Count} ajuste(s) seguro(s) com backup automático para restaurar quando quiser?", "Aplicar agora", "Cancelar"))
                return;

            var failed = await Task.Run(() =>
            {
                var errors = new List<string>();
                foreach (var tw in candidates)
                    try { tw.Write(true, _svc.Settings); }
                    catch (Exception ex) { Infrastructure.AppLog.Warn("tweaks", ex); errors.Add(tw.Title); }
                _svc.Save();
                return errors;
            });
            int ok = candidates.Count - failed.Count;
            _svc.Toast("Ajustes aplicados", failed.Count == 0
                ? $"{ok} melhoria(s) aplicada(s) com backup salvo."
                : $"{ok} de {candidates.Count} aplicada(s). Não foi possível: {string.Join(", ", failed)}.");
            await RefreshAsync();
        }
        finally { Working = false; }
    }

    [RelayCommand(CanExecute = nameof(CanRunCatalogAction))]
    private async Task RestoreAll()
    {
        if (!CatalogReady) return;
        if (!await _svc.Confirm("Restaurar padrões originais?",
                "Desfazer os ajustes salvos no backup e voltar o Windows ao estado anterior?", "Restaurar", "Cancelar"))
            return;
        Working = true;
        try
        {
            var all = _all.Select(r => r.Tweak).ToList();
            var (result, extraFailed) = await Task.Run(() =>
            {
                var beforeBackupKeys = _svc.Settings.Read(s => s.TweakBackup.Keys.ToHashSet(StringComparer.Ordinal));
                var r = RecoveryCenter.RestoreGroup(RecoveryCenter.Windows, _svc.Settings, all);
                var errors = new List<string>();
                foreach (var tw in Enumerable.Reverse(all))
                {
                    if (tw.VerifyRestoredKeys != null) continue;
                    if (beforeBackupKeys.Any(k => WindowsTweaks.BackupMatchesTweak(k, tw.Id))) continue;
                    try
                    {
                        if (ReadState(tw) == true)
                        {
                            tw.Restore(_svc.Settings);
                            if (ReadState(tw) == true) errors.Add(tw.Title);
                        }
                    }
                    catch (Exception ex) { Infrastructure.AppLog.Warn("tweaks", ex); errors.Add(tw.Title); }
                }
                _svc.Save();
                return (r, errors);
            });
            LastRestoreResult = result;
            var allFailed = result.Failures.Concat(extraFailed).ToList();
            _svc.Toast("Ajustes restaurados", result.AllRestored && allFailed.Count == 0
                ? "Os ajustes revertíveis voltaram ao padrão."
                : WindowsTweaks.DescribeRestoreFailure(allFailed)
                  + (result.PendingCount > 0 ? $" ({result.PendingCount} pendência(s) restante(s).)" : ""));
            await RefreshAsync();
        }
        finally { Working = false; }
    }

    [RelayCommand]
    private Task Reload() => RefreshAsync();

    [RelayCommand]
    private void SetFilter(string mode) => Filter = mode;
}
