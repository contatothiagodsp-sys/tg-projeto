using System.Text.RegularExpressions;

namespace ThgOptimization.Core.Performance;

/// <summary>Entrada que está consultando a elegibilidade automática de um ajuste.</summary>
public enum TweakEligibilityMode
{
    /// <summary>Botão "Aplicar recomendados" na tela Ajustes (pula ajustes que exigem reinício).</summary>
    Recommended,
    /// <summary>Auditoria TURBO ("Corrigir tudo": inclui ajustes que exigem reinício).</summary>
    Turbo,
    /// <summary>GAME BOOST em sessão (só ajustes que valem sem reinício).</summary>
    GameBoostSession,
    /// <summary>Ajustes recomendados que exigem reinício, contados como pendentes no TURBO pelo GAME BOOST.</summary>
    GameBoostRestart,
}

/// <summary>Contexto puro de hardware e máquina usado para decidir elegibilidade de ajustes.</summary>
public sealed record TweakEligibilityContext(
    string CpuName,
    bool IsLaptop,
    bool IsHybridCpu,
    bool IsDualCcdX3d)
{
    public static TweakEligibilityContext Unknown { get; } = new("", IsLaptop: false, IsHybridCpu: false, IsDualCcdX3d: false);

    public bool IsCpuKnown => !string.IsNullOrWhiteSpace(CpuName);

    public static TweakEligibilityContext Create(
        string? cpuName,
        bool isLaptop,
        bool? isHybridCpu = null,
        bool? isDualCcdX3d = null)
    {
        string cpu = (cpuName ?? "").Trim();
        bool dualX3d = isDualCcdX3d ?? WindowsTweaks.IsDualCcdX3D(cpu);
        bool hybrid = isHybridCpu ?? (TweakEligibility.DetectHybridByName(cpu) ?? (cpu.Length > 0 && CpuTopology.IsHybrid));
        return new TweakEligibilityContext(cpu, isLaptop, hybrid, dualX3d);
    }
}

public sealed record TweakEligibilityResult(bool Eligible, string Reason);

/// <summary>
/// Regra única de elegibilidade automática de ajustes do Windows, compartilhada por "Aplicar recomendados",
/// TURBO e GAME BOOST.
/// </summary>
public static class TweakEligibility
{
    internal const string HybridParkingReason =
        "CPU com núcleos P e E: o Windows e o Thread Director usam o core parking para mandar o jogo aos núcleos P. Deixe no padrão.";

    /// <summary>
    /// Identificação pura de CPU híbrida pelo nome para testes e contexto sintético; retorna null quando não há
    /// certeza pelo nome (caso em que o chamador usa a topologia real quando disponível).
    /// </summary>
    internal static bool? DetectHybridByName(string? cpuName)
    {
        if (string.IsNullOrWhiteSpace(cpuName)) return null;
        string cpu = cpuName.Trim();
        if (cpu.Contains("Ryzen", StringComparison.OrdinalIgnoreCase) && !cpu.Contains("Ryzen AI", StringComparison.OrdinalIgnoreCase))
            return false;
        if (cpu.Contains("Athlon", StringComparison.OrdinalIgnoreCase) || cpu.Contains("FX-", StringComparison.OrdinalIgnoreCase))
            return false;
        if (cpu.Contains("Core Ultra", StringComparison.OrdinalIgnoreCase) || cpu.Contains("Core(TM) Ultra", StringComparison.OrdinalIgnoreCase))
            return true;

        int? gen = CpuTier.IntelGeneration(cpu);
        if (gen is >= 13)
            return !cpu.Contains("i3-", StringComparison.OrdinalIgnoreCase);
        if (gen == 12)
        {
            if (cpu.Contains("i7-", StringComparison.OrdinalIgnoreCase) || cpu.Contains("i9-", StringComparison.OrdinalIgnoreCase))
                return true;
            if (cpu.Contains("i3-", StringComparison.OrdinalIgnoreCase))
                return false;
            if (Regex.IsMatch(cpu, @"\bi5-12[456]00[FT]?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                return false;
            if (Regex.IsMatch(cpu, @"\bi5-12(?:600K|600KF|450H|500H|600H|40P|60P)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                return true;
        }
        return null;
    }

    public static string? AvoidReason(Tweak t, TweakEligibilityContext ctx)
    {
        if (t.AvoidFor(ctx.CpuName) is { } custom)
            return custom;
        if (t.AvoidDualCcdX3d && ctx.IsDualCcdX3d)
            return WindowsTweaks.DualCcdX3dReason;
        if (t.AvoidHybridCpu && ctx.IsHybridCpu)
            return HybridParkingReason;
        return null;
    }

    /// <summary>Usado pelo filtro visual "Recomendados" da tela Ajustes (sem bloquear por contexto ainda carregando).</summary>
    public static bool IsRecommendedForDisplay(Tweak t, TweakEligibilityContext ctx)
    {
        if (t.Id.StartsWith("clean.", StringComparison.Ordinal)) return false;
        if (!t.AntiCheatSafe) return false;
        if (t.Weight <= 0) return false;
        if (t.Safety != TweakSafety.Safe) return false;
        if (t.Impact == TweakImpact.Situational) return false;
        if (ctx.IsCpuKnown)
        {
            if (AvoidReason(t, ctx) != null) return false;
            if (ctx.IsLaptop && t.LaptopCaution) return false;
        }
        return true;
    }

    public static TweakEligibilityResult Evaluate(Tweak t, TweakEligibilityContext ctx, TweakEligibilityMode mode)
    {
        if (!ctx.IsCpuKnown)
            return new(false, "Processador ainda não identificado: aplicação automática bloqueada até confirmar o hardware.");
        if (t.Id.StartsWith("clean.", StringComparison.Ordinal))
            return new(false, "Limpeza do Windows não entra na seleção automática.");
        if (!t.AntiCheatSafe)
            return new(false, "Requer revisão manual de compatibilidade com anti-cheat.");
        if (t.Weight <= 0)
            return new(false, "Ajuste opcional ou informativo (peso 0): aplique à mão, se precisar.");
        if (t.Safety != TweakSafety.Safe)
            return new(false, "Ajuste moderado ou avançado: aplique à mão após revisar os efeitos.");
        if (t.Impact == TweakImpact.Situational)
            return new(false, "Ajuste situacional: aplique à mão apenas se atender ao seu cenário.");
        if (AvoidReason(t, ctx) is { } avoid)
            return new(false, avoid);
        if (ctx.IsLaptop && t.LaptopCaution)
            return new(false, "Gasta mais bateria: em notebook, aplique à mão se for jogar na tomada.");

        return mode switch
        {
            TweakEligibilityMode.Recommended when t.NeedsRestart =>
                new(false, "Exige reiniciar o PC: use o TURBO ou aplique manualmente."),
            TweakEligibilityMode.GameBoostSession when t.NeedsRestart =>
                new(false, "Exige reiniciar o PC: não entra na sessão temporária."),
            TweakEligibilityMode.GameBoostRestart when !t.NeedsRestart =>
                new(false, "Não exige reiniciar o PC."),
            _ => new(true, ""),
        };
    }
}
