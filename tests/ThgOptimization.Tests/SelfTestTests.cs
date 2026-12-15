using System.IO;
using System.Text;
using System.Text.Json;
using ThgOptimization.Core.Diagnostics;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

public sealed class SelfTestTests
{
    private sealed class FakeProvider : ISelfTestProvider
    {
        public SelfTestSensorResults Sensors { get; set; } = new(
            SelfTestProbeResult.Ok("CPU: sensores responderam."),
            SelfTestProbeResult.Ok("GPU: sensores responderam."),
            SelfTestProbeResult.Ok("Placa-mãe: sensores responderam."),
            SelfTestProbeResult.Ok("Driver PawnIO ativo."));
        public SelfTestAgentResult Agent { get; set; } = new(SelfTestProbeResult.Ok("Agente respondeu."), "3.2.1");
        public SelfTestProbeResult FrameEtw { get; set; } = SelfTestProbeResult.Ok("Sessão ETW abriu e fechou.");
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
        public bool ThrowOnSensors { get; set; }

        public SelfTestSensorResults ReadSensors()
        {
            if (ThrowOnSensors) throw new InvalidOperationException("sensores explodiram");
            return Sensors;
        }

        public SelfTestAgentResult ReadAgent() => Agent;
        public SelfTestProbeResult CheckFrameEtw() => FrameEtw;
        public SelfTestProbeResult CheckPresentMon() => PresentMon;
        public SelfTestProbeResult CheckVault() => Vault;
        public IReadOnlyList<SelfTestTweakInfo> Tweaks => TweakList;
        public SelfTestProbeResult ReadTweak(SelfTestTweakInfo tweak) => ReadTweakHandler(tweak);
        public SelfTestProbeResult CheckGpuApi(SelfTestGpuApi api) => GpuApis.TryGetValue(api, out var result)
            ? result
            : SelfTestProbeResult.Failed("API não configurada.");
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

    private static SelfTestOptions Options(StepTimeProvider? time = null, params string[] sensitiveTerms) => new()
    {
        ExpectedAgentVersion = "3.2.1",
        AppVersion = "3.2.1",
        SensitiveTerms = sensitiveTerms,
        TimeProvider = time ?? new StepTimeProvider(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero)),
    };

    [Fact]
    public void Leitura_com_tudo_ok_gera_relatorio_aprovado_com_json_e_texto()
    {
        var provider = new FakeProvider
        {
            TweakList = new()
            {
                new SelfTestTweakInfo("power", "Plano de energia"),
                new SelfTestTweakInfo("gamemode", "Modo de Jogo"),
            },
        };
        var report = SelfTest.RunRead(provider, Options());

        Assert.True(report.Passed);
        Assert.Equal("leitura", report.Mode);
        Assert.Equal("3.2.1", report.AppVersion);
        Assert.Equal(16, report.Total);
        Assert.Equal(16, report.OkCount);
        Assert.Equal(0, report.FailedCount);
        Assert.Equal(0, report.UnavailableCount);
        Assert.Equal(0, report.SkippedCount);
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero), report.GeneratedAt);
        Assert.All(report.Checks, c =>
        {
            Assert.False(string.IsNullOrWhiteSpace(c.Id));
            Assert.False(string.IsNullOrWhiteSpace(c.Area));
            Assert.False(string.IsNullOrWhiteSpace(c.Title));
            Assert.Equal(SelfTestStatus.Ok, c.Status);
            Assert.Equal("ok", c.Result);
            Assert.True(c.DurationMs > 0);
            Assert.False(string.IsNullOrWhiteSpace(c.Detail));
        });
        Assert.Equal(new[]
        {
            "sensores.cpu", "sensores.gpu", "sensores.placa_mae", "sensores.pawnio",
            "agente.responde", "agente.versao", "frames.etw", "presentmon.sha256",
            "cofre.abre_decifra", "ajuste.power", "ajuste.gamemode",
            "gpu.adlx", "gpu.nvml", "gpu.nvapi", "jogos.biblioteca", "energia.plano",
        }, report.Checks.Select(c => c.Id).ToArray());

        string json = report.ToJson();
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("leitura", root.GetProperty("modo").GetString());
        Assert.Equal("3.2.1", root.GetProperty("versao").GetString());
        Assert.StartsWith("2026-12-14T12:00:00", root.GetProperty("geradoEm").GetString());
        var resumo = root.GetProperty("resumo");
        Assert.Equal(16, resumo.GetProperty("total").GetInt32());
        Assert.Equal(16, resumo.GetProperty("ok").GetInt32());
        Assert.Equal(0, resumo.GetProperty("falhou").GetInt32());
        Assert.Equal(0, resumo.GetProperty("indisponivel").GetInt32());
        Assert.Equal(0, resumo.GetProperty("ignorado").GetInt32());
        Assert.True(resumo.GetProperty("aprovado").GetBoolean());
        var verificacoes = root.GetProperty("verificacoes");
        Assert.Equal(16, verificacoes.GetArrayLength());
        var first = verificacoes[0];
        Assert.Equal("sensores.cpu", first.GetProperty("id").GetString());
        Assert.Equal("Sensores", first.GetProperty("area").GetString());
        Assert.Equal("Sensores da CPU", first.GetProperty("titulo").GetString());
        Assert.Equal("ok", first.GetProperty("resultado").GetString());
        Assert.True(first.GetProperty("duracaoMs").GetInt64() > 0);
        Assert.False(string.IsNullOrWhiteSpace(first.GetProperty("detalhe").GetString()));

        string text = report.ToText();
        Assert.Contains("Autoteste — modo leitura", text);
        Assert.Contains("Resumo: 16 verificações · 16 ok", text);
        Assert.Contains("Resultado: sem falhas.", text);
        Assert.Contains("[ok] Sensores · Sensores da CPU", text);
    }

    [Fact]
    public void Falha_reprova_relatorio_e_nao_impede_as_outras_verificacoes()
    {
        var provider = new FakeProvider
        {
            Sensors = new SelfTestSensorResults(
                SelfTestProbeResult.Ok("CPU ok."),
                SelfTestProbeResult.Failed("GPU não entregou leitura."),
                SelfTestProbeResult.Ok("Placa-mãe ok."),
                SelfTestProbeResult.Ok("PawnIO ok.")),
            PresentMon = SelfTestProbeResult.Failed("SHA-256 diferente do fixado."),
        };
        var report = SelfTest.RunRead(provider, Options());

        Assert.False(report.Passed);
        Assert.Equal(2, report.FailedCount);
        Assert.Equal(13, report.OkCount);
        Assert.Equal(SelfTestStatus.Failed, report.Checks.Single(c => c.Id == "sensores.gpu").Status);
        Assert.Equal("falhou", report.Checks.Single(c => c.Id == "sensores.gpu").Result);
        Assert.Equal("GPU não entregou leitura.", report.Checks.Single(c => c.Id == "sensores.gpu").Detail);
        Assert.Equal(SelfTestStatus.Ok, report.Checks.Single(c => c.Id == "sensores.cpu").Status);

        using var doc = JsonDocument.Parse(report.ToJson());
        Assert.False(doc.RootElement.GetProperty("resumo").GetProperty("aprovado").GetBoolean());
        Assert.Equal(2, doc.RootElement.GetProperty("resumo").GetProperty("falhou").GetInt32());
        Assert.Contains(doc.RootElement.GetProperty("verificacoes").EnumerateArray().ToArray(),
            e => e.GetProperty("id").GetString() == "presentmon.sha256" && e.GetProperty("resultado").GetString() == "falhou");
        Assert.Contains("Resultado: 2 falha(s).", report.ToText());
    }

    [Fact]
    public void Indisponivel_nao_e_falha_e_agente_ausente_ignora_versao()
    {
        var provider = new FakeProvider
        {
            Sensors = new SelfTestSensorResults(
                SelfTestProbeResult.Ok("CPU ok."),
                SelfTestProbeResult.Unavailable("GPU ausente."),
                SelfTestProbeResult.Unavailable("Placa-mãe sem sensores."),
                SelfTestProbeResult.Unavailable("PawnIO ausente.")),
            Agent = new SelfTestAgentResult(SelfTestProbeResult.Unavailable("Agente não está ativo."), null),
            PresentMon = SelfTestProbeResult.Unavailable("PresentMon não salvo."),
        };
        provider.GpuApis[SelfTestGpuApi.Adlx] = SelfTestProbeResult.Unavailable("ADLX ausente.");
        provider.GpuApis[SelfTestGpuApi.Nvml] = SelfTestProbeResult.Unavailable("NVML ausente.");
        provider.GpuApis[SelfTestGpuApi.Nvapi] = SelfTestProbeResult.Unavailable("NVAPI ausente.");

        var report = SelfTest.RunRead(provider, Options());

        Assert.True(report.Passed);
        Assert.Equal(0, report.FailedCount);
        Assert.Equal(8, report.UnavailableCount);
        Assert.Equal(1, report.SkippedCount);
        var version = report.Checks.Single(c => c.Id == "agente.versao");
        Assert.Equal(SelfTestStatus.Skipped, version.Status);
        Assert.Equal("ignorado", version.Result);
        Assert.Contains("versão não conferida", version.Detail);
        Assert.Equal("indisponível", report.Checks.Single(c => c.Id == "gpu.adlx").Result);

        using var doc = JsonDocument.Parse(report.ToJson());
        var resumo = doc.RootElement.GetProperty("resumo");
        Assert.True(resumo.GetProperty("aprovado").GetBoolean());
        Assert.Equal(8, resumo.GetProperty("indisponivel").GetInt32());
        Assert.Equal(1, resumo.GetProperty("ignorado").GetInt32());
        Assert.Contains("[indisponível] Drivers de vídeo · ADLX (AMD)", report.ToText());
        Assert.Contains("[ignorado] Agente · Versão do agente", report.ToText());
    }

    [Fact]
    public void Agente_em_versao_diferente_ou_sem_versao_falha()
    {
        var provider = new FakeProvider
        {
            Agent = new SelfTestAgentResult(SelfTestProbeResult.Ok("Agente respondeu."), "3.0.0"),
        };
        var report = SelfTest.RunRead(provider, Options());
        var version = report.Checks.Single(c => c.Id == "agente.versao");
        Assert.False(report.Passed);
        Assert.Equal(SelfTestStatus.Failed, version.Status);
        Assert.Contains("3.0.0", version.Detail);
        Assert.Contains("3.2.1", version.Detail);

        provider.Agent = new SelfTestAgentResult(SelfTestProbeResult.Ok("Agente respondeu."), null);
        var semVersao = SelfTest.RunRead(provider, Options());
        Assert.Equal(SelfTestStatus.Failed, semVersao.Checks.Single(c => c.Id == "agente.versao").Status);
        Assert.Contains("sem informar a versão", semVersao.Checks.Single(c => c.Id == "agente.versao").Detail);
    }

    [Fact]
    public void Cada_ajuste_e_lido_e_excecao_vira_falha_sem_parar_os_outros()
    {
        var provider = new FakeProvider
        {
            TweakList = new()
            {
                new SelfTestTweakInfo("um", "Ajuste um"),
                new SelfTestTweakInfo("dois", "Ajuste dois"),
                new SelfTestTweakInfo("tres", "Ajuste três"),
            },
            ReadTweakHandler = t => t.Id switch
            {
                "um" => SelfTestProbeResult.Ok("Valor lido: ligado."),
                "dois" => throw new InvalidOperationException("leitura explodiu"),
                "tres" => SelfTestProbeResult.Unavailable("não retornou valor"),
                _ => SelfTestProbeResult.Failed("inesperado"),
            },
        };
        var report = SelfTest.RunRead(provider, Options());

        Assert.False(report.Passed);
        Assert.Equal(SelfTestStatus.Ok, report.Checks.Single(c => c.Id == "ajuste.um").Status);
        var dois = report.Checks.Single(c => c.Id == "ajuste.dois");
        Assert.Equal(SelfTestStatus.Failed, dois.Status);
        Assert.Contains("leitura explodiu", dois.Detail);
        Assert.Equal(SelfTestStatus.Unavailable, report.Checks.Single(c => c.Id == "ajuste.tres").Status);
        Assert.Equal(SelfTestStatus.Ok, report.Checks.Single(c => c.Id == "energia.plano").Status);
    }

    [Fact]
    public void Excecao_no_provedor_de_sensores_vira_falha_nas_quatro_verificacoes()
    {
        var provider = new FakeProvider { ThrowOnSensors = true };
        var report = SelfTest.RunRead(provider, Options());

        Assert.False(report.Passed);
        Assert.Equal(4, report.FailedCount);
        foreach (string id in new[] { "sensores.cpu", "sensores.gpu", "sensores.placa_mae", "sensores.pawnio" })
        {
            var check = report.Checks.Single(c => c.Id == id);
            Assert.Equal(SelfTestStatus.Failed, check.Status);
            Assert.Contains("sensores explodiram", check.Detail);
        }
        Assert.Equal(SelfTestStatus.Ok, report.Checks.Single(c => c.Id == "agente.responde").Status);
    }

    [Fact]
    public void Saida_nao_contem_dado_pessoal()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string userFile = Path.Combine(profile, "Documentos", "relatorio.txt");
        var provider = new FakeProvider
        {
            Sensors = new SelfTestSensorResults(
                SelfTestProbeResult.Ok("Arquivo lido em " + userFile),
                SelfTestProbeResult.Ok(@"Caminho C:\Users\Fulano\AppData\Local\segredo.txt"),
                SelfTestProbeResult.Ok("Serial SN-ABC-98765"),
                SelfTestProbeResult.Ok("ok")),
            TweakList = new() { new SelfTestTweakInfo("power", "Ajuste de " + Path.Combine(profile, "nome.txt")) },
            ReadTweakHandler = _ => SelfTestProbeResult.Ok("Detalhe " + userFile + " serial SN-ABC-98765"),
        };
        var report = SelfTest.RunRead(provider, Options(null, "SN-ABC-98765"));

        string json = report.ToJson();
        string text = report.ToText();
        foreach (string output in new[] { json, text })
        {
            Assert.DoesNotContain(profile, output, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Fulano", output, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Documentos", output, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"C:\Users\", output, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SN-ABC-98765", output, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains("%PERFIL%", json);
        Assert.Contains("[removido]", json);
        Assert.DoesNotContain("\"serial\"", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Relatorio_salvo_em_json_e_texto_no_caminho_informado()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thg-autoteste-" + Guid.NewGuid().ToString("N"));
        try
        {
            var report = SelfTest.RunRead(new FakeProvider(), Options());
            string jsonPath = Path.Combine(dir, SelfTestReport.FileName);
            string textPath = Path.Combine(dir, SelfTestReport.TextFileName);
            report.SaveJson(jsonPath);
            report.SaveText(textPath);

            Assert.True(File.Exists(jsonPath));
            Assert.True(File.Exists(textPath));
            Assert.Equal(report.ToJson(), File.ReadAllText(jsonPath, Encoding.UTF8));
            Assert.Equal(report.ToText(), File.ReadAllText(textPath, Encoding.UTF8));
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath, Encoding.UTF8));
            Assert.Equal("leitura", doc.RootElement.GetProperty("modo").GetString());
            Assert.Equal(report.Total, doc.RootElement.GetProperty("verificacoes").GetArrayLength());
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
            catch (Exception ex) { AppLog.Debug("autoteste-teste", ex); }
        }
    }
}
