using System.IO;
using System.Text;
using System.Text.Json;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

/// <summary>
/// A-046: o resultado do IPC discrimina ausência, prazo, cancelamento e resposta inválida, preservando o formato antigo
/// do agente 3.2.1. Tudo com transporte e stream falsos, sem tocar no agente instalado.
/// </summary>
public sealed class AgentIpcResultTests
{
    [Fact]
    public async Task Ausencia_no_transporte_falso_da_categoria_Unavailable()
    {
        var result = await AgentClient.SendResultAsync(
            "ping",
            args: null,
            pipeName: "thg-fake-ausente",
            timeoutMs: 500,
            ct: CancellationToken.None,
            connect: (_, _) => throw new IOException("pipe ausente"));

        Assert.Equal(AgentIpcOutcome.Unavailable, result.Outcome);
        Assert.Null(result.Response);
    }

    [Fact]
    public async Task Fim_do_stream_sem_resposta_da_categoria_InvalidResponse()
    {
        await using var stream = new ScriptedStream([]);
        var result = await AgentClient.ExchangeAsync(stream, "ping", args: null, timeoutMs: 500, ct: CancellationToken.None);

        Assert.Equal(AgentIpcOutcome.InvalidResponse, result.Outcome);
        Assert.Null(result.Response);
    }

    [Fact]
    public async Task Resposta_json_invalida_da_categoria_InvalidResponse()
    {
        await using var stream = new ScriptedStream(Encoding.UTF8.GetBytes("{isto-nao-e-json\n"));
        var result = await AgentClient.ExchangeAsync(stream, "ping", args: null, timeoutMs: 500, ct: CancellationToken.None);

        Assert.Equal(AgentIpcOutcome.InvalidResponse, result.Outcome);
        Assert.Null(result.Response);
    }

    [Fact]
    public async Task Prazo_sem_resposta_da_categoria_Timeout()
    {
        await using var stream = new ScriptedStream([], stallRead: true);
        var result = await AgentClient.ExchangeAsync(stream, "ping", args: null, timeoutMs: 100, ct: CancellationToken.None);

        Assert.Equal(AgentIpcOutcome.Timeout, result.Outcome);
        Assert.Null(result.Response);
    }

    [Fact]
    public async Task Cancelamento_externo_da_categoria_Canceled()
    {
        await using var stream = new ScriptedStream([], stallRead: true);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var result = await AgentClient.ExchangeAsync(stream, "ping", args: null, timeoutMs: 5000, ct: cts.Token);

        Assert.Equal(AgentIpcOutcome.Canceled, result.Outcome);
        Assert.Null(result.Response);
    }

    [Fact]
    public async Task Mensagem_valida_da_categoria_Ok()
    {
        await using var stream = new ScriptedStream(Encoding.UTF8.GetBytes("{\"ok\":true,\"message\":\"pong\"}\n"));
        var result = await AgentClient.ExchangeAsync(stream, "ping", args: null, timeoutMs: 500, ct: CancellationToken.None);

        Assert.Equal(AgentIpcOutcome.Ok, result.Outcome);
        Assert.NotNull(result.Response);
        Assert.True(result.Response!.Ok);
        Assert.Equal("pong", result.Response.Message);
        Assert.Contains("\"command\":\"ping\"", stream.WrittenText);
    }

    [Fact]
    public async Task Resposta_no_formato_do_agente_3_2_1_e_aceita_sem_capabilities()
    {
        const string legado = """{"ok":true,"message":"ok","status":{"pid":7,"workingSetMb":1,"privateMb":2,"uptimeSeconds":3,"totalRamMb":4,"availRamMb":5,"version":"3.2.1","elevated":false},"freedBytes":0}""";
        await using var stream = new ScriptedStream(Encoding.UTF8.GetBytes(legado + "\n"));

        var result = await AgentClient.SendResultAsync(
            "status",
            args: null,
            pipeName: "thg-fake-321",
            timeoutMs: 500,
            ct: CancellationToken.None,
            connect: (_, _) => Task.FromResult<Stream>(stream));

        Assert.Equal(AgentIpcOutcome.Ok, result.Outcome);
        Assert.NotNull(result.Response);
        Assert.True(result.Response!.Ok);
        Assert.NotNull(result.Response.Status);
        Assert.Equal("3.2.1", result.Response.Status!.Version);
        Assert.Null(result.Response.Status.Capabilities);
        Assert.False(result.Response.Status.Supports(AgentIpc.CapabilityOverlayHotkeyOwner));
    }

    [Fact]
    public void Status_com_capabilities_aditivas_e_lido()
    {
        const string atual = """{"ok":true,"message":"ok","status":{"pid":7,"workingSetMb":1,"privateMb":2,"uptimeSeconds":3,"totalRamMb":4,"availRamMb":5,"version":"3.3.0","elevated":true,"capabilities":["overlay-hotkey-owner","overlay-metrics"]},"freedBytes":0}""";
        var resp = JsonSerializer.Deserialize(atual, AgentJsonContext.Default.AgentResponse);

        Assert.NotNull(resp?.Status);
        Assert.True(resp!.Status!.Elevated);
        Assert.Contains(AgentIpc.CapabilityOverlayHotkeyOwner, resp.Status.Capabilities!);
        Assert.True(resp.Status.Supports(AgentIpc.CapabilityOverlayHotkeyOwner));
        Assert.False(resp.Status.Supports("nao-existe"));
    }

    [Fact]
    public void Codigos_agregados_e_classificacao_de_saida_do_agente()
    {
        Assert.Equal("resposta-invalida", AgentIpc.Code(AgentIpcOutcome.InvalidResponse));
        long antes = AgentIpcDiagnostics.Count(AgentIpcOutcome.Timeout);
        AgentIpcDiagnostics.Record(AgentIpcOutcome.Timeout);
        Assert.True(AgentIpcDiagnostics.Count(AgentIpcOutcome.Timeout) > antes);
        Assert.Equal(2, AgentIpc.AgentServiceFailureExitCode);
        Assert.Equal(AgentIpcOutcome.ServiceFailed, AgentIpc.ClassifyEarlyExit(AgentIpc.AgentServiceFailureExitCode));
        Assert.Equal(AgentIpcOutcome.LaunchFailed, AgentIpc.ClassifyEarlyExit(1));
    }

    private sealed class ScriptedStream(byte[] response, bool stallRead = false) : Stream
    {
        private readonly MemoryStream _written = new();
        private int _readPos;

        public string WrittenText => Encoding.UTF8.GetString(_written.ToArray());

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush() { }
        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (stallRead)
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            int available = Math.Min(buffer.Length, response.Length - _readPos);
            if (available <= 0) return 0;
            response.AsSpan(_readPos, available).CopyTo(buffer.Span);
            _readPos += available;
            return available;
        }

        public override void Write(byte[] buffer, int offset, int count) => _written.Write(buffer, offset, count);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _written.Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
