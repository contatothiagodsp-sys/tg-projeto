using ThgOptimization.Core.Performance;
using ThgOptimization.Services;
using ThgOptimization.ViewModels;

namespace ThgOptimization.Views.Pages;

/// <summary>Otimizar › Restaurar: de onde vêm os grupos da Central de Restauração (a tela é o <see cref="RecoveryViewModel"/>).</summary>
public partial class OptimizePage
{
    internal static RecoveryServices RecoveryFor(AppSessionContext ctx, Action afterUndo) => new(
        () => RecoveryGroups(ctx), ctx.ConfirmAsync, ctx.Toast, afterUndo, () => RecoveryCenter.DescribeQuarantine(ctx.Settings));

    private static List<RecoveryGroup> RecoveryGroups(AppSessionContext ctx)
    {
        var rows = new List<RecoveryGroup>();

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
}
