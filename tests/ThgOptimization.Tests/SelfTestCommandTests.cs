using System.IO;
using System.Text;
using System.Text.Json;
using ThgOptimization.Core.Diagnostics;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

public sealed class SelfTestCommandTests
{
    private sealed class FakeProvider : ISelfTestProvider
    {
        public SelfTestSensorResults Sensors { get; set; } = new(
            SelfTestProbeResult.Ok("CPU: sensores responderam."),
            SelfTestProbeResult.Unavailable("GPU: hardware não encontrado."),
            SelfTestProbeResult.Unavailable("Placa-mãe: hardware não encontrado."),
            SelfTestProbeResult.Unavailable("Driver PawnIO não encontrado ou parado."));
        public SelfTestAgentResult Agent { get; set; } = new(
            SelfTestProbeResult.Unavailable("Agente não respondeu (não está ativo ou não está instalado)."), null);
        public SelfTestProbeResult FrameEtw { get; set; } = SelfTestProbeResult.Unavailable("A sessão ETW de frames exige administrador.");
        public SelfTestProbeResult PresentMon { get; set; } = SelfTestProbeResult.Unavailable("PresentMon não está salvo neste PC.");
        public SelfTestProbeResult Vault { get; set; } = SelfTestProbeResult.Unavailable("Cofre ainda não tem chave local neste usuário.");
        public SelfTestProbeResult GpuApi { get; set; } = SelfTestProbeResult.Unavailable("Ausente (normal em PC sem a placa).");
        public SelfTestProbeResult GameLibrary { get; set; } = SelfTestProbeResult.Ok("0 jogo(s) encontrado(s).");
        public SelfTestProbeResult PowerPlan { get; set; } = SelfTestProbeResult.Ok("Plano de energia ativo lido.");

        public SelfTestSensorResults ReadSensors() => Sensors;
        public SelfTestAgentResult ReadAgent() => Agent;
        public SelfTestProbeResult CheckFrameEtw() => FrameEtw;
        public SelfTestProbeResult CheckPresentMon() => PresentMon;
        public SelfTestProbeResult CheckVault() => Vault;
        public IReadOnlyList<SelfTestTweakInfo> Tweaks => Array.Empty<SelfTestTweakInfo>();
        public SelfTestProbeResult ReadTweak(SelfTestTweakInfo tweak) => SelfTestProbeResult.Ok("lido");
        public SelfTestTweakState ReadTweakState(SelfTestTweakInfo tweak) => SelfTestTweakState.Ok(false, "lido");
        public SelfTestProbeResult ApplyTweak(SelfTestTweakInfo tweak) => SelfTestProbeResult.Ok("aplicado");
        public SelfTestProbeResult UndoTweak(SelfTestTweakInfo tweak) => SelfTestProbeResult.Ok("desfeito");
        public void AcceptRoundTrip(SelfTestTweakInfo tweak) { }
        public void LeaveRoundTripPending(SelfTestTweakInfo tweak, string reason) { }
        public SelfTestProbeResult CheckGpuApi(SelfTestGpuApi api) => GpuApi;
        public SelfTestProbeResult CheckGameLibrary() => GameLibrary;
        public SelfTestProbeResult CheckPowerPlan() => PowerPlan;
    }

    private static SelfTestOptions Options(params string[] sensitiveTerms) => new()
    {
        ExpectedAgentVersion = "3.2.1",
        AppVersion = "3.2.1",
        SensitiveTerms = sensitiveTerms,
    };

    private static string TempFile(string name = "autoteste.json") =>
        Path.Combine(Path.GetTempPath(), "thg-autoteste-cli-" + Guid.NewGuid().ToString("N"), name);

    private static void Cleanup(string path)
    {
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (Exception ex) { AppLog.Debug("autoteste-cli-teste", ex); }
    }

    [Fact]
    public void Leitura_com_ok_e_indisponivel_grava_json_imprime_resumo_e_sai_com_zero()
    {
        string path = TempFile();
        try
        {
            var provider = new FakeProvider();
            var output = new StringWriter();
            var error = new StringWriter();
            int code = SelfTestCommand.Run(new[] { "--autoteste", path }, () => provider, output, error, Options());

            Assert.Equal(SelfTestCommand.ExitOk, code);
            Assert.True(File.Exists(path));
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            Assert.Equal("leitura", doc.RootElement.GetProperty("modo").GetString());
            Assert.True(doc.RootElement.GetProperty("resumo").GetProperty("aprovado").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("resumo").GetProperty("indisponivel").GetInt32() > 0);
            Assert.Equal(0, doc.RootElement.GetProperty("resumo").GetProperty("falhou").GetInt32());

            string text = output.ToString();
            Assert.Contains("Autoteste — modo leitura", text);
            Assert.Contains("indisponível", text);
            Assert.Contains("Resultado: sem falhas.", text);
            Assert.Equal("", error.ToString());
        }
        finally { Cleanup(path); }
    }

    [Fact]
    public void Falha_em_verificacao_grava_json_e_sai_com_um()
    {
        string path = TempFile();
        try
        {
            var provider = new FakeProvider { PowerPlan = SelfTestProbeResult.Failed("Não foi possível ler o plano de energia ativo.") };
            var output = new StringWriter();
            var error = new StringWriter();
            int code = SelfTestCommand.Run(new[] { "--autoteste", path }, () => provider, output, error, Options());

            Assert.Equal(SelfTestCommand.ExitFailed, code);
            Assert.True(File.Exists(path));
            using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            Assert.False(doc.RootElement.GetProperty("resumo").GetProperty("aprovado").GetBoolean());
            Assert.Equal(1, doc.RootElement.GetProperty("resumo").GetProperty("falhou").GetInt32());
            Assert.Contains("Resultado: 1 falha(s).", output.ToString());
            Assert.Equal("", error.ToString());
        }
        finally { Cleanup(path); }
    }

    [Fact]
    public void Argumento_ausente_vazio_ou_outra_opcao_sai_com_um_sem_executar_provedor()
    {
        int created = 0;
        ISelfTestProvider Factory() { created++; return new FakeProvider(); }
        var cases = new[]
        {
            new[] { "--autoteste" },
            new[] { "--autoteste", "" },
            new[] { "--autoteste", "   " },
            new[] { "--autoteste", "--outra" },
        };
        foreach (string[] args in cases)
        {
            var output = new StringWriter();
            var error = new StringWriter();
            int code = SelfTestCommand.Run(args, Factory, output, error, Options());
            Assert.Equal(SelfTestCommand.ExitFailed, code);
            Assert.Equal(0, created);
            Assert.Contains("Uso:", error.ToString());
        }
    }

    [Fact]
    public void Falha_ao_gravar_arquivo_sai_com_um_sem_expor_o_caminho()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thg-autoteste-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();
            int code = SelfTestCommand.Run(new[] { "--autoteste", dir }, () => new FakeProvider(), output, error, Options());

            Assert.Equal(SelfTestCommand.ExitFailed, code);
            Assert.Contains("Não foi possível gravar o arquivo do autoteste.", error.ToString());
            Assert.DoesNotContain(dir, error.ToString(), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("", output.ToString());
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (Exception ex) { AppLog.Debug("autoteste-cli-teste", ex); }
        }
    }

    [Fact]
    public void Saida_e_arquivo_nao_contem_dado_pessoal()
    {
        string path = TempFile();
        try
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string userFile = Path.Combine(profile, "Documentos", "relatorio.txt");
            var provider = new FakeProvider
            {
                PowerPlan = SelfTestProbeResult.Failed("Plano lido em " + userFile + " serial SN-ABC-98765"),
            };
            var output = new StringWriter();
            int code = SelfTestCommand.Run(new[] { "--autoteste", path }, () => provider, output, new StringWriter(),
                Options("SN-ABC-98765"));

            Assert.Equal(SelfTestCommand.ExitFailed, code);
            string json = File.ReadAllText(path, Encoding.UTF8);
            string text = output.ToString();
            foreach (string captured in new[] { json, text })
            {
                Assert.DoesNotContain(profile, captured, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(@"C:\Users\", captured, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("SN-ABC-98765", captured, StringComparison.OrdinalIgnoreCase);
            }
            Assert.Contains("%PERFIL%", json);
            Assert.Contains("%PERFIL%", text);
        }
        finally { Cleanup(path); }
    }

    [Fact]
    public void Flag_e_caminho_sao_lidos_no_padrao_do_worker()
    {
        Assert.False(SelfTestCommand.Matches(new[] { "--ddu-worker" }));
        Assert.True(SelfTestCommand.Matches(new[] { "--autoteste", "saida.json" }));
        Assert.True(SelfTestCommand.TryGetOutputPath(new[] { "--outra", "--autoteste", "saida.json" }, out string? path));
        Assert.Equal("saida.json", path);
        Assert.False(SelfTestCommand.TryGetOutputPath(new[] { "--autoteste" }, out _));
    }
}
