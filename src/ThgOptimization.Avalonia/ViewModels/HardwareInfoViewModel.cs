using System.Collections.ObjectModel;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ThgOptimization.ViewModels;

/// <summary>O que as abas Sistema, Placa de vídeo, Discos e Rede do Meu PC usam de fora. Os testes trocam por falsos.</summary>
public sealed record HardwareInfoServices(
    Func<IReadOnlyList<InfoNode>> SystemInfo,
    Func<IReadOnlyList<InfoNode>> CollectSystemInfo,
    Action<IReadOnlyList<InfoNode>> SystemInfoCollected,
    Func<IReadOnlyList<GpuInfo>> Gpus,
    Func<string, string?> SpecLookup,
    Func<IReadOnlyList<DiskHealthCard>> Disks,
    Func<Action<string>, Task<IReadOnlyList<DiskHealthCard>>> NetworkTest,
    Action OpenDdu);

/// <summary>Uma linha de texto num cartão: grupo em negrito, item apagado, título de seção. O recuo vem da profundidade.</summary>
public sealed record InfoLine(string Text, bool IsGroup, bool IsSection, int Depth)
{
    public bool IsItem => !IsGroup && !IsSection;
    public Thickness Indent => new(Depth * 12, IsGroup ? 4 : IsSection ? 6 : 0, 0, 0);
}

public sealed record InfoCard(string Header, IReadOnlyList<InfoLine> Lines);

public sealed record GpuCard(string Name, string Vendor, string Subtitle, IReadOnlyList<InfoLine> Lines)
{
    public bool HasSubtitle => Subtitle.Length > 0;
}

/// <summary>Cartão de saúde (disco, bateria, rede) com o selo colorido pelo veredito.</summary>
public sealed record HealthRow(string Verdict, string Title, string Reasons)
{
    public string Tone => HardwareInfoViewModel.VerdictTone(Verdict);
    public bool IsOk => Tone == "Ok";
    public bool IsWarn => Tone == "Warn";
    public bool IsBad => Tone == "Bad";
}

/// <summary>Meu PC › Sistema, Placa de vídeo, Discos e Rede (o teste de conexão). Sensores e fans ficam no <see cref="HardwareViewModel"/>.</summary>
public sealed partial class HardwareInfoViewModel : ObservableObject
{
    private readonly HardwareInfoServices _svc;

    public HardwareInfoViewModel(HardwareInfoServices services) => _svc = services;

    // ---- Sistema ----
    public ObservableCollection<InfoCard> SystemLeft { get; } = new();
    public ObservableCollection<InfoCard> SystemRight { get; } = new();

    /// <summary>Distribui as categorias em duas colunas pelo número de linhas, para as colunas ficarem parecidas em altura.</summary>
    public void RenderSystem()
    {
        SystemLeft.Clear();
        SystemRight.Clear();
        int left = 0, right = 0;
        foreach (var cat in _svc.SystemInfo())
        {
            var lines = new List<InfoLine>();
            Flatten(cat.Children, 0, lines);
            var card = new InfoCard(cat.Header, lines);
            int weight = 2 + lines.Count;
            if (left <= right) { SystemLeft.Add(card); left += weight; }
            else { SystemRight.Add(card); right += weight; }
        }
    }

    private static void Flatten(IEnumerable<InfoNode> nodes, int depth, List<InfoLine> into)
    {
        foreach (var n in nodes)
        {
            if (n.Children.Count > 0)
            {
                into.Add(new InfoLine(n.Header, IsGroup: true, IsSection: false, depth));
                Flatten(n.Children, depth + 1, into);
            }
            else into.Add(new InfoLine($"{n.Header}: {n.Value}", IsGroup: false, IsSection: false, depth));
        }
    }

    [RelayCommand]
    private async Task RefreshSystem()
    {
        try
        {
            var info = await Task.Run(_svc.CollectSystemInfo);
            _svc.SystemInfoCollected(info);
            RenderSystem();
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("sistema", ex); }
    }

    // ---- Placa de vídeo ----
    public ObservableCollection<GpuCard> Gpus { get; } = new();
    [ObservableProperty] private bool _noGpus;
    [ObservableProperty] private string _specQuery = "";
    [ObservableProperty] private string _specResult = "";

    public void RenderGpus()
    {
        Gpus.Clear();
        foreach (var g in _svc.Gpus())
        {
            var lines = new List<InfoLine>();
            foreach (var sec in g.Sections)
            {
                lines.Add(new InfoLine(sec.Header, IsGroup: false, IsSection: true, 0));
                foreach (var item in sec.Children) lines.Add(new InfoLine($"{item.Header}: {item.Value}", false, false, 0));
            }
            Gpus.Add(new GpuCard(g.Name, g.Vendor, g.Subtitle, lines));
        }
        NoGpus = Gpus.Count == 0;
    }

    [RelayCommand]
    private void SpecLookup()
    {
        string name = SpecQuery.Trim();
        SpecResult = name.Length < 3 ? "Digite o nome da placa, por exemplo RTX 4070 ou RX 7800 XT."
            : _svc.SpecLookup(name) ?? $"Não encontrei \"{name}\" no banco de especificações.";
    }

    [RelayCommand]
    private void OpenDdu() => _svc.OpenDdu();

    // ---- Discos e energia ----
    public ObservableCollection<HealthRow> Disks { get; } = new();
    [ObservableProperty] private bool _readingDisks;
    public bool DisksLoaded { get; private set; }

    [RelayCommand]
    public async Task RefreshDisks()
    {
        if (ReadingDisks) return;
        ReadingDisks = true;
        Disks.Clear();
        try
        {
            var cards = await Task.Run(_svc.Disks);
            foreach (var c in cards) Disks.Add(new HealthRow(c.VerdictText, $"{c.Title} · {c.Meta}", c.Reasons));
            DisksLoaded = true;
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("discos", ex); }
        finally { ReadingDisks = false; }
    }

    // ---- Rede ----
    public ObservableCollection<HealthRow> Network { get; } = new();
    [ObservableProperty] private string _netStatus = "Teste de ping, jitter, bufferbloat e perda de pacotes";
    [ObservableProperty] private bool _testingNet;

    [RelayCommand]
    private async Task RunNetwork()
    {
        if (TestingNet) return;
        TestingNet = true;
        Network.Clear();
        try
        {
            var cards = await _svc.NetworkTest(msg => NetStatus = msg);
            NetStatus = "Teste de rede concluído";
            foreach (var c in cards) Network.Add(new HealthRow(c.VerdictText, c.Title, c.Reasons));
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Warn("rede", ex);
            NetStatus = "O teste de rede falhou: " + Infrastructure.FriendlyError.Of(ex);
        }
        finally { TestingNet = false; }
    }

    internal static string VerdictTone(string verdict)
    {
        if (verdict.Contains("Crít", StringComparison.OrdinalIgnoreCase)
            || verdict.Contains("Ruim", StringComparison.OrdinalIgnoreCase)
            || verdict.Contains("Alerta", StringComparison.OrdinalIgnoreCase))
            return "Bad";
        if (verdict.Contains("Aten", StringComparison.OrdinalIgnoreCase)
            || verdict.Contains("Méd", StringComparison.OrdinalIgnoreCase))
            return "Warn";
        return "Ok";
    }
}
