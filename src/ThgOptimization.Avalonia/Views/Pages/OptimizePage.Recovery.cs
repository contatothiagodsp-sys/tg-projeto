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
        var rows = new List<RecoveryGroup> { BuildBoostRecoveryGroup(ctx), BuildFanRecoveryGroup(ctx) };

        foreach (var item in RecoveryCenter.Items(ctx.Settings))
        {
            string id = item.Id;
            string unit = id == RecoveryCenter.Startup ? "item(ns)" : "valor(es) guardado(s)";
            rows.Add(new(item.Title, item.Detail, item.Count, unit,
                () => Task.Run(() => RecoveryCenter.Restore(id, ctx.Settings)), UndoItems: item.Affected));
        }
        return rows;
    }

    private static RecoveryGroup BuildFanRecoveryGroup(AppSessionContext ctx) =>
        CreateFanRecoveryGroup(ctx.Settings,
            () => ctx.Fans?.Channels ?? (IReadOnlyList<FanChannelView>)Array.Empty<FanChannelView>(),
            () =>
            {
                if (ctx.Fans is { } svc) return svc.Save();
                try { ctx.Settings.Save(); return true; }
                catch (Exception ex) { Infrastructure.AppLog.Warn("fans", ex); return false; }
            });

    internal static RecoveryGroup CreateFanRecoveryGroup(
        AppSettings settings,
        Func<IReadOnlyList<FanChannelView>> detected,
        Func<bool> persist)
    {
        var (connected, missing) = PendingFanChannels(settings, detected());
        int count = connected.Count + missing.Count;
        string detail = "Saídas de fan seguindo uma curva do tHg (Meu PC › Fans).";
        if (missing.Count > 0)
            detail += $" {missing.Count} saída(s) desconectada(s) mantêm a pendência até reconectar; use Arquivar para limpar a preferência.";
        return new RecoveryGroup("Curvas de fan", detail, count, "saída(s) pendente(s)",
            () => Task.FromResult(RestoreConnectedFanChannels(settings, detected, persist)),
            missing.Count > 0
                ? () => Task.FromResult(ArchiveMissingFanChannels(settings, detected, persist))
                : null);
    }

    private static (List<FanChannelView> Connected, List<FanChannelSettings> Missing) PendingFanChannels(
        AppSettings settings, IReadOnlyList<FanChannelView> detected)
    {
        var detectedById = new Dictionary<string, FanChannelView>(StringComparer.Ordinal);
        foreach (var view in detected) detectedById.TryAdd(view.Output.Id, view);
        var savedById = new Dictionary<string, FanChannelSettings>(StringComparer.Ordinal);
        foreach (var cfg in settings.Read(s => s.Fans.Channels.ToList())) savedById[cfg.Id] = cfg;
        var connected = new List<FanChannelView>();
        foreach (var view in detectedById.Values)
            if (view.Preset != "bios") connected.Add(view);
        var missing = new List<FanChannelSettings>();
        foreach (var cfg in savedById.Values)
            if (cfg.Preset != "bios" && !detectedById.ContainsKey(cfg.Id)) missing.Add(cfg);
        return (connected, missing);
    }

    private static IReadOnlyList<string> RestoreConnectedFanChannels(
        AppSettings settings, Func<IReadOnlyList<FanChannelView>> detected, Func<bool> persist)
    {
        var (connected, missing) = PendingFanChannels(settings, detected());
        var notes = new List<string>();
        if (connected.Count > 0)
        {
            var previous = connected.Select(v => (View: v, Preset: v.Preset)).ToList();
            try
            {
                foreach (var (view, _) in previous) view.Preset = "bios";
                bool saved;
                try { saved = persist(); }
                catch (Exception ex) { Infrastructure.AppLog.Warn("fans", ex); saved = false; }
                if (!saved)
                {
                    foreach (var (view, preset) in previous) view.Preset = preset;
                    notes.Add("Não foi possível salvar as configurações: as curvas conectadas continuam pendentes.");
                }
            }
            catch (Exception ex)
            {
                Infrastructure.AppLog.Warn("fans", ex);
                foreach (var (view, preset) in previous) view.Preset = preset;
                notes.Add("Não foi possível restaurar as curvas conectadas: " + Infrastructure.FriendlyError.Of(ex));
            }
        }
        foreach (var cfg in missing)
            notes.Add($"{cfg.Id}: saída desconectada; a pendência fica até reconectar ou use Arquivar.");
        return notes;
    }

    private static IReadOnlyList<string> ArchiveMissingFanChannels(
        AppSettings settings, Func<IReadOnlyList<FanChannelView>> detected, Func<bool> persist)
    {
        var (_, missing) = PendingFanChannels(settings, detected());
        if (missing.Count == 0) return Array.Empty<string>();
        var previous = missing.Select(c => (Cfg: c, Preset: c.Preset)).ToList();
        settings.Mutate(() => { foreach (var (cfg, _) in previous) cfg.Preset = "bios"; });
        bool saved;
        try { saved = persist(); }
        catch (Exception ex) { Infrastructure.AppLog.Warn("fans", ex); saved = false; }
        if (saved) return Array.Empty<string>();
        settings.Mutate(() => { foreach (var (cfg, preset) in previous) cfg.Preset = preset; });
        return new[] { "Não foi possível salvar as configurações: as pendências de canais desconectados continuam." };
    }
}
