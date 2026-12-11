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
    Action<string, string> Toast);

/// <summary>Uma linha da auditoria. O botão de correção aplica só este item.</summary>
public sealed partial class CheckRow : ObservableObject
{
    private readonly AuditViewModel _owner;

    internal CheckRow(GamerCheck check, AuditViewModel owner, bool canFix)
    {
        Check = check;
        _owner = owner;
        HasFix = canFix && check.AutoFix != null && check.IsProblem;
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
    private List<GamerCheck> _last = new();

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
        Score = idleTitle;
    }

    private readonly string _runningText;
    public bool CanFix { get; }
    public ObservableCollection<CheckRow> Rows { get; } = new();

    [ObservableProperty] private string _score;
    [ObservableProperty] private bool _running;
    [ObservableProperty] private bool _onlyIssues = true;

    public bool HasResult => _last.Count > 0;

    partial void OnOnlyIssuesChanged(bool value) => Render();

    [RelayCommand]
    private void ShowIssues(string? onlyIssues) => OnlyIssues = onlyIssues != "all";

    [RelayCommand]
    public async Task Run()
    {
        if (Running) return;
        Running = true;
        Score = _runningText;
        try
        {
            _last = await Task.Run(_svc.Run);
            var s = GamerAudit.Score(_last, _security);
            Score = $"Nota {_name}: {s.Total}/100 · {s.Verdict} ({s.Problems} pendência(s))";
            OnPropertyChanged(nameof(HasResult));
            Render();
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Warn(_name.ToLowerInvariant(), ex);
            Score = $"Não deu para auditar: {Infrastructure.FriendlyError.Of(ex)}";
        }
        finally { Running = false; }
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
        if (row.Check.AutoFix is not { } fix) return;
        row.FixEnabled = false;
        string err = await Task.Run(() =>
        {
            string e = fix(_svc.Settings);
            _svc.Save();
            return e;
        });
        row.FixText = string.IsNullOrEmpty(err) ? "Aplicado" : "Erro";
        if (!string.IsNullOrEmpty(err)) _svc.Toast(row.Check.Title, err);
    }

    [RelayCommand]
    private async Task FixAll()
    {
        if (_last.Count == 0) return;
        var fixable = _last.Where(c => c.InTurbo && c.AutoFix != null).ToList();
        if (fixable.Count == 0)
        {
            _svc.Toast(_name, "Nenhum item pendente com correção automática.");
            return;
        }
        if (!await _svc.Confirm($"Aplicar correções {_name}?", $"Aplicar {fixable.Count} melhoria(s) segura(s) com backup automático?", "Aplicar", "Cancelar"))
            return;
        int ok = await Task.Run(() =>
        {
            int n = 0;
            foreach (var c in fixable)
                if (string.IsNullOrEmpty(c.AutoFix!(_svc.Settings))) n++;
            _svc.Save();
            return n;
        });
        _svc.Toast(_name, $"{ok} de {fixable.Count} correções aplicadas.");
        await Run();
    }
}
