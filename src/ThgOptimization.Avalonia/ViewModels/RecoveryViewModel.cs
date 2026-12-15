using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ThgOptimization.ViewModels;

/// <summary>Um grupo do que o tHg mudou: quantos itens estão alterados e como desfazer (devolve o que não voltou).</summary>
public sealed record RecoveryGroup(string Title, string Detail, int Count, string Unit, Func<Task<IReadOnlyList<string>>> Undo,
    Func<Task<IReadOnlyList<string>>>? Archive = null, IReadOnlyList<string>? UndoItems = null);

/// <summary>O que a Central de Restauração usa de fora. Os testes passam grupos falsos.</summary>
public sealed record RecoveryServices(
    Func<List<RecoveryGroup>> Groups,
    Func<string, string, string, string, Task<bool>> Confirm,
    Action<string, string> Toast,
    Action AfterUndo,
    Func<string?>? QuarantineWarning = null);

public sealed partial class RecoveryRowItem : ObservableObject
{
    private readonly RecoveryViewModel _owner;

    internal RecoveryRowItem(RecoveryGroup group, RecoveryViewModel owner)
    {
        Group = group;
        _owner = owner;
    }

    internal RecoveryGroup Group { get; }
    public string Title => Group.Title;
    public string Detail => Group.Detail;
    public bool Changed => Group.Count > 0;
    public string Badge => Changed ? $"{Group.Count} {Group.Unit}" : "Original";
    public bool CanUndo => Changed && !_owner.Busy;
    public bool HasArchive => Changed && Group.Archive != null;
    public bool CanArchive => HasArchive && !_owner.Busy;

    internal void NotifyBusy()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanArchive));
    }

    [RelayCommand]
    private Task Undo() => _owner.RunAsync([Group]);

    [RelayCommand]
    private Task Archive() => _owner.RunArchiveAsync(Group);
}

/// <summary>
/// `Otimizar › Restaurar`: tudo o que o tHg mudou e sabe desfazer, por grupo ou de uma vez. O que não voltar continua
/// guardado e aparece no texto. Sem Avalonia: roda nos testes.
/// </summary>
public sealed partial class RecoveryViewModel : ObservableObject
{
    private readonly RecoveryServices _svc;

    public RecoveryViewModel(RecoveryServices services) => _svc = services;

    public ObservableCollection<RecoveryRowItem> Rows { get; } = new();

    [ObservableProperty] private string _status = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuarantineWarning))]
    private string _quarantineWarning = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndoAll))]
    private bool _busy;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndoAll))]
    private int _pending;

    public bool HasQuarantineWarning => !string.IsNullOrEmpty(QuarantineWarning);
    public bool CanUndoAll => Pending > 0 && !Busy;

    partial void OnBusyChanged(bool value)
    {
        foreach (var r in Rows) r.NotifyBusy();
    }

    /// <summary>Relê os grupos e redesenha. Alterados primeiro.</summary>
    public void Refresh()
    {
        QuarantineWarning = _svc.QuarantineWarning?.Invoke() ?? "";
        var groups = _svc.Groups();
        Pending = groups.Count(g => g.Count > 0);
        Status = Pending == 0 ? "Nada alterado pelo tHg neste PC no momento." : $"{Pending} grupo(s) com alterações do tHg.";
        Rows.Clear();
        foreach (var g in groups.OrderByDescending(g => g.Count > 0)) Rows.Add(new RecoveryRowItem(g, this));
    }

    [RelayCommand]
    private async Task UndoAll()
    {
        var rows = _svc.Groups().Where(g => g.Count > 0).ToList();
        if (rows.Count == 0) return;
        var listed = rows.Select(r => r.UndoItems is { Count: > 0 } items
            ? $"{r.Title} ({string.Join(", ", items)})"
            : r.Title);
        if (!await _svc.Confirm("Desfazer tudo o que o tHg mudou?",
                "Volta ao valor original: " + string.Join("; ", listed) + ". Alguns itens só valem depois de reiniciar o PC.",
                "Desfazer tudo", "Cancelar"))
            return;
        await RunAsync(rows);
    }

    internal async Task RunAsync(IReadOnlyList<RecoveryGroup> rows)
    {
        if (Busy) return;
        Busy = true;
        var failed = new List<string>();
        try
        {
            foreach (var r in rows)
            {
                Status = $"Desfazendo: {r.Title}…";
                try { failed.AddRange((await r.Undo()).Select(f => $"{r.Title}: {f}")); }
                catch (Exception ex)
                {
                    Infrastructure.AppLog.Warn("restaurar", ex);
                    failed.Add($"{r.Title}: {Infrastructure.FriendlyError.Of(ex)}");
                }
            }
        }
        finally { Busy = false; }
        Refresh();
        _svc.AfterUndo();
        bool anyStillPending = rows.Any(orig => Rows.FirstOrDefault(cur => cur.Title == orig.Title)?.Group.Count > 0);
        if (failed.Count == 0 && anyStillPending)
            failed.Add("Alguns itens continuam pendentes após a tentativa.");
        int remainingItems = Rows.Sum(r => r.Group.Count);
        Status = failed.Count == 0
            ? $"Pronto: {rows.Count} grupo(s) de volta ao original. Ajustes que pedem reinício valem depois de reiniciar o PC."
            : WindowsTweaks.DescribeRestoreFailure(failed) + (remainingItems > 0 ? $" ({remainingItems} pendência(s) restante(s).)" : "");
        _svc.Toast("Central de Restauração", failed.Count == 0 ? "Alterações desfeitas." : "Parte não voltou: veja Otimizar › Restaurar.");
    }

    internal async Task RunArchiveAsync(RecoveryGroup group)
    {
        if (Busy || group.Archive == null) return;
        if (!await _svc.Confirm("Arquivar pendências de canais desconectados?",
                $"A preferência salva de \"{group.Title}\" para os canais ausentes será limpa. As curvas dos canais conectados não mudam.",
                "Arquivar", "Cancelar"))
            return;
        Busy = true;
        var failed = new List<string>();
        try
        {
            Status = $"Arquivando: {group.Title}…";
            try { failed.AddRange((await group.Archive()).Select(f => $"{group.Title}: {f}")); }
            catch (Exception ex)
            {
                Infrastructure.AppLog.Warn("restaurar", ex);
                failed.Add($"{group.Title}: {Infrastructure.FriendlyError.Of(ex)}");
            }
        }
        finally { Busy = false; }
        Refresh();
        _svc.AfterUndo();
        int remainingItems = Rows.Sum(r => r.Group.Count);
        string remaining = remainingItems > 0 ? $" ({remainingItems} pendência(s) restante(s).)" : "";
        Status = failed.Count == 0
            ? "Pronto: pendência(s) de canal desconectado arquivada(s)." + remaining
            : $"Não foi possível arquivar: {string.Join("; ", failed.Take(4))}{(failed.Count > 4 ? $" e mais {failed.Count - 4}" : "")}.{remaining}";
        _svc.Toast("Central de Restauração", failed.Count == 0 ? "Pendência arquivada." : "Não foi possível arquivar: veja Otimizar › Restaurar.");
    }
}
