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
    private readonly LightPump _pump = new();
    private readonly List<LightDevice> _devices = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private CancellationTokenSource? _cts;
    private Task _loop = Task.CompletedTask;
    private (byte R, byte G, byte B) _primaryColor = (0, 180, 255);
    private RgbEffectMode _mode = RgbEffectMode.Static;
    private int _fps = 20;
    private Func<float?>? _tempProvider;
    private bool _disposed;

    public bool Running { get { lock (_gate) return _cts != null && !_loop.IsCompleted; } }
    public long FailedSends => _pump.FailedSends;

    public void Configure(
        IEnumerable<LightDevice> devices,
        RgbEffectMode mode,
        (byte R, byte G, byte B) primaryColor,
        int fps = 20,
        Func<float?>? tempProvider = null)
    {
        lock (_gate)
        {
            _devices.Clear();
            _devices.AddRange(devices);
            _mode = mode;
            _primaryColor = primaryColor;
            _fps = Math.Clamp(fps, 1, 30);
            _tempProvider = tempProvider;
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _cts != null) return;
            foreach (var d in _devices)
            {
                try { d.Backend.Acquire(d, exclusive: false); }
                catch (Exception ex) { AppLog.Debug("rgb", ex); }
            }
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _loop = Task.Run(() => RunLoopAsync(ct), ct);
        }
    }

    public async Task StopAsync()
    {
        CancellationTokenSource? cts;
        Task loop;
        List<LightDevice> snapshot;
        lock (_gate)
        {
            cts = _cts;
            _cts = null;
            loop = _loop;
            snapshot = _devices.ToList();
        }
        cts?.Cancel();
        try { await loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
        catch (Exception ex) when (ex is OperationCanceledException or TimeoutException) { }
        cts?.Dispose();

        _pump.Drain(TimeSpan.FromMilliseconds(500));
        var backends = new HashSet<ILightBackend>();
        foreach (var d in snapshot)
        {
            try { d.Backend.Release(d); backends.Add(d.Backend); }
            catch (Exception ex) { AppLog.Debug("rgb", ex); }
        }
        foreach (var b in backends)
        {
            try { b.EndSession(); }
            catch (Exception ex) { AppLog.Debug("rgb", ex); }
        }
    }

    private async Task RunLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            List<LightDevice> devs;
            RgbEffectMode mode;
            (byte R, byte G, byte B) color;
            int fps;
            Func<float?>? tempFn;
            lock (_gate)
            {
                devs = _devices.ToList();
                mode = _mode;
                color = _primaryColor;
                fps = _fps;
                tempFn = _tempProvider;
            }

            if (devs.Count > 0)
            {
                double t = _clock.Elapsed.TotalSeconds;
                float? tempC = mode == RgbEffectMode.TemperatureReactive ? tempFn?.Invoke() : null;
                foreach (var d in devs)
                {
                    if (ct.IsCancellationRequested) break;
                    int count = Math.Max(1, d.LedCount);
                    var frame = new (byte R, byte G, byte B)[count];
                    RenderFrame(frame, d.LedX, mode, color, t, tempC);
                    _pump.Post(d, frame, null);
                }
            }

            try { await Task.Delay(LightPump.LightFrameInterval(fps), ct).ConfigureAwait(false); }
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
        if (_disposed) return;
        _disposed = true;
        try { StopAsync().GetAwaiter().GetResult(); }
        catch (Exception ex) { AppLog.Debug("rgb", ex); }
        _pump.Dispose();
    }
}
