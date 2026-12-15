using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ThgOptimization.ViewModels;

/// <summary>O que uma auditoria (TURBO ou SHIELD) usa de fora. Os testes passam verificações falsas e um "salvar" que não grava.</summary>
public sealed record AuditServices(
    Func<List<GamerCheck>> Run,
    AppSettings Settings,
    Action Save,
    Func<string, string, string, string, Task<bool>> Confirm,
    Action<string, string> Toast,
    Func<CancellationToken, List<GamerCheck>>? RunCancellable = null,
    TimeSpan? Budget = null);

/// <summary>Uma linha da auditoria. O botão de correção aplica só este item.</summary>
public sealed partial class CheckRow : ObservableObject
{
    private readonly AuditViewModel _owner;

    internal CheckRow(GamerCheck check, AuditViewModel owner, bool canFix)
    {
        Check = check;
        _owner = owner;
        HasFix = canFix && (check.AutoFix != null || check.ConfirmAutoFix != null) && check.IsProblem;
        FixText = string.IsNullOrEmpty(check.FixLabel) ? "Corrigir" : check.FixLabel;
    }

    internal GamerCheck Check { get; }
    public string Title => Check.Title;
    public string Text => string.IsNullOrWhiteSpace(Check.Advice) ? Check.Found : $"{Check.Found} — {Check.Advice}";
    public string Tip => $"{Check.Found}\n\n{Check.Advice}";
    public string LevelLabel => Check.Level switch { CheckLevel.Ok => "OK", CheckLevel.Warn => "Atenção", CheckLevel.Bad => "Crítico", _ => "Info" };
    public bool IsOk => Check.Level == CheckLevel.Ok;
    public bool IsWarn => Check.Level == CheckLevel.Warn;
    public bool IsBad => Check.Level == CheckLevel.Bad;
    public bool HasFix { get; }

    [ObservableProperty] private string _fixText;
    [ObservableProperty] private bool _fixEnabled = true;

    [RelayCommand]
    private Task Fix() => _owner.FixOneAsync(this);
}

/// <summary>
/// Auditoria com nota (`Otimizar › TURBO` e `Otimizar › SHIELD`): roda em segundo plano, ordena pendências primeiro,
/// corrige um item ou todos os seguros (só no TURBO). Sem Avalonia: roda nos testes.
/// </summary>
public sealed partial class AuditViewModel : ObservableObject
{
    private readonly AuditServices _svc;
    private readonly string _name;
    private readonly bool _security;
    private readonly TimeSpan _budget;
    private List<GamerCheck> _last = new();
    private Task<List<GamerCheck>>? _inFlight;
    private int _generation;
    private static readonly TimeSpan TimeoutGrace = TimeSpan.FromMilliseconds(100);

    /// <param name="name">TURBO ou SHIELD, como aparece na nota.</param>
    /// <param name="security">Pesos de segurança na nota (SHIELD).</param>
    /// <param name="canFix">Mostra correções por item e o "aplicar seguros".</param>
    public AuditViewModel(AuditServices services, string name, string idleTitle, string runningText, bool security, bool canFix)
    {
        _svc = services;
        _name = name;
        _security = security;
        CanFix = canFix;
        _runningText = runningText;
        _budget = services.Budget is { } budget && budget > TimeSpan.Zero ? budget : Infrastructure.Wmi.DefaultTimeout;
        Score = idleTitle;
    }

    private readonly string _runningText;
    public bool CanFix { get; }
    public ObservableCollection<CheckRow> Rows { get; } = new();
    internal AuditBatchResult? LastBatchResult { get; private set; }

    [ObservableProperty] private string _score;
    [ObservableProperty] private bool _running;
    [ObservableProperty] private bool _onlyIssues = true;
    [ObservableProperty] private bool _isIncomplete;

    public bool HasResult => _last.Count > 0;

    partial void OnOnlyIssuesChanged(bool value) => Render();

    [RelayCommand]
    private void ShowIssues(string? onlyIssues) => OnlyIssues = onlyIssues != "all";

    [RelayCommand]
    public async Task Run()
    {
        if (Running) return;
        if (Volatile.Read(ref _inFlight) is { IsCompleted: false })
        {
            Score = $"A auditoria {_name} ainda está concluindo a coleta anterior. Aguarde alguns instantes e rode de novo.";
            return;
        }

        int generation = ++_generation;
        Running = true;
        IsIncomplete = false;
        Score = _runningText;
        var cts = new CancellationTokenSource();
        Task<List<GamerCheck>> task;
        using (Infrastructure.Wmi.UseBudget(_budget, cts.Token))
        {
            task = Task.Run(() => _svc.RunCancellable is { } cancellable ? cancellable(cts.Token) : _svc.Run(), cts.Token);
        }
        Volatile.Write(ref _inFlight, task);
        _ = task.ContinueWith(t =>
        {
            _ = t.Exception;
            if (ReferenceEquals(Volatile.Read(ref _inFlight), t)) Volatile.Write(ref _inFlight, null);
            cts.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        try
        {
            using var delayCts = new CancellationTokenSource();
            var finished = await Task.WhenAny(task, Task.Delay(_budget, delayCts.Token)).ConfigureAwait(false);
            if (finished == task)
            {
                delayCts.Cancel();
                try
                {
                    var result = await task.ConfigureAwait(false);
                    if (generation != _generation) return;
                    ApplyResult(result, incomplete: false);
                }
                catch (OperationCanceledException)
                {
                    if (generation != _generation) return;
                    MarkIncompleteWithoutResult();
                }
                catch (Exception ex)
                {
                    if (generation != _generation) return;
                    Infrastructure.AppLog.Warn(_name.ToLowerInvariant(), ex);
                    Score = $"Não deu para auditar: {Infrastructure.FriendlyError.Of(ex)}";
                }
                return;
            }

            try { cts.Cancel(); } catch (ObjectDisposedException) { /* a auditoria já terminou e liberou o token */ }
            var grace = await Task.WhenAny(task, Task.Delay(TimeoutGrace)).ConfigureAwait(false);
            List<GamerCheck>? partial = null;
            if (grace == task)
            {
                try { partial = await task.ConfigureAwait(false); }
                catch (OperationCanceledException) { /* cancelada pelo prazo: sem resultado parcial */ }
                catch (Exception ex) { Infrastructure.AppLog.Warn(_name.ToLowerInvariant(), ex); }
            }
            if (generation != _generation) return;
            if (partial is { Count: > 0 } && partial.Any(c => c.Id != "audit.incomplete"))
                ApplyResult(partial, incomplete: true);
            else
                MarkIncompleteWithoutResult();
            _generation++;
        }
        finally { Running = false; }
    }

    private void ApplyResult(List<GamerCheck> checks, bool incomplete)
    {
        _last = checks;
        IsIncomplete = incomplete || checks.Any(c => c.Id == "audit.incomplete");
        var s = GamerAudit.Score(_last, _security);
        string suffix = IsIncomplete ? " · incompleta" : "";
        Score = $"Nota {_name}: {s.Total}/100 · {s.Verdict} ({s.Problems} pendência(s)){suffix}";
        OnPropertyChanged(nameof(HasResult));
        Render();
    }

    private void MarkIncompleteWithoutResult()
    {
        _last = new();
        IsIncomplete = true;
        Score = $"Auditoria {_name} incompleta — o tempo limite foi atingido. Rode de novo para completar.";
        OnPropertyChanged(nameof(HasResult));
        Render();
    }

    /// <summary>Pendências primeiro; com o filtro ligado, só elas (se houver alguma).</summary>
    private void Render()
    {
        Rows.Clear();
        var ordered = _last.OrderByDescending(c => c.IsProblem).ThenByDescending(c => c.Level == CheckLevel.Bad);
        IEnumerable<GamerCheck> items = OnlyIssues && _last.Any(c => c.IsProblem) ? ordered.Where(c => c.IsProblem) : ordered;
        foreach (var c in items) Rows.Add(new CheckRow(c, this, CanFix));
    }

    internal async Task FixOneAsync(CheckRow row)
    {
        var confirmFix = row.Check.ConfirmAutoFix;
        var fix = row.Check.AutoFix;
        if (confirmFix == null && fix == null) return;

        row.FixEnabled = false;
        bool succeeded = false;
        string err = "";
        try
        {
            if (confirmFix != null)
            {
                var (ok, message) = await confirmFix(
                    _svc.Settings,
                    seconds => _svc.Confirm(
                        "Manter a nova taxa?",
                        $"O monitor está na taxa máxima. A imagem está normal? Sem resposta em {seconds} s, volta à taxa anterior.",
                        "Manter",
                        "Voltar"));
                if (ok) _svc.Save();
                succeeded = ok;
                err = message;
            }
            else
            {
                err = await Task.Run(() =>
                {
                    string e = fix!(_svc.Settings);
                    _svc.Save();
                    return e;
                });
                succeeded = string.IsNullOrEmpty(err);
            }
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Warn(_name.ToLowerInvariant(), ex);
            err = Infrastructure.FriendlyError.Of(ex);
        }
        finally
        {
            row.FixText = succeeded ? "Aplicado" : "Erro";
            row.FixEnabled = !succeeded;
        }
        if (!succeeded) _svc.Toast(row.Check.Title, err);
    }

    [RelayCommand]
    private async Task FixAll()
    {
        if (_last.Count == 0 || Running) return;
        var fixable = _last.Where(c => c.InTurbo && c.AutoFix != null).ToList();
        if (fixable.Count == 0)
        {
            _svc.Toast(_name, "Nenhum item pendente com correção automática.");
            return;
        }
        if (!await _svc.Confirm($"Aplicar correções {_name}?", $"Aplicar {fixable.Count} melhoria(s) segura(s) com backup automático?", "Aplicar", "Cancelar"))
            return;

        Running = true;
        try
        {
            var batch = await Task.Run(() =>
            {
                var items = new List<AuditFixItemResult>(fixable.Count);
                bool interrupted = false;
                for (int i = 0; i < fixable.Count; i++)
                {
                    var c = fixable[i];
                    try
                    {
                        string e = c.AutoFix!(_svc.Settings);
                        if (string.IsNullOrEmpty(e))
                            items.Add(new(c.Id, c.Title, AuditFixStatus.Applied, ""));
                        else
                            items.Add(new(c.Id, c.Title, AuditFixStatus.RecoverableError, e));
                    }
                    catch (AuditPersistenceException pex)
                    {
                        Infrastructure.AppLog.Error(_name.ToLowerInvariant(), pex);
                        items.Add(new(c.Id, c.Title, AuditFixStatus.PersistenceError, pex.Message));
                        interrupted = true;
                        for (int j = i + 1; j < fixable.Count; j++)
                            items.Add(new(fixable[j].Id, fixable[j].Title, AuditFixStatus.NotExecuted, "Não executado após falha de persistência."));
                        break;
                    }
                    catch (Exception ex)
                    {
                        Infrastructure.AppLog.Warn(_name.ToLowerInvariant(), ex);
                        items.Add(new(c.Id, c.Title, AuditFixStatus.RecoverableError, Infrastructure.FriendlyError.Of(ex)));
                    }
                }

                if (!interrupted)
                {
                    try { _svc.Save(); }
                    catch (Exception ex)
                    {
                        Infrastructure.AppLog.Error(_name.ToLowerInvariant(), ex);
                        interrupted = true;
                        items.Add(new("settings.save", "Salvar configurações", AuditFixStatus.PersistenceError, Infrastructure.FriendlyError.Of(ex)));
                    }
                }

                int ok = items.Count(x => x.Status == AuditFixStatus.Applied);
                var failed = items.Where(x => x.Status is AuditFixStatus.RecoverableError or AuditFixStatus.PersistenceError).ToList();
                int notExec = items.Count(x => x.Status == AuditFixStatus.NotExecuted);
                string summary;
                if (failed.Count == 0 && notExec == 0 && !interrupted)
                {
                    summary = $"{ok} de {fixable.Count} correções aplicadas.";
                }
                else
                {
                    var parts = new List<string> { $"{ok} de {fixable.Count} correções aplicadas" };
                    if (failed.Count > 0)
                        parts.Add("falharam: " + string.Join("; ", failed.Select(x => $"{x.Title} ({x.Message})")));
                    if (notExec > 0)
                        parts.Add($"{notExec} não executado(s) após falha ao salvar");
                    summary = string.Join(" · ", parts) + ".";
                }
                return new AuditBatchResult(items, interrupted, summary);
            });
            LastBatchResult = batch;
            _svc.Toast(_name, batch.Summary);
        }
        finally
        {
            Running = false;
        }
        await Run();
    }
}
