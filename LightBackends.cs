using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace ThgOptimization;

/// <summary>Uma "ponte" para um fabricante/serviço de iluminação (Corsair iCUE, OpenRGB, Razer Chroma...).</summary>
public interface ILightBackend
{
    string Name { get; }
    /// <summary>Intervalo mínimo entre envios para o mesmo dispositivo (0 = a cada quadro).</summary>
    int MinIntervalMs { get; }
    /// <summary>O que Send espera receber. Quem converte para o formato físico é a ponte, quando declara NormalizedRgb.</summary>
    LightBackendContract Contract { get; }
    /// <summary>Assume o controle do dispositivo. Devolve 0 se deu certo.</summary>
    int Acquire(LightDevice d, bool exclusive);
    int Send(LightDevice d, ReadOnlySpan<(byte R, byte G, byte B)> colors);
    void Release(LightDevice d);
    /// <summary>Chamado depois de liberar todos os dispositivos desta ponte.</summary>
    void EndSession();
    string ErrorText(int e);
    void Shutdown();
}

/// <summary>Dispositivo de iluminação já traduzido para um formato comum entre as pontes.</summary>
public sealed class LightDevice
{
    public ILightBackend Backend { get; init; } = null!;
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";
    /// <summary>Onde o aparelho está conectado (caminho USB com o VID, quando a ponte informa). Não aparece na tela.</summary>
    public string Location { get; init; } = "";
    /// <summary>Posição horizontal (0–1) de cada LED; o tamanho do vetor é a quantidade de LEDs.</summary>
    public double[] LedX { get; init; } = Array.Empty<double>();
    public int LedCount => LedX.Length;
    public object? Native { get; init; }
    /// <summary>Marca informada pelo SDK. Vazio quando a ponte não informa.</summary>
    public string Vendor { get; init; } = "";
    /// <summary>Nome da zona dentro do controlador. Duas zonas do mesmo controlador têm resoluções independentes.</summary>
    public string ZoneName { get; init; } = "";
    public LightZoneKind ZoneKind { get; init; }
    /// <summary>Tipo do controlador segundo o SDK, em minúsculas (motherboard, dram, ledstrip...). Vazio quando a ponte não informa.</summary>
    public string ControllerType { get; init; } = "";
    private string? _key;
    /// <summary>Calculada uma vez: o efeito de luz pergunta a cada quadro.</summary>
    public string Key => _key ??= Backend.Name + "|" + Id;
    public LightDeviceMetadata Metadata => new(Backend.Name, Backend.Contract, Name, Vendor, ZoneName, ZoneKind, ControllerType, Location);
}

// =====================================================================================================================
// Corsair iCUE (usa CorsairSdk.cs)
// =====================================================================================================================
public sealed class CorsairBackend : ILightBackend
{
    private readonly CorsairSdk _sdk;
    public CorsairBackend(CorsairSdk sdk) => _sdk = sdk;

    public string Name => "Corsair iCUE";
    public int MinIntervalMs => 0;
    public LightBackendContract Contract => LightBackendContract.NormalizedRgb;

    public List<LightDevice> Wrap(IEnumerable<CorsairDevice> devs) => devs.Select(d => new LightDevice
    {
        Backend = this, Id = d.Id,
        Name = string.IsNullOrWhiteSpace(d.Model) ? d.TypeName : d.Model,
        Detail = $"Corsair · {d.TypeName} · {d.LedCount} LEDs",
        LedX = d.LedX, Native = d, Vendor = "Corsair", ControllerType = d.TypeName.ToLowerInvariant(),
    }).ToList();

    public int Acquire(LightDevice d, bool exclusive) => _sdk.RequestControl((CorsairDevice)d.Native!, exclusive ? 1 : 0);
    public int Send(LightDevice d, ReadOnlySpan<(byte R, byte G, byte B)> colors) => _sdk.SetColors((CorsairDevice)d.Native!, colors);
    public void Release(LightDevice d) { _sdk.ReleaseControl((CorsairDevice)d.Native!); }
    public void EndSession() { }
    public string ErrorText(int e) => CorsairSdk.ErrorText(e);
    public void Shutdown() { }
}

// =====================================================================================================================
// OpenRGB (servidor SDK em localhost:6742). Cobre MSI Mystic Light, Gigabyte RGB Fusion, ASUS Aura, RAM, Razer, Logitech, etc.
// Protocolo binário little-endian; negociamos a versão 3 do protocolo.
// =====================================================================================================================
public sealed class OpenRgbBackend : ILightBackend
{
    private TcpClient? _tcp;
    private NetworkStream? _ns;
    private int _proto = 3;
    private readonly Dictionary<string, (int Index, int ActiveMode, byte[]? ModeBytes)> _info = new();

    /// <summary>Um modo do controlador como o OpenRGB descreve, com as posições dos campos que mudamos dentro dos bytes.</summary>
    private sealed record OrgbMode(int Index, string Name, uint ColorMode, int BrightnessAt, uint BrightnessMax, int NumColorsAt, int NumColors, byte[] Bytes);
    private readonly Dictionary<string, List<OrgbMode>> _modes = new();
    /// <summary>Modo escolhido para receber nossas cores em cada aparelho (Direct; sem Direct, Static).</summary>
    private readonly Dictionary<string, OrgbMode?> _ctl = new();
    private readonly Dictionary<string, string> _modeNote = new();
    private readonly Dictionary<string, string> _locationByName = new();
    private const uint ColorModePerLed = 1, ColorModeSpecific = 2;

    /// <summary>
    /// Cada zona (header) do controlador vira um dispositivo próprio: numa placa-mãe, o header 12 V e os headers ARGB
    /// podem ter ordens de cor diferentes (ARGB costuma ser GRB) e precisam de ajuste separado.
    /// </summary>
    private sealed record OrgbZone(string Ctl, int Zone, int Start);
    private static string Cid(LightDevice d) => d.Native is OrgbZone z ? z.Ctl : d.Id;
    private const uint DeviceTypeDram = 1;

    /// <summary>zone_type do OpenRGB: 0 = single, 1 = linear, 2 = matrix.</summary>
    internal static LightZoneKind ZoneKindOf(int type) => type switch { 0 => LightZoneKind.Single, 1 => LightZoneKind.Linear, 2 => LightZoneKind.Matrix, _ => LightZoneKind.Unknown };

    /// <summary>device_type do OpenRGB, só os que mudam a resolução. O resto fica vazio em vez de virar suposição.</summary>
    internal static string ControllerTypeName(int type) => type switch { 0 => "motherboard", 1 => "dram", 2 => "gpu", 3 => "cooler", 4 => "ledstrip", 5 => "keyboard", 6 => "mouse", _ => "" };
    /// <summary>
    /// Quadro com todos os LEDs de cada controlador. Cada zona escreve a sua parte e o controlador inteiro vai num
    /// UpdateLeds: o UpdateZoneLeds não acende nada em alguns controladores no modo Direct (ex.: ASRock Polychrome USB).
    /// </summary>
    private readonly Dictionary<string, (byte R, byte G, byte B)[]> _frame = new();

    /// <summary>Qual modo o aparelho recebeu no último Acquire (para o diagnóstico).</summary>
    public string ModeNote(LightDevice d) => _modeNote.TryGetValue(Cid(d), out var n) ? n : "";

    public string Name => "OpenRGB";
    public int MinIntervalMs => 25;
    /// <summary>O protocolo do SDK leva RGBColor, e o driver de cada controlador faz a conversão física.</summary>
    public LightBackendContract Contract => LightBackendContract.NormalizedRgb;
    /// <summary>A última tentativa não achou servidor na porta (recusada ou sem resposta): vale tentar abrir o OpenRGB.</summary>
    public bool LastRefused { get; private set; }

    private const uint ReqControllerCount = 0, ReqControllerData = 1, ReqProtocolVersion = 40, SetClientName = 50,
                       UpdateMode = 1101, UpdateLeds = 1050, SetCustomMode = 1100;

    // O envio de cores roda na thread do LightPump; conectar, assumir e soltar, na janela. Um pacote nunca se mistura com outro.
    private readonly object _wire = new();

    private byte[]? _txBuf;

    private void WriteUnlocked(uint dev, uint type, ReadOnlySpan<byte> payload)
    {
        int total = 16 + payload.Length;
        var pkt = _txBuf != null && _txBuf.Length >= total ? _txBuf : (_txBuf = new byte[Math.Max(256, total)]);
        "ORGB"u8.CopyTo(pkt);
        BitConverter.TryWriteBytes(pkt.AsSpan(4), dev);
        BitConverter.TryWriteBytes(pkt.AsSpan(8), type);
        BitConverter.TryWriteBytes(pkt.AsSpan(12), (uint)payload.Length);
        if (payload.Length > 0) payload.CopyTo(pkt.AsSpan(16));
        _ns!.Write(pkt, 0, total);
        _ns.Flush();
    }

    private byte[] ReadExact(int n)
    {
        var b = new byte[n];
        int o = 0;
        while (o < n)
        {
            int r = _ns!.Read(b, o, n - o);
            if (r <= 0) throw new IOException("conexão encerrada pelo OpenRGB");
            o += r;
        }
        return b;
    }

    /// <summary>Lê pacotes até chegar o do tipo pedido (ignora avisos assíncronos do servidor).</summary>
    private byte[] ReadType(uint wanted)
    {
        for (int i = 0; i < 20; i++)
        {
            var h = ReadExact(16);
            if (h[0] != 'O' || h[1] != 'R' || h[2] != 'G' || h[3] != 'B') throw new IOException("resposta inválida (não é o protocolo do OpenRGB)");
            uint type = BitConverter.ToUInt32(h, 8);
            int size = (int)BitConverter.ToUInt32(h, 12);
            if (size < 0 || size > 4_000_000) throw new IOException("pacote grande demais");
            var data = size > 0 ? ReadExact(size) : Array.Empty<byte>();
            if (type == wanted) return data;
        }
        throw new IOException("o OpenRGB não respondeu como esperado");
    }

    private static string Str(BinaryReader r)
    {
        int len = r.ReadUInt16();
        var b = r.ReadBytes(len);
        int n = b.Length;
        while (n > 0 && b[n - 1] == 0) n--;
        return Encoding.UTF8.GetString(b, 0, n);
    }

    private (string Name, string Vendor, int Type, int Leds, int Active, byte[]? ModeBytes, List<OrgbMode> Modes, List<(string Name, int Leds, int Type)> Zones) Parse(byte[] data)
    {
        using var ms = new MemoryStream(data);
        using var r = new BinaryReader(ms);
        r.ReadUInt32(); // tamanho
        int devType = r.ReadInt32();
        string name = Str(r);
        string vendor = _proto >= 1 ? Str(r) : "";
        Str(r);                       // descrição
        Str(r); Str(r);               // versão, serial
        _locationByName[name] = Str(r); // local: em USB, o caminho traz o VID (detecção do fabricante)
        int numModes = r.ReadUInt16();
        int active = r.ReadInt32();
        byte[]? activeBytes = null;
        var modes = new List<OrgbMode>();
        for (int m = 0; m < numModes; m++)
        {
            int start = (int)ms.Position;
            string modeName = Str(r); r.ReadInt32(); r.ReadUInt32();  // nome, valor, flags
            r.ReadUInt32(); r.ReadUInt32();                           // velocidade mín/máx
            uint brMax = 0;
            if (_proto >= 3) { r.ReadUInt32(); brMax = r.ReadUInt32(); } // brilho mín/máx
            r.ReadUInt32(); r.ReadUInt32();                           // cores mín/máx
            r.ReadUInt32();                                           // velocidade
            int brAt = -1;
            if (_proto >= 3) { brAt = (int)ms.Position - start; r.ReadUInt32(); } // brilho
            r.ReadUInt32();                                           // direção
            uint colorMode = r.ReadUInt32();                          // modo de cor
            int ncAt = (int)ms.Position - start;
            int nc = r.ReadUInt16();
            r.ReadBytes(nc * 4);
            var bytes = data[start..(int)ms.Position];
            modes.Add(new OrgbMode(m, modeName, colorMode, brAt, brMax, ncAt, nc, bytes));
            if (m == active) activeBytes = bytes;
        }
        int numZones = r.ReadUInt16();
        var zones = new List<(string, int, int)>();
        for (int z = 0; z < numZones; z++)
        {
            string zoneName = Str(r); int zoneType = r.ReadInt32(); r.ReadUInt32(); r.ReadUInt32();  // nome, tipo, LEDs mín/máx
            zones.Add((zoneName, (int)r.ReadUInt32(), zoneType));                                     // LEDs
            int matrixLen = r.ReadUInt16();
            if (matrixLen > 0) r.ReadBytes(matrixLen);
        }
        int numLeds = r.ReadUInt16();
        return (name, vendor, devType, numLeds, active, activeBytes, modes, zones);
    }

    private string _host = "127.0.0.1";
    private int _port = 6742;
    private string _lastError = "";
    private DateTime _lastReconnect;

    /// <summary>Abre o socket, negocia o protocolo e lê todos os controladores. Chame com _wire travado.</summary>
    private List<(int Index, string Name, string Vendor, int Type, int Leds, int Active, byte[]? ModeBytes, List<OrgbMode> Modes, List<(string Name, int Leds, int Type)> Zones)> Handshake()
    {
        var tcp = new TcpClient { NoDelay = true };
        using (var cts = new CancellationTokenSource(2000))
            try { tcp.ConnectAsync(_host, _port, cts.Token).AsTask().GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { tcp.Dispose(); throw new TimeoutException("o OpenRGB não respondeu na porta " + _port + "."); }
        _tcp = tcp;
        _ns = tcp.GetStream();
        _ns.ReadTimeout = 3000;
        _ns.WriteTimeout = 3000;

        WriteUnlocked(0, SetClientName, Encoding.ASCII.GetBytes("tHg Optimization\0"));
        WriteUnlocked(0, ReqProtocolVersion, BitConverter.GetBytes(3u));
        uint server;
        try { server = BitConverter.ToUInt32(ReadType(ReqProtocolVersion), 0); }
        catch (IOException) { throw new NotSupportedException("o OpenRGB é antigo demais (sem negociação de protocolo). Atualize para a versão 0.9 ou mais nova."); }
        _proto = (int)Math.Min(3u, server);
        if (_proto < 3) throw new NotSupportedException($"protocolo {_proto} do OpenRGB é antigo. Atualize para a versão 0.9 ou mais nova.");

        WriteUnlocked(0, ReqControllerCount, Array.Empty<byte>());
        int count = (int)BitConverter.ToUInt32(ReadType(ReqControllerCount), 0);
        var list = new List<(int, string, string, int, int, int, byte[]?, List<OrgbMode>, List<(string, int, int)>)>();
        for (int i = 0; i < count; i++)
        {
            WriteUnlocked((uint)i, ReqControllerData, BitConverter.GetBytes((uint)_proto));
            var (name, vendor, type, leds, active, modeBytes, modes, zones) = Parse(ReadType(ReqControllerData));
            list.Add((i, name, vendor, type, leds, active, modeBytes, modes, zones));
        }
        return list;
    }

    /// <summary>
    /// A conexão caiu (OpenRGB reiniciado, servidor desligado e ligado, nova detecção de aparelhos): conecta de novo e acha
    /// cada aparelho pelo nome, porque os índices mudam quando o OpenRGB refaz a detecção. O modo de antes (para devolver no
    /// fim) continua o da primeira conexão. No máximo uma tentativa a cada 3 s, para não travar o envio de cores.
    /// </summary>
    private bool Reconnect()
    {
        if ((DateTime.Now - _lastReconnect).TotalSeconds < 3) return false;
        _lastReconnect = DateTime.Now;
        Shutdown();
        try
        {
            var ctrls = Handshake();
            var used = new HashSet<int>();
            foreach (var id in _info.Keys.ToList())
            {
                var (oldIdx, active, mode) = _info[id];
                string name = id[(id.IndexOf(':') + 1)..];
                var match = ctrls.Where(c => c.Name == name && c.Leds > 0 && !used.Contains(c.Index))
                                 .OrderBy(c => Math.Abs(c.Index - oldIdx)).Select(c => (int?)c.Index).FirstOrDefault();
                if (match is int ni) { used.Add(ni); _info[id] = (ni, active, mode); }
                else _info.Remove(id);
            }
            return true;
        }
        catch (Exception ex) { _lastError = ex.Message; Shutdown(); return false; }
    }

    /// <summary>Manda um pacote ao aparelho; se a conexão caiu, reconecta uma vez e tenta de novo. 0 = deu certo.</summary>
    private int Do(LightDevice d, uint type, ReadOnlySpan<byte> payload)
    {
        lock (_wire)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                if (!_info.TryGetValue(Cid(d), out var info)) { _lastError = "o aparelho sumiu da lista do OpenRGB; clique em conectar de novo"; return 1; }
                try
                {
                    if (_ns == null) throw new IOException("sem conexão com o servidor");
                    WriteUnlocked((uint)info.Index, type, payload);
                    _lastError = "";
                    return 0;
                }
                catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
                {
                    _lastError = ex.Message;
                    if (attempt == 0 && !Reconnect()) break;
                }
            }
            return 1;
        }
    }

    /// <summary>Conecta e lista os aparelhos. A conversa com o servidor é síncrona com timeout: chame por Task.Run.</summary>
    public Task<(List<LightDevice> Devices, string Status)> ConnectAsync(string host, int port)
    {
        lock (_wire) return Task.FromResult(ConnectCore(host, port));
    }

    private (List<LightDevice> Devices, string Status) ConnectCore(string host, int port)
    {
        Shutdown();
        LastRefused = false;
        _host = host; _port = port;
        var list = new List<LightDevice>();
        try
        {
            var ctrls = Handshake();
            int count = ctrls.Count;
            _info.Clear(); _modes.Clear(); _ctl.Clear(); _modeNote.Clear(); _frame.Clear();
            foreach (var (i, name, vendor, devType, leds, active, modeBytes, modes, zones) in ctrls)
            {
                if (leds <= 0) continue;
                string id = $"{i}:{name}";
                _info[id] = (i, active, modeBytes);
                _modes[id] = modes;
                _frame[id] = new (byte, byte, byte)[leds];
                string brand = string.IsNullOrWhiteSpace(vendor) ? "—" : vendor;
                int start = 0;
                for (int z = 0; z < zones.Count; z++)
                {
                    var (zoneName, zl, zoneType) = zones[z];
                    int zoneStart = start;
                    start += Math.Max(zl, 0);
                    if (zl <= 0 || zoneStart + zl > leds) continue;
                    var x = new double[zl];
                    for (int k = 0; k < zl; k++) x[k] = zl > 1 ? k / (double)(zl - 1) : 0;
                    list.Add(new LightDevice
                    {
                        Backend = this, Id = $"{id}#{z}:{zoneName}",
                        Name = zones.Count > 1 ? $"{name} · {zoneName}" : name,
                        Detail = $"OpenRGB · {brand} · {zl} LEDs",
                        Location = _locationByName.GetValueOrDefault(name, ""),
                        LedX = x, Native = new OrgbZone(id, z, zoneStart),
                        Vendor = vendor, ZoneName = zoneName, ZoneKind = ZoneKindOf(zoneType), ControllerType = ControllerTypeName(devType),
                    });
                }
            }
            string ram = ctrls.Any(c => c.Type == DeviceTypeDram) ? ""
                : " Nenhuma memória RAM apareceu: o OpenRGB só enxerga as memórias aberto como administrador (e com o driver de SMBus instalado).";
            return (list, $"conectado (protocolo {_proto}) · {list.Count} zona(s) com LEDs em {count} controlador(es).{ram}");
        }
        catch (Exception ex)
        {
            Shutdown();
            bool refused = ex is TimeoutException or SocketException || ex.InnerException is SocketException;
            LastRefused = refused;
            return (list, ex switch
            {
                TimeoutException or NotSupportedException => ex.Message,
                _ when refused => "o OpenRGB não está com o servidor SDK ligado em " + host + ":" + port + ".",
                _ => "falha na conversa com o OpenRGB: " + ex.Message,
            });
        }
    }

    /// <summary>
    /// Põe o aparelho num modo que obedece às nossas cores. Só o SetCustomMode não basta: muitos controladores de fan e
    /// de placa-mãe ignoram o pedido sem avisar e seguem no efeito de hardware (cores "nada a ver"). Por isso escolhemos o
    /// modo pelo nome: Direct (cor por LED); sem ele, Static (cor do modo), já com brilho no máximo.
    /// </summary>
    public int Acquire(LightDevice d, bool exclusive)
    {
        var modes = _modes.TryGetValue(Cid(d), out var ms) ? ms : new List<OrgbMode>();
        var pick = modes.FirstOrDefault(m => m.Name.Equals("Direct", StringComparison.OrdinalIgnoreCase) && m.ColorMode == ColorModePerLed)
                ?? modes.FirstOrDefault(m => m.Name.Equals("Static", StringComparison.OrdinalIgnoreCase) && m.ColorMode is ColorModePerLed or ColorModeSpecific)
                ?? modes.FirstOrDefault(m => m.ColorMode == ColorModePerLed);
        _ctl[Cid(d)] = pick;
        if (pick == null)
        {
            _modeNote[Cid(d)] = "sem modo Direct/Static na lista; tentando o modo personalizado (o aparelho pode ignorar)";
            return Do(d, SetCustomMode, Array.Empty<byte>());
        }
        _modeNote[Cid(d)] = $"modo \"{pick.Name}\" ({(pick.ColorMode == ColorModePerLed ? "cor por LED" : "cor do modo")})";
        return Do(d, UpdateMode, ModePacket(pick, null));
    }

    /// <summary>Pacote UpdateMode do modo, com brilho no máximo e, se pedido, a cor do modo trocada pela nossa.</summary>
    private static byte[] ModePacket(OrgbMode m, (byte R, byte G, byte B)? color)
    {
        var mode = (byte[])m.Bytes.Clone();
        if (m.BrightnessAt >= 0 && m.BrightnessMax > 0) BitConverter.TryWriteBytes(mode.AsSpan(m.BrightnessAt), m.BrightnessMax);
        if (color is { } c)
            for (int k = 0; k < m.NumColors; k++)
            {
                int o = m.NumColorsAt + 2 + k * 4;
                mode[o] = c.R; mode[o + 1] = c.G; mode[o + 2] = c.B; mode[o + 3] = 0;
            }
        var p = new byte[8 + mode.Length];
        BitConverter.TryWriteBytes(p.AsSpan(0), (uint)p.Length);
        BitConverter.TryWriteBytes(p.AsSpan(4), (uint)m.Index);
        mode.CopyTo(p, 8);
        return p;
    }

    private byte[]? _ledBuf;

    public int Send(LightDevice d, ReadOnlySpan<(byte R, byte G, byte B)> colors)
    {
        // Modo com cor própria (Static sem cor por LED): a cor vai dentro do modo, não pelo UpdateLeds.
        if (_ctl.TryGetValue(Cid(d), out var ctl) && ctl is { ColorMode: ColorModeSpecific, NumColors: > 0 } && colors.Length > 0)
            return Do(d, UpdateMode, ModePacket(ctl, colors[0]));
        int n = Math.Min(colors.Length, d.LedCount);
        if (d.Native is OrgbZone zone)
        {
            lock (_wire)
            {
                if (!_frame.TryGetValue(zone.Ctl, out var frame)) { _lastError = "o aparelho sumiu da lista do OpenRGB; clique em conectar de novo"; return 1; }
                colors[..n].CopyTo(frame.AsSpan(zone.Start, n));
                colors = frame;
                n = frame.Length;
            }
        }
        int pktLen = 6 + 4 * n;
        var p = _ledBuf != null && _ledBuf.Length >= pktLen ? _ledBuf : (_ledBuf = new byte[Math.Max(256, pktLen)]);
        BitConverter.TryWriteBytes(p.AsSpan(0), (uint)pktLen);
        BitConverter.TryWriteBytes(p.AsSpan(4), (ushort)n);
        for (int i = 0; i < n; i++) { p[6 + i * 4] = colors[i].R; p[7 + i * 4] = colors[i].G; p[8 + i * 4] = colors[i].B; p[9 + i * 4] = 0; }
        return Do(d, UpdateLeds, p.AsSpan(0, pktLen));
    }

    /// <summary>Volta o dispositivo ao modo que estava ativo quando conectamos.</summary>
    public void Release(LightDevice d)
    {
        if (!_info.TryGetValue(Cid(d), out var info) || info.ModeBytes is not { } mode) return;
        var p = new byte[8 + mode.Length];
        BitConverter.TryWriteBytes(p.AsSpan(0), (uint)p.Length);
        BitConverter.TryWriteBytes(p.AsSpan(4), (uint)info.ActiveMode);
        mode.CopyTo(p, 8);
        Do(d, UpdateMode, p);
    }

    public void EndSession() { }
    public string ErrorText(int e) => e == 0 ? "ok"
        : "falha de comunicação com o OpenRGB" + (_lastError.Length > 0 ? $" ({_lastError})" : "") +
          ". Feche o MSI Center / Mystic Light, que disputa o controlador, e confira o servidor SDK do OpenRGB";

    public void Shutdown()
    {
        try { _ns?.Dispose(); } catch { }
        try { _tcp?.Dispose(); } catch { }
        _ns = null; _tcp = null;
    }
}

// =====================================================================================================================
// Razer Chroma (API REST local do Razer Synapse, porta 54235). Cor única por categoria de dispositivo.
// =====================================================================================================================
public sealed class RazerChromaBackend : ILightBackend
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(3) };
    private string? _uri;
    private int _errors;

    private static readonly (string Key, string Name)[] Kinds =
    {
        ("keyboard", "Teclado"), ("mouse", "Mouse"), ("headset", "Headset"), ("mousepad", "Mousepad"),
        ("keypad", "Keypad"), ("chromalink", "Chroma Link (iluminação do case)"),
    };

    public string Name => "Razer Chroma";
    public int MinIntervalMs => 100;
    public LightBackendContract Contract => LightBackendContract.NormalizedRgb; // a ponte converte para o formato do fabricante dentro de Send
    public int Errors => _errors;

    private async Task<string?> InitAsync()
    {
        var body = JsonSerializer.Serialize(new
        {
            title = "tHg Optimization",
            description = "Controle de iluminação do tHg Optimization",
            author = new { name = "tHg", contact = "https://github.com/GustavoReset/ResetExplode" },
            device_supported = Kinds.Select(k => k.Key).ToArray(),
            category = "application",
        });
        using var resp = await Http.PostAsync("http://localhost:54235/razer/chromasdk", new StringContent(body, Encoding.UTF8, "application/json"));
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.TryGetProperty("uri", out var u) ? u.GetString() : null;
    }

    public async Task<(List<LightDevice> Devices, string Status)> ConnectAsync()
    {
        var list = new List<LightDevice>();
        try
        {
            _uri = await InitAsync();
            if (string.IsNullOrEmpty(_uri)) return (list, "o Razer Synapse respondeu, mas não abriu a sessão do Chroma. Ative o Chroma Connect no Synapse.");
            Volatile.Write(ref _lastBeatTicks, Environment.TickCount64);
            foreach (var (key, name) in Kinds)
                list.Add(new LightDevice { Backend = this, Id = key, Name = name, Detail = "Razer Chroma · cor única (se você tiver este tipo de dispositivo)", LedX = new[] { 0.0 } });
            return (list, "conectado ao Razer Synapse (Chroma). A lista mostra as categorias; as que você não tem simplesmente não reagem.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (list, "Razer Chroma não encontrado. Instale o Razer Synapse (com o módulo Chroma) e deixe-o aberto.");
        }
        catch (Exception ex) { return (list, "falha no Razer Chroma: " + ex.Message); }
    }

    public int Acquire(LightDevice d, bool exclusive)
    {
        if (_uri != null) return 0;
        // Sem travar a janela: a sessão abre em segundo plano e o Send começa a valer quando ela ficar pronta.
        _init ??= Task.Run(InitAsync);
        Volatile.Write(ref _lastBeatTicks, Environment.TickCount64);
        return 0;
    }
    private Task<string?>? _init;

    /// <summary>Pega a sessão aberta em segundo plano pelo Acquire, se já terminou.</summary>
    private void TakeInit()
    {
        if (_uri != null || _init is not { IsCompleted: true } t) return;
        _uri = t.IsCompletedSuccessfully ? t.Result : null; // já terminou: não bloqueia
        _init = null;
        if (_uri == null) Interlocked.Increment(ref _errors);
    }

    private int _inFlight;
    private long _lastBeatTicks;

    public int Send(LightDevice d, ReadOnlySpan<(byte R, byte G, byte B)> colors)
    {
        TakeInit();
        if (_init != null) return 0; // sessão ainda abrindo
        if (_uri == null || colors.Length == 0) return 1;
        if (Volatile.Read(ref _inFlight) >= 4) return 0; // evita fila ilimitada quando Synapse demora
        int color = colors[0].R | (colors[0].G << 8) | (colors[0].B << 16); // Chroma usa BGR
        string uri = _uri, kind = d.Id;
        Interlocked.Increment(ref _inFlight);
        _ = Task.Run(async () =>
        {
            try
            {
                var json = "{\"effect\":\"CHROMA_STATIC\",\"param\":{\"color\":" + color + "}}";
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var r = await Http.PutAsync($"{uri}/{kind}", content);
            }
            catch { Interlocked.Increment(ref _errors); }
            finally { Interlocked.Decrement(ref _inFlight); }
        });
        long now = Environment.TickCount64;
        long prevBeat = Interlocked.Read(ref _lastBeatTicks);
        if (now - prevBeat > 8000 && Interlocked.CompareExchange(ref _lastBeatTicks, now, prevBeat) == prevBeat)
        {
            _ = Task.Run(async () =>
            {
                try { using var content = new StringContent(""); using var r = await Http.PutAsync(uri + "/heartbeat", content); }
                catch { }
            });
        }
        return 0;
    }

    public void Release(LightDevice d) { }

    /// <summary>Fecha a sessão: o Synapse volta às luzes dele na hora.</summary>
    public void EndSession()
    {
        var uri = _uri;
        _uri = null;
        _init = null;
        if (uri == null) return;
        // Fecha a sessão em segundo plano (antes a janela esperava até 1,5 s por isso).
        _ = Task.Run(async () => { try { using var r = await Http.DeleteAsync(uri); } catch { } });
    }

    public string ErrorText(int e) => e == 0 ? "ok" : "sessão do Razer Chroma indisponível";
    public void Shutdown() => EndSession();
}

// =====================================================================================================================
// Iluminação Dinâmica do Windows (LampArray, HID LampArray). Sem programa do fabricante: o próprio Windows fala com
// os aparelhos (Logitech, Razer, ASUS, teclados e mouses recentes). O Windows só entrega o controle ao app em primeiro
// plano; com o tHg minimizado, as luzes voltam ao efeito de Configurações → Personalização → Iluminação dinâmica.
// =====================================================================================================================
public sealed class DynamicLightingBackend : ILightBackend
{
    private readonly List<Windows.Devices.Lights.LampArray> _open = new();

    public string Name => "Iluminação Dinâmica";
    public int MinIntervalMs => 33;
    public LightBackendContract Contract => LightBackendContract.NormalizedRgb;

    public async Task<(List<LightDevice> Devices, string Status)> ConnectAsync()
    {
        Shutdown();
        var list = new List<LightDevice>();
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
            return (list, "requer o Windows 10 1809 ou mais novo.");
        try
        {
            var infos = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync(Windows.Devices.Lights.LampArray.GetDeviceSelector());
            foreach (var info in infos)
            {
                Windows.Devices.Lights.LampArray? la;
                try { la = await Windows.Devices.Lights.LampArray.FromIdAsync(info.Id); }
                catch { continue; }
                if (la == null || la.LampCount <= 0) continue;
                _open.Add(la);

                // Posição horizontal de cada LED dentro da caixa do aparelho, para o arco-íris correr de um lado ao outro.
                var x = new double[la.LampCount];
                float width = la.BoundingBox.X;
                for (int i = 0; i < x.Length; i++)
                {
                    float px = la.GetLampInfo(i).Position.X;
                    x[i] = width > 0.0001f ? Math.Clamp(px / width, 0, 1) : (x.Length > 1 ? i / (double)(x.Length - 1) : 0);
                }
                string kind = KindText(la.LampArrayKind);
                list.Add(new LightDevice
                {
                    Backend = this, Id = info.Id,
                    Name = string.IsNullOrWhiteSpace(info.Name) ? kind : info.Name,
                    Detail = $"Iluminação Dinâmica · {kind} · {la.LampCount} LEDs",
                    LedX = x, Native = la,
                });
            }
            return (list, list.Count == 0
                ? "o Windows não listou nenhum aparelho compatível."
                : $"{list.Count} aparelho(s), {list.Sum(d => d.LedCount)} LEDs. O Windows só deixa o tHg controlar as luzes enquanto a janela dele está em primeiro plano.");
        }
        catch (Exception ex) { return (list, "falha ao listar: " + ex.Message); }
    }

    private static string KindText(Windows.Devices.Lights.LampArrayKind k) => k switch
    {
        Windows.Devices.Lights.LampArrayKind.Keyboard => "Teclado",
        Windows.Devices.Lights.LampArrayKind.Mouse => "Mouse",
        Windows.Devices.Lights.LampArrayKind.GameController => "Controle",
        Windows.Devices.Lights.LampArrayKind.Peripheral => "Periférico",
        Windows.Devices.Lights.LampArrayKind.Scene => "Ambiente",
        Windows.Devices.Lights.LampArrayKind.Notification => "Notificação",
        Windows.Devices.Lights.LampArrayKind.Chassis => "Gabinete",
        Windows.Devices.Lights.LampArrayKind.Wearable => "Vestível",
        Windows.Devices.Lights.LampArrayKind.Furniture => "Móvel",
        Windows.Devices.Lights.LampArrayKind.Art => "Decoração",
        // Tipos novos do Windows 11, ausentes neste SDK
        (Windows.Devices.Lights.LampArrayKind)11 => "Headset",
        (Windows.Devices.Lights.LampArrayKind)12 => "Microfone",
        (Windows.Devices.Lights.LampArrayKind)13 => "Caixa de som",
        _ => "Aparelho",
    };

    public int Acquire(LightDevice d, bool exclusive) => d.Native is Windows.Devices.Lights.LampArray ? 0 : 1;

    private readonly Dictionary<string, (Windows.UI.Color[] Cols, int[] Idx)> _bufs = new(StringComparer.Ordinal);

    public int Send(LightDevice d, ReadOnlySpan<(byte R, byte G, byte B)> colors)
    {
        try
        {
            var la = (Windows.Devices.Lights.LampArray)d.Native!;
            int n = Math.Min(colors.Length, la.LampCount);
            if (!_bufs.TryGetValue(d.Id, out var buf) || buf.Cols.Length != n)
            {
                var idx = new int[n];
                for (int i = 0; i < n; i++) idx[i] = i;
                buf = (new Windows.UI.Color[n], idx);
                _bufs[d.Id] = buf;
            }
            var cols = buf.Cols;
            for (int i = 0; i < n; i++)
                cols[i] = Windows.UI.Color.FromArgb(255, colors[i].R, colors[i].G, colors[i].B);
            la.SetColorsForIndices(cols, buf.Idx);
            return 0;
        }
        catch { return 1; }
    }

    public void Release(LightDevice d) { }
    public void EndSession() { }
    public string ErrorText(int e) => e == 0 ? "ok" : "o Windows recusou as cores (o aparelho saiu ou o tHg não está em primeiro plano)";

    public void Shutdown() => _open.Clear();
}

// =====================================================================================================================
// Teclados AULA HE (WIN60/WIN68 HE e irmãos, VID 1CA2). Protocolo lido do driver web oficial (magnet.aulastar.com):
// relatórios de 64 bytes na interface de página 0xFFA0 = [0x5C, tamanho, comando, checksum, dados...]. A luz geral é o
// comando PRGB (0x18): efeito, paleta de 7 cores em BGR, brilho (0–4) e o índice da paleta em uso. Pomos a nossa cor
// na posição 0 e escolhemos o índice 0, então qualquer cor vale (o teclado só tem as 7 da paleta no próprio driver).
// =====================================================================================================================
public sealed class AulaHeBackend : ILightBackend
{
    private const ushort Vid = 0x1CA2, FirstPid = 0x1901, LastPid = 0x190B, VendorPage = 0xFFA0;

    /// <summary>VID/PID de um teclado AULA HE que esta ponte controla (usado pela detecção de hardware, sem abrir o aparelho).</summary>
    public static bool IsSupported(ushort vid, ushort pid) => vid == Vid && pid is >= FirstPid and <= LastPid;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (byte R, byte G, byte B)> _last = new();

    public string Name => "AULA HE";
    /// <summary>O driver oficial manda um pacote por mudança; não há por que mandar mais que isso.</summary>
    public int MinIntervalMs => 100;
    public LightBackendContract Contract => LightBackendContract.NormalizedRgb; // a ponte converte para o formato do fabricante dentro de Send

    /// <summary>Paleta e parâmetros capturados do driver oficial com "cor fixa" ativa (bytes 4–47 do pacote PRGB).</summary>
    private static readonly byte[] PrgbTemplate =
    {
        0x01, 0x00, 0x00, 0x00, 0x00,                                    // efeito 1 = cor fixa
        0x00, 0x00, 0xFF, 0xFF, 0x00, 0xFF, 0x00, 0xFF, 0x00, 0x7F, 0x7F, 0xFF, 0xFF, 0x00, 0x00, 0xFF,
        0x7F, 0x00, 0x7F, 0xFF, 0x7F, 0x7F, 0x00, 0xFF, 0x7F, 0x7F, 0x7F, 0xFF, // 7 cores BGR + 0xFF
        0x00, 0x00, 0x00, 0x00,
        0x01,                                                            // áreas acesas (teclas)
        0x04,                                                            // brilho máximo
        0x00, 0x03, 0x02,                                                // velocidade, direção, extra (como o driver)
        0x00,                                                            // índice da paleta: 0 = a nossa cor
        0xFF,
    };

    private static byte[] Packet(byte cmd, ReadOnlySpan<byte> data)
    {
        var p = new byte[65]; // byte 0 = ID do relatório (0)
        p[1] = 0x5C; p[2] = (byte)data.Length; p[3] = cmd;
        data.CopyTo(p.AsSpan(5));
        // checksum do driver: 53 + cabeçalho (3 bytes) + último byte dos dados
        p[4] = (byte)(53 + p[1] + p[2] + p[3] + (data.Length > 0 ? data[^1] : 0));
        return p;
    }

    /// <summary>Abre as interfaces de configuração (página 0xFFA0) de todos os teclados AULA HE ligados.</summary>
    private static List<(ushort Pid, string Path, HidDevice H)> OpenAll()
    {
        var found = new List<(ushort, string, HidDevice)>();
        for (ushort pid = FirstPid; pid <= LastPid; pid++)
            foreach (var path in HidDevice.Find(Vid, pid))
            {
                var h = HidDevice.Open(path);
                if (h == null) continue;
                if (h.UsagePage != VendorPage || h.OutputLength < 65) { h.Dispose(); continue; }
                found.Add((pid, path, h));
            }
        return found;
    }

    public Task<(List<LightDevice> Devices, string Status)> ConnectAsync()
    {
        Shutdown();
        var list = new List<LightDevice>();
        lock (_gate)
            foreach (var (pid, _, h) in OpenAll())
            {
                string id = $"{pid:x4}:{list.Count}";
                _devs[id] = (pid, h);
                list.Add(new LightDevice
                {
                    Backend = this, Id = id, Name = $"Teclado AULA HE ({pid:X4})",
                    Detail = "AULA HE · cor única no teclado inteiro", LedX = new[] { 0.0 },
                });
            }
        return Task.FromResult((list, list.Count == 0
            ? "nenhum teclado AULA HE encontrado (feche o driver web da AULA, que segura o teclado)."
            : $"{list.Count} teclado(s) AULA HE."));
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, (ushort Pid, HidDevice? H)> _devs = new();

    /// <summary>
    /// Escreve no teclado; se o handle caiu (o teclado se reconecta sozinho ao trocar de perfil, ou foi desplugado),
    /// reabre pelo mesmo modelo e tenta mais uma vez.
    /// </summary>
    private bool Write(string id, byte[] packet)
    {
        lock (_gate)
        {
            if (!_devs.TryGetValue(id, out var e)) return false;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (e.H == null) throw new IOException("sem handle");
                    e.H.Write(packet);
                    return true;
                }
                catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException or InvalidOperationException)
                {
                    e.H?.Dispose();
                    var again = OpenAll();
                    var pick = again.FirstOrDefault(x => x.Pid == e.Pid);
                    foreach (var x in again) if (!ReferenceEquals(x.H, pick.H)) x.H.Dispose();
                    e = (e.Pid, pick.H);
                    _devs[id] = e;
                    if (e.H == null) return false;
                }
            }
            return false;
        }
    }

    /// <summary>
    /// Troca o perfil ativo do teclado (0–3 = perfis 1 a 4 do driver da AULA): curso, Rapid Trigger e luz de cada perfil
    /// ficam gravados no teclado. Comando do driver oficial: CMD 0x00, ordem 0x70 (ID da configuração); 4 = só consultar.
    /// Abre o teclado na hora se a iluminação não estiver conectada. Devolve quantos teclados aceitaram.
    /// </summary>
    public int SetProfile(int index)
    {
        if (index is < 0 or > 3) return 0;
        var pkt = Packet(0x00, new byte[] { 0x70, (byte)index, 0xFF, 0xFF });
        List<string> ids;
        lock (_gate)
        {
            if (_devs.Count == 0)
                foreach (var (pid, _, h) in OpenAll()) _devs[$"{pid:x4}:{_devs.Count}"] = (pid, h);
            ids = _devs.Keys.ToList();
        }
        int ok = ids.Count(id => Write(id, pkt));
        _last.Clear(); // o perfil novo tem a cor dele: o próximo envio da iluminação precisa ir de novo
        return ok;
    }

    public int Acquire(LightDevice d, bool exclusive)
    {
        _last.TryRemove(d.Id, out _);
        // Mesmo "sincronizar" que o driver oficial manda ao conectar.
        return Write(d.Id, Packet(0x01, new byte[] { 0x01, 0x02, 0x03, 0x04, 0xFF, 0xFF })) ? 0 : 1;
    }

    public int Send(LightDevice d, ReadOnlySpan<(byte R, byte G, byte B)> colors)
    {
        if (colors.Length == 0) return 0;
        var c = colors[0];
        // O pacote fica gravado na memória do teclado: só manda quando a cor muda (nada de reenvio a cada 2 s).
        if (_last.TryGetValue(d.Id, out var prev) && prev == c) return 0;
        var data = (byte[])PrgbTemplate.Clone();
        data[5] = c.B; data[6] = c.G; data[7] = c.R;
        if (!Write(d.Id, Packet(0x18, data))) return 1;
        _last[d.Id] = c;
        return 0;
    }

    public void Release(LightDevice d) => _last.TryRemove(d.Id, out _);
    public void EndSession() { }
    public string ErrorText(int e) => e == 0 ? "ok" : "o teclado AULA não aceitou o pacote (desconectado, ou o driver web da AULA está aberto e segurando o teclado)";
    public void Shutdown()
    {
        lock (_gate) { foreach (var (_, h) in _devs.Values) h?.Dispose(); _devs.Clear(); }
        _last.Clear();
    }
}

// =====================================================================================================================
// Hubs Lian Li UNI FAN (SL Infinity, SL V2, AL V2; VID 0CF2) em HID, relatório 0xE0 de 65 bytes. Sem medição em hardware
// real neste repositório: se o hub não acender, é aqui que se confere o protocolo. Ponte de canais crus: as cores já chegam
// em GRB pelo Mapper. Canal limitado a 0–3, porque 0x20+canal é o comando de velocidade das fans e este código nunca o envia.
// =====================================================================================================================
public static class LianLiHidProtocol
{
    public const byte ReportId = 0xE0;
    public const int PacketLength = 65, HeaderLength = 4, MaxLedsPerPacket = 20, Channels = 4;
    /// <summary>Degrau de brilho do hub. O brilho do app já vem aplicado nas cores, então o hub fica no máximo.</summary>
    public const byte FullBrightnessStep = 0;

    /// <summary>Quantos pacotes de cor um canal com esta quantidade de LEDs precisa.</summary>
    public static int PacketCount(int leds) => (leds + MaxLedsPerPacket - 1) / MaxLedsPerPacket;

    /// <summary>Liga o modo direto do canal: [0xE0, 0x10+canal, 0x00, 0x01, 0x00, brilho, 0x00, ...].</summary>
    public static void WriteActivate(Span<byte> packet, int channel, byte brightnessStep)
    {
        CheckChannel(channel);
        packet[..PacketLength].Clear();
        packet[0] = ReportId;
        packet[1] = (byte)(0x10 + channel);
        packet[3] = 0x01;
        packet[5] = brightnessStep;
    }

    /// <summary>Um bloco de até 20 LEDs: [0xE0, 0x30+canal, índice, LEDs, bytes...], na ordem em que as cores chegaram. Devolve quantos LEDs consumiu.</summary>
    public static int WriteColors(Span<byte> packet, int channel, int packetIndex, ReadOnlySpan<(byte R, byte G, byte B)> colors)
    {
        CheckChannel(channel);
        int leds = Math.Min(colors.Length, MaxLedsPerPacket);
        packet[..PacketLength].Clear();
        packet[0] = ReportId;
        packet[1] = (byte)(0x30 + channel);
        packet[2] = (byte)packetIndex;
        packet[3] = (byte)leds;
        for (int i = 0, o = HeaderLength; i < leds; i++)
        {
            packet[o++] = colors[i].R;
            packet[o++] = colors[i].G;
            packet[o++] = colors[i].B;
        }
        return leds;
    }

    private static void CheckChannel(int channel)
    {
        if (channel is < 0 or >= Channels) throw new ArgumentOutOfRangeException(nameof(channel));
    }
}

public sealed class LianLiHubBackend : ILightBackend
{
    private const ushort Vid = 0x0CF2;
    private static readonly ushort[] Pids = { 0xA102, 0xA103, 0xA104, 0xA105 };
    /// <summary>O hub não informa o que está ligado em cada canal: 4 fans de até 20 LEDs. LEDs a mais são ignorados por ele.</summary>
    private const int LedsPerChannel = 80;

    public string Name => "LianLi";
    public int MinIntervalMs => 50;
    public LightBackendContract Contract => LightBackendContract.RawChannels;

    private sealed record Channel(HidDevice Hub, int Index);
    private readonly object _gate = new();
    private readonly byte[] _packet = new byte[LianLiHidProtocol.PacketLength];
    private readonly List<HidDevice> _hubs = new();

    public (List<LightDevice> Devices, string Status) Connect()
    {
        Shutdown();
        var list = new List<LightDevice>();
        lock (_gate)
            foreach (ushort pid in Pids)
                foreach (string path in HidDevice.Find(Vid, pid))
                {
                    var hub = HidDevice.Open(path);
                    if (hub == null) continue;
                    if (hub.OutputLength < LianLiHidProtocol.PacketLength) { hub.Dispose(); continue; }
                    int number = _hubs.Count + 1;
                    _hubs.Add(hub);
                    var leds = new double[LedsPerChannel];
                    for (int i = 0; i < leds.Length; i++) leds[i] = (double)i / (leds.Length - 1);
                    for (int channel = 0; channel < LianLiHidProtocol.Channels; channel++)
                        list.Add(new LightDevice
                        {
                            Backend = this, Id = $"{pid:x4}:{number}:{channel}", Name = $"Lian Li UNI Hub {number} · canal {channel + 1}",
                            Detail = "Lian Li · ligação direta por USB", Location = path, LedX = leds, Native = new Channel(hub, channel),
                            Vendor = "Lian Li", ZoneName = $"Canal {channel + 1}", ZoneKind = LightZoneKind.Linear, ControllerType = "cooler",
                        });
                }
        return (list, list.Count == 0
            ? "nenhum hub UNI FAN encontrado (feche o L-Connect, que segura o hub)."
            : $"{list.Count / LianLiHidProtocol.Channels} hub(s) UNI FAN.");
    }

    public int Acquire(LightDevice d, bool exclusive)
    {
        var c = (Channel)d.Native!;
        lock (_gate)
        {
            LianLiHidProtocol.WriteActivate(_packet, c.Index, LianLiHidProtocol.FullBrightnessStep);
            return TryWrite(c.Hub) ? 0 : 1;
        }
    }

    public int Send(LightDevice d, ReadOnlySpan<(byte R, byte G, byte B)> colors)
    {
        var c = (Channel)d.Native!;
        lock (_gate)
        {
            for (int index = 0; colors.Length > 0; index++)
            {
                colors = colors[LianLiHidProtocol.WriteColors(_packet, c.Index, index, colors)..];
                if (!TryWrite(c.Hub)) return 1;
            }
        }
        return 0;
    }

    private bool TryWrite(HidDevice hub)
    {
        try { hub.Write(_packet); return true; }
        catch (Exception ex) when (ex is IOException or TimeoutException or ObjectDisposedException)
        {
            Infrastructure.AppLog.Debug("rgb", ex);
            return false;
        }
    }

    public void Release(LightDevice d) { }
    public void EndSession() { }
    public string ErrorText(int e) => e == 0 ? "ok" : "o hub Lian Li não aceitou o pacote (desconectado, ou o L-Connect está aberto e segurando o hub)";

    public void Shutdown()
    {
        lock (_gate)
        {
            foreach (var hub in _hubs) hub.Dispose();
            _hubs.Clear();
        }
    }
}

/// <summary>
/// Envia as cores numa thread própria, de prioridade baixa: a janela (e o jogo) nunca esperam um dispositivo lento.
/// Guarda só o quadro mais recente de cada dispositivo ("o último vence"): se um aparelho atrasar, quadros velhos são sobrescritos
/// em vez de formar fila. Cada aparelho tem dois buffers fixos, então enviar não aloca. A memória fica limitada por aparelho.
/// </summary>
public sealed class LightPump : IDisposable
{
    /// <summary>Envio mais lento que isto vai para o registro, uma vez por aparelho.</summary>
    private const long SlowSendMs = 500;

    private sealed class Slot
    {
        public required LightDevice Device;
        public (byte R, byte G, byte B)[] Pending = Array.Empty<(byte, byte, byte)>();
        public (byte R, byte G, byte B)[] Sending = Array.Empty<(byte, byte, byte)>();
        public int PendingCount, SendingCount;
        public Action<int>? Done;
        public bool Queued, FailureLogged, SlowLogged;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Slot> _slots = new();
    private readonly List<Slot> _ready = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _thread;
    private bool _sending, _stop, _disposed;

    public LightPump()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "tHg RGB", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>Envios que lançaram exceção ou devolveram erro. Para o diagnóstico.</summary>
    public long FailedSends => Interlocked.Read(ref _failedSends);
    private long _failedSends;

    /// <summary>Copia as cores e agenda o envio. Depois do encerramento não faz nada e devolve false.</summary>
    public bool Post(LightDevice d, ReadOnlySpan<(byte R, byte G, byte B)> colors, Action<int>? done)
    {
        lock (_gate)
        {
            if (_stop) return false;
            if (!_slots.TryGetValue(d.Key, out var slot)) _slots[d.Key] = slot = new Slot { Device = d };
            slot.Device = d; // a reconexão recria o aparelho com a mesma chave
            if (slot.Pending.Length < colors.Length) slot.Pending = new (byte, byte, byte)[colors.Length];
            colors.CopyTo(slot.Pending);
            slot.PendingCount = colors.Length;
            slot.Done = done;
            if (!slot.Queued) { slot.Queued = true; _ready.Add(slot); }
            _signal.Set(); // dentro da trava: o evento só é fechado depois de _stop marcado nela
            return true;
        }
    }

    /// <summary>
    /// Descarta o que não foi enviado e espera o envio em andamento. Depois disto nenhum quadro antigo chega ao aparelho,
    /// e quem chama pode devolver o controle. false = o aparelho não respondeu no tempo pedido.
    /// </summary>
    public bool Drain(TimeSpan timeout)
    {
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        lock (_gate)
        {
            foreach (var slot in _ready) slot.Queued = false;
            _ready.Clear();
            while (_sending)
            {
                long left = deadline - Environment.TickCount64;
                if (left <= 0 || !Monitor.Wait(_gate, (int)left)) return !_sending;
            }
            return true;
        }
    }

    private void Run()
    {
        var batch = new List<Slot>();
        while (true)
        {
            _signal.WaitOne(); // sem acordar à toa: só quando há quadro novo ou no encerramento
            lock (_gate)
            {
                if (_stop) return;
                batch.Clear();
                batch.AddRange(_ready);
                _ready.Clear();
                foreach (var slot in batch)
                {
                    slot.Queued = false;
                    (slot.Pending, slot.Sending) = (slot.Sending, slot.Pending);
                    slot.SendingCount = slot.PendingCount;
                }
                _sending = batch.Count > 0;
            }
            try
            {
                foreach (var slot in batch)
                {
                    lock (_gate) { if (_stop) return; }
                    Send(slot);
                }
            }
            finally
            {
                lock (_gate) { _sending = false; Monitor.PulseAll(_gate); }
            }
        }
    }

    private void Send(Slot slot)
    {
        var d = slot.Device;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        int err;
        try { err = d.Backend.Send(d, slot.Sending.AsSpan(0, slot.SendingCount)); }
        catch (Exception ex)
        {
            err = -1;
            if (!slot.FailureLogged) { slot.FailureLogged = true; Infrastructure.AppLog.Error("rgb", $"{d.Name}: {ex.GetType().Name}: {ex.Message}"); }
        }
        if (err != 0) Interlocked.Increment(ref _failedSends);
        else slot.FailureLogged = false;
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        if (ms > SlowSendMs && !slot.SlowLogged) { slot.SlowLogged = true; Infrastructure.AppLog.Info("rgb", $"{d.Name}: envio levou {ms:0} ms."); }
        try { slot.Done?.Invoke(err); }
        catch (Exception ex) { Infrastructure.AppLog.Error("rgb", ex); }
    }

    /// <summary>Para de enviar e espera a thread terminar. false = um aparelho travou o envio: a thread é de fundo e morre com o processo.</summary>
    public bool Shutdown(TimeSpan timeout)
    {
        lock (_gate)
        {
            if (_disposed) return true;
            _stop = true;
            _ready.Clear();
            _signal.Set();
        }
        if (!_thread.Join(timeout))
        {
            Infrastructure.AppLog.Error("rgb", "A thread de envio não terminou no tempo: um aparelho travou o envio.");
            return false;
        }
        lock (_gate)
        {
            if (!_disposed) { _disposed = true; _signal.Dispose(); }
            _slots.Clear();
        }
        return true;
    }

    public void Dispose() => Shutdown(TimeSpan.FromSeconds(2));
}
