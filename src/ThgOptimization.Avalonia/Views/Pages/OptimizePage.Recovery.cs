using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ThgOptimization.Core.Performance;
using ThgOptimization.Infrastructure;
using ThgOptimization.Services;

namespace ThgOptimization.Views.Pages;

/// <summary>Otimizar › Restaurar: a Central de Restauração. Lista o que está alterado e desfaz por grupo ou tudo de uma vez.</summary>
public partial class OptimizePage
{
    private bool _recoveryBusy;

    private sealed record RecoveryRow(string Title, string Detail, int Count, string Unit, Func<Task<IReadOnlyList<string>>> Undo);

    private List<RecoveryRow> RecoveryRows()
    {
        var ctx = _ctx!;
        var rows = new List<RecoveryRow>();

        int boost = ctx.BoostActive ? Math.Max(1, ctx.Settings.Read(s => s.BoostSessionTweaks.Count)) : 0;
        rows.Add(new("GAME BOOST", "Ajustes da sessão de jogo (voltam sozinhos ao desligar o Boost ou fechar o tHg).", boost, "ajuste(s) ligado(s)", async () =>
        {
            if (ctx.BoostActive) await ctx.ToggleBoostAsync();
            return Array.Empty<string>();
        }));

        int fans = ctx.Fans?.Channels.Count(c => c.Preset != "bios") ?? ctx.Settings.Read(s => s.Fans.Channels.Count(c => c.Preset != "bios"));
        rows.Add(new("Curvas de fan", "Saídas de fan seguindo uma curva do tHg (Meu PC › Fans).", fans, "saída(s) em curva", () =>
        {
            if (ctx.Fans is { } svc && svc.Channels.Count > 0)
                foreach (var c in svc.Channels) c.Preset = "bios";
            else
                ctx.Settings.Mutate(() => { foreach (var c in ctx.Settings.Fans.Channels) c.Preset = "bios"; });
            ctx.Fans?.Save();
            return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        }));

        foreach (var item in RecoveryCenter.Items(ctx.Settings))
        {
            string id = item.Id;
            rows.Add(new(item.Title, item.Detail, item.Count, "valor(es) guardado(s)",
                () => Task.Run(() => RecoveryCenter.Restore(id, ctx.Settings, ctx.Tweaks))));
        }
        return rows;
    }

    private void RenderRecovery()
    {
        if (_ctx == null) return;
        RecoveryList.Children.Clear();
        var rows = RecoveryRows();
        int pending = rows.Count(r => r.Count > 0);
        TxtRecoveryStatus.Text = pending == 0
            ? "Nada alterado pelo tHg neste PC no momento."
            : $"{pending} grupo(s) com alterações do tHg.";
        BtnRecoveryAll.IsEnabled = pending > 0 && !_recoveryBusy;

        foreach (var r in rows.OrderByDescending(r => r.Count > 0))
        {
            var row = r;
            var text = new StackPanel { Spacing = 2, Margin = new Thickness(0, 0, 12, 0) };
            text.Children.Add(new TextBlock { Text = r.Title, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock { Text = r.Detail, Classes = { "Muted" }, TextWrapping = TextWrapping.Wrap });

            var pill = UiStyle.MakePill(r.Count > 0 ? $"{r.Count} {r.Unit}" : "Original", r.Count > 0 ? "Warn" : "Ok", r.Count > 0 ? "Warn" : "Ok");
            pill.VerticalAlignment = VerticalAlignment.Center;
            pill.Margin = new Thickness(0, 0, 10, 0);
            Grid.SetColumn(pill, 1);

            var undo = new Button { Classes = { "Subtle" }, Content = "Desfazer", IsEnabled = r.Count > 0 && !_recoveryBusy, VerticalAlignment = VerticalAlignment.Center };
            undo.Click += async (_, _) => await RunRecoveryAsync(new[] { row });
            Grid.SetColumn(undo, 2);

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto") };
            grid.Children.Add(text);
            grid.Children.Add(pill);
            grid.Children.Add(undo);
            RecoveryList.Children.Add(new Border { Classes = { "TweakCard" }, Padding = new Thickness(14, 10), Child = grid });
        }
    }

    private async void BtnRecoveryAll_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        var rows = RecoveryRows().Where(r => r.Count > 0).ToList();
        if (rows.Count == 0) return;
        if (!await _ctx.ConfirmAsync("Desfazer tudo o que o tHg mudou?",
                "Volta ao valor original: " + string.Join(", ", rows.Select(r => r.Title)) + ". Alguns itens só valem depois de reiniciar o PC.",
                "Desfazer tudo", "Cancelar"))
            return;
        await RunRecoveryAsync(rows);
    }

    private async Task RunRecoveryAsync(IReadOnlyList<RecoveryRow> rows)
    {
        if (_recoveryBusy || _ctx == null) return;
        _recoveryBusy = true;
        BtnRecoveryAll.IsEnabled = false;
        var failed = new List<string>();
        try
        {
            foreach (var r in rows)
            {
                TxtRecoveryStatus.Text = $"Desfazendo: {r.Title}…";
                try { failed.AddRange((await r.Undo()).Select(f => $"{r.Title}: {f}")); }
                catch (Exception ex)
                {
                    AppLog.Warn("restaurar", ex);
                    failed.Add($"{r.Title}: {FriendlyError.Of(ex)}");
                }
            }
        }
        finally { _recoveryBusy = false; }
        RenderRecovery();
        _ = _tweaks?.RefreshAsync();
        TxtRecoveryStatus.Text = failed.Count == 0
            ? $"Pronto: {rows.Count} grupo(s) de volta ao original. Ajustes que pedem reinício valem depois de reiniciar o PC."
            : WindowsTweaks.DescribeRestoreFailure(failed);
        _ctx.Toast("Central de Restauração", failed.Count == 0 ? "Alterações desfeitas." : "Parte não voltou: veja Otimizar › Restaurar.");
    }
}
