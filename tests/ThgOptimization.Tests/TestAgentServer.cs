using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ThgOptimization.Infrastructure;

/// <summary>Servidor do pipe em C#, só para os testes do cliente (o agente de verdade é o ThgAgent.exe em Rust). Saiu do núcleo na 3.1.</summary>
public sealed class AgentServer
{
    private readonly string _pipeName;
    private readonly Func<AgentRequest, CancellationToken, Task<AgentResponse>> _handler;

    public AgentServer(string pipeName, Func<AgentRequest, CancellationToken, Task<AgentResponse>> handler)
    {
        if (!AgentIpc.IsValidPipeName(pipeName))
            throw new ArgumentException("Nome de pipe inválido.", nameof(pipeName));
        _pipeName = pipeName;
        _handler = handler;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var security = AgentIpc.BuildPipeSecurity();
        await using var pipe = NamedPipeServerStreamAcl.Create(
            _pipeName,
            PipeDirection.InOut,
            1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance,
            AgentIpc.MaxMessageBytes,
            AgentIpc.MaxMessageBytes,
            security);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await pipe.WaitForConnectionAsync(ct).ConfigureAwait(false);
                await HandleConnectionAsync(pipe, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (IOException)
            {
                // Cliente desconectou antes de concluir; reutiliza a instância única do pipe.
            }
            finally
            {
                if (pipe.IsConnected)
                {
                    try
                    {
                        await Task.Run(() => { try { pipe.WaitForPipeDrain(); } catch { } })
                            .WaitAsync(TimeSpan.FromMilliseconds(500))
                            .ConfigureAwait(false);
                    }
                    catch { }
                    try { pipe.Disconnect(); } catch { }
                }
            }
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        connCts.CancelAfter(AgentIpc.ConnectionTimeoutMs);

        using var writer = new StreamWriter(pipe, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        string? line = await AgentIpc.ReadBoundedLineAsync(pipe, AgentIpc.MaxMessageBytes, connCts.Token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(line))
        {
            string bad = JsonSerializer.Serialize(new AgentResponse(false, "Requisição inválida ou acima de 16 KB."), AgentJsonContext.Default.AgentResponse);
            await writer.WriteLineAsync(bad.AsMemory(), connCts.Token).ConfigureAwait(false);
            return;
        }

        AgentResponse resp;
        try
        {
            var req = JsonSerializer.Deserialize(line, AgentJsonContext.Default.AgentRequest);
            resp = req != null
                ? await _handler(req, connCts.Token).ConfigureAwait(false)
                : new AgentResponse(false, "Comando ausente.");
        }
        catch (JsonException)
        {
            resp = new AgentResponse(false, "JSON inválido.");
        }

        string respJson = JsonSerializer.Serialize(resp, AgentJsonContext.Default.AgentResponse);
        await writer.WriteLineAsync(respJson.AsMemory(), connCts.Token).ConfigureAwait(false);
    }
}
