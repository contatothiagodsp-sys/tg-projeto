using ThgOptimization.Infrastructure;
using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Painel (Visão Geral) com serviços falsos: nada acessa sensores reais, agente, cofre ou RAM do sistema.</summary>
public class DashViewModelTests
{
    private sealed class Fake
    {
        public bool Boost;
        public string? Game;
        public Func<Task>? ToggleBoostFn;
        public Func<Task<AgentResponse?>> PurgeAgentFn = () => Task.FromResult<AgentResponse?>(null);
        public Func<(bool Ok, long FreedBytes, string? Error)> PurgeLocalFn = () => (true, 256L * 1048576L, null);
        public readonly List<(string Title, string Message)> Toasts = new();
        public int OverlayToggles;
        public readonly List<string> Navigated = new();
        public Func<CryptoVault.VaultHealth> VaultFn = () => new(true, "AES-256-GCM + HKDF-SHA256 + DPAPI", 3, 0);
        public DashTelemetry Telemetry = new(null, null, null, null, null, null, null, null, false, "", null);
        public Func<Task<AgentResponse?>> AgentStatusFn = () => Task.FromResult<AgentResponse?>(null);

        public DashViewModel Vm() => new(new DashServices(
            () => Boost,
            () => Game,
            () => ToggleBoostFn != null ? ToggleBoostFn() : Task.Run(() => { Boost = !Boost; }),
            () => PurgeAgentFn(),
            () => PurgeLocalFn(),
            (t, m) => Toasts.Add((t, m)),
            () => OverlayToggles++,
            target => Navigated.Add(target),
            () => VaultFn(),
            () => Telemetry,
            () => AgentStatusFn()));
    }

    [Fact]
    public void Cofre_sem_arquivos_em_texto_claro_fica_ok()
    {
        var f = new Fake();
        var vm = f.Vm();

        vm.RefreshVault();

        Assert.Equal("Cofre seguro (3)", vm.VaultText);
        Assert.True(vm.VaultOk);
        Assert.False(vm.VaultWarn);
        Assert.Equal("AES-256-GCM + HKDF-SHA256 + DPAPI · Cifrados: 3 · Texto claro: 0", vm.VaultTip);
    }

    [Fact]
    public void Cofre_com_pendencias_ativa_alerta()
    {
        var f = new Fake
        {
            VaultFn = () => new(true, "AES-256-GCM + HKDF-SHA256 + DPAPI", 1, 2)
        };
        var vm = f.Vm();

        vm.RefreshVault();

        Assert.Equal("Cofre: 2 pendente(s)", vm.VaultText);
        Assert.False(vm.VaultOk);
        Assert.True(vm.VaultWarn);
        Assert.Equal("AES-256-GCM + HKDF-SHA256 + DPAPI · Cifrados: 1 · Texto claro: 2", vm.VaultTip);
    }

    [Fact]
    public void Cofre_sem_permissao_e_erro_generico_sao_tratados()
    {
        var f = new Fake
        {
            VaultFn = () => throw new UnauthorizedAccessException("negado")
        };
        var vm = f.Vm();

        vm.RefreshVault();

        Assert.Equal("Cofre protegido", vm.VaultText);
        Assert.True(vm.VaultOk);
        Assert.False(vm.VaultWarn);
        Assert.Equal("Criptografia AES-256-GCM + HKDF-SHA256 + DPAPI", vm.VaultTip);

        f.VaultFn = () => throw new IOException("falha de disco");
        vm.RefreshVault();
        Assert.Equal("Cofre protegido", vm.VaultText);
    }

    [Fact]
    public void Tick_formata_telemetria_e_retorna_valores_dos_sparklines()
    {
        const ulong gb = 1073741824UL;
        var f = new Fake
        {
            Telemetry = new DashTelemetry(
                CpuLoad: 42f,
                CpuTemp: 61.5f,
                CpuClockMhz: 4850f,
                GpuLoad: 88f,
                GpuTemp: 70.2f,
                GpuPowerW: 215.4f,
                Memory: new NativeSystemInfo.MemoryStatus(32UL * gb, 12UL * gb, 0, 0),
                Fps: new FrameStats(100, "cs2.exe", 240, 4.2, 165, ReadOnlyMemory<double>.Empty),
                OverlayActive: true,
                CpuName: "Ryzen 7 7800X3D",
                PrimaryGpuName: "RTX 4080")
        };
        var vm = f.Vm();

        var (cpu, gpu, ram) = vm.Tick(new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc));

        Assert.Equal(42.0, cpu);
        Assert.Equal(88.0, gpu);
        Assert.NotNull(ram);
        Assert.Equal(62.5, ram!.Value, 3);

        Assert.Equal("42 %", vm.CpuLoadText);
        Assert.Equal($"{61.5f:0.#} °C · 4850 MHz", vm.CpuDetailText);
        Assert.Equal("88 %", vm.GpuLoadText);
        Assert.Equal($"{70.2f:0.#} °C · {215.4f:0.#} W", vm.GpuDetailText);
        Assert.Equal($"{20.0:0.0} GB", vm.RamUsedText);
        Assert.Equal($"{12.0:0.0} GB livre de {32.0:0.0} GB ({62.5:0}%)", vm.RamDetailText);
        Assert.Equal("240 FPS", vm.FpsText);
        Assert.Equal($"1% low 165 · {4.2:0.0} ms", vm.FpsDetailText);
        Assert.True(vm.OverlayOn);
        Assert.Equal("Desligar Overlay", vm.OverlayButtonText);
        Assert.Equal("Ryzen 7 7800X3D · RTX 4080", vm.Subtitle);
    }

    [Fact]
    public void Tick_com_valores_nulos_mostra_placeholders()
    {
        var f = new Fake
        {
            Telemetry = new DashTelemetry(null, null, null, null, null, null, null, null, false, "Intel i9", null)
        };
        var vm = f.Vm();

        var (cpu, gpu, ram) = vm.Tick(new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc));

        Assert.Null(cpu);
        Assert.Null(gpu);
        Assert.Null(ram);
        Assert.Equal("— %", vm.CpuLoadText);
        Assert.Equal("— °C · — MHz", vm.CpuDetailText);
        Assert.Equal("— %", vm.GpuLoadText);
        Assert.Equal("— °C · — W", vm.GpuDetailText);
        Assert.Equal("— GB", vm.RamUsedText);
        Assert.Equal("— livre", vm.RamDetailText);
        Assert.Equal("—", vm.FpsText);
        Assert.Equal("Overlay desligado", vm.FpsDetailText);
        Assert.False(vm.OverlayOn);
        Assert.Equal("Ligar Overlay", vm.OverlayButtonText);
        Assert.Equal("Intel i9", vm.Subtitle);

        f.Telemetry = f.Telemetry with { OverlayActive = true };
        vm.Tick(new DateTime(2026, 12, 11, 10, 0, 5, DateTimeKind.Utc));
        Assert.Equal("Overlay ativo (aguardando jogo)", vm.FpsDetailText);
    }

    [Fact]
    public async Task Game_boost_alterna_estado_e_trata_concorrencia_e_erro()
    {
        var gate = new TaskCompletionSource();
        var calls = 0;
        var f = new Fake
        {
            ToggleBoostFn = async () =>
            {
                calls++;
                await gate.Task;
                throw new InvalidOperationException("falha simulada");
            }
        };
        var vm = f.Vm();

        vm.RefreshBoost();
        Assert.False(vm.BoostOn);
        Assert.Equal("DESLIGADO", vm.BoostStateText);
        Assert.Equal("ATIVAR GAME BOOST", vm.BoostButtonText);
        Assert.Equal("Nenhum jogo em foco no momento", vm.ActiveGameText);

        var first = vm.ToggleBoostCommand.ExecuteAsync(null);
        Assert.True(vm.TogglingBoost);
        await vm.ToggleBoostCommand.ExecuteAsync(null); // ignorada enquanto TogglingBoost == true
        Assert.Equal(1, calls);

        gate.SetResult();
        await first;
        Assert.False(vm.TogglingBoost);

        f.Boost = true;
        vm.RefreshBoost();
        Assert.True(vm.BoostOn);
        Assert.Equal("ATIVO", vm.BoostStateText);
        Assert.Equal("DESLIGAR GAME BOOST", vm.BoostButtonText);
        Assert.Equal("GAME BOOST ativo · aguardando abertura de jogo", vm.ActiveGameText);

        f.Game = "CS2";
        vm.RefreshBoost();
        Assert.Equal("Jogo ativo: CS2 (modo leve e otimizações aplicadas)", vm.ActiveGameText);
    }

    [Fact]
    public async Task Agente_atualiza_pilula_e_respeita_intervalo_de_10_segundos()
    {
        int calls = 0;
        var f = new Fake
        {
            AgentStatusFn = () =>
            {
                calls++;
                return Task.FromResult<AgentResponse?>(new AgentResponse(
                    true,
                    "ok",
                    new AgentStatusPayload(4321, 20, 14, 120, 32768, 16384, "3.1.0")));
            }
        };
        var vm = f.Vm();

        var t0 = new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);
        vm.Tick(t0);
        await Task.Delay(50);
        Assert.Equal(1, calls);
        Assert.Equal("Agente ativo (14 MB)", vm.AgentText);
        Assert.True(vm.AgentOk);
        Assert.Equal("ThgAgent PID 4321 · v3.1.0 · 14 MB privados", vm.AgentTip);

        vm.Tick(t0.AddSeconds(5));
        await Task.Delay(30);
        Assert.Equal(1, calls);

        f.AgentStatusFn = () =>
        {
            calls++;
            return Task.FromResult<AgentResponse?>(null);
        };
        vm.Tick(t0.AddSeconds(10));
        await Task.Delay(50);
        Assert.Equal(2, calls);
        Assert.Equal("Modo integrado", vm.AgentText);
        Assert.False(vm.AgentOk);
        Assert.Equal("Executando em modo portátil sem agente auxiliar separado", vm.AgentTip);
    }

    [Fact]
    public async Task Agente_evita_reentrada_e_captura_excecao()
    {
        var gate = new TaskCompletionSource<AgentResponse?>();
        int calls = 0;
        var f = new Fake
        {
            AgentStatusFn = () =>
            {
                calls++;
                return gate.Task;
            }
        };
        var vm = f.Vm();

        var first = vm.RefreshAgentStatusAsync();
        await vm.RefreshAgentStatusAsync();
        Assert.Equal(1, calls);

        gate.SetException(new IOException("pipe quebrado"));
        await first;
        Assert.Equal("Agente verificando…", vm.AgentText);
        Assert.False(vm.AgentOk);
    }

    [Fact]
    public async Task Limpar_ram_usa_agente_ou_fallback_local_e_trata_erro()
    {
        int localCalls = 0;
        var f = new Fake
        {
            PurgeAgentFn = () => Task.FromResult<AgentResponse?>(new AgentResponse(true, "ok", FreedBytes: 512L * 1048576L)),
            PurgeLocalFn = () => { localCalls++; return (true, 128L * 1048576L, null); }
        };
        var vm = f.Vm();

        await vm.PurgeRamCommand.ExecuteAsync(null);
        Assert.Equal(0, localCalls);
        Assert.Single(f.Toasts);
        Assert.Equal("Memória RAM", f.Toasts[0].Title);
        Assert.Equal($"Memória em espera limpa pelo agente: {512.0:N0} MB liberados.", f.Toasts[0].Message);

        f.PurgeAgentFn = () => Task.FromResult<AgentResponse?>(null);
        await vm.PurgeRamCommand.ExecuteAsync(null);
        Assert.Equal(1, localCalls);
        Assert.Equal($"Memória limpa: {128.0:N0} MB liberados.", f.Toasts[1].Message);

        f.PurgeLocalFn = () => (false, 0, "acesso negado");
        await vm.PurgeRamCommand.ExecuteAsync(null);
        Assert.Equal("Não foi possível limpar: acesso negado", f.Toasts[2].Message);

        f.PurgeAgentFn = () => throw new InvalidOperationException("erro inesperado");
        await vm.PurgeRamCommand.ExecuteAsync(null);
        Assert.StartsWith("Não foi possível limpar: ", f.Toasts[3].Message);
    }

    [Fact]
    public void Overlay_e_atalhos_de_navegacao_acionam_servicos()
    {
        var f = new Fake();
        var vm = f.Vm();

        Assert.False(vm.OverlayOn);
        Assert.Equal("Ligar Overlay", vm.OverlayButtonText);

        vm.ToggleOverlayCommand.Execute(null);
        Assert.Equal(1, f.OverlayToggles);
        Assert.True(vm.OverlayOn);
        Assert.Equal("Desligar Overlay", vm.OverlayButtonText);

        vm.NavigateCommand.Execute("Optimize:Turbo");
        vm.NavigateCommand.Execute("Optimize:Shield");
        vm.NavigateCommand.Execute("Optimize:Ddu");
        Assert.Equal(new[] { "Optimize:Turbo", "Optimize:Shield", "Optimize:Ddu" }, f.Navigated);
    }
}
