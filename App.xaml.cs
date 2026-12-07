using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using ThgOptimization.Core;
using ThgOptimization.Infrastructure;
using ThgOptimization.UI.Services;
using ThgOptimization.UI.ViewModels;

namespace ThgOptimization;

public partial class App : Application
{
    /// <summary>Contêiner de serviços do app (montado em OnStartup, só para a janela principal).</summary>
    public static IServiceProvider Services { get; private set; } = null!;

    /// <summary>Todos os serviços e ViewModels registrados num lugar só. Singletons: há uma janela e um conjunto de sensores.</summary>
    private static ServiceProvider BuildServices(AppSettings settings)
    {
        var s = new ServiceCollection();
        s.AddSingleton(settings);
        s.AddSingleton<SensorMonitor>();
        s.AddSingleton<NavigationService>();
        s.AddSingleton<INavigationService>(sp => sp.GetRequiredService<NavigationService>());
        s.AddSingleton<ICpuInfoProvider, WindowsCpuInfoProvider>();
        s.AddSingleton<CpuViewModel>();
        s.AddSingleton<MainWindow>();
        return s.BuildServiceProvider();
    }

    // Uma única instância: abrir o tHg Optimization de novo só traz a janela que já está aberta para a frente.
    private static Mutex? _single;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? cls, string title);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);

    private const string ShowEventName = @"Local\ThgOptimization.Show";

    /// <summary>Uma segunda abertura do app só sinaliza; esta instância mostra a janela (mesmo que esteja na bandeja).</summary>
    private static void ListenForShowRequests(MainWindow main)
    {
        try { _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName); } catch { return; }
        // Sem uma thread parada só para esperar. Os dois ficam em campos: a espera não pode ser coletada pelo GC.
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent, (_, _) => main.Dispatcher.InvokeAsync(main.ShowFromTray),
                                                           null, Timeout.Infinite, executeOnlyOnce: false);
    }

    private static EventWaitHandle? _showEvent;
    private static RegisteredWaitHandle? _showWait;

    public static string CrashLogPath => CrashReporter.LogPath;

    private static void CrashLog(Exception? ex, string where)
    {
        CrashReporter.Log(ex, where);
    }

    /// <summary>Reabre o app (ex.: depois de instalar o driver de sensores). A nova instância espera esta fechar.</summary>
    public static void Restart()
    {
        try
        {
            using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, $"--after {Environment.ProcessId}")
            { UseShellExecute = true });
        }
        catch { return; }
        Current.Shutdown();
    }

    /// <summary>Configurações, registro e backups ficam na pasta protegida: sem ela comprovada, o tHg (administrador) não trabalha.</summary>
    private static bool ProtectedFolderReady(out string problem)
    {
        problem = "";
        try { _ = AppSettings.Folder; return true; }
        catch (UnauthorizedAccessException ex) { problem = ex.Message; return false; }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        Infrastructure.StartupLog.Mark("App.OnStartup");
        // Registro de falhas: se o app fechar sozinho, o motivo fica em %AppData%\tHgOptimization\falhas.txt.
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
        {
            FrameMonitor.EmergencyStopSessions();
            FanControlEngine.EmergencyReleaseAll();
            Nvml.Shutdown();
            CrashLog(ev.ExceptionObject as Exception, "processo");
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            FrameMonitor.EmergencyStopSessions();
            FanControlEngine.EmergencyReleaseAll();
            Nvml.Shutdown();
        };
        DispatcherUnhandledException += (_, ev) =>
        {
            FrameMonitor.EmergencyStopSessions();
            FanControlEngine.EmergencyReleaseAll();
            CrashLog(ev.Exception, "janela");
        };
        TaskScheduler.UnobservedTaskException += (_, ev) => { CrashLog(ev.Exception, "tarefa"); ev.SetObserved(); };

        // Processo separado da DDU: sem janela e sem o "uma instância só" (a janela principal continua aberta).
        if (e.Args.Contains("--ddu-worker"))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (!ProtectedFolderReady(out _)) { Shutdown(0); return; } // 0 = nada removido
            int code = DduCleaner.WorkerMain(e.Args.Contains("--finish"));
            Shutdown(code);
            return;
        }

        // Reaberto por Restart(): espera a instância anterior fechar antes de pegar o "uma instância só".
        int at = Array.IndexOf(e.Args, "--after");
        if (at >= 0 && at + 1 < e.Args.Length && int.TryParse(e.Args[at + 1], out int pid))
            try { using var prev = System.Diagnostics.Process.GetProcessById(pid); prev.WaitForExit(15000); } catch { }

        bool first;
        try { _single = new Mutex(true, @"Local\ThgOptimization.SingleInstance", out first); }
        catch (UnauthorizedAccessException) { first = false; } // criado por outra instância com outro nível de permissão

        if (!first)
        {
            // Já aberto (talvez escondido na bandeja): pede para a instância aberta mostrar a janela.
            try
            {
                if (EventWaitHandle.TryOpenExisting(ShowEventName, out var show))
                {
                    using (show) { show.Set(); Shutdown(); return; }
                }
            }
            catch { }
            IntPtr h = FindWindow(null, "tHg Optimization");
            if (h != IntPtr.Zero)
            {
                if (IsIconic(h)) ShowWindow(h, 9); // SW_RESTORE
                SetForegroundWindow(h);
            }
            Shutdown();
            return;
        }
        base.OnStartup(e);
        if (!ProtectedFolderReady(out string problem))
        {
            MessageBox.Show($"{problem}\n\nO tHg Optimization vai fechar sem alterar nada. Abra o app como administrador. Se o erro continuar, confira as permissões de {SecureFolder.Root}.",
                            "tHg Optimization", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        // Aberto pelo agendamento do DDU no Modo de Segurança: só a janela de limpeza.
        if (e.Args.Contains("--ddu") || (DduCleaner.InSafeMode && DduCleaner.Pending(AppSettings.Load()) != null))
        {
            // Sem a placa de vídeo para desenhar: a janela não cai quando o driver de vídeo sai.
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            new DduRunWindow().Show();
            return;
        }
        WindowsTweaks.PrewarmDeviceKeys(); // WMI dos ajustes MSI em paralelo com a montagem da janela
        var settings = AppSettings.Load();
        ThemeManager.SetMode(settings.ThemeMode);
        var services = BuildServices(settings);
        Services = services;
        Exit += (_, _) =>
        {
            services.Dispose();
            CryptoVault.Default.Dispose();
            try { _showWait?.Unregister(null); } catch { }
            try { _showEvent?.Dispose(); } catch { }
            try { _single?.Dispose(); } catch { }
        };
        var main = services.GetRequiredService<MainWindow>();
        MainWindow = main;
        ListenForShowRequests(main);
        if (e.Args.Contains("--after-update")) main.AnnounceUpdated();
        else if (e.Args.Contains("--tray")) main.StartInTray();
        else main.Show();
    }
}
