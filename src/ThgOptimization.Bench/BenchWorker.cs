using System.Diagnostics;
using ThgOptimization.Core.Benchmark;

namespace ThgOptimization;

/// <summary>
/// Entrada do processo da GPU (tHgOptimization.exe --bench-worker ...). Fala com o app por linhas "THG {json}" na saída
/// e para com "stop" (ou com a entrada fechada, que é o app ter saído). Uma queda do driver derruba só este processo.
/// </summary>
public static class BenchWorker
{
    public static int Main(IReadOnlyList<string> args)
    {
        var req = GpuWorkerRequest.Parse(args);
        if (req == null) return 2;
        var stop = new CancellationTokenSource();
        var input = new Thread(() =>
        {
            try
            {
                string? line;
                while ((line = Console.In.ReadLine()) != null)
                    if (line.Trim() == "stop") break;
            }
            catch { /* o fim da entrada padrão só encerra a leitura do comando stop */ }
            stop.Cancel();
        }) { IsBackground = true, Name = "stop" };
        input.Start();

        try
        {
            return req.Mode switch
            {
                GpuWorkerRequest.Game => RunGame(req, stop.Token),
                GpuWorkerRequest.Vram => RunVram(req, stop.Token),
                _ => RunBurn(req, stop.Token),
            };
        }
        catch (Exception ex)
        {
            Emit(new GpuWorkerMessage("error", Message: ex.Message));
            return 1;
        }
    }

    private static readonly object OutGate = new();

    private static void Emit(GpuWorkerMessage m)
    {
        lock (OutGate)
        {
            Console.Out.WriteLine(m.Format());
            Console.Out.Flush();
        }
    }

    private static int RunBurn(GpuWorkerRequest req, CancellationToken ct)
    {
        var burn = new GpuBurn();
        burn.Start(new GpuBurnSettings
        {
            Width = req.Width, Height = req.Height, Fullscreen = req.Fullscreen, Msaa = req.Msaa,
            Shells = req.Shells, Iterations = req.Iterations, AdapterName = req.Adapter,
        });
        var sw = Stopwatch.StartNew();
        while (burn.Running && !ct.IsCancellationRequested)
        {
            Thread.Sleep(500);
            Emit(new GpuWorkerMessage("status", Fps: burn.Fps, Frames: burn.Frames, Adapter: burn.AdapterUsed));
        }
        burn.Stop();
        if (burn.Error != null) { Emit(new GpuWorkerMessage("error", Message: burn.Error, Adapter: burn.AdapterUsed)); return 1; }
        if (burn.ClosedByUser) { Emit(new GpuWorkerMessage("closed", Frames: burn.Frames, Adapter: burn.AdapterUsed)); return 0; }
        Emit(new GpuWorkerMessage("result", Frames: burn.Frames, AvgFps: burn.AverageFps, Seconds: sw.Elapsed.TotalSeconds, Adapter: burn.AdapterUsed));
        return 0;
    }

    private static int RunVram(GpuWorkerRequest req, CancellationToken ct)
    {
        var test = new VramTest { AdapterName = req.Adapter, Percent = req.VramPercent, Duration = TimeSpan.FromSeconds(req.Seconds) };
        var sw = Stopwatch.StartNew();
        var last = TimeSpan.Zero;
        test.Run(ct, () =>
        {
            if (sw.Elapsed - last < TimeSpan.FromMilliseconds(500) && test.Errors == 0) return;
            last = sw.Elapsed;
            Emit(new GpuWorkerMessage("status", Progress: test.Progress, Adapter: test.AdapterUsed, Errors: test.Errors,
                                      TestedGb: test.ReservedGb, VerifiedGb: test.VerifiedGb, Passes: test.Passes,
                                      Message: $"passada {test.Passes}"));
        });
        var (code, finalMsg) = BuildVramFinalOutcome(test, ct.IsCancellationRequested, sw.Elapsed.TotalSeconds);
        Emit(finalMsg);
        return code;
    }

    internal static (int ExitCode, GpuWorkerMessage Message) BuildVramFinalOutcome(VramTest test, bool cancelRequested, double elapsedSeconds)
    {
        bool cancelled = test.Cancelled || cancelRequested;
        if (test.Errors > 0)
        {
            return (1, new GpuWorkerMessage(
                "error",
                Seconds: elapsedSeconds,
                Adapter: test.AdapterUsed,
                Errors: test.Errors,
                TestedGb: test.ReservedGb,
                VerifiedGb: test.VerifiedGb,
                Passes: test.Passes,
                Message: $"{test.Errors} erro(s) na memória de vídeo em {test.Passes} passada(s)."));
        }
        if (cancelled)
        {
            return (0, new GpuWorkerMessage(
                "cancelled",
                Progress: test.Progress,
                Seconds: elapsedSeconds,
                Adapter: test.AdapterUsed,
                Errors: test.Errors,
                TestedGb: test.ReservedGb,
                VerifiedGb: test.VerifiedGb,
                Passes: test.Passes,
                Message: $"Interrompido ({test.Passes} passada(s) completas)."));
        }
        return (0, new GpuWorkerMessage(
            "result",
            Seconds: elapsedSeconds,
            Adapter: test.AdapterUsed,
            Errors: test.Errors,
            TestedGb: test.ReservedGb,
            VerifiedGb: test.VerifiedGb,
            Passes: test.Passes,
            Message: $"{test.Passes} passada(s)"));
    }

    private static int RunGame(GpuWorkerRequest req, CancellationToken ct)
    {
        var bench = new GpuGameBench { Width = req.Width, Height = req.Height, Duration = TimeSpan.FromSeconds(req.Seconds), AdapterName = req.Adapter };
        GpuGameResult? result = null;
        Exception? crash = null;
        var run = new Thread(() =>
        {
            try { result = bench.Run(); }
            catch (Exception ex) { crash = ex; }
        }) { IsBackground = true, Name = "Cena de jogo" };
        run.Start();
        while (!run.Join(500))
        {
            if (ct.IsCancellationRequested) bench.Cancel();
            Emit(new GpuWorkerMessage("status", Fps: bench.CurrentFps, Progress: bench.Progress));
        }
        if (crash != null) { Emit(new GpuWorkerMessage("error", Message: crash.Message)); return 1; }
        if (result != null)
        {
            Emit(new GpuWorkerMessage("result", Frames: result.Frames, AvgFps: result.AvgFps, Low1Fps: result.Low1Fps, Seconds: result.Seconds,
                                      Width: result.Width, Height: result.Height, Adapter: result.Adapter));
            return 0;
        }
        if (bench.Error != null) { Emit(new GpuWorkerMessage("error", Message: bench.Error)); return 1; }
        if (ct.IsCancellationRequested) return 0; // o app pediu para parar: sem resultado e sem erro
        Emit(new GpuWorkerMessage("closed"));
        return 0;
    }
}
