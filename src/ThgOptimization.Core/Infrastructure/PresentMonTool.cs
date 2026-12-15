using System.Diagnostics;
using System.IO;
using System.Net.Http;
using ThgOptimization.Core.Benchmark;

namespace ThgOptimization.Infrastructure;

/// <summary>
/// Intel PresentMon (MIT, github.com/GameTechDev/PresentMon), o mesmo coletor do CapFrameX e do FrameView. Ele lê do kernel
/// (DxgKrnl) o que o monitor interno do tHg não alcança: jogos Vulkan e OpenGL, quando cada frame realmente chegou à tela,
/// GPU Busy (quanto do frame a GPU passou trabalhando), latência até a tela e erro de animação.
///
/// Não vem dentro do tHg: é baixado na primeira medição, do release oficial, e só roda se o SHA-256 bater com o fixado aqui.
/// Fica na pasta protegida (só administradores escrevem), e a conferência e a execução usam a mesma trava do arquivo
/// (<see cref="VerifiedLaunch"/>): o que executa é o que foi conferido.
/// </summary>
public static class PresentMonTool
{
    public const string Version = "2.6.1";
    public const string Url = "https://github.com/GameTechDev/PresentMon/releases/download/v2.6.1/PresentMon-2.6.1-x64.exe";
    /// <summary>SHA-256 publicado pelo GitHub para o asset do release v2.6.1 (04/12/2026).</summary>
    public const string Sha256 = "809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a";
    private const long MaxBytes = 16 * 1024 * 1024;
    private const string SessionName = "tHg-PresentMon";

    public static string ExePath => Path.Combine(SecureFolder.Get("PresentMon"), $"PresentMon-{Version}-x64.exe");

    public static bool IsDownloaded => File.Exists(ExePath);

    private static readonly HttpClient Http = ResilientHttpHandler.CreateClient(TimeSpan.FromMinutes(3));

    /// <summary>Baixa e confere. Arquivo que não bate com o SHA-256 é apagado e nada roda.</summary>
    public static async Task EnsureAsync(CancellationToken ct)
    {
        if (IsDownloaded) return;
        string tmp = Path.Combine(SecureFolder.Get("tmp"), "pm-" + Guid.NewGuid().ToString("N") + ".exe");
        try
        {
            using (var resp = await Http.GetAsync(Url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                if (resp.Content.Headers.ContentLength is long len && len > MaxBytes)
                    throw new InvalidDataException("O arquivo do PresentMon veio maior que o esperado.");
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using var dst = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                var buf = new byte[81920];
                long total = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    total += n;
                    if (total > MaxBytes) throw new InvalidDataException("O arquivo do PresentMon veio maior que o esperado.");
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                }
            }
            if (!BinaryTrust.Sha256(tmp).Equals(Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("O PresentMon baixado não confere com o original (SHA-256 diferente). Nada foi executado.");
            if (File.Exists(ExePath) && DduCleaner.PassesThroughReparse(ExePath))
                throw new InvalidDataException("O destino do PresentMon passa por um atalho/reparse não confiável.");
            File.Move(tmp, ExePath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch (IOException) { /* limpeza de melhor esforço: o arquivo pode já ter sumido */ } catch (UnauthorizedAccessException) { /* sem permissão: melhor esforço */ }
        }
    }

    /// <summary>
    /// Mede um processo por <paramref name="duration"/>. Devolve o resumo, ou null se o processo não apresentou frames.
    /// <paramref name="onFrames"/> recebe a contagem a cada segundo, para a tela mostrar o andamento.
    /// </summary>
    public static async Task<PresentMonSummary?> CaptureAsync(int pid, TimeSpan duration, Action<int>? onFrames, CancellationToken ct, List<double>? frameTimesMs = null)
    {
        await EnsureAsync(ct);
        int seconds = CaptureSeconds(duration);
        using var proc = VerifiedLaunch.Run(ExePath,
            (hold, _) => VerifiedLaunch.CheckSha256(hold, Sha256, "O PresentMon salvo foi alterado (SHA-256 diferente). Ele foi apagado e nada rodou."),
            canonical =>
            {
                var psi = new ProcessStartInfo(canonical)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                psi.ArgumentList.Add("--process_id");
                psi.ArgumentList.Add(pid.ToString(System.Globalization.CultureInfo.InvariantCulture));
                psi.ArgumentList.Add("--output_stdout");
                psi.ArgumentList.Add("--no_console_stats");
                psi.ArgumentList.Add("--session_name");
                psi.ArgumentList.Add(SessionName);
                psi.ArgumentList.Add("--stop_existing_session");
                psi.ArgumentList.Add("--timed");
                psi.ArgumentList.Add(seconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
                psi.ArgumentList.Add("--terminate_after_timed");
                return Process.Start(psi) ?? throw new InvalidOperationException("O Windows não iniciou o PresentMon.");
            });

        var frames = new List<PresentMonFrame>(seconds * 240);
        string app = "";
        PresentMonCsvParser? parser = null;
        var lastReport = Stopwatch.StartNew();
        using var reg = ct.Register(() => StopSessionAndProcess(proc));
        try
        {
            var errTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
            while (await proc.StandardOutput.ReadLineAsync(CancellationToken.None) is string line)
            {
                if (parser == null) { parser = PresentMonCsvParser.FromHeader(line); continue; }
                if (!parser.TryParse(line, out var f, out int linePid) || (linePid != 0 && linePid != pid)) continue;
                frames.Add(f);
                frameTimesMs?.Add(f.MsBetweenPresents);
                if (app.Length == 0) app = parser.Application(line) ?? "";
                if (lastReport.ElapsedMilliseconds >= 1000) { onFrames?.Invoke(frames.Count); lastReport.Restart(); }
            }
            await proc.WaitForExitAsync(CancellationToken.None);
            ct.ThrowIfCancellationRequested();
            string err = (await errTask).Trim();
            if (frames.Count == 0 && err.Length > 0) AppLog.Warn("presentmon", err.Length > 400 ? err[..400] : err);
            return PresentMonSummary.From(frames, app);
        }
        finally
        {
            StopOrphanKernelSession();
        }
    }

    /// <summary>O PresentMon conta em segundos inteiros: arredonda para cima para nunca encurtar a margem pedida.</summary>
    internal static int CaptureSeconds(TimeSpan duration) => Math.Clamp((int)Math.Ceiling(duration.TotalSeconds), 5, 600);

    private static void StopSessionAndProcess(Process proc)
    {
        StopOrphanKernelSession();
        try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { /* o objeto pode já ter mudado de estado ou saído */ }
    }

    internal static void StopOrphanKernelSession()
    {
        try
        {
            using var s = Microsoft.Diagnostics.Tracing.Session.TraceEventSession.GetActiveSession(SessionName);
            s?.Stop(noThrow: true);
        }
        catch (Exception ex) { AppLog.Debug("presentmon", ex); }
    }
}
