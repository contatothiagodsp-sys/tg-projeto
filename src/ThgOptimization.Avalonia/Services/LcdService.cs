using System.IO;
using Avalonia.Threading;
using SkiaSharp;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Services;

/// <summary>Uma tela de destino: aparelho real (fan TL LCD, TURZX, Turing por COM) ou "arquivo" (só salvar o quadro).</summary>
public sealed class LcdScreen
{
    public required string Key { get; init; }
    public required string Label { get; init; }
    /// <summary>"tl", "turzx", "turingA" ou "file".</summary>
    public required string Kind { get; init; }
    public required LcdTarget Target { get; set; }
    public string? Com { get; init; }
    internal TlLcdScreen? Tl { get; set; }
    internal LcdStudio Studio { get; } = new();
    internal string? LoadedImage { get; set; }
    public string State { get; set; } = "";
    public bool? Ok { get; set; }
    internal int Fails { get; set; }
    internal DateTime RetryAt { get; set; }
}

/// <summary>
/// LCD Studio (voltou na 3.2: a 3.0 só detectava as telas). Monta o quadro de cada tela com o LcdStudio do núcleo e envia
/// pelo protocolo de cada fabricante. A atualização contínua vive aqui, não na página: segue com a janela na bandeja e, com
/// jogo aberto, espaça para 1 quadro a cada 3 s (UiThrottle).
/// </summary>
public sealed class LcdService : IDisposable
{
    private static readonly (string Vid, string Pid)[] TurzxIds = { ("1A86", "CA21"), ("1D6B", "0121"), ("1D6B", "0106"), ("0525", "A4A7") };
    private const int PortReleaseMs = 300;

    private readonly AppSettings _settings;
    private readonly SensorMonitor _monitor;
    private readonly Func<bool> _gameActive, _windowActive;
    private readonly List<LcdScreen> _screens = new();
    private readonly Dictionary<string, TuringSerial> _serials = new();
    private TuringRevC? _turzx;
    private LcdPortLockedException? _portLock;
    private DispatcherTimer? _loop;
    private DateTime _lastRound;
    private bool _sending, _disposed;

    public LcdService(AppSettings settings, SensorMonitor monitor, Func<bool> gameActive, Func<bool> windowActive)
    {
        _settings = settings;
        _monitor = monitor;
        _gameActive = gameActive;
        _windowActive = windowActive;
    }

    public IReadOnlyList<LcdScreen> Screens => _screens;
    public bool LoopOn => _loop?.IsEnabled == true;
    public bool Busy => _sending;
    public event Action<LcdScreen>? StateChanged;

    /// <summary>Procura as telas. Devolve o texto de resumo para a página.</summary>
    public async Task<string> RefreshAsync()
    {
        if (_sending) return "Aguarde o envio atual terminar e procure de novo.";
        _sending = true;
        try
        {
            foreach (var s in _screens) { s.Tl?.Dispose(); s.Studio.Dispose(); }
            _screens.Clear();

            var usb = await Task.Run(UsbInventory.Scan);
            List<TlLcdScreen> tls = new();
            string? tlError = null;
            if (usb.Any(d => d.Vid == "04FC" && d.Pid == "7393"))
                try { tls = await Task.Run(TlLcdScreen.OpenAll); } catch (Exception ex) { tlError = FriendlyError.Of(ex); }

            var tl400 = LcdStudio.Targets.First(t => t.Key == "lianli400");
            int n = 0;
            foreach (var t in tls)
            {
                n++;
                // Sem posição informada pela fan: numera na ordem do Windows (pode mudar se trocar a porta USB).
                _screens.Add(new LcdScreen { Key = t.Key, Label = t.Port >= 0 ? t.Label : $"Fan TL LCD {n}", Kind = "tl", Target = tl400, Tl = t, State = "conectada", Ok = true });
            }
            int tlUsb = usb.Count(d => d.Vid == "04FC" && d.Pid == "7393" && d.Interface == "" && d.Class == "USB");
            if (tlUsb > tls.Count)
                tlError = $"{tlUsb} fan(s) TL LCD no USB, {tls.Count} abriram para envio" + (tlError != null ? $" ({tlError})" : "") + ".";

            if (usb.Any(d => d.ComPort != null && TurzxIds.Contains((d.Vid, d.Pid))) || usb.Any(d => (d.Vid, d.Pid) == ("1A86", "CA21")))
            {
                bool asleep = usb.Any(d => (d.Vid, d.Pid) == ("1A86", "CA21")) && !usb.Any(d => TurzxIds.Skip(1).Contains((d.Vid, d.Pid)));
                _screens.Add(new LcdScreen
                {
                    Key = "turzx", Label = "TURZX redonda 2,1\"/2,8\"", Kind = "turzx", Target = LcdStudio.Targets.First(t => t.Key == "round480"),
                    State = _turzx != null ? $"conectada ({_turzx.Port})" : asleep ? "em espera (acorda ao enviar)" : "encontrada", Ok = _turzx != null ? true : null,
                });
            }

            foreach (var d in usb.Where(d => d.ComPort != null && d.Vid == "1A86" && d.Pid == "5722").GroupBy(d => d.ComPort).Select(g => g.First()))
            {
                var k = d.Known;
                var target = (k != null ? LcdStudio.Targets.FirstOrDefault(t => t.Width == k.Width && t.Height == k.Height) : null)
                             ?? LcdStudio.Targets.First(t => t.Key == "turing35");
                _screens.Add(new LcdScreen { Key = "com:" + d.ComPort, Label = $"{k?.Model ?? "Tela serial"} ({d.ComPort})", Kind = "turingA", Com = d.ComPort, Target = target, State = "encontrada" });
            }

            var fileTarget = LcdStudio.Targets.FirstOrDefault(t => t.Key == _settings.LcdTarget) ?? LcdStudio.Targets[0];
            _screens.Add(new LcdScreen { Key = "file", Label = "Só salvar arquivo", Kind = "file", Target = fileTarget, State = "sem envio" });

            int real = _screens.Count - 1;
            bool slWireless = usb.Any(d => d.Vid == "1CBE" && d.Pid == "0005");
            return (real == 0 ? "Nenhuma tela compatível conectada. Dá para montar a imagem e salvar o quadro como arquivo." :
                       $"{real} tela{(real > 1 ? "s" : "")} encontrada{(real > 1 ? "s" : "")}.") +
                   (tlError != null ? " " + tlError : "") +
                   (slWireless ? " Receptor do UNI FAN SL Wireless (1CBE:0005) encontrado: o envio de imagem por esse receptor ainda não é suportado." : "") +
                   (LConnectRunning() ? " O L-Connect 3 está aberto e pode sobrescrever as fans: feche-o antes de aplicar." : "");
        }
        finally { _sending = false; }
    }

    /// <summary>Configuração salva da tela. A primeira vez herda a imagem e a rotação das versões anteriores.</summary>
    public LcdScreenConfig Config(LcdScreen s)
    {
        var c = _settings.Read(st => st.LcdScreens.GetValueOrDefault(s.Key));
        if (c == null)
        {
            var created = c = new LcdScreenConfig { Image = _settings.LcdImage, Rotation = s.Kind == "turzx" ? _settings.TurzxRotation : 0 };
            _settings.Mutate(() => _settings.LcdScreens[s.Key] = created);
        }
        return c;
    }

    public void Save()
    {
        try { _settings.Save(); } catch (Exception ex) { AppLog.Warn("lcd", ex); }
    }

    /// <summary>Carrega a imagem configurada no estúdio da tela (só se mudou). Devolve o erro, ou null.</summary>
    public string? EnsureImage(LcdScreen s)
    {
        var cfg = Config(s);
        if (s.LoadedImage == cfg.Image) return null;
        s.LoadedImage = cfg.Image;
        s.Studio.Clear();
        if (cfg.Image is not string img) return null;
        try { s.Studio.Load(img); return null; }
        catch (Exception ex) { AppLog.Warn("lcd", ex); return FriendlyError.Of(ex); }
    }

    private LcdSensors Sensors() => new(_monitor.CpuTemperature, _monitor.GpuTemperature, _monitor.CpuLoad, _monitor.GpuCoreLoad);

    /// <summary>Prévia em PNG (sem rotação: mostra como fica de frente).</summary>
    public byte[] PreviewPng(LcdScreen s)
    {
        EnsureImage(s);
        using var frame = s.Studio.Render(s.Target, Config(s).Overlay(), Sensors());
        return LcdStudio.ToPng(frame);
    }

    /// <summary>Salva o quadro na Área de Trabalho. Devolve o caminho.</summary>
    public string SaveFrame(LcdScreen s)
    {
        EnsureImage(s);
        using var frame = s.Studio.Render(s.Target, Config(s).Overlay(), Sensors());
        string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), $"tHg - tela {DateTime.Now:HHmmss}.jpg");
        File.WriteAllBytes(path, LcdStudio.ToJpeg(frame));
        return path;
    }

    private static bool LConnectRunning() =>
        ProcessUtil.Snapshot().Any(p => p.Name.Replace(" ", "").StartsWith("L-Connect", StringComparison.OrdinalIgnoreCase) || p.Name.StartsWith("LConnect", StringComparison.OrdinalIgnoreCase));

    /// <summary>JPEG de até 64 KB (limite das telas TL): baixa a qualidade até caber.</summary>
    private static ArraySegment<byte> JpegUnder(LcdStudio studio, SKBitmap f, int max)
    {
        for (int q = 90; q >= 40; q -= 10)
        {
            var j = studio.JpegInto(f, q);
            if (j.Count <= max) return j;
        }
        return studio.JpegInto(f, 30);
    }

    private sealed record Job(LcdScreen Screen, ArraySegment<byte> Data, int Brightness);

    /// <summary>Envia o conteúdo de cada tela para ela. Com staticImage, devolve o resumo para a página; no laço, null.</summary>
    public async Task<string?> SendAsync(IReadOnlyList<LcdScreen> screens, bool staticImage)
    {
        if (_sending || _disposed || screens.Count == 0) return staticImage ? "Um envio já está em andamento." : null;
        _sending = true;
        _portLock = null;
        try
        {
            var sensors = Sensors();
            var jobs = new List<Job>();
            foreach (var s in screens)
            {
                var cfg = Config(s);
                EnsureImage(s);
                var frame = s.Studio.RenderLive(s.Target, cfg.Overlay(), sensors);
                ArraySegment<byte> data = s.Kind switch
                {
                    "tl" => JpegUnder(s.Studio, s.Studio.Rotate(frame, cfg.Rotation), TlLcdScreen.MaxJpeg),
                    "turzx" => s.Studio.BgraInto(frame, cfg.Rotation),
                    "turingA" => s.Studio.Rgb565Into(s.Studio.Rotate(frame, cfg.Rotation)),
                    _ => ArraySegment<byte>.Empty,
                };
                if (data.Count > 0) jobs.Add(new Job(s, data, cfg.Brightness));
            }

            var results = await Task.Run(() => jobs.Select(j => (j.Screen, Error: SendOne(j, staticImage))).ToList());
            foreach (var (s, err) in results)
            {
                if (err == null)
                {
                    s.Ok = true; s.Fails = 0; s.RetryAt = default;
                    if (staticImage) Config(s).LastSent = DateTime.Now;
                    s.State = staticImage ? "imagem aplicada" : "ao vivo";
                }
                else if (staticImage) { s.Ok = false; s.State = err; }
                else
                {
                    // Laço: um tropeço (porta ocupada, USB reiniciando) não tira a tela da rodada. Depois de 3 falhas, a cada 5 s.
                    s.Fails++;
                    s.RetryAt = s.Fails >= 3 ? DateTime.Now.AddSeconds(5) : default;
                    s.Ok = null;
                    s.State = $"falha temporária ({err}); reconectando…";
                }
                StateChanged?.Invoke(s);
            }
            if (!staticImage) return null;
            Save();
            if (_portLock is { } locked) return locked.Message;
            int ok = results.Count(r => r.Error == null);
            return (results.Count == 1
                       ? results[0].Error == null ? $"{results[0].Screen.Label}: imagem aplicada." : $"{results[0].Screen.Label}: {results[0].Error}"
                       : $"{ok} de {results.Count} telas atualizadas, cada uma com o seu conteúdo." +
                         string.Concat(results.Where(r => r.Error != null).Select(r => $" {r.Screen.Label}: {r.Error}"))) +
                   (LConnectRunning() ? " O L-Connect 3 está aberto e pode sobrescrever as telas: feche-o." : "");
        }
        catch (Exception ex)
        {
            AppLog.Warn("lcd", ex);
            return staticImage ? "Falhou: " + FriendlyError.Of(ex) : null;
        }
        finally { _sending = false; }
    }

    /// <summary>Envia para uma tela. Null se deu certo, ou o motivo (texto curto para o cartão).</summary>
    private string? SendOne(Job j, bool staticImage)
    {
        var s = j.Screen;
        try
        {
            switch (s.Kind)
            {
                case "tl":
                    if (s.Tl == null && !staticImage) s.Tl = ReopenTl(s.Key);
                    if (s.Tl == null) return "desconectada: clique em Procurar telas de novo";
                    if (staticImage) s.Tl.SendStatic(j.Data, j.Brightness); else s.Tl.SendFrame(j.Data);
                    return null;
                case "turzx":
                    if (_turzx == null)
                    {
                        string? com = TuringRevC.WakeAndFind();
                        if (com == null)
                        {
                            // Acordar é abrir a porta "dormindo": um programa segurando essa porta aparece aqui, não como acesso negado.
                            var conflicts = TuringConflictDetector.DetectRunningConflicts();
                            if (conflicts.Count > 0) throw new LcdPortLockedException(TuringRevC.FindSleepingPort() ?? "da tela", conflicts);
                            return "a tela não acordou. Feche o app da TURZX e tente de novo.";
                        }
                        _turzx = TuringRevC.Open(com, j.Brightness);
                    }
                    else if (staticImage) _turzx.SetBrightness(j.Brightness);
                    _turzx.SendFrame480(j.Data);
                    return null;
                case "turingA":
                    // A porta fica aberta entre os quadros (abrir de novo a cada segundo pode reiniciar a tela).
                    if (!_serials.TryGetValue(s.Com!, out var ser)) _serials[s.Com!] = ser = TuringSerial.Open(s.Com!);
                    if (staticImage) ser.SetBrightness(j.Brightness);
                    ser.SendImage(j.Data, s.Target.Width, s.Target.Height);
                    return null;
            }
            return "sem envio";
        }
        catch (Exception ex)
        {
            switch (s.Kind)
            {
                case "tl": s.Tl?.Dispose(); s.Tl = null; break;
                case "turzx": _turzx?.Dispose(); _turzx = null; break;
                case "turingA": if (_serials.Remove(s.Com!, out var bad)) bad.Dispose(); break;
            }
            var locked = ex as LcdPortLockedException;
            if (locked == null && ex is UnauthorizedAccessException)
                locked = new LcdPortLockedException(s.Com ?? s.Label, TuringConflictDetector.DetectRunningConflicts(), ex);
            if (locked != null)
            {
                _portLock = locked;
                return locked.Message;
            }
            AppLog.Warn("lcd", ex);
            return FriendlyError.Of(ex);
        }
    }

    private static TlLcdScreen? ReopenTl(string key)
    {
        var all = TlLcdScreen.OpenAll();
        var hit = all.FirstOrDefault(x => x.Key == key);
        foreach (var o in all) if (o != hit) o.Dispose();
        return hit;
    }

    /// <summary>Solta as portas COM abertas pelo tHg (depois que o usuário fechou o outro programa) e reenvia.</summary>
    public async Task<string?> ReconnectAsync(IReadOnlyList<LcdScreen> screens)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (_sending)
        {
            if (clock.ElapsedMilliseconds >= 10_000) return "Um envio ainda está em andamento. Aguarde e clique em Reconectar de novo.";
            await Task.Delay(100);
        }
        _sending = true;
        try
        {
            await Task.Run(CloseSerials);
            await Task.Delay(PortReleaseMs);
        }
        finally { _sending = false; }
        return screens.Count == 0 ? "Portas liberadas. Clique em Procurar telas de novo." : await SendAsync(screens, staticImage: true);
    }

    private void CloseSerials()
    {
        foreach (var serial in _serials.Values) serial.CloseSafe();
        _serials.Clear();
        _turzx?.CloseSafe();
        _turzx = null;
    }

    /// <summary>Atualização contínua: cada tela recebe o seu conteúdo 1 vez por segundo (a cada 3 s com jogo aberto).</summary>
    public void SetLoop(bool on)
    {
        if (!on) { _loop?.Stop(); return; }
        _loop ??= new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, async (_, _) =>
        {
            if (_disposed || !UiThrottle.LcdRoundDue(_gameActive(), _windowActive(), _lastRound, DateTime.Now)) return;
            _lastRound = DateTime.Now;
            await SendAsync(_screens.Where(s => s.Kind != "file" && DateTime.Now >= s.RetryAt).ToList(), staticImage: false);
        });
        _loop.Start();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loop?.Stop();
        try { CloseSerials(); } catch (Exception ex) { AppLog.Debug("lcd", ex); }
        foreach (var s in _screens)
        {
            try { s.Tl?.Dispose(); } catch (Exception ex) { AppLog.Debug("lcd", ex); }
            s.Studio.Dispose();
        }
        _screens.Clear();
    }
}
