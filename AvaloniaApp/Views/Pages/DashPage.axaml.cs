using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using LibreHardwareMonitor.Hardware;
using ThgOptimization.Infrastructure;
using ThgOptimization.Services;

namespace ThgOptimization.Views.Pages;

public partial class DashPage : UserControl, ILazyPage
{
    private readonly AppSessionContext? _ctx;
    private readonly List<double> _cpuHist = new(40);
    private readonly List<double> _gpuHist = new(40);
    private readonly List<double> _ramHist = new(40);
    private DateTime _lastAgentCheck;

    public DashPage() => InitializeComponent();

    public DashPage(AppSessionContext ctx)
    {
        _ctx = ctx;
        InitializeComponent();
        OnActivated();
    }

    public void OnActivated()
    {
        if (_ctx == null) return;
        RefreshBoostCard();
        try
        {
            var health = CryptoVault.InspectHealth(AppSettings.Folder);
            TxtVaultPill.Text = health.PlaintextFiles == 0
                ? $"Cofre seguro ({health.EncryptedFiles})"
                : $"Cofre: {health.PlaintextFiles} pendente(s)";
            DotVault.Fill = Application.Current?.FindResource(health.PlaintextFiles == 0 ? "Good" : "Warn") as IBrush;
            ToolTip.SetTip(PillVault, $"{health.CipherSuite} · Cifrados: {health.EncryptedFiles} · Texto claro: {health.PlaintextFiles}");
        }
        catch (UnauthorizedAccessException)
        {
            TxtVaultPill.Text = "Cofre protegido";
            DotVault.Fill = Application.Current?.FindResource("Good") as IBrush;
            ToolTip.SetTip(PillVault, "Criptografia AES-256-GCM + HKDF-SHA256 + DPAPI");
        }
        OnTick();
    }

    public void OnTick()
    {
        if (_ctx == null) return;
        RefreshBoostCard();

        var m = _ctx.Monitor;
        float? cpuLoad = m.CpuLoad;
        float? cpuTemp = m.CpuTemperature;
        float? cpuClk = m.Rows.Where(r => r.HardwareType == HardwareType.Cpu && r.Type == SensorType.Clock && r.RawValue is > 100)
            .Select(r => r.RawValue).DefaultIfEmpty(null).Average();
        TxtCpuLoad.Text = cpuLoad is float cl ? $"{cl:0} %" : "— %";
        TxtCpuDetail.Text = $"{(cpuTemp is float ct ? $"{ct:0.#} °C" : "— °C")} · {(cpuClk is float cc ? $"{cc:0} MHz" : "— MHz")}";
        if (cpuLoad is float cVal) Push(_cpuHist, cVal, SparkCpu);

        float? gpuLoad = m.GpuCoreLoad;
        float? gpuTemp = m.GpuTemperature;
        float? gpuPow = m.Rows.FirstOrDefault(r => r.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel && r.Type == SensorType.Power && r.RawValue is > 0)?.RawValue;
        TxtGpuLoad.Text = gpuLoad is float gl ? $"{gl:0} %" : "— %";
        TxtGpuDetail.Text = $"{(gpuTemp is float gt ? $"{gt:0.#} °C" : "— °C")} · {(gpuPow is float gp ? $"{gp:0.#} W" : "— W")}";
        if (gpuLoad is float gVal) Push(_gpuHist, gVal, SparkGpu);

        if (NativeSystemInfo.ReadMemoryStatus() is { } ms)
        {
            double totalGb = ms.TotalPhys / 1073741824.0;
            double availGb = ms.AvailPhys / 1073741824.0;
            double usedGb = Math.Max(0, totalGb - availGb);
            double pct = totalGb > 0 ? 100.0 * usedGb / totalGb : 0;
            TxtRamUsed.Text = $"{usedGb:0.0} GB";
            TxtRamDetail.Text = $"{availGb:0.0} GB livre de {totalGb:0.0} GB ({pct:0}%)";
            Push(_ramHist, pct, SparkRam);
        }

        var fps = _ctx.Frames.GetForegroundStats();
        if (fps != null && fps.Fps > 0)
        {
            TxtFps.Text = $"{fps.Fps:0} FPS";
            TxtFpsDetail.Text = $"1% low {fps.Low1Fps:0} · {fps.FrameTimeMs:0.0} ms";
        }
        else
        {
            TxtFps.Text = "—";
            TxtFpsDetail.Text = _ctx.OverlayActive ? "Overlay ativo (aguardando jogo)" : "Overlay desligado";
        }
        BtnOverlay.Content = _ctx.OverlayActive ? "Desligar Overlay" : "Ligar Overlay";

        if (!string.IsNullOrWhiteSpace(_ctx.CpuName))
            TxtSub.Text = $"{_ctx.CpuName}{(_ctx.Gpus.Count > 0 ? " · " + _ctx.Gpus[0].Name : "")}";

        if ((DateTime.UtcNow - _lastAgentCheck).TotalSeconds >= 10)
        {
            _lastAgentCheck = DateTime.UtcNow;
            _ = RefreshAgentStatusAsync();
        }
    }

    private void RefreshBoostCard()
    {
        if (_ctx == null) return;
        bool on = _ctx.BoostActive;

        HeroBoostCard.Classes.Remove("Active");
        if (on) HeroBoostCard.Classes.Add("Active");

        BoostBadge.Background = Application.Current?.FindResource(on ? "GoodSoft" : "Hover") as IBrush;
        DotBoostState.Fill = Application.Current?.FindResource(on ? "Good" : "Muted") as IBrush;
        TxtBoostState.Foreground = Application.Current?.FindResource(on ? "Good" : "Muted") as IBrush;
        TxtBoostState.Text = on ? "ATIVO" : "DESLIGADO";

        BtnBoost.Classes.Remove("Primary");
        BtnBoost.Classes.Remove("Danger");
        BtnBoost.Classes.Add(on ? "Danger" : "Primary");
        BtnBoost.Content = on ? "DESLIGAR GAME BOOST" : "ATIVAR GAME BOOST";

        TxtActiveGame.Text = _ctx.GameMode is { Active: true, ActiveGameName: { } gn }
            ? $"Jogo ativo: {gn} (modo leve e otimizações aplicadas)"
            : on ? "GAME BOOST ativo · aguardando abertura de jogo" : "Nenhum jogo em foco no momento";
    }

    private async Task RefreshAgentStatusAsync()
    {
        var resp = await AgentClient.GetStatusAsync();
        if (resp is { Ok: true, Status: { } st })
        {
            TxtAgentPill.Text = $"Agente ativo ({st.PrivateMb} MB)";
            TxtAgentPill.Foreground = Application.Current?.FindResource("Fg") as IBrush;
            DotAgent.Fill = Application.Current?.FindResource("Good") as IBrush;
            ToolTip.SetTip(PillAgent, $"ThgAgent PID {st.Pid} · v{st.Version} · {st.PrivateMb} MB privados");
        }
        else
        {
            TxtAgentPill.Text = "Modo integrado";
            TxtAgentPill.Foreground = Application.Current?.FindResource("Muted") as IBrush;
            DotAgent.Fill = Application.Current?.FindResource("Muted") as IBrush;
            ToolTip.SetTip(PillAgent, "Executando em modo portátil sem agente auxiliar separado");
        }
    }

    private static void Push(List<double> buf, double val, Controls.SparklineControl spark)
    {
        buf.Add(val);
        if (buf.Count > 40) buf.RemoveAt(0);
        spark.Values = buf.ToArray();
    }

    private async void BtnBoost_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        BtnBoost.IsEnabled = false;
        try { await _ctx.ToggleBoostAsync(); }
        finally { BtnBoost.IsEnabled = true; RefreshBoostCard(); }
    }

    private void BtnPurgeRam_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        _ = Task.Run(async () =>
        {
            var agent = await AgentClient.PurgeStandbyRamAsync().ConfigureAwait(false);
            if (agent is { Ok: true })
            {
                _ctx.Toast("Memória RAM", $"Memória em espera limpa pelo agente: {agent.FreedBytes / 1048576.0:N0} MB liberados.");
                return;
            }
            var (ok, freed, err) = Optimizer.PurgeMemoryLists();
            _ctx.Toast("Memória RAM", ok ? $"Memória limpa: {freed / 1048576.0:N0} MB liberados." : $"Não foi possível limpar: {err}");
        });
    }

    private void BtnOverlay_Click(object? sender, RoutedEventArgs e) => _ctx?.ToggleOverlay();

    private void BtnGoTurbo_Click(object? sender, RoutedEventArgs e) => _ctx?.NavigateTo("Optimize:Turbo");
    private void BtnGoShield_Click(object? sender, RoutedEventArgs e) => _ctx?.NavigateTo("Optimize:Shield");
    private void BtnGoDdu_Click(object? sender, RoutedEventArgs e) => _ctx?.NavigateTo("Optimize:Ddu");
}
