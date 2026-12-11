using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ThgOptimization;

/// <summary>
/// Backup das preferências num arquivo JSON legível, para levar a outro PC ou reinstalar.
/// Só entra o que é escolha do usuário (perfis de jogo, GAME BOOST, overlay, atalhos, tema). Fica de fora o que é deste PC:
/// valores guardados para desfazer ajustes, PIDs, perfis de overclock, curvas de fan, medições e históricos.
/// Importar nunca mexe no sistema: troca as preferências, e os ajustes só valem quando forem aplicados de novo.
/// </summary>
public static class SettingsBackup
{
    public const string Marker = "thgBackup";
    public const int FormatVersion = 1;

    public static readonly string[] Keys =
    {
        nameof(AppSettings.ThemeMode), nameof(AppSettings.CloseToTray), nameof(AppSettings.AutoCheckUpdates), nameof(AppSettings.BetaUpdates),
        nameof(AppSettings.AdvancedMode), nameof(AppSettings.ShowAllHardwareModules), nameof(AppSettings.UserProfile), nameof(AppSettings.AlertsEnabled),
        nameof(AppSettings.OpenNavGroups), nameof(AppSettings.PinnedSensors),
        nameof(AppSettings.GameProfiles), nameof(AppSettings.CustomGames), nameof(AppSettings.AutoGameMode),
        nameof(AppSettings.BoostKeepAfterExit), nameof(AppSettings.BoostLightAgent), nameof(AppSettings.GameModeCleanRam), nameof(AppSettings.GameModePowerPlan),
        nameof(AppSettings.GameModeAffinity), nameof(AppSettings.GameModeCloseApps), nameof(AppSettings.GameModeTimer), nameof(AppSettings.GameModeQuiet),
        nameof(AppSettings.GameModeMaxRefresh), nameof(AppSettings.GameModeSuspend), nameof(AppSettings.GameModeSuspendList), nameof(AppSettings.GameModeEcoQos),
        nameof(AppSettings.GameModeBgCores), nameof(AppSettings.GameModeAvoidCpu0), nameof(AppSettings.GameModeServices), nameof(AppSettings.GameModeProBalance),
        nameof(AppSettings.GameModeAutoEconomyOverlay), nameof(AppSettings.NvDlssLatest),
        nameof(AppSettings.IntelligenceAutomation), nameof(AppSettings.IntelligenceNetProbe), nameof(AppSettings.IntelligenceRetentionDays),
        nameof(AppSettings.OverlayCorner), nameof(AppSettings.OverlayScale), nameof(AppSettings.OverlayLayout), nameof(AppSettings.OverlayItems),
        nameof(AppSettings.OverlayHotkeyMods), nameof(AppSettings.OverlayHotkeyVk), nameof(AppSettings.BoostHotkeyMods), nameof(AppSettings.BoostHotkeyVk),
        nameof(AppSettings.RamHotkeyMods), nameof(AppSettings.RamHotkeyVk), nameof(AppSettings.ShowHotkeyMods), nameof(AppSettings.ShowHotkeyVk),
        nameof(AppSettings.MonitorProfile), nameof(AppSettings.LightMaxFps),
    };

    private static PropertyInfo Prop(string key) => typeof(AppSettings).GetProperty(key)!;

    public static string Export(AppSettings s)
    {
        var copy = s.Read(x => x.Snapshot());
        var root = new JsonObject { [Marker] = FormatVersion, ["app"] = AppUpdater.Current.ToString(), ["exported"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm") };
        foreach (var k in Keys)
        {
            var p = Prop(k);
            root[k] = JsonSerializer.SerializeToNode(p.GetValue(copy), p.PropertyType);
        }
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>Lê e aplica. Devolve quantas preferências entraram, ou o erro (arquivo de outro programa, versão nova, JSON quebrado).</summary>
    public static (int Applied, string? Error) Import(AppSettings s, string json)
    {
        JsonObject root;
        try { root = JsonNode.Parse(json) as JsonObject ?? throw new JsonException(); }
        catch (JsonException) { return (0, "O arquivo não é um backup do tHg (JSON inválido)."); }
        if (root[Marker] is not JsonValue v || !v.TryGetValue(out int ver)) return (0, "O arquivo não é um backup do tHg.");
        if (ver > FormatVersion) return (0, "Backup feito por uma versão mais nova do tHg. Atualize o app antes de importar.");

        var values = new List<(PropertyInfo P, object? V)>();
        foreach (var k in Keys)
        {
            if (!root.TryGetPropertyValue(k, out var node)) continue;
            var p = Prop(k);
            try
            {
                object? val = node?.Deserialize(p.PropertyType);
                // Nulo só vale onde nulo quer dizer "padrão" (itens do overlay); lista, dicionário ou texto nulo quebraria quem lê.
                if (val == null && k != nameof(AppSettings.OverlayItems)) continue;
                values.Add((p, val));
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException) { }
        }
        if (values.Count == 0) return (0, "O backup não tem nenhuma preferência que esta versão reconheça.");
        s.Mutate(() => { foreach (var (p, val) in values) p.SetValue(s, val); });

        return (values.Count, null);
    }
}
