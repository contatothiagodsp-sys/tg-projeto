using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace ThgOptimization.Core.Benchmark;

/// <summary>
/// Carga extra que o stress liga junto com CPU e RAM (hoje, a GPU em processo separado). Failure != null para o teste:
/// FailureIsError diz se conta como erro (processo caiu) ou só interrompe (janela fechada pelo usuário).
/// </summary>
public interface IStressLoad
{
    void Start();
    void Stop();
    string? Failure { get; }
    bool FailureIsError { get; }
    /// <summary>Linha curta para a tela, ex.: "GPU 812 FPS".</summary>
    string Status { get; }
}

/// <summary>O que o processo da GPU deve rodar. Vai por argumentos de linha de comando, só números e o nome da placa.</summary>
public sealed record GpuWorkerRequest(string Mode, int Width = 1280, int Height = 720, bool Fullscreen = false, int Msaa = 4,
                                      int Shells = 128, int Iterations = 48, int Seconds = 60, string Adapter = "", int VramPercent = 70)
{
    public const string Burn = "burn", Game = "game", Vram = "vram";
    public const string Flag = "--bench-worker";

    public IReadOnlyList<string> ToArgs()
    {
        var inv = CultureInfo.InvariantCulture;
        return new[]
        {
            Flag, Mode, "--w", Width.ToString(inv), "--h", Height.ToString(inv), "--msaa", Msaa.ToString(inv), "--shells", Shells.ToString(inv),
            "--iter", Iterations.ToString(inv), "--secs", Seconds.ToString(inv), "--full", Fullscreen ? "1" : "0", "--pct", VramPercent.ToString(inv), "--adapter", Adapter,
        };
    }

    /// <summary>Null = argumentos inválidos. Os limites impedem que outro programa peça uma carga absurda ao abrir o exe.</summary>
    public static GpuWorkerRequest? Parse(IReadOnlyList<string> args)
    {
        int at = -1;
        for (int i = 0; i < args.Count; i++) if (args[i] == Flag) { at = i; break; }
        if (at < 0 || at + 1 >= args.Count || args[at + 1] is not (Burn or Game or Vram)) return null;
        var map = new Dictionary<string, string>();
        for (int i = at + 2; i + 1 < args.Count; i += 2) map[args[i]] = args[i + 1];
        int Int(string k, int def, int min, int max) =>
            map.TryGetValue(k, out var v) && int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? Math.Clamp(n, min, max) : def;
        string adapter = map.TryGetValue("--adapter", out var a) ? a : "";
        if (adapter.Length > 128) adapter = adapter[..128];
        return new GpuWorkerRequest(args[at + 1], Int("--w", 1280, 320, 7680), Int("--h", 720, 240, 4320), Int("--full", 0, 0, 1) == 1,
            Int("--msaa", 4, 1, 8), Int("--shells", 128, 8, 512), Int("--iter", 48, 0, 512), Int("--secs", 60, 5, 3600), adapter, Int("--pct", 70, 10, 90));
    }
}

/// <summary>Uma linha do processo da GPU: "THG " + JSON. Kind: status, result, error, closed, cancelled.</summary>
public sealed record GpuWorkerMessage(string Kind, double Fps = 0, long Frames = 0, double Progress = 0, string? Adapter = null,
                                      double AvgFps = 0, double Low1Fps = 0, double Seconds = 0, int Width = 0, int Height = 0, string? Message = null,
                                      long Errors = 0, double TestedGb = 0, double VerifiedGb = 0, int Passes = 0)
{
    public const string Prefix = "THG ";
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public string Format() => Prefix + JsonSerializer.Serialize(this, Options);

    public static GpuWorkerMessage? TryParse(string? line)
    {
        if (line == null || !line.StartsWith(Prefix, StringComparison.Ordinal)) return null;
        try { return JsonSerializer.Deserialize<GpuWorkerMessage>(line.AsSpan(Prefix.Length), Options); }
        catch (JsonException) { return null; }
    }

    /// <summary>Nota da cena de jogo: FPS médio × 10, como na 2.4.0.</summary>
    public double GameScore => AvgFps * 10;
}

/// <summary>
/// Roda a GPU em outro processo (o próprio tHgOptimization.exe com --bench-worker). Se o driver de vídeo reinicia (TDR) ou o
/// Direct3D derruba o processo, só ele cai: o app, os sensores e o stress de CPU seguem, e a queda vira erro no resumo.
/// Parar = "stop" na entrada; sem resposta em 3 s, o processo é encerrado.
/// </summary>
public class GpuWorkerClient : IStressLoad, IDisposable, IAsyncDisposable
{
    private readonly GpuWorkerRequest _request;
    private readonly string _exe;
    private readonly IReadOnlyList<string>? _argsOverride;
    private Process? _proc;
    private volatile bool _stopRequested;
    private readonly TaskCompletionSource<GpuWorkerMessage?> _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <param name="exe">Padrão: o exe do próprio app.</param>
    /// <param name="argsOverride">Só nos testes: troca os argumentos (ex.: cmd /c echo).</param>
    public GpuWorkerClient(GpuWorkerRequest request, string? exe = null, IReadOnlyList<string>? argsOverride = null)
    {
        _request = request;
        _exe = exe ?? Environment.ProcessPath ?? "tHgOptimization.exe";
        _argsOverride = argsOverride;
    }

    /// <summary>Prazo de espera pela saída depois de pedir a parada; passado ele, o processo é encerrado.</summary>
    public TimeSpan StopGrace { get; set; } = TimeSpan.FromSeconds(3);

    public double Fps { get; private set; }
    public long Frames { get; private set; }
    public double Progress { get; private set; }
    public string Adapter { get; private set; } = "";
    public GpuWorkerMessage? Result { get; private set; }
    public string? Error { get; private set; }
    public bool ClosedByUser { get; private set; }
    public bool Cancelled { get; private set; }
    public bool Running => _proc is { HasExited: false };
    public virtual Task<GpuWorkerMessage?> Completion => _done.Task;
    /// <summary>Conclui na primeira linha de saída do processo (sinal de que o worker iniciou).</summary>
    public Task Started => _started.Task;

    public string? Failure { get; private set; }
    public bool FailureIsError { get; private set; }
    public string Status => Error != null ? "GPU: erro" : TestedGb > 0 ? $"VRAM {TestedGb:0.0} GB · {Errors} erro(s)" : Fps > 0 ? $"GPU {Fps:0} FPS" : "GPU iniciando";

    public virtual void Start()
    {
        if (_proc != null) return;
        var psi = new ProcessStartInfo(_exe)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in _argsOverride ?? _request.ToArgs()) psi.ArgumentList.Add(a);
        try
        {
            _proc = Process.Start(psi) ?? throw new InvalidOperationException("o processo não abriu");
        }
        catch (Exception ex)
        {
            Fail($"Não foi possível abrir o teste de GPU: {ex.Message}", error: true);
            _done.TrySetResult(null);
            return;
        }
        var p = _proc;
        p.ErrorDataReceived += (_, _) => { };
        p.BeginErrorReadLine();
        var reader = new Thread(() => ReadLoop(p)) { IsBackground = true, Name = "GPU worker (leitura)" };
        reader.Start();
    }

    private void ReadLoop(Process p)
    {
        try
        {
            string? line;
            while ((line = p.StandardOutput.ReadLine()) != null)
            {
                _started.TrySetResult();
                Feed(line);
            }
            p.WaitForExit();
        }
        catch (Exception ex) { Infrastructure.AppLog.Debug("gpuworker", ex); }
        int code = -1;
        try { code = p.ExitCode; } catch { /* o processo pode já ter saído e o código de saída fica indisponível */ }
        Exited(code);
    }

    /// <summary>Aplica uma linha do processo. Linhas sem o prefixo são ignoradas.</summary>
    internal void Feed(string line)
    {
        if (GpuWorkerMessage.TryParse(line) is not { } m) return;
        _started.TrySetResult();
        if (m.Adapter is { Length: > 0 } a) Adapter = a;
        switch (m.Kind)
        {
            case "status":
                Fps = m.Fps; Frames = m.Frames; Progress = m.Progress;
                Vram(m);
                break;
            case "result":
                Result = m; Frames = m.Frames; Progress = 1;
                Vram(m);
                _done.TrySetResult(Result);
                break;
            case "error":
                Error = m.Message ?? "erro desconhecido";
                Fail($"REPROVADO: o teste de GPU parou com erro: {Error}", error: true);
                break;
            case "closed":
                ClosedByUser = true;
                Fail("Interrompido: a janela do teste de GPU foi fechada.", error: false);
                break;
            case "cancelled":
                Cancelled = true;
                Vram(m);
                if (!_stopRequested) Fail(m.Message ?? "Interrompido antes de concluir.", error: false);
                break;
        }
    }

    /// <summary>Teste de VRAM: erros de conferência acumulados, memória reservada, verificada e passadas concluídas.</summary>
    public long Errors { get; private set; }
    public double TestedGb { get; private set; }
    public double VerifiedGb { get; private set; }
    public int Passes { get; private set; }

    private void Vram(GpuWorkerMessage m)
    {
        if (m.TestedGb > 0) TestedGb = m.TestedGb;
        if (m.VerifiedGb > 0) VerifiedGb = m.VerifiedGb;
        if (m.Passes > Passes) Passes = m.Passes;
        if (m.Errors <= Errors) return;
        Errors = m.Errors;
        Fail($"REPROVADO: {Errors} erro(s) na memória de vídeo. Se a memória da GPU tem overclock, volte um passo.", error: true);
    }

    /// <summary>Saída sem resultado, sem erro e sem pedido de parada = o processo caiu.</summary>
    internal void Exited(int code)
    {
        Fps = 0;
        if (Result == null && Error == null && !ClosedByUser && !Cancelled && !_stopRequested)
        {
            Error = $"o processo da GPU fechou sem aviso (código {code})";
            Fail("REPROVADO: o teste de GPU caiu sem aviso. Costuma ser o driver de vídeo reiniciando (TDR) por overclock ou undervolt instável na placa de vídeo.", error: true);
        }
        _done.TrySetResult(Result);
    }

    private void Fail(string reason, bool error)
    {
        if (Failure != null) return;
        FailureIsError = error;
        Failure = reason;
    }

    public void Stop() => StopAsync().GetAwaiter().GetResult();

    /// <summary>Pede a parada e espera a saída sem bloquear a thread; passado o prazo, encerra a árvore de processos.</summary>
    public virtual async Task StopAsync(TimeSpan? grace = null)
    {
        _stopRequested = true;
        var p = Volatile.Read(ref _proc);
        if (p == null) return;
        try
        {
            if (HasExited(p)) return;
            try { p.StandardInput.WriteLine("stop"); p.StandardInput.Flush(); }
            catch (IOException) { /* o worker pode já ter fechado a entrada; segue para a espera */ }
            catch (ObjectDisposedException) { /* o processo já foi liberado; segue para a espera */ }
            var wait = grace ?? StopGrace;
            if (wait < TimeSpan.Zero) wait = TimeSpan.Zero;
            try
            {
                await p.WaitForExitAsync().WaitAsync(wait).ConfigureAwait(false);
                return;
            }
            catch (TimeoutException) { /* prazo de saída voluntária venceu: encerra o processo abaixo */ }
            catch (InvalidOperationException) { return; }
            if (!HasExited(p)) p.Kill(entireProcessTree: true);
            try { await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch (Exception ex) { Infrastructure.AppLog.Debug("gpuworker", ex); }
        }
        catch (Exception ex) { Infrastructure.AppLog.Debug("gpuworker", ex); }
    }

    private static bool HasExited(Process p)
    {
        try { return p.HasExited; }
        catch (InvalidOperationException) { return true; }
    }

    public void Dispose()
    {
        Stop();
        try { _done.Task.Wait(1000); } catch (Exception ex) { Infrastructure.AppLog.Debug("gpuworker", ex); }
        Volatile.Read(ref _proc)?.Dispose();
    }

    public virtual async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        try { await _done.Task.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
        catch (Exception ex) { Infrastructure.AppLog.Debug("gpuworker", ex); }
        Volatile.Read(ref _proc)?.Dispose();
    }
}
