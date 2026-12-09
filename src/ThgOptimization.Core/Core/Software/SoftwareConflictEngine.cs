using ThgOptimization.Core.Hardware;

namespace ThgOptimization.Core.Software;

public sealed record SoftwareConflict(
    string Id,
    string Title,
    string Detail,
    CheckLevel Severity);

/// <summary>
/// Cruza os softwares detectados em execução com as capacidades da GPU e recursos ativos do tHg
/// para revelar conflitos reais (empilhamento de overlays, consumo oculto de VRAM, disputa de Super I/O/Fans e stutter killers).
/// </summary>
public static class SoftwareConflictEngine
{
    public static List<SoftwareConflict> Analyze(
        IEnumerable<string> runningProcessNames,
        GpuCapabilities? gpuCaps,
        bool tHgOverlayActive = false,
        bool tHgFansActive = false,
        bool tHgRgbActive = false,
        bool tHgGameModeActive = false)
    {
        var detected = SoftwareKnowledgeDb.MatchRunning(runningProcessNames);
        var conflicts = new List<SoftwareConflict>();
        if (detected.Count == 0) return conflicts;

        // 1. Empilhamento de Overlays
        var overlays = detected.Where(s => (s.Flags & SoftwareFlags.HasOverlay) != 0).Select(s => s.DisplayName).ToList();
        if (tHgOverlayActive) overlays.Insert(0, "Overlay tHg");
        if (overlays.Count >= 3 || (overlays.Count == 2 && overlays.Any(o => o.Contains("Overwolf", StringComparison.OrdinalIgnoreCase))))
        {
            conflicts.Add(new SoftwareConflict(
                "sw.overlays",
                "Múltiplos overlays injetados ao mesmo tempo",
                $"Ativos agora: {string.Join(", ", overlays)}. Empilhar vários hooks DX/Vulkan reduz o 1% low e pode causar travamentos.",
                CheckLevel.Warn));
        }

        // 2. Disputa de controle de Fans / Super I/O
        var fanTools = detected.Where(s => (s.Flags & SoftwareFlags.ControlsFans) != 0).Select(s => s.DisplayName).ToList();
        if (tHgFansActive && fanTools.Count > 0)
        {
            conflicts.Add(new SoftwareConflict(
                "sw.fans",
                "Outro software também controla ventoinhas",
                $"O controle de fans do tHg está ligado junto com {string.Join(", ", fanTools)}. Use apenas um para evitar oscilação de RPM.",
                CheckLevel.Warn));
        }

        // 3. Disputa de controle RGB
        var rgbTools = detected.Where(s => (s.Flags & SoftwareFlags.ControlsRgb) != 0).Select(s => s.DisplayName).ToList();
        if ((tHgRgbActive && rgbTools.Count >= 1) || (!tHgRgbActive && rgbTools.Count >= 2))
        {
            conflicts.Add(new SoftwareConflict(
                "sw.rgb",
                tHgRgbActive ? "Outro software RGB ativo junto ao tHg" : "Várias suítes RGB disputando iluminação",
                tHgRgbActive
                    ? $"O controle RGB do tHg está ligado junto com {string.Join(", ", rgbTools)}. Feche ou desative os efeitos externos para evitar conflito USB HID/SMBus."
                    : $"Detectado: {string.Join(", ", rgbTools)}. Feche as suítes extras ao usar iluminação centralizada.",
                tHgRgbActive ? CheckLevel.Warn : CheckLevel.Info));
        }

        // 3b. Disputa de controle de clock/energia de GPU
        var gpuOcTools = detected.Where(s => (s.Flags & SoftwareFlags.ControlsGpuOc) != 0).Select(s => s.DisplayName).ToList();
        if (gpuOcTools.Count >= 2)
        {
            conflicts.Add(new SoftwareConflict(
                "sw.gpuoc",
                "Múltiplos softwares controlando clock/energia da GPU",
                $"Ativos simultaneamente: {string.Join(", ", gpuOcTools)}. Deixe curvas de fan e teto de energia em apenas um aplicativo.",
                CheckLevel.Warn));
        }

        // 3c. Contenção de barramento Super I/O / sensores
        var superIoTools = detected.Where(s => (s.Flags & SoftwareFlags.AccessesSuperIo) != 0).Select(s => s.DisplayName).ToList();
        if (superIoTools.Count >= 2)
        {
            conflicts.Add(new SoftwareConflict(
                "sw.superio",
                "Disputa de leitura no barramento Super I/O",
                $"Vários monitores/controladores ativos: {string.Join(", ", superIoTools)}. Polling duplicado aumenta latência DPC e oscila sensores.",
                CheckLevel.Info));
        }

        // 3d. Softwares associados ao driver vulnerável WinRing0
        var winRingTools = detected.Where(s => (s.Flags & SoftwareFlags.KnownWinRing0) != 0).Select(s => s.DisplayName).ToList();
        if (winRingTools.Count > 0)
        {
            conflicts.Add(new SoftwareConflict(
                "sw.winring0",
                "Softwares associados ao driver WinRing0 em execução",
                $"Detectado: {string.Join(", ", winRingTools)}. Prefira versões atualizadas com PawnIO (ou remova se não precisar) para compatibilidade com HVCI/Defender.",
                CheckLevel.Info));
        }

        // 4. Consumo oculto de VRAM / Encoder em GPUs <= 8 GB
        if (gpuCaps != null && gpuCaps.VramTier is VramTier.Low or VramTier.Tight)
        {
            var vramHogs = detected.Where(s => (s.Flags & (SoftwareFlags.HighVramImpact | SoftwareFlags.CapturesVideo)) != 0)
                                   .Select(s => s.DisplayName).ToList();
            if (vramHogs.Count > 0)
            {
                conflicts.Add(new SoftwareConflict(
                    "sw.vram.bg",
                    $"Consumo de VRAM em segundo plano (GPU {gpuCaps.VramGb:0} GB)",
                    $"Softwares usando VRAM/encoder agora: {string.Join(", ", vramHogs)}. Desativar replay contínuo ou aceleração de hardware neles evita engasgos por falta de VRAM.",
                    CheckLevel.Warn));
            }
        }

        // 5. Conflito direto com Modo Jogo (Razer Cortex / Process Lasso) e stutter killers conhecidos
        if (tHgGameModeActive && detected.Any(s => s.Id == "rgb.cortex"))
        {
            conflicts.Add(new SoftwareConflict(
                "sw.cortex",
                "Razer Cortex competindo com o Modo Jogo",
                "Razer Cortex e o Modo Jogo do tHg ajustam prioridades ao mesmo tempo. Desative o Game Booster de um dos dois.",
                CheckLevel.Warn));
        }
        if (tHgGameModeActive && detected.Any(s => s.Id == "ov.processlasso"))
        {
            conflicts.Add(new SoftwareConflict(
                "sw.processlasso",
                "Process Lasso competindo com o Modo Jogo",
                "Process Lasso e o ProBalance do Modo Jogo ajustam prioridades/afinidade simultaneamente.",
                CheckLevel.Info));
        }

        foreach (var stutter in detected.Where(s => (s.Flags & SoftwareFlags.KnownGameStutter) != 0 && s.Id is not "rgb.cortex" and not "ov.processlasso"))
        {
            conflicts.Add(new SoftwareConflict(
                $"sw.stutter.{stutter.Id}",
                $"Software associado a microengasgos: {stutter.DisplayName}",
                stutter.Guidance ?? "Pode impactar latência de áudio/frame pacing em jogos.",
                CheckLevel.Info));
        }

        return conflicts;
    }
}
