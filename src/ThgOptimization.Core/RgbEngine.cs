using System.Diagnostics;
using ThgOptimization.Infrastructure;

namespace ThgOptimization;

public enum RgbEffectMode { Static, Breathing, Rainbow, TemperatureReactive, Off }

/// <summary>
/// Motor unificado de iluminação RGB do tHg Optimization. Coordena os backends ativos
/// (OpenRGB, Razer Chroma, Corsair iCUE, AULA HE, Lian Li Hub) sobre o <see cref="LightPump"/>
/// sem bloquear a UI e devolve o controle aos softwares/controladores originais ao parar.
/// </summary>
public sealed class RgbEngine : IDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _operations = new(1, 1);
    private LightPump? _pump;

    internal LightPump? PumpForTests => _pump;
    private readonly List<LightDevice> _devices = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private CancellationTokenSource? _cts;
    private Task _loop = Task.CompletedTask;
    private (byte R, byte G, byte B) _primaryColor = (0, 180, 255);
    private RgbEffectMode _mode = RgbEffectMode.Static;
    private int _fps = 20;
    private Func<float?>? _tempProvider;
    private bool _disposed;

    private sealed record FrameConfig(
        LightDevice[] Devices,
        RgbEffectMode Mode,
        (byte R, byte G, byte B) PrimaryColor,
        int Fps,
        Func<float?>? TempProvider);

    private FrameConfig _config = new(Array.Empty<LightDevice>(), RgbEffectMode.Static, (0, 180, 255), 20, null);

    public bool Running { get { lock (_gate) return _cts != null && !_loop.IsCompleted; } }
    public long FailedSends { get { lock (_gate) return _pump?.FailedSends ?? 0; } }

    /// <summary>Troca somente o efeito, sem mexer nos dispositivos já assumidos.</summary>
    public void ConfigureEffect(
        RgbEffectMode mode,
        (byte R, byte G, byte B) primaryColor,
        int fps = 20,
        Func<float?>? tempProvider = null)
    {
        lock (_gate)
        {
            _mode = mode;
            _primaryColor = primaryColor;
            _fps = Math.Clamp(fps, 1, 30);
            _tempProvider = tempProvider;
            PublishConfigLocked();
        }
    }

    private void PublishConfigLocked() =>
        _config = new FrameConfig(_devices.ToArray(), _mode, _primaryColor, _fps, _tempProvider);

    /// <summary>
    /// Troca o inventário de dispositivos. A operação é serializada: drena e encerra a sessão anterior
    /// (Release por dispositivo e EndSession por backend) antes de assumir a nova e ativar o envio.
    /// Lista vazia encerra a sessão anterior e deixa o motor parado.
    /// </summary>
    public async Task ReplaceDevicesAsync(
        IEnumerable<LightDevice> devices,
        RgbEffectMode mode,
        (byte R, byte G, byte B) primaryColor,
        int fps = 20,
        Func<float?>? tempProvider = null)
    {
        if (Volatile.Read(ref _disposed)) return;
        var next = devices.ToList();
        await _operations.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopSessionCoreAsync().ConfigureAwait(false);
            ConfigureEffect(mode, primaryColor, fps, tempProvider);
            if (Volatile.Read(ref _disposed)) return;

            var acquired = new List<LightDevice>(next.Count);
            foreach (var d in next)
            {
                try
                {
                    int error = d.Backend.Acquire(d, exclusive: false);
                    if (error != 0)
                    {
                        AppLog.Warn("rgb", $"{d.Backend.Name}: falha ao assumir {d.Name}: {d.Backend.ErrorText(error)} ({error})");
                        continue;
                    }
                    acquired.Add(d);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    AppLog.Warn("rgb", $"{d.Backend.Name}: falha ao assumir {d.Name}: {ex.GetType().Name}: {ex.Message}");
                }
            }

            lock (_gate)
            {
                _devices.Clear();
                _devices.AddRange(acquired);
                PublishConfigLocked();
                if (_disposed || acquired.Count == 0) return;
                var pump = _pump ??= new LightPump();
                _cts = new CancellationTokenSource();
                var ct = _cts.Token;
                _loop = Task.Run(() => RunLoopAsync(pump, ct), ct);
            }
        }
        finally
        {
            _operations.Release();
        }
    }

    public async Task StopAsync()
    {
        await _operations.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopSessionCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _operations.Release();
        }
    }

    private async Task StopSessionCoreAsync()
    {
        CancellationTokenSource? cts;
        Task loop;
        List<LightDevice> snapshot;
        LightPump? pump;
        lock (_gate)
        {
            cts = _cts;
            _cts = null;
            loop = _loop;
            _loop = Task.CompletedTask;
            snapshot = _devices.ToList();
            _devices.Clear();
            PublishConfigLocked();
            pump = _pump;
        }
        cts?.Cancel();
        try { await loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException) { }
        cts?.Dispose();

        pump?.Drain(TimeSpan.FromMilliseconds(500));
        var backends = new HashSet<ILightBackend>();
        foreach (var d in snapshot)
        {
            try { d.Backend.Release(d); backends.Add(d.Backend); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AppLog.Warn("rgb", $"{d.Backend.Name}: falha ao liberar {d.Name}: {ex.GetType().Name}: {ex.Message}");
            }
        }
        foreach (var b in backends)
        {
            try { b.EndSession(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AppLog.Warn("rgb", $"{b.Name}: falha ao encerrar a sessão: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    private async Task RunLoopAsync(LightPump pump, CancellationToken ct)
    {
        (byte R, byte G, byte B)[] buffer = Array.Empty<(byte R, byte G, byte B)>();
        while (!ct.IsCancellationRequested)
        {
            FrameConfig config;
            lock (_gate) config = _config;

            if (config.Devices.Length > 0)
            {
                double t = _clock.Elapsed.TotalSeconds;
                float? tempC = config.Mode == RgbEffectMode.TemperatureReactive ? config.TempProvider?.Invoke() : null;
                foreach (var d in config.Devices)
                {
                    if (ct.IsCancellationRequested) break;
                    int count = Math.Max(1, d.LedCount);
                    if (buffer.Length < count) buffer = new (byte R, byte G, byte B)[count];
                    var frame = buffer.AsSpan(0, count);
                    RenderFrame(frame, d.LedX, config.Mode, config.PrimaryColor, t, tempC);
                    pump.Post(d, frame, null);
                }
            }

            try { await Task.Delay(LightPump.LightFrameInterval(config.Fps), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
        }
    }

    internal static void RenderFrame(
        Span<(byte R, byte G, byte B)> dst,
        double[] ledX,
        RgbEffectMode mode,
        (byte R, byte G, byte B) primary,
        double elapsedSeconds,
        float? tempC)
    {
        for (int i = 0; i < dst.Length; i++)
        {
            double x = i < ledX.Length ? ledX[i] : (dst.Length > 1 ? i / (double)(dst.Length - 1) : 0);
            dst[i] = mode switch
            {
                RgbEffectMode.Off => (0, 0, 0),
                RgbEffectMode.Breathing => Scale(primary, 0.15 + 0.85 * (0.5 + 0.5 * Math.Sin(elapsedSeconds * 2.1))),
                RgbEffectMode.Rainbow => HsvToRgb((elapsedSeconds * 0.25 + x) % 1.0, 1.0, 1.0),
                RgbEffectMode.TemperatureReactive => TempColor(tempC ?? 45f),
                _ => primary,
            };
        }
    }

    internal static (byte R, byte G, byte B) TempColor(float tempC)
    {
        double ratio = Math.Clamp((tempC - 35.0) / 55.0, 0.0, 1.0); // 35°C verde/ciano -> 90°C vermelho
        double hue = (1.0 - ratio) * (160.0 / 360.0);
        return HsvToRgb(hue, 0.95, 1.0);
    }

    private static (byte R, byte G, byte B) Scale((byte R, byte G, byte B) c, double k)
    {
        k = Math.Clamp(k, 0.0, 1.0);
        return ((byte)Math.Round(c.R * k), (byte)Math.Round(c.G * k), (byte)Math.Round(c.B * k));
    }

    internal static (byte R, byte G, byte B) HsvToRgb(double h, double s, double v)
    {
        h = (h % 1.0 + 1.0) % 1.0 * 6.0;
        int sector = (int)Math.Floor(h);
        double f = h - sector;
        double p = v * (1.0 - s);
        double q = v * (1.0 - s * f);
        double t = v * (1.0 - s * (1.0 - f));
        var (r, g, b) = (sector % 6) switch
        {
            0 => (v, t, p),
            1 => (q, v, p),
            2 => (p, v, t),
            3 => (p, q, v),
            4 => (t, p, v),
            _ => (v, p, q),
        };
        return ((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        try { StopAsync().GetAwaiter().GetResult(); }
        catch (Exception ex) { AppLog.Debug("rgb", ex); }
        LightPump? pump;
        lock (_gate)
        {
            pump = _pump;
            _pump = null;
        }
        pump?.Dispose();
    }
}
