namespace ThgOptimization.Core.Oc;

/// <summary>Limite de energia e teto de clock de uma GPU. Códigos NVML: 0 = sucesso. Implementação real: NvmlGpuTuningDevice.</summary>
public interface IGpuTuningDevice
{
    uint? PowerLimitMw();
    int SetPowerLimitMw(uint mw);
    uint? ClockMhz();
    int LockClocks(uint minMhz, uint maxMhz);
    int ResetClocks();
}

/// <summary>O que a tela precisa ler da placa além do que a transação grava.</summary>
public interface IGpuTuningInfo : IGpuTuningDevice
{
    (uint Min, uint Max)? PowerConstraintsMw();
    uint? PowerDefaultMw();
    uint? MaxClockMhz();
    double? TempC();
    /// <summary>Volta energia e clock ao padrão. Códigos NVML de cada parte.</summary>
    (int Power, int Clock) ResetToDefault() =>
        (PowerDefaultMw() is uint def ? SetPowerLimitMw(def) : 3, ResetClocks());
}

public sealed class NvmlGpuTuningDevice : IGpuTuningInfo
{
    private readonly IntPtr _device;
    public NvmlGpuTuningDevice(IntPtr device) => _device = device;
    public (uint Min, uint Max)? PowerConstraintsMw() => Nvml.PowerConstraintsMw(_device);
    public uint? PowerDefaultMw() => Nvml.PowerDefaultMw(_device);
    public uint? MaxClockMhz() => Nvml.MaxClock(_device, Nvml.ClockGraphics);
    public double? TempC() => Nvml.GpuTempC(_device);
    public uint? PowerLimitMw() => Nvml.PowerLimitMw(_device);
    public int SetPowerLimitMw(uint mw) => Nvml.SetPowerLimitMw(_device, mw);
    public uint? ClockMhz() => Nvml.Clock(_device, Nvml.ClockGraphics);
    public int LockClocks(uint minMhz, uint maxMhz) => Nvml.LockGpuClocks(_device, minMhz, maxMhz);
    public int ResetClocks() => Nvml.ResetGpuClocks(_device);
}

/// <param name="Applied">True só depois de ler de volta o que foi pedido.</param>
/// <param name="Restored">Falhou e o estado anterior voltou. Falso com Applied falso = pode ter ficado parte do ajuste, e a mensagem diz.</param>
/// <param name="PreviousMw">Limite de energia lido no início da transação (origem validada).</param>
public sealed record GpuOcOutcome(bool Applied, bool Restored, string Message, uint? PreviousMw = null);

/// <summary>Identidade da placa e estado de ajuste confirmado pelo próprio tHg.</summary>
public sealed record GpuManagedAdjustment(string HardwareId, uint? AppliedPowerMw, uint? AppliedCapMhz);

/// <summary>
/// Aplica energia e teto como uma transação: guarda o estado, grava, lê de volta e, se algo não bater, volta tudo.
/// O driver pode responder sucesso e aplicar outra coisa (BIOS travada, limite da placa), por isso a resposta dele sozinha não basta.
/// A NVML não informa o teto em vigor: o que dá para conferir é se o clock atual passou dele. Com a GPU parada, essa conferência
/// só prova que o teto não foi desrespeitado até agora.
/// </summary>
public static class GpuOcTransaction
{
    public const uint PowerToleranceMw = 5000, ClockToleranceMhz = 50, MinLockMhz = 210;
    /// <summary>O clock leva um instante para descer depois de travar. O teto só é dado como desrespeitado depois de todas as leituras.</summary>
    private const int ClockChecks = 5;
    private static readonly TimeSpan ClockCheckEvery = TimeSpan.FromMilliseconds(100);

    /// <param name="previousCap">Teto em vigor, que a NVML não informa: quem chama guarda. Null = nenhum aplicado pelo tHg.</param>
    /// <param name="wait">Espera entre as leituras do clock. Os testes passam uma que não espera.</param>
    public static GpuOcOutcome Apply(IGpuTuningDevice device, uint requestedMw, uint? capMhz, uint? previousCap, Action<TimeSpan>? wait = null)
    {
        if (device.PowerLimitMw() is not uint previousMw)
            return new(false, true, "Não foi possível ler o limite de energia atual: nada foi alterado.");

        string? why;
        try { why = PowerProblem(device, requestedMw) ?? ClockProblem(device, capMhz, previousCap, wait ?? Thread.Sleep); }
        catch (Exception ex) { why = ex.Message; }
        if (why == null)
            return new(true, false, $"Energia: {requestedMw / 1000.0:0} W confirmado. " +
                                    (capMhz is uint cap ? $"Teto de clock: {cap} MHz aplicado." : "Teto de clock: removido."), previousMw);

        string? restore = RestoreProblem(device, previousMw, previousCap);
        return restore == null
            ? new(false, true, $"{why} Nada ficou valendo: o estado anterior foi restaurado.", previousMw)
            : new(false, false, $"{why} Também não foi possível voltar ao estado anterior ({restore}): reinicie o PC para voltar ao padrão.", previousMw);
    }

    /// <summary>Volta energia e teto ao padrão da placa e exige releitura confirmada do limite de energia.</summary>
    public static GpuOcOutcome ResetToDefaultVerified(IGpuTuningInfo device, uint? previousCap)
    {
        if (device.PowerDefaultMw() is not uint def)
            return new(false, false, "Não foi possível ler o limite de energia padrão da placa.");

        string? powerErr = PowerProblem(device, def);
        if (powerErr != null)
            return new(false, false, powerErr);

        int clockCode = device.ResetClocks();
        if (clockCode != 0 && (previousCap != null || clockCode != 3))
            return new(false, false, $"Energia voltou para {def / 1000.0:0} W, mas o teto de clock não foi removido ({Nvml.Explain(clockCode)}).");

        return new(true, true, $"Energia restaurada para {def / 1000.0:0} W e teto de clock no padrão.");
    }

    private static string? PowerProblem(IGpuTuningDevice device, uint requestedMw)
    {
        if (Nvml.Explain(device.SetPowerLimitMw(requestedMw)) is string error) return $"Energia não aplicada ({error}).";
        if (device.PowerLimitMw() is not uint applied) return "O driver não confirmou o limite de energia.";
        uint difference = applied > requestedMw ? applied - requestedMw : requestedMw - applied;
        return difference > PowerToleranceMw ? $"O driver respondeu OK, mas aplicou {applied / 1000.0:0} W em vez de {requestedMw / 1000.0:0} W." : null;
    }

    private static string? ClockProblem(IGpuTuningDevice device, uint? capMhz, uint? previousCap, Action<TimeSpan> wait)
    {
        if (capMhz is not uint cap)
        {
            int code = device.ResetClocks();
            // Placa sem suporte a teto, sem nenhum teto do tHg em vigor: não há o que desfazer, e isso não invalida o limite de energia.
            return code != 0 && previousCap != null ? $"O teto de clock não foi removido ({Nvml.Explain(code)})." : null;
        }
        if (Nvml.Explain(device.LockClocks(MinLockMhz, cap)) is string error) return $"Teto de clock não aplicado ({error}).";
        uint? clock = null;
        for (int i = 0; i < ClockChecks; i++)
        {
            if (i > 0) wait(ClockCheckEvery);
            clock = device.ClockMhz();
            if (clock is uint now && now <= cap + ClockToleranceMhz) return null;
        }
        return clock == null ? "O driver não informou o clock depois de aplicar o teto." : $"O clock está em {clock} MHz, acima do teto de {cap} MHz.";
    }

    private static string? RestoreProblem(IGpuTuningDevice device, uint previousMw, uint? previousCap)
    {
        var problems = new List<string>();
        try
        {
            if (Nvml.Explain(device.SetPowerLimitMw(previousMw)) is string power) problems.Add($"energia: {power}");
            else if (device.PowerLimitMw() is not uint read) problems.Add("energia sem confirmação");
            else if ((read > previousMw ? read - previousMw : previousMw - read) > PowerToleranceMw) problems.Add($"energia em {read / 1000.0:0} W");
        }
        catch (Exception ex) { problems.Add($"energia: {ex.Message}"); }
        try
        {
            int code = previousCap is uint cap ? device.LockClocks(MinLockMhz, cap) : device.ResetClocks();
            // Sem teto anterior, a placa que não suporta teto também não tem nada a soltar.
            if (code != 0 && (previousCap != null || code != 3)) problems.Add($"clock: {Nvml.Explain(code)}");
        }
        catch (Exception ex) { problems.Add($"clock: {ex.Message}"); }
        return problems.Count == 0 ? null : string.Join("; ", problems);
    }
}

/// <summary>Qual chip de teto de clock mostrar marcado, e o teto guardado de uma sessão anterior.</summary>
public static class OcClockState
{
    /// <summary>O teto guardado só vale se foi aplicado depois do último boot: reiniciar devolve a placa ao padrão.</summary>
    public static uint? RestoredCap(uint? savedCap, DateTime? savedAtUtc, DateTime bootTimeUtc) =>
        savedCap != null && savedAtUtc is DateTime at && at > bootTimeUtc ? savedCap : null;

    /// <summary>Clock máximo baixo demais (leitura estranha do driver): a subtração daria a volta no uint e pediria um teto absurdo.</summary>
    public const uint MinClockForCaps = 1000;

    /// <summary>Opções de teto da placa: sem teto, leve (-300), equilibrado (-500), econômico (-800). Um teto em uso fora delas entra no fim.</summary>
    public static List<(string Label, uint? Cap)> Choices(uint? maxClockMhz, uint? current)
    {
        var list = new List<(string Label, uint? Cap)> { ("Sem teto", null) };
        if (maxClockMhz is uint max && max > MinClockForCaps)
        {
            list.Add(($"Leve · {max - 300} MHz", max - 300));
            list.Add(($"Equilibrado · {max - 500} MHz", max - 500));
            list.Add(($"Econômico · {max - 800} MHz", max - 800));
        }
        if (SelectedChip(list.Select(c => c.Cap).ToList(), current) < 0) list.Add(($"Em uso · {current} MHz", current));
        return list;
    }

    /// <summary>Índice em caps do teto em vigor. null em caps é "Sem teto". -1 = o teto em vigor não está entre as opções.</summary>
    public static int SelectedChip(IReadOnlyList<uint?> caps, uint? current)
    {
        for (int i = 0; i < caps.Count; i++)
            if (caps[i] == current) return i;
        return -1;
    }
}
