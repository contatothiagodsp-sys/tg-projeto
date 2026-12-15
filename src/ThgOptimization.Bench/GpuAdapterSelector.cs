namespace ThgOptimization;

/// <summary>Adaptador visto pela enumeração, sem referências ao DXGI: nome real, VRAM dedicada, se é de software e identidade estável.</summary>
public sealed record GpuAdapterCandidate(string Name, ulong DedicatedVideoMemory, bool IsSoftware = false, string Identity = "");

public enum GpuAdapterSelectionStatus
{
    NoGpu,
    Automatic,
    Explicit,
    ExplicitUnavailable,
}

/// <summary>Resultado da escolha: <see cref="Index"/> aponta para a lista original recebida pelo seletor (-1 quando não há escolha).</summary>
public sealed record GpuAdapterSelection(GpuAdapterSelectionStatus Status, int Index, GpuAdapterCandidate? Adapter, string? Error)
{
    public bool Succeeded => Adapter != null;
}

/// <summary>
/// Seletor único de GPU dos motores de benchmark, stress e teste de VRAM. A escolha é pura (não toca no DXGI):
/// ausência de GPU de hardware, escolha automática (maior VRAM dedicada, empate por identidade estável) e pedido
/// explícito. Um pedido sem correspondência é rejeitado em vez de cair silenciosamente em outra placa.
/// </summary>
public static class GpuAdapterSelector
{
    public const string MissingGpuMessage = "Nenhuma GPU compatível com Direct3D 11.";
    public const string OnlySoftwareMessage = "Nenhuma GPU de hardware compatível com Direct3D 11 (apenas adaptador de software).";

    public static GpuAdapterSelection Select(IEnumerable<GpuAdapterCandidate> candidates, string? requestedName)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var all = candidates.ToList();
        var hardware = new List<(int Index, GpuAdapterCandidate Candidate)>();
        for (int i = 0; i < all.Count; i++)
            if (!all[i].IsSoftware) hardware.Add((i, all[i]));

        if (hardware.Count == 0)
        {
            string message = all.Any(c => c.IsSoftware) ? OnlySoftwareMessage : MissingGpuMessage;
            return new(GpuAdapterSelectionStatus.NoGpu, -1, null, message);
        }

        var ordered = hardware
            .OrderByDescending(h => h.Candidate.DedicatedVideoMemory)
            .ThenBy(h => h.Candidate.Identity, StringComparer.OrdinalIgnoreCase)
            .ThenBy(h => h.Index)
            .ToList();

        string requested = (requestedName ?? "").Trim();
        if (requested.Length == 0)
            return new(GpuAdapterSelectionStatus.Automatic, ordered[0].Index, ordered[0].Candidate, null);

        var exact = ordered.FirstOrDefault(h => string.Equals((h.Candidate.Name ?? "").Trim(), requested, StringComparison.OrdinalIgnoreCase));
        if (exact.Candidate != null)
            return new(GpuAdapterSelectionStatus.Explicit, exact.Index, exact.Candidate, null);

        var partial = ordered.FirstOrDefault(h => (h.Candidate.Name ?? "").Contains(requested, StringComparison.OrdinalIgnoreCase));
        if (partial.Candidate != null)
            return new(GpuAdapterSelectionStatus.Explicit, partial.Index, partial.Candidate, null);

        return new(GpuAdapterSelectionStatus.ExplicitUnavailable, -1, null,
            $"A placa solicitada (\"{requested}\") não foi encontrada entre as GPUs compatíveis com Direct3D 11. Nenhuma avaliação foi feita em outra placa.");
    }
}
