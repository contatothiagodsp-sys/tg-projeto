using Avalonia.Threading;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Services;

/// <summary>
/// Curvas de fan da interface Avalonia (voltaram na 3.2: na 3.0 o editor aparecia, mas a curva não ia para as fans). Vive o app
/// inteiro, não a página: com uma curva salva, as fans seguem a curva também com a janela na bandeja. O controle em si é o
/// FanControlEngine do núcleo (histerese, failsafe de 15 s sem leitura, 100% acima de 95 °C na CPU ou 88 °C na GPU); ao fechar,
/// o SensorMonitor devolve as saídas da placa-mãe à BIOS e o hub Lian Li volta ao MB Sync.
/// </summary>
public sealed class FanService : IDisposable
{
    private readonly AppSettings _settings;
    private readonly SensorMonitor _monitor;
    private readonly Action<string, string> _toast;
    private readonly FanPageViewModel _page = new();
    private FanControlEngine? _engine;
    private TlFanHub? _tlHub;
    private bool _tlHubTried, _building, _disposed;
    private readonly Dictionary<string, CancellationTokenSource> _tests = new();

    public FanService(AppSettings settings, SensorMonitor monitor, Action<string, string> toast)
    {
        _settings = settings;
        _monitor = monitor;
        _toast = toast;
    }

    public IReadOnlyList<FanChannelView> Channels => _page.Channels;
    public bool SensorsOpen => _monitor.IsOpen;
    public bool SensorUnavailable => _engine?.SensorUnavailable == true;
    public event Action? ChannelsChanged;

    /// <summary>Procura as saídas (placa-mãe e hub Lian Li) e liga o motor. O Super I/O leva de 10 a 50 ms: fora da janela.</summary>
    public async Task EnsureAsync()
    {
        if (_disposed || _building || !_monitor.IsOpen) return;
        _building = true;
        try
        {
            await _monitor.RefreshMotherboardAsync();
            if (!_tlHubTried)
            {
                _tlHubTried = true;
                try { _tlHub = await Task.Run(TlFanHub.Open); }
                catch (Exception ex) { AppLog.Warn("fans", ex); }
            }
            if (_disposed) return;
            Build();
        }
        catch (Exception ex) { AppLog.Error("fans", ex); }
        finally { _building = false; }
    }

    private void Build()
    {
        var outputs = _monitor.FanOutputs.ToList();
        // Controladora Lian Li UNI FAN TL: as portas entram como saídas (o L-Connect 3 precisa estar fechado).
        if (_tlHub != null) outputs.AddRange(_tlHub.Outputs());
        int before = _page.Channels.Count;
        foreach (var o in outputs)
        {
            if (_page.Channels.Any(v => v.Output.Id == o.Id)) continue;
            var cfg = _settings.Read(s => s.Fans.Channels.FirstOrDefault(c => c.Id == o.Id));
            if (cfg == null)
            {
                var created = cfg = new FanChannelSettings { Id = o.Id };
                _settings.Mutate(() => _settings.Fans.Channels.Add(created));
            }
            _page.Channels.Add(new FanChannelView(o, cfg));
        }
        if (_page.Channels.Count == 0) return;
        if (_engine == null)
        {
            _engine = new FanControlEngine(_monitor.ReadFanInputs, () => _settings.Fans, () => false);
            _engine.SensorStateChanged += unavailable => Dispatcher.UIThread.Post(() =>
            {
                if (_disposed) return;
                if (unavailable) _toast("Fans: sensores sem leitura", "As curvas foram suspensas e o controle voltou à BIOS. Elas retomam quando a leitura voltar.");
                else _toast("Fans: leitura de volta", "As curvas foram retomadas.");
            });
        }
        _engine.SetChannels(_page.Channels);
        _engine.Start();
        if (_page.Channels.Count != before) ChannelsChanged?.Invoke();
    }

    /// <summary>
    /// Tique da janela (1 s). Na abertura do app, liga sozinho quem tem curva salva; com a página aberta, copia a leitura do
    /// motor para a tela e lê também a placa-mãe (RPM). Página fechada: o Super I/O fica de fora, porque lê-lo no jogo engasga.
    /// </summary>
    public void Tick(bool pageVisible)
    {
        if (_disposed || !_monitor.IsOpen) return;
        if (_page.Channels.Count == 0 && !_building && _settings.Read(s => s.Fans.Channels.Any(c => c.Preset != "bios")))
            _ = EnsureAsync();
        _page.Publish(_engine, pageVisible);
    }

    public bool Save()
    {
        try { _settings.Save(); return true; }
        catch (Exception ex) { AppLog.Warn("fans", ex); return false; }
    }

    /// <summary>A curva vale 10 s pelo próprio motor (com a mesma proteção) e nada é gravado. Depois volta como estava.</summary>
    public async Task TestCurveAsync(FanChannelView v, string text)
    {
        if (_tests.Remove(v.Output.Id, out var prev)) { prev.Cancel(); prev.Dispose(); }
        var cts = new CancellationTokenSource();
        _tests[v.Output.Id] = cts;
        string preset = v.Preset, custom = v.Custom;
        v.Custom = text;
        v.Preset = "custom";
        try { await Task.Delay(TimeSpan.FromSeconds(10), cts.Token); }
        catch (OperationCanceledException) { /* cancelamento esperado */ }
        finally
        {
            if (_tests.TryGetValue(v.Output.Id, out var cur) && ReferenceEquals(cur, cts))
            {
                _tests.Remove(v.Output.Id);
                cts.Dispose();
                if (v.Custom == text && v.Preset == "custom") { v.Custom = custom; v.Preset = preset; }
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var t in _tests.Values) { try { t.Cancel(); } catch { /* o cancelamento pode já ter sido concluído */ } }
        // Para antes do SensorMonitor.Dispose, que devolve as saídas da placa-mãe à BIOS.
        try { _engine?.Dispose(); } catch (Exception ex) { AppLog.Warn("fans", ex); }
        if (_tlHub != null)
        {
            foreach (var v in _page.Channels.Where(c => c.Output.Chip.Contains("Lian", StringComparison.OrdinalIgnoreCase)))
                try { v.Output.SetDefault(); } catch (Exception ex) { AppLog.Debug("fans", ex); }
            try { _tlHub.Dispose(); } catch (Exception ex) { AppLog.Debug("fans", ex); }
        }
    }
}
