using ThgOptimization.Core.Performance;
using ThgOptimization.Services;
using ThgOptimization.ViewModels;

namespace ThgOptimization.Views.Pages;

/// <summary>Otimizar › Restaurar: de onde vêm os grupos da Central de Restauração (a tela é o <see cref="RecoveryViewModel"/>).</summary>
public partial class OptimizePage
{
    internal static RecoveryServices RecoveryFor(AppSessionContext ctx, Action afterUndo) => new(
        () => RecoveryGroups(ctx), ctx.ConfirmAsync, ctx.Toast, afterUndo, () => RecoveryCenter.DescribeQuarantine(ctx.Settings));

    internal static RecoveryGroup BuildBoostRecoveryGroup(AppSessionContext ctx)
    {
        int pendingSession = GameBoostSession.PendingCount(ctx.Settings);
        int boost = ctx.BoostActive ? Math.Max(1, pendingSession) : pendingSession;
        return new("GAME BOOST", "Ajustes da sessão de jogo (voltam sozinhos ao desligar o Boost ou fechar o tHg).", boost, "ajuste(s) ligado(s)", async () =>
        {
            if (ctx.BoostActive)
            {
                ctx.LastBoostRevert = null;
                await ctx.ToggleBoostAsync();
                if (ctx.LastBoostRevert is { } res)
                {
                    if (res.Notes.Count > 0) return res.Notes;
                    if (res.PendingCount > 0) return new[] { $"{res.PendingCount} pendência(s) restante(s) no GAME BOOST." };
                }
                int stillPending = GameBoostSession.PendingCount(ctx.Settings);
                return stillPending > 0 ? new[] { $"{stillPending} pendência(s) restante(s) no GAME BOOST." } : Array.Empty<string>();
            }
            if (GameBoostSession.HasPendingSession(ctx.Settings))
            {
                var res = await Task.Run(() => GameBoostSession.RevertDetailed(ctx.Settings, ctx.Tweaks));
                ctx.LastBoostRevert = res;
                if (res.Notes.Count > 0) return res.Notes;
                if (res.PendingCount > 0) return new[] { $"{res.PendingCount} pendência(s) restante(s) no GAME BOOST." };
            }
            return Array.Empty<string>();
        });
    }

    private static List<RecoveryGroup> RecoveryGroups(AppSessionContext ctx)
    {
        var rows = new List<RecoveryGroup> { BuildBoostRecoveryGroup(ctx) };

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
                () => Task.Run(() => RecoveryCenter.Restore(id, ctx.Settings))));
        }
        return rows;
    }
}
