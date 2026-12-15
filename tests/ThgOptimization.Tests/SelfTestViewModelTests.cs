using System.IO;
using System.Text;
using ThgOptimization.Core.Diagnostics;
using ThgOptimization.Infrastructure;
using ThgOptimization.ViewModels;

namespace ThgOptimization.Tests;

/// <summary>Configurações › Autoteste com provedores e serviços falsos: sem tocar o PC real.</summary>
public sealed class SelfTestViewModelTests
{
    private sealed class CoreProvider : ISelfTestProvider
    {
        public SelfTestSensorResults Sensors { get; set; } = new(
            SelfTestProbeResult.Ok("CPU: 1 sensor respondeu."),
            SelfTestProbeResult.Ok("GPU: 1 sensor respondeu."),
            SelfTestProbeResult.Ok("Placa-mãe: 1 sensor respondeu."),
            SelfTestProbeResult.Ok("Driver PawnIO ativo."));
        public SelfTestAgentResult Agent { get; set; } = new(SelfTestProbeResult.Ok("Agente respondeu."), "3.2.1");
        public SelfTestProbeResult FrameEtw { get; set; } = SelfTestProbeResult.Ok("ETW abriu e fechou.");
        public SelfTestProbeResult PresentMon { get; set; } = SelfTestProbeResult.Ok("SHA-256 confere.");
        public SelfTestProbeResult Vault { get; set; } = SelfTestProbeResult.Ok("Cofre decifrou.");
        public List<SelfTestTweakInfo> TweakList { get; set; } = new() { new SelfTestTweakInfo("power", "Plano de energia") };
        public Func<SelfTestTweakInfo, SelfTestProbeResult> ReadTweakHandler { get; set; } =
            t => SelfTestProbeResult.Ok($"Ajuste {t.Id} lido.");
        public Dictionary<SelfTestGpuApi, SelfTestProbeResult> GpuApis { get; } = new()
        {
            [SelfTestGpuApi.Adlx] = SelfTestProbeResult.Ok("ADLX presente."),
            [SelfTestGpuApi.Nvml] = SelfTestProbeResult.Ok("NVML presente."),
            [SelfTestGpuApi.Nvapi] = SelfTestProbeResult.Ok("NVAPI presente."),
        };
        public SelfTestProbeResult GameLibrary { get; set; } = SelfTestProbeResult.Ok("2 jogo(s) encontrado(s).");
        public SelfTestProbeResult PowerPlan { get; set; } = SelfTestProbeResult.Ok("Plano ativo lido.");
        public Dictionary<string, bool?> States { get; } = new(StringComparer.Ordinal);
        public Func<SelfTestTweakInfo, SelfTestProbeResult>? ApplyHandler { get; set; }
        public Func<SelfTestTweakInfo, SelfTestProbeResult>? UndoHandler { get; set; }
        public Func<SelfTestTweakInfo, SelfTestTweakState>? ReadStateHandler { get; set; }
        public List<string> Pending { get; } = new();

        public SelfTestSensorResults ReadSensors() => Sensors;
        public SelfTestAgentResult ReadAgent() => Agent;
        public SelfTestProbeResult CheckFrameEtw() => FrameEtw;
        public SelfTestProbeResult CheckPresentMon() => PresentMon;
        public SelfTestProbeResult CheckVault() => Vault;
        public IReadOnlyList<SelfTestTweakInfo> Tweaks => TweakList;
        public SelfTestProbeResult ReadTweak(SelfTestTweakInfo tweak) => ReadTweakHandler(tweak);

        public SelfTestTweakState ReadTweakState(SelfTestTweakInfo tweak)
        {
            if (ReadStateHandler != null) return ReadStateHandler(tweak);
            return States.TryGetValue(tweak.Id, out bool? value) && value is bool on
                ? SelfTestTweakState.Ok(on, on ? "Valor lido: ligado." : "Valor lido: desligado.")
                : SelfTestTweakState.Unavailable("A leitura do ajuste não retornou valor.");
        }

        public SelfTestProbeResult ApplyTweak(SelfTestTweakInfo tweak)
        {
            if (ApplyHandler != null) return ApplyHandler(tweak);
            States[tweak.Id] = true;
            return SelfTestProbeResult.Ok("Ajuste aplicado.");
        }

        public SelfTestProbeResult UndoTweak(SelfTestTweakInfo tweak)
        {
            if (UndoHandler != null) return UndoHandler(tweak);
            States[tweak.Id] = false;
            return SelfTestProbeResult.Ok("Ajuste desfeito.");
        }

        public void AcceptRoundTrip(SelfTestTweakInfo tweak) { }
        public void LeaveRoundTripPending(SelfTestTweakInfo tweak, string reason) => Pending.Add(tweak.Id);
        public SelfTestProbeResult CheckGpuApi(SelfTestGpuApi api) => GpuApis[api];
        public SelfTestProbeResult CheckGameLibrary() => GameLibrary;
        public SelfTestProbeResult CheckPowerPlan() => PowerPlan;
    }

    private sealed class StepTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;
        private long _timestamp;

        public StepTimeProvider(DateTimeOffset now) => _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public override long GetTimestamp() => Interlocked.Add(ref _timestamp, 100);
        public override long TimestampFrequency => 1000;
    }

    private static SelfTestOptions Options(params string[] sensitiveTerms) => new()
    {
        ExpectedAgentVersion = "3.2.1",
        AppVersion = "3.2.1",
        SensitiveTerms = sensitiveTerms,
        TimeProvider = new StepTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero)),
    };

    private static SelfTestReport Report(string mode, params SelfTestCheck[] checks) => new(
        mode, "3.2.1", new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero), 2500, checks);

    private static SelfTestCheck Check(string id, SelfTestStatus status, string detail) =>
        new(id, "Área", "Título " + id, status, 12, detail);

    private sealed class Fake
    {
        public Func<SelfTestReport> RunRead = () => Report(SelfTest.ReadMode, Check("um", SelfTestStatus.Ok, "ok"));
        public Func<SelfTestReport> RunRoundTrip = () => Report(SelfTest.RoundTripMode, Check("um", SelfTestStatus.Ok, "igual ao original"));
        public string Folder = "";
        public readonly List<string> Opened = new();
        public string? OpenError;
        public bool ConfirmResult = true;
        public readonly List<string> ConfirmTitles = new();
        public int ReadCalls;
        public int RoundTripCalls;
        public int ConfirmCalls;

        public SelfTestViewModel Vm() => new(new SelfTestUiServices(
            () => { ReadCalls++; return RunRead(); },
            () => { RoundTripCalls++; return RunRoundTrip(); },
            () => Folder,
            path => { Opened.Add(path); return OpenError; },
            (title, _, _, _) => { ConfirmCalls++; ConfirmTitles.Add(title); return Task.FromResult(ConfirmResult); }));
    }

    private static string TempFolder() => Path.Combine(Path.GetTempPath(), "thg-autoteste-vm-" + Guid.NewGuid().ToString("N"));

    private static void DeleteTemp(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        catch (Exception ex) { AppLog.Debug("autoteste-vm-teste", ex); }
    }

    [Fact]
    public async Task Leitura_ok_e_indisponivel_sao_aprovadas_e_salvam_json_e_texto()
    {
        var provider = new CoreProvider
        {
            Sensors = new SelfTestSensorResults(
                SelfTestProbeResult.Ok("CPU: 1 sensor respondeu."),
                SelfTestProbeResult.Unavailable("GPU ausente."),
                SelfTestProbeResult.Ok("Placa-mãe: 1 sensor respondeu."),
                SelfTestProbeResult.Ok("Driver PawnIO ativo.")),
        };
        var expected = SelfTest.RunRead(provider, Options());
        string folder = TempFolder();
        try
        {
            var f = new Fake
            {
                Folder = folder,
                RunRead = () => SelfTest.RunRead(provider, Options()),
            };
            var vm = f.Vm();

            await vm.RunReadCommand.ExecuteAsync(null);

            Assert.Equal(1, f.ReadCalls);
            Assert.False(vm.IsRunning);
            Assert.True(vm.CanRun);
            Assert.Equal(100, vm.ProgressPercent);
            Assert.Equal("Autoteste concluído.", vm.ProgressText);
            Assert.True(expected.Passed);
            Assert.Equal(expected.Total, vm.Checks.Count);
            Assert.Contains($"{expected.Total} verificações", vm.SummaryText);
            Assert.Contains($"{expected.OkCount} ok", vm.SummaryText);
            Assert.Contains("1 indisponível", vm.SummaryText);
            Assert.Equal("Resultado: sem falhas.", vm.ResultText);
            var gpu = vm.Checks.Single(c => c.Id == "sensores.gpu");
            Assert.True(gpu.IsUnavailable);
            Assert.Equal("indisponível", gpu.Result);
            Assert.True(gpu.IsOk == false && gpu.IsFailed == false);
            Assert.Equal("100 ms", gpu.DurationText);
            Assert.Contains("autoteste.json", vm.SavedText);

            string jsonPath = Path.Combine(folder, SelfTestReport.FileName);
            string textPath = Path.Combine(folder, SelfTestReport.TextFileName);
            Assert.True(File.Exists(jsonPath));
            Assert.True(File.Exists(textPath));
            Assert.Equal(expected.ToJson(), File.ReadAllText(jsonPath, Encoding.UTF8));
            Assert.Equal(expected.ToText(), File.ReadAllText(textPath, Encoding.UTF8));
        }
        finally { DeleteTemp(folder); }
    }

    [Fact]
    public async Task Falha_reprova_o_resultado_e_aparece_na_lista()
    {
        var provider = new CoreProvider
        {
            PresentMon = SelfTestProbeResult.Failed("SHA-256 diferente do fixado."),
        };
        var f = new Fake { RunRead = () => SelfTest.RunRead(provider, Options()) };
        var vm = f.Vm();
        string folder = TempFolder();
        f.Folder = folder;
        try
        {
            await vm.RunReadCommand.ExecuteAsync(null);

            Assert.False(vm.IsRunning);
            Assert.Equal("Resultado: 1 falha(s).", vm.ResultText);
            Assert.Contains("1 falhou", vm.SummaryText);
            var row = vm.Checks.Single(c => c.Id == "presentmon.sha256");
            Assert.True(row.IsFailed);
            Assert.Equal("falhou", row.Result);
            Assert.Contains("SHA-256 diferente", row.Detail);
        }
        finally { DeleteTemp(folder); }
    }

    [Fact]
    public async Task Resultado_na_interface_nao_expoe_caminho_pessoal_nem_serial()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string userFile = Path.Combine(profile, "Documentos", "oculto.txt");
        var provider = new CoreProvider
        {
            Sensors = new SelfTestSensorResults(
                SelfTestProbeResult.Ok("Lido em " + userFile + " serial SN-SECRETO-123"),
                SelfTestProbeResult.Ok("ok"),
                SelfTestProbeResult.Ok("ok"),
                SelfTestProbeResult.Ok("ok")),
            TweakList = new() { new SelfTestTweakInfo("power", "Ajuste " + userFile) },
            ReadTweakHandler = _ => SelfTestProbeResult.Ok("Detalhe " + userFile),
        };
        string folder = TempFolder();
        try
        {
            var f = new Fake
            {
                Folder = folder,
                RunRead = () => SelfTest.RunRead(provider, Options("SN-SECRETO-123")),
            };
            var vm = f.Vm();

            await vm.RunReadCommand.ExecuteAsync(null);

            string shown = vm.SummaryText + "\n" + vm.ResultText + "\n" + vm.ProgressText + "\n" + vm.SavedText + "\n" +
                           string.Join("\n", vm.Checks.Select(c => $"{c.Id}|{c.Title}|{c.Detail}|{c.Result}"));
            Assert.DoesNotContain(profile, shown, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Documentos", shown, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"C:\Users\", shown, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SN-SECRETO-123", shown, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("%PERFIL%", shown);
            Assert.Contains("[removido]", shown);
        }
        finally { DeleteTemp(folder); }
    }

    [Fact]
    public async Task Ida_e_volta_sem_confirmacao_nao_executa_e_com_confirmacao_mostra_o_resultado()
    {
        string folder = TempFolder();
        try
        {
            var f = new Fake
            {
                Folder = folder,
                ConfirmResult = false,
                RunRoundTrip = () => Report(SelfTest.RoundTripMode,
                    Check("ida_volta.power", SelfTestStatus.Ok, "Aplicou, releu ligado, desfez e releu desligado igual ao original.")),
            };
            var vm = f.Vm();

            await vm.RunRoundTripCommand.ExecuteAsync(null);

            Assert.Equal(1, f.ConfirmCalls);
            Assert.Contains("ida e volta", f.ConfirmTitles[0], StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, f.RoundTripCalls);
            Assert.Equal(0, f.ReadCalls);
            Assert.Empty(vm.Checks);
            Assert.Contains("cancelada", vm.ProgressText);
            Assert.False(File.Exists(Path.Combine(folder, SelfTestReport.FileName)));

            f.ConfirmResult = true;
            await vm.RunRoundTripCommand.ExecuteAsync(null);

            Assert.Equal(2, f.ConfirmCalls);
            Assert.Equal(1, f.RoundTripCalls);
            Assert.Single(vm.Checks);
            Assert.True(vm.Checks[0].IsOk);
            Assert.Contains("modo ida e volta", vm.SummaryText);
            Assert.Equal("Resultado: sem falhas.", vm.ResultText);
            Assert.True(File.Exists(Path.Combine(folder, SelfTestReport.FileName)));
            Assert.True(File.Exists(Path.Combine(folder, SelfTestReport.TextFileName)));
        }
        finally { DeleteTemp(folder); }
    }

    [Fact]
    public async Task Ida_e_volta_com_divergencia_mostra_falha_e_pendencia_na_lista()
    {
        var provider = new CoreProvider
        {
            TweakList = new() { new SelfTestTweakInfo("power", "Plano de energia") },
        };
        provider.States["power"] = false;
        provider.UndoHandler = _ => SelfTestProbeResult.Ok("Ajuste desfeito.");
        var f = new Fake { RunRoundTrip = () => SelfTest.RunRoundTrip(provider, confirmed: true, Options()) };
        string folder = TempFolder();
        f.Folder = folder;
        try
        {
            var vm = f.Vm();

            await vm.RunRoundTripCommand.ExecuteAsync(null);

            Assert.False(vm.IsRunning);
            Assert.Equal("Resultado: 1 falha(s).", vm.ResultText);
            var row = Assert.Single(vm.Checks);
            Assert.True(row.IsFailed);
            Assert.Contains("Divergência após desfazer", row.Detail);
            Assert.Contains("Pendência deixada na Central de Restauração", row.Detail);
            Assert.Equal(new[] { "power" }, provider.Pending);
        }
        finally { DeleteTemp(folder); }
    }

    [Fact]
    public async Task Enquanto_roda_mostra_progresso_e_bloqueia_nova_execucao()
    {
        using var started = new ManualResetEventSlim(false);
        using var release = new ManualResetEventSlim(false);
        var f = new Fake();
        f.RunRead = () =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            return Report(SelfTest.ReadMode, Check("um", SelfTestStatus.Ok, "ok"));
        };
        var vm = f.Vm();

        Task first = vm.RunReadCommand.ExecuteAsync(null);
        Assert.True(started.Wait(TimeSpan.FromSeconds(5)));
        Assert.True(vm.IsRunning);
        Assert.False(vm.CanRun);
        Assert.Contains("Executando", vm.ProgressText);
        Assert.Equal(0, vm.ProgressPercent);

        await vm.RunReadCommand.ExecuteAsync(null);
        Assert.Equal(1, f.ReadCalls);

        release.Set();
        await first;
        Assert.False(vm.IsRunning);
        Assert.True(vm.CanRun);
        Assert.Equal(100, vm.ProgressPercent);
        Assert.Equal(1, f.ReadCalls);
        Assert.Single(vm.Checks);
    }

    [Fact]
    public async Task Erro_inesperado_do_servico_vira_mensagem_sem_derrubar()
    {
        var f = new Fake { RunRead = () => throw new InvalidOperationException("falha interna do provedor") };
        var vm = f.Vm();

        await vm.RunReadCommand.ExecuteAsync(null);

        Assert.False(vm.IsRunning);
        Assert.Contains("não pôde ser executado", vm.ProgressText);
        Assert.Equal("Nenhum resultado disponível.", vm.SummaryText);
        Assert.Equal("", vm.ResultText);
        Assert.Empty(vm.Checks);
    }

    [Fact]
    public void Abrir_pasta_chama_o_servico_com_a_pasta_e_mostra_erro_quando_falha()
    {
        var f = new Fake { Folder = @"C:\pasta\do\app" };
        var vm = f.Vm();

        vm.OpenFolderCommand.Execute(null);
        Assert.Equal(new[] { f.Folder }, f.Opened);
        Assert.Equal("", vm.SavedText);

        f.OpenError = "Não foi possível abrir a pasta do app.";
        vm.OpenFolderCommand.Execute(null);
        Assert.Equal(f.OpenError, vm.SavedText);
        Assert.Equal(2, f.Opened.Count);
    }
}
