using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ThgOptimization.ViewModels;

/// <summary>
/// Iniciar jogo pela biblioteca: perfil por jogo (modo de janela, resolução, taxa, estilo da engine, argumentos extras, GPU dedicada,
/// sem otimização de tela cheia, plano de desempenho). Jogo fora da Steam recebe os argumentos direto; na Steam, a linha vai para as
/// Opções de inicialização do jogo, que só o próprio Steam grava com segurança.
/// </summary>
public partial class GameLaunchViewModel : ObservableObject
{
    public static readonly string[] WinModes = { "default", "full", "borderless", "window" };
    public static readonly string[] WinModeLabels = { "Padrão do jogo", "Tela cheia", "Janela sem borda", "Janela" };
    public static readonly string[] Resolutions = { "default", "1280x720", "1920x1080", "2560x1440", "3840x2160" };
    public static readonly string[] ResolutionLabels = { "Padrão do jogo", "1280×720", "1920×1080", "2560×1440", "3840×2160" };
    public static readonly int[] RefreshRates = { 0, 60, 120, 144, 165, 240, 360 };
    public static readonly string[] RefreshLabels = { "Padrão", "60 Hz", "120 Hz", "144 Hz", "165 Hz", "240 Hz", "360 Hz" };
    public static readonly string[] Styles = { "source", "unity", "unreal" };
    public static readonly string[] StyleLabels = { "Source / CS2", "Unity", "Unreal" };

    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly Func<LibGame, GameProfile, Action<string>, Action<string>, CancellationToken, Task> _run;
    private CancellationTokenSource? _cts;
    private bool _loading;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasGame))] private LibGame? _game;
    [ObservableProperty] private int _winModeIndex;
    [ObservableProperty] private int _resolutionIndex;
    [ObservableProperty] private int _refreshIndex;
    [ObservableProperty] private int _styleIndex;
    [ObservableProperty] private string _extra = "";
    [ObservableProperty] private bool _gpuHigh;
    [ObservableProperty] private bool _disableFso;
    [ObservableProperty] private bool _highPerfPlan;
    [ObservableProperty] private string _argsText = "";
    [ObservableProperty] private string _statusText = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Idle))] private bool _running;

    public bool HasGame => Game != null;
    public bool Idle => !Running;
    public string Title => Game == null ? "Escolha um jogo da lista" : $"{Game.Name} · {Game.Store}";

    public GameLaunchViewModel(AppSettings settings, Action save,
                               Func<LibGame, GameProfile, Action<string>, Action<string>, CancellationToken, Task>? run = null)
    {
        _settings = settings;
        _save = save;
        _run = run ?? GameLauncher.RunAsync;
    }

    public void Select(LibGame g)
    {
        Game = g;
        var p = _settings.Read(s => s.GameProfiles.TryGetValue(g.Name, out var x) && x != null ? x.Copy() : new GameProfile());
        _loading = true;
        WinModeIndex = Math.Max(0, Array.IndexOf(WinModes, p.WinMode));
        ResolutionIndex = Math.Max(0, Array.IndexOf(Resolutions, p.Res));
        RefreshIndex = Math.Max(0, Array.IndexOf(RefreshRates, p.Hz));
        StyleIndex = Math.Max(0, Array.IndexOf(Styles, p.Style));
        Extra = p.Extra ?? "";
        GpuHigh = p.GpuHigh;
        DisableFso = p.DisableFso;
        HighPerfPlan = p.HighPerfPlan;
        _loading = false;
        OnPropertyChanged(nameof(Title));
        StatusText = "";
        UpdateArgs();
    }

    internal GameProfile Current()
    {
        var p = Game != null ? _settings.Read(s => s.GameProfiles.TryGetValue(Game.Name, out var x) && x != null ? x.Copy() : new GameProfile()) : new GameProfile();
        p.WinMode = WinModes[Math.Clamp(WinModeIndex, 0, WinModes.Length - 1)];
        p.Res = Resolutions[Math.Clamp(ResolutionIndex, 0, Resolutions.Length - 1)];
        p.Hz = RefreshRates[Math.Clamp(RefreshIndex, 0, RefreshRates.Length - 1)];
        p.Style = Styles[Math.Clamp(StyleIndex, 0, Styles.Length - 1)];
        p.Extra = Extra.Replace("\r", " ").Replace("\n", " ").Trim();
        p.GpuHigh = GpuHigh;
        p.DisableFso = DisableFso;
        p.HighPerfPlan = HighPerfPlan;
        return p;
    }

    partial void OnWinModeIndexChanged(int value) => Changed();
    partial void OnResolutionIndexChanged(int value) => Changed();
    partial void OnRefreshIndexChanged(int value) => Changed();
    partial void OnStyleIndexChanged(int value) => Changed();
    partial void OnExtraChanged(string value) => Changed();
    partial void OnGpuHighChanged(bool value) => Changed();
    partial void OnDisableFsoChanged(bool value) => Changed();
    partial void OnHighPerfPlanChanged(bool value) => Changed();

    private void Changed()
    {
        if (_loading || Game == null) return;
        var p = Current();
        string name = Game.Name;
        _settings.Mutate(() => _settings.GameProfiles[name] = p);
        _save();
        UpdateArgs();
    }

    private void UpdateArgs()
    {
        if (Game == null) { ArgsText = ""; return; }
        string args = GameLauncher.BuildArgs(Current());
        ArgsText = args.Length == 0
            ? "Sem argumentos: o jogo abre com as configurações dele."
            : Game.IsSteam
                ? $"Opções de inicialização da Steam (clique com o botão direito no jogo › Propriedades › Opções de inicialização):\n{args}"
                : $"Argumentos: {args}";
    }

    [RelayCommand]
    private async Task Play()
    {
        if (Game == null || Running) return;
        Running = true;
        _cts = new CancellationTokenSource();
        var g = Game;
        try
        {
            await _run(g, Current(), msg => Avalonia.Threading.Dispatcher.UIThread.Post(() => StatusText = msg),
                       exe => Avalonia.Threading.Dispatcher.UIThread.Post(() => LearnExe(g.Name, exe)), _cts.Token);
            StatusText = $"{g.Name} fechou. O que era temporário foi desfeito.";
        }
        catch (OperationCanceledException) { StatusText = "Acompanhamento cancelado. O que era temporário foi desfeito."; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            StatusText = "Não abriu: " + ex.Message;
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            Running = false;
        }
    }

    private void LearnExe(string game, string exe)
    {
        _settings.Mutate(() =>
        {
            if (!_settings.GameProfiles.TryGetValue(game, out var p) || p == null) _settings.GameProfiles[game] = p = new GameProfile();
            p.ExePath ??= exe;
        });
        _save();
    }

    [RelayCommand]
    private void StopWatching() => _cts?.Cancel();
}
