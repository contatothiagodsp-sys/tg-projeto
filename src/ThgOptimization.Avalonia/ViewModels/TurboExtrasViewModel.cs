using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ThgOptimization.Core.Performance;

namespace ThgOptimization.ViewModels;

/// <summary>O que o TURBO lê e muda nos monitores e nos guias. Os testes trocam cada peça.</summary>
public sealed record TurboExtrasServices(
    Func<List<DisplayState>> Displays,
    Func<IEnumerable<DisplayState>, VrrCapability> Vrr,
    Func<List<DisplayExtras.HdrDisplay>> Hdr,
    Func<bool, int> SetHdr,
    Func<DisplayState, Func<int, Task<bool>>, Task<(bool Ok, string Message)>> ApplyMaxHz,
    Func<int, Task<bool>> ConfirmHz,
    Func<X3dGuardian.X3dStatus> X3d,
    Func<HagsAdvisor.HagsRecommendation?> Hags,
    Func<bool?> HagsOn,
    Func<string?> RamGuide,
    Func<string> BiosGuide,
    Func<bool> IsAdmin);

public sealed record DisplayRow(DisplayState State)
{
    public string Label => State.Label;
    public string Rate => State.BelowMax ? $"{State.CurrentHz} Hz · aceita até {State.MaxHz} Hz" : $"{State.CurrentHz} Hz · na taxa máxima";
    public bool CanRaise => State.BelowMax;
    public string RaiseText => $"Usar {State.MaxHz} Hz";
}

/// <summary>
/// TURBO, além da auditoria: monitores (taxa de atualização com confirmação que volta sozinha, VRR e HDR) e guias de X3D,
/// agendamento de GPU (HAGS), RAM, timer por jogo e BIOS. Os guias só explicam: nada aqui muda a BIOS.
/// </summary>
public partial class TurboExtrasViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly TurboExtrasServices _svc;

    public ObservableCollection<DisplayRow> Displays { get; } = new();

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Idle))] private bool _busy;
    [ObservableProperty] private string _displayText = "Lendo os monitores…";
    [ObservableProperty] private string _vrrText = "";
    [ObservableProperty] private string _hdrText = "";
    [ObservableProperty] private bool _hdrAvailable;
    [ObservableProperty] private bool _hdrOn;
    [ObservableProperty] private string _x3dText = "";
    [ObservableProperty] private string _hagsText = "";
    [ObservableProperty] private string _ramText = "";
    [ObservableProperty] private string _timerText = "";
    [ObservableProperty] private string _biosText = "";

    public bool Idle => !Busy;
    public string HdrButtonText => HdrOn ? "Desligar HDR" : "Ligar HDR";

    public TurboExtrasViewModel(AppSettings settings, TurboExtrasServices services)
    {
        _settings = settings;
        _svc = services;
        TimerText = TimerSummary(settings);
    }

    partial void OnHdrOnChanged(bool value) => OnPropertyChanged(nameof(HdrButtonText));

    private static T? Safe<T>(Func<T> f, string area)
    {
        try { return f(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Infrastructure.AppLog.Debug(area, ex); return default; }
    }

    /// <summary>WMI, registro e DisplayConfig: tudo fora da thread da janela.</summary>
    public async Task LoadAsync()
    {
        Busy = true;
        try
        {
            var displays = await Task.Run(() => Safe(_svc.Displays, "monitor") ?? new List<DisplayState>());
            Displays.Clear();
            foreach (var d in displays) Displays.Add(new DisplayRow(d));
            DisplayText = displays.Count == 0 ? "Nenhum monitor lido."
                : displays.Any(d => d.BelowMax) ? "Há monitor abaixo da taxa máxima: o jogo nunca passa da taxa em uso, mesmo com FPS sobrando."
                : "Todos os monitores estão na taxa máxima.";
            var vrr = await Task.Run(() => Safe(() => _svc.Vrr(displays), "vrr"));
            VrrText = vrr is { Supported: true }
                ? $"Taxa variável (G-SYNC/FreeSync) disponível ({vrr.Source}" + (vrr.MinHz is int lo && vrr.MaxHz is int hi ? $", {lo} a {hi} Hz" : "") + "). Ligue no painel da placa de vídeo e limite o FPS 3 abaixo da taxa máxima."
                : "Taxa variável (G-SYNC/FreeSync) não detectada neste monitor.";
            await RefreshHdrAsync();

            var x3d = await Task.Run(() => Safe(_svc.X3d, "x3d"));
            X3dText = x3d is not { IsDualCcdX3d: true } ? "Não se aplica: o processador não é um X3D de dois CCDs."
                : x3d.Problem ?? "Tudo certo: otimizador da AMD instalado, plano Equilibrado e Modo de Jogo ligado. O jogo fica no CCD com 3D V-Cache.";
            var hags = await Task.Run(() => Safe(_svc.Hags, "hags"));
            bool? on = await Task.Run(() => Safe(_svc.HagsOn, "hags"));
            HagsText = hags == null ? "Não foi possível avaliar o agendamento de GPU."
                : $"Agendamento de GPU por hardware (HAGS) {(on == true ? "ligado" : on == false ? "desligado" : "em estado desconhecido")}. " +
                  (hags.Recommended ? "Recomendado ligado: " : "Recomendado desligado: ") + hags.Reason +
                  (on is bool cur && cur != hags.Recommended ? " Dá para mudar no item do HAGS da auditoria TURBO, com reinício." : "");
            RamText = await Task.Run(() => Safe(_svc.RamGuide, "ram")) ?? "Não foi possível ler os pentes de memória.";
            BiosText = await Task.Run(() => Safe(_svc.BiosGuide, "bios")) ?? "";
            TimerText = TimerSummary(_settings);
        }
        finally { Busy = false; }
    }

    private async Task RefreshHdrAsync()
    {
        var hdr = await Task.Run(() => Safe(_svc.Hdr, "hdr") ?? new List<DisplayExtras.HdrDisplay>());
        HdrAvailable = hdr.Any(h => h.Supported);
        HdrOn = hdr.Any(h => h.Supported && h.Enabled);
        HdrText = !HdrAvailable ? "Nenhum monitor com HDR." : HdrOn
            ? "HDR ligado. Em jogos sem HDR, as cores podem ficar lavadas: desligue para esses."
            : "HDR disponível e desligado. Ligue para jogos com HDR; o Windows aplica na hora.";
    }

    [RelayCommand]
    private async Task RaiseHz(DisplayRow? row)
    {
        if (row == null || Busy) return;
        Busy = true;
        try
        {
            var (_, message) = await _svc.ApplyMaxHz(row.State, _svc.ConfirmHz);
            DisplayText = message.Length > 0 ? message : $"{row.Label} em {row.State.MaxHz} Hz.";
        }
        finally { Busy = false; }
        var displays = await Task.Run(() => Safe(_svc.Displays, "monitor") ?? new List<DisplayState>());
        Displays.Clear();
        foreach (var d in displays) Displays.Add(new DisplayRow(d));
    }

    [RelayCommand]
    private async Task ToggleHdr()
    {
        if (Busy || !HdrAvailable) return;
        Busy = true;
        try
        {
            int changed = await Task.Run(() => _svc.SetHdr(!HdrOn));
            if (changed == 0) HdrText = "O Windows não mudou o HDR. Tente em Configurações › Vídeo.";
        }
        finally { Busy = false; }
        await RefreshHdrAsync();
    }

    /// <summary>O que a medição do timer de 0,5 ms concluiu em cada jogo (GAME BOOST).</summary>
    internal static string TimerSummary(AppSettings s)
    {
        var off = s.Read(x => x.GameProfiles.Where(p => p.Value.TimerResolution == "off").Select(p => p.Key).ToList());
        var pending = s.Read(x => x.PendingTimerMeasurement);
        var lines = new List<string>
        {
            "O GAME BOOST usa o timer de 0,5 ms durante o jogo e mede, por jogo, se ele ajuda. Onde não ajuda, desliga sozinho.",
        };
        if (pending is { Kind: "timer", Game: { Length: > 0 } g }) lines.Add($"Medindo agora: {g}.");
        lines.Add(off.Count == 0 ? "Nenhum jogo ficou sem o timer até agora." : "Sem o timer (a medição não viu ganho): " + string.Join(", ", off.Order()) + ".");
        return string.Join("\n", lines);
    }
}
