using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using ThgOptimization.Infrastructure;

namespace ThgOptimization;

internal static class Program
{
    private static Mutex? _single;
    private static EventWaitHandle? _showEvent;
    private static RegisteredWaitHandle? _showWait;
    internal const string ShowEventName = @"Local\ThgOptimization.Show";

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr FindWindow(string? cls, string title);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool ShowWindow(IntPtr h, int cmd);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool IsIconic(IntPtr h);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetForegroundWindow(IntPtr h);

    internal static string[] LaunchArgs { get; private set; } = Array.Empty<string>();

    private static bool ProtectedFolderReady(out string problem)
    {
        problem = "";
        try { _ = AppSettings.Folder; return true; }
        catch (UnauthorizedAccessException ex) { problem = ex.Message; return false; }
    }

    internal static void ListenForShowRequests(Action onShow)
    {
        try { _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName); } catch { return; }
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    internal static void ReleaseSyncObjects()
    {
        try { _showWait?.Unregister(null); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
        try { _showEvent?.Dispose(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
        try { _single?.Dispose(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
    }

    [STAThread]
    /// <summary>
    /// Fora do Main de propósito: citar o BenchWorker no Main faz o JIT carregar a biblioteca dos testes de GPU em toda
    /// abertura, mesmo sem nenhum teste. Aqui ela só carrega no processo do worker.
    /// </summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int RunBenchWorker(string[] args) => BenchWorker.Main(args);

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static int RunSelfTestCommand(string[] args) =>
        Core.Diagnostics.SelfTestCommand.Run(
            args,
            () => new Core.Diagnostics.WindowsSelfTestProvider(),
            Console.Out,
            Console.Error);

    internal static bool IsAuxiliaryWorker(string[] args) =>
        Core.Diagnostics.SelfTestCommand.Matches(args) ||
        (args.Length > 0 && args[0] == Core.Benchmark.GpuWorkerRequest.Flag) ||
        args.Contains("--ddu-worker");

    private static void RegisterWorkerCrashHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
            CrashReporter.Log(ev.ExceptionObject as Exception, "processo");
        TaskScheduler.UnobservedTaskException += (_, ev) =>
        {
            CrashReporter.Log(ev.Exception, "tarefa");
            ev.SetObserved();
        };
    }

    public static int Main(string[] args)
    {
        ProcessHardening.Apply();
        LaunchArgs = args;
        StartupLog.Mark("Program.Main (Avalonia)");

        // Processos auxiliares (GPU e DDU) saem antes dos finalizadores exclusivos do aplicativo.
        if (IsAuxiliaryWorker(args))
        {
            RegisterWorkerCrashHandlers();
            if (Core.Diagnostics.SelfTestCommand.Matches(args))
                return RunSelfTestCommand(args);
            if (args.Contains("--ddu-worker"))
            {
                if (!ProtectedFolderReady(out _)) return 0;
                return DduCleaner.WorkerMain(args.Contains("--finish"));
            }
            return RunBenchWorker(args);
        }

        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
        {
            FrameMonitor.EmergencyStopSessions();
            FanControlEngine.EmergencyReleaseAll();
            Nvml.Shutdown();
            CrashReporter.Log(ev.ExceptionObject as Exception, "processo");
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            FrameMonitor.EmergencyStopSessions();
            FanControlEngine.EmergencyReleaseAll();
            Nvml.Shutdown();
            CryptoVault.Default.Dispose();
            ReleaseSyncObjects();
        };
        TaskScheduler.UnobservedTaskException += (_, ev) =>
        {
            CrashReporter.Log(ev.Exception, "tarefa");
            ev.SetObserved();
        };

        int at = Array.IndexOf(args, "--after");
        if (at >= 0 && at + 1 < args.Length && int.TryParse(args[at + 1], out int pid))
            try { using var prev = Process.GetProcessById(pid); prev.WaitForExit(15_000); } catch { /* o processo anterior pode já ter saído */ }

        bool first;
        try { _single = new Mutex(true, @"Local\ThgOptimization.SingleInstance", out first); }
        catch (UnauthorizedAccessException) { first = false; }

        if (!first)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(ShowEventName, out var show))
                {
                    using (show) { show.Set(); return 0; }
                }
            }
            catch (Exception ex) { AppLog.Warn("instancia-unica", ex); }
            IntPtr h = FindWindow(null, "tHg Optimization");
            if (h != IntPtr.Zero)
            {
                if (IsIconic(h)) ShowWindow(h, 9);
                SetForegroundWindow(h);
            }
            return 0;
        }

        if (!ProtectedFolderReady(out string problem))
        {
            AppLog.Error("seguranca", $"Pasta protegida indisponível: {problem}");
            return 1;
        }

        try
        {
            bool dduUi = args.Contains("--ddu");
            return BuildAvaloniaApp(dduUi).StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            ReleaseSyncObjects();
        }
    }

    public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(softwareMode: false);

    public static AppBuilder BuildAvaloniaApp(bool softwareMode)
    {
        SkiaSharp.SKGraphics.SetResourceCacheTotalByteLimit(12 * 1024 * 1024);
        return AppBuilder.Configure<App>()
            .UseWin32()
            .With(new Win32PlatformOptions
            {
                RenderingMode = softwareMode
                    ? new[] { Win32RenderingMode.Software }
                    : new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Wgl, Win32RenderingMode.Software }
            })
            .UseSkia()
            .With(new SkiaOptions { MaxGpuResourceSizeBytes = 16 * 1024 * 1024 })
            .UseHarfBuzz()
            .WithInterFont()
            .LogToTrace();
    }
}
