using ThgOptimization.Infrastructure;

namespace ThgOptimization.Core.Performance;

public sealed record GamerBoostReport(
    int TweaksApplied,
    int TweaksAlreadyOn,
    int TweaksFailed,
    double RamFreedMb,
    int ProfilesPrepared,
    bool NvidiaShaderCacheApplied,
    bool VrrAutoDetected,
    bool NeedsRestart,
    List<string> Notes,
    string Summary,
    int RestartPending = 0);

/// <summary>
/// Orquestra o Modo Gamer em 1 clique: habilita todos os pilares seguros do Modo Jogo, aplica ajustes seguros
/// do Windows recomendados para este hardware (respeitando notebook e Ryzen X3D de 2 CCDs), detecta VRR,
/// prepara perfis competitivos e shader cache NVIDIA, e limpa a Standby List.
/// </summary>
public static class GamerBoostOrchestrator
{
    /// <summary>Liga todos os pilares seguros do Modo Jogo automático sem sobrescrever preferências opcionais do usuário.</summary>
    public static void ApplyGameModeDefaults(AppSettings s, CpuTopologySnapshot topo, bool hasGameCoresMask)
    {
        s.AutoGameMode = true;
        s.GameModeCleanRam = true;
        s.GameModePowerPlan = true;
        s.GameModeQuiet = true;
        s.GameModeMaxRefresh = true;
        s.GameModeProBalance = true;
        s.GameModeEcoQos = true;
        s.GameModeServices = true;

        var plan = CpuSetPlanner.Plan(topo, new CpuPlanOptions(false, false, true));
        s.GameModeBgCores = !topo.HasAsymmetricCache && plan.BackgroundCpuSets.Count > 0;
        s.GameModeAffinity = hasGameCoresMask;
    }

    /// <summary>Seleciona ajustes seguros do Windows adequados à CPU e ao tipo de máquina (desktop ou notebook).</summary>
    public static List<Tweak> SelectRecommendedWindowsTweaks(IEnumerable<Tweak> tweaks, string cpuName, bool isLaptop) =>
        SelectRecommendedWindowsTweaks(tweaks, TweakEligibilityContext.Create(cpuName, isLaptop));

    public static List<Tweak> SelectRecommendedWindowsTweaks(IEnumerable<Tweak> tweaks, TweakEligibilityContext ctx) =>
        tweaks.Where(t => TweakEligibility.Evaluate(t, ctx, TweakEligibilityMode.Turbo).Eligible).ToList();

    /// <summary>Executa a ativação completa do Modo Gamer em 1 clique.</summary>
    public static GamerBoostReport Execute(
        AppSettings settings,
        IReadOnlyList<Tweak> allTweaks,
        string cpuName,
        bool isLaptop,
        bool hasNvidiaGpu,
        bool isElevated,
        Action<string>? progress = null)
    {
        var notes = new List<string>();
        bool hasMask = CpuTopology.GameCoresMask(out _) != null;
        ApplyGameModeDefaults(settings, CpuTopologySnapshot.Current, hasMask);

        bool vrrDetected = false;
        if (!settings.HasVrr && VrrDetector.IsVrrSupported())
        {
            settings.HasVrr = true;
            vrrDetected = true;
        }

        int applied = 0, alreadyOn = 0, failed = 0, profilesPrepared = 0;
        bool shaderCacheApplied = false, needsRestart = false;
        int restartPending = 0;

        if (isElevated)
        {
            // 2.4: camada do Windows por sessão (GameBoostSession), desfeita ao desligar o Boost ou fechar o app.
            // Os que exigem reiniciar não entram: ficam no TURBO como preparação única.
            var layer = GameBoostSession.Apply(settings, allTweaks, cpuName, isLaptop, progress);
            applied = layer.Applied;
            alreadyOn = layer.AlreadyOn;
            failed = layer.Failed;
            notes.AddRange(layer.Notes);
            restartPending = layer.RestartPending;

            try
            {
                progress?.Invoke("Preparando perfis competitivos (IFEO)…");
                var prep = CompetitiveProfiles.Prepare(settings);
                profilesPrepared = prep.Count;
            }
            catch (Exception ex) { notes.Add($"Perfis automáticos: {ex.Message}"); }

            if (hasNvidiaGpu)
            {
                try
                {
                    progress?.Invoke("Configurando Cache de Shaders NVIDIA…");
                    var (scApplied, scErr) = NvDriverProfiles.EnsureGlobalShaderCache(settings);
                    shaderCacheApplied = scApplied;
                    if (scErr != null) notes.Add($"Shader Cache NVIDIA: {scErr}");
                }
                catch (Exception ex) { notes.Add($"Shader Cache NVIDIA: {ex.Message}"); }
            }
        }
        else
        {
            notes.Add("Sem administrador: ajustes do registro do Windows e IFEO ficaram de fora.");
        }

        double ramFreedMb = 0;
        try
        {
            var (totalMem, availMem) = Optimizer.MemoryStatus();
            if (totalMem > 0 && availMem < totalMem * 0.20)
            {
                progress?.Invoke("Limpando memória em espera (RAM < 20% livre)…");
                var (ok, freed, err) = Optimizer.PurgeMemoryLists();
                if (ok) ramFreedMb = freed / 1048576.0;
                else if (err != null) notes.Add($"Limpeza de RAM: {err}");
            }
        }
        catch (Exception ex) { notes.Add($"Limpeza de RAM: {ex.Message}"); }

        if (applied > 0) settings.TurboAppliedAt ??= DateTime.Now;
        settings.Save();

        var summaryParts = new List<string> { "GAME BOOST ligado" };
        if (applied > 0) summaryParts.Add($"{applied} ajuste(s) do Windows aplicados");
        else if (alreadyOn > 0) summaryParts.Add($"{alreadyOn} ajuste(s) do Windows já ativos");
        if (ramFreedMb >= 1) summaryParts.Add($"{ramFreedMb:N0} MB de RAM liberados");
        if (profilesPrepared > 0) summaryParts.Add($"{profilesPrepared} perfil(is) preparados");
        if (shaderCacheApplied) summaryParts.Add("Shader Cache NVIDIA ilimitado ativo");
        if (vrrDetected) summaryParts.Add("G-SYNC/VRR detectado");
        summaryParts.Add("Wi-Fi Boost e ProBalance prontos");
        if (restartPending > 0) summaryParts.Add($"{restartPending} ajuste(s) permanente(s) que exigem reiniciar estão no TURBO");
        summaryParts.Add(settings.BoostKeepAfterExit ? "fica ligado até você desligar" : "tudo volta ao normal ao desligar ou fechar o tHg");

        return new GamerBoostReport(
            TweaksApplied: applied,
            TweaksAlreadyOn: alreadyOn,
            TweaksFailed: failed,
            RamFreedMb: ramFreedMb,
            ProfilesPrepared: profilesPrepared,
            NvidiaShaderCacheApplied: shaderCacheApplied,
            VrrAutoDetected: vrrDetected,
            NeedsRestart: needsRestart,
            Notes: notes,
            Summary: string.Join(" · ", summaryParts) + ".",
            RestartPending: restartPending);
    }
}
