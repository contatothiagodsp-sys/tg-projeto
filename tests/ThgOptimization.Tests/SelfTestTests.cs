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
        public Dictionary<string, bool?> TweakStates { get; } = new(StringComparer.Ordinal);
        public List<string> RoundTripCalls { get; } = new();
        public List<string> PendingTweaks { get; } = new();
        public Func<SelfTestTweakInfo, SelfTestProbeResult>? ApplyHandler { get; set; }
        public Func<SelfTestTweakInfo, SelfTestProbeResult>? UndoHandler { get; set; }
        public Func<SelfTestTweakInfo, SelfTestTweakState>? ReadStateHandler { get; set; }
        public string? LastPendingReason { get; private set; }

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

        public SelfTestTweakState ReadTweakState(SelfTestTweakInfo tweak)
        {
            RoundTripCalls.Add("ler:" + tweak.Id);
            if (ReadStateHandler != null) return ReadStateHandler(tweak);
            return TweakStates.TryGetValue(tweak.Id, out bool? value) && value is bool on
                ? SelfTestTweakState.Ok(on, on ? "Valor lido: ligado." : "Valor lido: desligado.")
                : SelfTestTweakState.Unavailable("A leitura do ajuste não retornou valor.");
        }

        public SelfTestProbeResult ApplyTweak(SelfTestTweakInfo tweak)
        {
            RoundTripCalls.Add("aplicar:" + tweak.Id);
            if (ApplyHandler != null) return ApplyHandler(tweak);
            TweakStates[tweak.Id] = true;
            return SelfTestProbeResult.Ok("Ajuste aplicado.");
        }

        public SelfTestProbeResult UndoTweak(SelfTestTweakInfo tweak)
        {
            RoundTripCalls.Add("desfazer:" + tweak.Id);
            if (UndoHandler != null) return UndoHandler(tweak);
            TweakStates[tweak.Id] = false;
            return SelfTestProbeResult.Ok("Ajuste desfeito.");
        }

        public void AcceptRoundTrip(SelfTestTweakInfo tweak) => RoundTripCalls.Add("confirmar:" + tweak.Id);

        public void LeaveRoundTripPending(SelfTestTweakInfo tweak, string reason)
        {
            RoundTripCalls.Add("pendencia:" + tweak.Id);
            PendingTweaks.Add(tweak.Id);
            LastPendingReason = reason;
        }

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
    public void Ida_e_volta_exige_confirmacao_explicita_e_nao_toca_no_provedor()
    {
        var provider = new FakeProvider
        {
            TweakList = new() { new SelfTestTweakInfo("power", "Plano de energia") },
        };
        provider.TweakStates["power"] = false;

        var report = SelfTest.RunRoundTrip(provider, confirmed: false, Options());

        Assert.True(report.Passed);
        Assert.Equal("ida_volta", report.Mode);
        Assert.Single(report.Checks);
        var check = report.Checks[0];
        Assert.Equal("ida_volta.confirmacao", check.Id);
        Assert.Equal("Ida e volta", check.Area);
        Assert.Equal(SelfTestStatus.Skipped, check.Status);
        Assert.Equal("ignorado", check.Result);
        Assert.Contains("confirmação explícita", check.Detail);
        Assert.Empty(provider.RoundTripCalls);
        Assert.Empty(provider.PendingTweaks);
        Assert.Equal("ida_volta", JsonDocument.Parse(report.ToJson()).RootElement.GetProperty("modo").GetString());
        Assert.Contains("Autoteste — modo ida e volta", report.ToText());
    }

    [Fact]
    public void Ida_e_volta_ok_aplica_rele_desfaz_rele_confirma_e_volta_ao_original()
    {
        var provider = new FakeProvider
        {
            TweakList = new()
            {
                new SelfTestTweakInfo("power", "Plano de energia"),
                new SelfTestTweakInfo("gamemode", "Modo de Jogo"),
            },
        };
        provider.TweakStates["power"] = false;
        provider.TweakStates["gamemode"] = false;

        var report = SelfTest.RunRoundTrip(provider, confirmed: true, Options());

        Assert.True(report.Passed);
        Assert.Equal("ida_volta", report.Mode);
        Assert.Equal(2, report.Total);
        Assert.Equal(2, report.OkCount);
        Assert.Equal(0, report.FailedCount);
        Assert.Equal(0, report.UnavailableCount);
        Assert.Equal(0, report.SkippedCount);
        Assert.All(report.Checks, c =>
        {
            Assert.StartsWith("ida_volta.", c.Id);
            Assert.Equal("Ida e volta", c.Area);
            Assert.Equal(SelfTestStatus.Ok, c.Status);
            Assert.True(c.DurationMs > 0);
            Assert.Contains("igual ao original", c.Detail);
        });
        Assert.Equal(new[]
        {
            "ler:power", "aplicar:power", "ler:power", "desfazer:power", "ler:power", "confirmar:power",
            "ler:gamemode", "aplicar:gamemode", "ler:gamemode", "desfazer:gamemode", "ler:gamemode", "confirmar:gamemode",
        }, provider.RoundTripCalls);
        Assert.False(provider.TweakStates["power"]);
        Assert.False(provider.TweakStates["gamemode"]);
        Assert.Empty(provider.PendingTweaks);

        using var doc = JsonDocument.Parse(report.ToJson());
        var root = doc.RootElement;
        Assert.Equal("ida_volta", root.GetProperty("modo").GetString());
        Assert.Equal(2, root.GetProperty("resumo").GetProperty("total").GetInt32());
        Assert.Equal(2, root.GetProperty("resumo").GetProperty("ok").GetInt32());
        Assert.True(root.GetProperty("resumo").GetProperty("aprovado").GetBoolean());
        Assert.Equal("ida_volta.power", root.GetProperty("verificacoes")[0].GetProperty("id").GetString());
        string text = report.ToText();
        Assert.Contains("Autoteste — modo ida e volta", text);
        Assert.Contains("Resumo: 2 verificações · 2 ok", text);
        Assert.Contains("[ok] Ida e volta · Plano de energia", text);
    }

    [Fact]
    public void Ida_e_volta_ignora_ajustes_com_reinicio_ou_seguranca_diferente_de_safe()
    {
        var provider = new FakeProvider
        {
            TweakList = new()
            {
                new SelfTestTweakInfo("ok", "Ajuste seguro"),
                new SelfTestTweakInfo("restart", "Exige reiniciar") { NeedsRestart = true },
                new SelfTestTweakInfo("moderado", "Moderado") { Safety = TweakSafety.Moderate },
                new SelfTestTweakInfo("avancado", "Avançado") { Safety = TweakSafety.Advanced },
                new SelfTestTweakInfo("reinicia_moderado", "Os dois") { NeedsRestart = true, Safety = TweakSafety.Moderate },
            },
        };
        provider.TweakStates["ok"] = false;

        var report = SelfTest.RunRoundTrip(provider, confirmed: true, Options());

        Assert.True(report.Passed);
        Assert.Equal(1, report.OkCount);
        Assert.Equal(4, report.SkippedCount);
        Assert.Equal(0, report.FailedCount);
        Assert.Contains("reiniciar", report.Checks.Single(c => c.Id == "ida_volta.restart").Detail);
        Assert.Contains("não é Safe", report.Checks.Single(c => c.Id == "ida_volta.moderado").Detail);
        Assert.Contains("não é Safe", report.Checks.Single(c => c.Id == "ida_volta.avancado").Detail);
        Assert.Contains("reiniciar", report.Checks.Single(c => c.Id == "ida_volta.reinicia_moderado").Detail);
        Assert.Contains("não é Safe", report.Checks.Single(c => c.Id == "ida_volta.reinicia_moderado").Detail);
        Assert.Equal(new[] { "ler:ok", "aplicar:ok", "ler:ok", "desfazer:ok", "ler:ok", "confirmar:ok" }, provider.RoundTripCalls);
    }

    [Fact]
    public void Ida_e_volta_indisponivel_e_ja_ligado_nao_sao_falha()
    {
        var provider = new FakeProvider
        {
            TweakList = new()
            {
                new SelfTestTweakInfo("sem_valor", "Sem valor"),
                new SelfTestTweakInfo("ja_ligado", "Já ligado"),
            },
        };
        provider.TweakStates["ja_ligado"] = true;

        var report = SelfTest.RunRoundTrip(provider, confirmed: true, Options());

        Assert.True(report.Passed);
        Assert.Equal(0, report.FailedCount);
        Assert.Equal(1, report.UnavailableCount);
        Assert.Equal(1, report.SkippedCount);
        var semValor = report.Checks.Single(c => c.Id == "ida_volta.sem_valor");
        Assert.Equal(SelfTestStatus.Unavailable, semValor.Status);
        Assert.Equal("indisponível", semValor.Result);
        Assert.Contains("não retornou valor", semValor.Detail);
        var jaLigado = report.Checks.Single(c => c.Id == "ida_volta.ja_ligado");
        Assert.Equal(SelfTestStatus.Skipped, jaLigado.Status);
        Assert.Contains("já está ligado", jaLigado.Detail);
        Assert.Equal(new[] { "ler:sem_valor", "ler:ja_ligado" }, provider.RoundTripCalls);
    }

    [Fact]
    public void Ida_e_volta_falha_ao_ler_ou_ao_aplicar_reprova_e_segue_os_outros()
    {
        var provider = new FakeProvider
        {
            TweakList = new()
            {
                new SelfTestTweakInfo("leitura", "Leitura explode"),
                new SelfTestTweakInfo("aplicar", "Aplicar recusa"),
                new SelfTestTweakInfo("ok", "Segue"),
            },
        };
        provider.TweakStates["aplicar"] = false;
        provider.TweakStates["ok"] = false;
        provider.ReadStateHandler = t => t.Id == "leitura"
            ? throw new InvalidOperationException("leitura explodiu")
            : provider.TweakStates.TryGetValue(t.Id, out bool? value) && value is bool on
                ? SelfTestTweakState.Ok(on, on ? "Valor lido: ligado." : "Valor lido: desligado.")
                : SelfTestTweakState.Unavailable("sem valor");
        provider.ApplyHandler = t => t.Id == "aplicar"
            ? SelfTestProbeResult.Failed("aplicação recusou")
            : (provider.TweakStates[t.Id] = true) == true
                ? SelfTestProbeResult.Ok("Ajuste aplicado.")
                : SelfTestProbeResult.Failed("inesperado");

        var report = SelfTest.RunRoundTrip(provider, confirmed: true, Options());

        Assert.False(report.Passed);
        Assert.Equal(2, report.FailedCount);
        Assert.Equal(1, report.OkCount);
        Assert.Contains("leitura explodiu", report.Checks.Single(c => c.Id == "ida_volta.leitura").Detail);
        Assert.Contains("aplicação recusou", report.Checks.Single(c => c.Id == "ida_volta.aplicar").Detail);
        Assert.Equal(SelfTestStatus.Ok, report.Checks.Single(c => c.Id == "ida_volta.ok").Status);
        Assert.Equal(new[]
        {
            "ler:leitura",
            "ler:aplicar", "aplicar:aplicar", "desfazer:aplicar", "ler:aplicar", "confirmar:aplicar",
            "ler:ok", "aplicar:ok", "ler:ok", "desfazer:ok", "ler:ok", "confirmar:ok",
        }, provider.RoundTripCalls);
        Assert.Empty(provider.PendingTweaks);
    }

    [Fact]
    public void Ida_e_volta_para_na_primeira_divergencia_ao_aplicar_e_deixa_pendencia()
    {
        var provider = new FakeProvider
        {
            TweakList = new()
            {
                new SelfTestTweakInfo("um", "Primeiro"),
                new SelfTestTweakInfo("dois", "Segundo"),
            },
        };
        provider.TweakStates["um"] = false;
        provider.TweakStates["dois"] = false;
        provider.ApplyHandler = t => SelfTestProbeResult.Ok("Ajuste aplicado.");

        var report = SelfTest.RunRoundTrip(provider, confirmed: true, Options());

        Assert.False(report.Passed);
        Assert.Single(report.Checks);
        var check = report.Checks[0];
        Assert.Equal("ida_volta.um", check.Id);
        Assert.Equal(SelfTestStatus.Failed, check.Status);
        Assert.Contains("Divergência após aplicar", check.Detail);
        Assert.Contains("Pendência deixada na Central de Restauração", check.Detail);
        Assert.Equal(new[] { "um" }, provider.PendingTweaks);
        Assert.Contains("Divergência após aplicar", provider.LastPendingReason);
        Assert.Equal(new[] { "ler:um", "aplicar:um", "ler:um", "pendencia:um" }, provider.RoundTripCalls);
        Assert.DoesNotContain(provider.RoundTripCalls, c => c.Contains("dois"));
    }

    [Fact]
    public void Ida_e_volta_para_na_primeira_divergencia_ao_desfazer_e_deixa_pendencia()
    {
        var provider = new FakeProvider
        {
            TweakList = new()
            {
                new SelfTestTweakInfo("um", "Primeiro"),
                new SelfTestTweakInfo("dois", "Segundo"),
            },
        };
        provider.TweakStates["um"] = false;
        provider.TweakStates["dois"] = false;
        provider.UndoHandler = _ => SelfTestProbeResult.Ok("Ajuste desfeito.");

        var report = SelfTest.RunRoundTrip(provider, confirmed: true, Options());

        Assert.False(report.Passed);
        Assert.Single(report.Checks);
        var check = report.Checks[0];
        Assert.Equal("ida_volta.um", check.Id);
        Assert.Equal(SelfTestStatus.Failed, check.Status);
        Assert.Contains("Divergência após desfazer", check.Detail);
        Assert.Contains("esperado desligado (original), lido ligado", check.Detail);
        Assert.Contains("Pendência deixada na Central de Restauração", check.Detail);
        Assert.Equal(new[] { "um" }, provider.PendingTweaks);
        Assert.Equal(new[] { "ler:um", "aplicar:um", "ler:um", "desfazer:um", "ler:um", "pendencia:um" }, provider.RoundTripCalls);
        Assert.DoesNotContain(provider.RoundTripCalls, c => c.Contains("dois"));
    }

    [Fact]
    public void Ida_e_volta_nao_contem_dado_pessoal()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string userFile = Path.Combine(profile, "Documentos", "relatorio.txt");
        var provider = new FakeProvider
        {
            TweakList = new()
            {
                new SelfTestTweakInfo("um", "Ajuste de " + Path.Combine(profile, "nome.txt")),
            },
        };
        provider.TweakStates["um"] = false;
        provider.ReadStateHandler = t =>
            provider.RoundTripCalls.Count == 1
                ? SelfTestTweakState.Ok(false, "Original lido em " + userFile)
                : SelfTestTweakState.Failed("Falhou em " + userFile + " serial SN-ABC-98765");
        provider.ApplyHandler = _ => SelfTestProbeResult.Ok("Aplicado em " + userFile);

        var report = SelfTest.RunRoundTrip(provider, confirmed: true, Options(null, "SN-ABC-98765"));

        string json = report.ToJson();
        string text = report.ToText();
        foreach (string output in new[] { json, text })
        {
            Assert.DoesNotContain(profile, output, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Documentos", output, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"C:\Users\", output, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SN-ABC-98765", output, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains("%PERFIL%", json);
        Assert.Contains("[removido]", json);
        Assert.Equal(new[] { "um" }, provider.PendingTweaks);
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
