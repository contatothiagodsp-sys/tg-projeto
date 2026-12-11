using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ThgOptimization.ViewModels;

/// <summary>O que a aba Competitivo usa do sistema. Os testes trocam cada peça.</summary>
public sealed record CompetitiveServices(
    Func<string, bool> IsPrepared,
    Func<List<string>> Prepare,
    Func<int> RestoreProfiles,
    Func<string?> NvInit,
    Func<List<GamePreset>> Installed,
    Func<(bool Vrr, int Hz)> Display,
    Func<IEnumerable<GamePreset>, bool, int, List<bool?>> AreApplied,
    Func<IEnumerable<GamePreset>, bool, int, (int Applied, List<string> Errors)> ApplyNv,
    Func<string> RestoreNv,
    Func<bool> IsAdmin);

public sealed record ProfileRow(string Name, string Description, string State);

public sealed record NvPresetRow(GamePreset Preset, string Recipe, bool? Applied)
{
    public string Name => Preset.Name;
    public string Kind => Preset.Kind;
    public string State => Applied switch { true => "aplicado", false => "não aplicado", _ => "estado desconhecido" };
}

/// <summary>
/// `Jogos › Competitivo`: o que o GAME BOOST faz em cada perfil (CS2, Valorant, LoL, Universal), com "preparar agora" e
/// "desfazer tudo", e os perfis do driver NVIDIA para os jogos do catálogo que estão instalados. Tudo guarda o valor de antes.
/// </summary>
public partial class CompetitiveViewModel : ObservableObject
{
    private readonly CompetitiveServices _svc;
    private (bool Vrr, int Hz) _display = (false, 60);

    public ObservableCollection<ProfileRow> Profiles { get; } = new();
    public ObservableCollection<NvPresetRow> NvPresets { get; } = new();

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Idle))] private bool _busy;
    [ObservableProperty] private string _profilesText = "";
    [ObservableProperty] private string _nvText = "Procurando jogos do catálogo e o driver NVIDIA…";
    [ObservableProperty] private bool _hasNvidia;

    public bool Idle => !Busy;

    public CompetitiveViewModel(CompetitiveServices services) => _svc = services;

    private static T? Safe<T>(Func<T> f, string area)
    {
        try { return f(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Infrastructure.AppLog.Debug(area, ex); return default; }
    }

    public async Task LoadAsync()
    {
        Busy = true;
        try
        {
            await RefreshProfilesAsync();
            string? nvError = await Task.Run(() =>
            {
                try { return _svc.NvInit(); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { return ex.Message; }
            });
            HasNvidia = nvError == null;
            if (nvError != null)
            {
                NvText = $"Perfis do driver só em placas NVIDIA ({nvError}).";
                return;
            }
            _display = await Task.Run(() => Safe(_svc.Display, "monitor") is { Hz: > 0 } d ? d : (false, 60));
            await RefreshNvAsync();
        }
        finally { Busy = false; }
    }

    private async Task RefreshProfilesAsync()
    {
        var rows = await Task.Run(() => new[] { AutoProfile.Cs2, AutoProfile.Valorant, AutoProfile.Lol, AutoProfile.Universal }.Select(p =>
        {
            string state = p switch
            {
                AutoProfile.Cs2 => Safe(() => _svc.IsPrepared("cs2.exe"), "comp") ? "pronto no registro" : "aplicado ao abrir o jogo",
                AutoProfile.Valorant => Safe(() => _svc.IsPrepared(CompetitiveProfiles.ValorantExe), "comp") ? "pronto no registro" : "aplicado ao abrir o jogo",
                _ => "aplicado ao abrir o jogo",
            };
            return new ProfileRow(CompetitiveProfiles.Label(p), CompetitiveProfiles.Description(p), state);
        }).ToList());
        Profiles.Clear();
        foreach (var r in rows) Profiles.Add(r);
        ProfilesText = "O GAME BOOST escolhe o perfil pelo jogo na tela. Preparar agora grava no registro o que CS2 e Valorant precisam, para valer já na primeira partida.";
    }

    private async Task RefreshNvAsync()
    {
        var (vrr, hz) = _display;
        var found = await Task.Run(() =>
        {
            var installed = (Safe(_svc.Installed, "biblioteca") ?? new List<GamePreset>()).OrderBy(p => p.Name).ToList();
            var applied = installed.Count > 0 ? Safe(() => _svc.AreApplied(installed, vrr, hz), "nv") ?? new List<bool?>() : new List<bool?>();
            return installed.Select((p, i) => new NvPresetRow(p, NvDriverProfiles.Describe(p, vrr, hz), applied.ElementAtOrDefault(i))).ToList();
        });
        NvPresets.Clear();
        foreach (var r in found) NvPresets.Add(r);
        NvText = found.Count == 0 ? "Nenhum jogo do catálogo encontrado nas bibliotecas (Steam, Epic, Riot…)."
            : $"{found.Count} jogo(s) do catálogo instalado(s). Monitor: {hz} Hz{(vrr ? " com G-SYNC/FreeSync" : "")}. Aplicar grava no perfil de cada jogo no driver; desfazer volta ao que estava.";
    }

    [RelayCommand]
    private async Task Prepare()
    {
        if (Busy) return;
        if (!_svc.IsAdmin()) { ProfilesText = "Abra o tHg Optimization como administrador para gravar os perfis."; return; }
        Busy = true;
        try
        {
            var done = await Task.Run(_svc.Prepare);
            await RefreshProfilesAsync();
            ProfilesText = done.Count == 0 ? "Já estava tudo pronto." : "Pronto: " + string.Join("; ", done) + ".";
        }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task RestoreProfiles()
    {
        if (Busy) return;
        if (!_svc.IsAdmin()) { ProfilesText = "Abra o tHg Optimization como administrador para desfazer."; return; }
        Busy = true;
        try
        {
            int n = await Task.Run(_svc.RestoreProfiles);
            await RefreshProfilesAsync();
            ProfilesText = n == 0 ? "Nada a desfazer: os perfis não tinham gravado nada." : $"{n} valor(es) voltaram ao que eram.";
        }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task ApplyNv()
    {
        if (Busy || NvPresets.Count == 0) return;
        if (!_svc.IsAdmin()) { NvText = "Abra o tHg Optimization como administrador para mudar o driver."; return; }
        Busy = true;
        try
        {
            var presets = NvPresets.Select(r => r.Preset).ToList();
            var (applied, errors) = await Task.Run(() => _svc.ApplyNv(presets, _display.Vrr, _display.Hz));
            await RefreshNvAsync();
            NvText = $"{applied} perfil(is) aplicado(s)." + (errors.Count > 0 ? " Erros: " + string.Join("; ", errors) : "");
        }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task RestoreNv()
    {
        if (Busy) return;
        if (!_svc.IsAdmin()) { NvText = "Abra o tHg Optimization como administrador para mudar o driver."; return; }
        Busy = true;
        try
        {
            string err = await Task.Run(_svc.RestoreNv);
            await RefreshNvAsync();
            NvText = err.Length == 0 ? "Os perfis do driver voltaram ao que eram." : err;
        }
        finally { Busy = false; }
    }
}
