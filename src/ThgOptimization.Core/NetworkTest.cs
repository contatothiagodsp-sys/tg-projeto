using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ThgOptimization;

/// <summary>
/// Diagnóstico de rede para lag: latência, jitter e perda de pacotes até o roteador e até a internet,
/// resolução de DNS, velocidade de download/upload e latência sob carga (bufferbloat).
/// Os testes de velocidade usam o servidor público speed.cloudflare.com. Não grava nada no disco.
/// </summary>
public static class NetworkTest
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    private sealed record PingStat(string Name, string Address, int Sent, int Lost, double Min, double Avg, double Max, double Jitter)
    {
        public double LossPct => Sent == 0 ? 0 : 100.0 * Lost / Sent;
        public bool Answered => Sent - Lost > 0;
        public string Text => !Answered ? "não responde"
            : $"média {Avg:0.#} ms · mín {Min:0.#} · máx {Max:0.#} · jitter {Jitter:0.#} ms · perda {LossPct:0.#}%";
    }

    private static PingStat Stat(string name, string address, List<double> rtts, int sent)
    {
        if (rtts.Count == 0) return new PingStat(name, address, sent, sent, 0, 0, 0, 0);
        double jit = 0;
        for (int i = 1; i < rtts.Count; i++) jit += Math.Abs(rtts[i] - rtts[i - 1]);
        jit = rtts.Count > 1 ? jit / (rtts.Count - 1) : 0;
        return new PingStat(name, address, sent, sent - rtts.Count, rtts.Min(), rtts.Average(), rtts.Max(), jit);
    }

    private static async Task<(List<double> Rtts, int Sent)> PingLoop(IPAddress ip, int count, int intervalMs, CancellationToken ct)
    {
        var rtts = new List<double>();
        int sent = 0;
        using var p = new Ping();
        for (int i = 0; (count <= 0 || i < count) && !ct.IsCancellationRequested; i++)
        {
            var sw = Stopwatch.StartNew();
            sent++;
            try
            {
                var r = await p.SendPingAsync(ip, 1500);
                if (r.Status == IPStatus.Success) rtts.Add(Math.Max(1, r.RoundtripTime));
            }
            catch (PingException) { /* sem resposta ao ping é resultado normal do teste */ }
            catch (InvalidOperationException) { /* o objeto pode já ter mudado de estado ou saído */ }
            int wait = intervalMs - (int)sw.ElapsedMilliseconds;
            if (wait > 0) { try { await Task.Delay(wait, ct); } catch (OperationCanceledException) { break; } }
        }
        return (rtts, sent);
    }

    private static async Task<double?> Download(int seconds, CancellationToken ct)
    {
        long total = 0;
        var sw = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(seconds * 1000);
        var tasks = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            try
            {
                var buf = new byte[81920];
                while (!cts.IsCancellationRequested)
                {
                    using var resp = await Http.GetAsync("https://speed.cloudflare.com/__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, cts.Token);
                    resp.EnsureSuccessStatusCode();
                    using var st = await resp.Content.ReadAsStreamAsync(cts.Token);
                    int n;
                    while ((n = await st.ReadAsync(buf, cts.Token)) > 0) Interlocked.Add(ref total, n);
                }
            }
            catch (OperationCanceledException) { /* cancelamento esperado */ }
            catch (HttpRequestException) { /* falha de rede tratada como resultado do teste */ }
        })).ToArray();
        await Task.WhenAll(tasks);
        ct.ThrowIfCancellationRequested();
        double secs = sw.Elapsed.TotalSeconds;
        return total > 0 && secs > 0 ? total * 8 / 1e6 / secs : null;
    }

    private static async Task<double?> Upload(int seconds, CancellationToken ct)
    {
        long total = 0;
        var sw = Stopwatch.StartNew();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(seconds * 1000);
        var payload = new byte[262_144]; // streaming em blocos de 256 KB
        new Random(1).NextBytes(payload);
        var tasks = Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    using var content = new StreamingUploadContent(payload, 8, chunk => Interlocked.Add(ref total, chunk));
                    using var resp = await Http.PostAsync("https://speed.cloudflare.com/__up", content, cts.Token);
                    resp.EnsureSuccessStatusCode();
                }
            }
            catch (OperationCanceledException) { /* cancelamento esperado */ }
            catch (HttpRequestException) { /* falha de rede tratada como resultado do teste */ }
        })).ToArray();
        await Task.WhenAll(tasks);
        ct.ThrowIfCancellationRequested();
        double secs = sw.Elapsed.TotalSeconds;
        return total > 0 && secs > 0 ? total * 8 / 1e6 / secs : null;
    }

    private static string AdapterType(NetworkInterfaceType t) => t switch
    {
        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => "Ethernet (cabo)",
        _ => t.ToString()
    };

    public static async Task<List<DiskHealthCard>> Run(Action<string, double> progress, CancellationToken ct)
    {
        progress("Procurando a conexão ativa…", 0.02);
        NetworkInterface? nic = Infrastructure.NetworkUtil.BestActiveNic(preferWiredWhenTied: false);
        if (nic == null)
            return new() { new DiskHealthCard
            {
                Title = "Sem conexão", Meta = "Nenhum adaptador conectado com gateway", Verdict = DiskVerdict.Critical, Label = "SEM REDE",
                Reasons = "O Windows não encontrou uma conexão ativa com acesso ao roteador. Verifique o cabo, o Wi-Fi ou o adaptador.",
            } };

        var props = nic.GetIPProperties();
        var gw = props.GatewayAddresses.First(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)).Address;
        string ip = props.UnicastAddresses.FirstOrDefault(u => u.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString() ?? "—";
        string dns = props.DnsAddresses.FirstOrDefault(d => d.AddressFamily == AddressFamily.InterNetwork)?.ToString() ?? "—";
        string link = nic.Speed > 0 ? $"{nic.Speed / 1_000_000.0:0} Mbps" : "—";

        // 1) Latência / jitter / perda: roteador e dois DNS públicos, em paralelo (30 pacotes cada)
        progress("Medindo latência e perda de pacotes (≈ 7 s)…", 0.08);
        var targets = new (string Name, IPAddress Addr)[]
        {
            ("Roteador", gw), ("Internet · Cloudflare", IPAddress.Parse("1.1.1.1")), ("Internet · Google", IPAddress.Parse("8.8.8.8")),
        };
        var pings = await Task.WhenAll(targets.Select(async t =>
        {
            var (rtts, sent) = await PingLoop(t.Addr, 30, 200, ct);
            return Stat(t.Name, t.Addr.ToString(), rtts, sent);
        }));
        ct.ThrowIfCancellationRequested();

        // 2) DNS
        progress("Testando o DNS…", 0.30);
        double? dnsMs = null;
        try
        {
            var sw = Stopwatch.StartNew();
            await Dns.GetHostAddressesAsync("www.cloudflare.com", ct);
            dnsMs = sw.Elapsed.TotalMilliseconds;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("networktest", swallowed); }

        var bufferbloatTarget = pings[1].Answered ? IPAddress.Parse("1.1.1.1") : (pings.Length > 2 && pings[2].Answered ? IPAddress.Parse("8.8.8.8") : IPAddress.Parse("1.1.1.1"));
        double? baselineTargetMs = bufferbloatTarget.ToString() == "8.8.8.8" && pings.Length > 2 && pings[2].Answered
            ? pings[2].Avg
            : (pings[1].Answered ? pings[1].Avg : (double?)null);

        // 3) Download com ping em paralelo no mesmo alvo da baseline (bufferbloat de download)
        progress("Medindo a velocidade de download (≈ 8 s)…", 0.36);
        using var downLoadStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var downLoadedPing = PingLoop(bufferbloatTarget, 0, 200, downLoadStop.Token);
        double? down = null; string? netErr = null;
        try { down = await Download(8, ct); }
        catch (OperationCanceledException) { downLoadStop.Cancel(); throw; }
        catch (Exception ex) { netErr = ex.Message; }
        downLoadStop.Cancel();
        var (dlRtts, _) = await downLoadedPing;
        double? downLoadedMs = dlRtts.Count >= 5 ? dlRtts.Average() : null;

        // 4) Upload com ping em paralelo no mesmo alvo da baseline (bufferbloat de upload)
        progress("Medindo a velocidade de upload (≈ 6 s)…", 0.66);
        using var upLoadStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var upLoadedPing = PingLoop(bufferbloatTarget, 0, 200, upLoadStop.Token);
        double? up = null;
        try { up = await Upload(6, ct); }
        catch (OperationCanceledException) { upLoadStop.Cancel(); throw; }
        catch (Exception ex) { netErr ??= ex.Message; }
        upLoadStop.Cancel();
        var (ulRtts, _) = await upLoadedPing;
        double? upLoadedMs = ulRtts.Count >= 5 ? ulRtts.Average() : null;

        double? worstLoadedMs = (downLoadedMs, upLoadedMs) switch
        {
            (double d, double u) => Math.Max(d, u),
            (double d, null) => d,
            (null, double u) => u,
            _ => null,
        };

        progress("Analisando…", 0.95);

        // ---- Veredito ----
        var gwS = pings[0];
        var net = pings.Skip(1).Where(p => p.Answered).ToList();
        double netAvg = net.Count > 0 ? net.Average(p => p.Avg) : 0;
        double netLoss = pings.Skip(1).Average(p => p.LossPct);
        double netJit = net.Count > 0 ? net.Max(p => p.Jitter) : 0;
        var warn = new List<string>();
        bool bad = false;

        bool lanBad = gwS.Answered && (gwS.LossPct > 2 || gwS.Avg > 30 || gwS.Jitter > 15);
        if (lanBad) warn.Add($"A rede local está instável (roteador: {gwS.Avg:0} ms, perda {gwS.LossPct:0.#}%, jitter {gwS.Jitter:0} ms). Se for Wi-Fi, aproxime-se do roteador ou use cabo.");
        if (!gwS.Answered) warn.Add("O roteador não responde a ping (alguns modelos bloqueiam). Isso por si só não é problema.");
        if (net.Count == 0) { bad = true; warn.Add("Nenhum dos servidores da internet respondeu: sem acesso à internet ou ping bloqueado pela rede."); }
        else
        {
            if (netLoss > 5 || netAvg > 150) bad = true;
            if (netLoss > 1) warn.Add($"Há perda de pacotes até a internet ({netLoss:0.#}%). {(lanBad ? "Provavelmente vem da rede local." : "Como o roteador está bem, o problema deve estar na linha ou no provedor.")}");
            if (netAvg > 80) warn.Add($"Latência alta até a internet ({netAvg:0} ms).{(lanBad ? "" : " O roteador responde bem, então o atraso vem do provedor.")}");
            if (netJit > 20) warn.Add($"O jitter está alto ({netJit:0} ms): a latência oscila, o que causa engasgos em jogos online.");
        }
        if (worstLoadedMs != null && baselineTargetMs is double baseMs && worstLoadedMs - baseMs > 50)
            warn.Add($"A latência para {bufferbloatTarget} sobe de {baseMs:0} ms para {worstLoadedMs:0} ms quando a conexão está cheia (bufferbloat). Ative SQM/QoS no roteador ou limite a velocidade a ~90%.");
        if (dnsMs > 150) warn.Add($"O DNS demorou {dnsMs:0} ms. Trocar para 1.1.1.1 ou 8.8.8.8 pode acelerar o carregamento de sites.");
        if (down is < 10) warn.Add($"Download baixo ({down:0.#} Mbps) para jogos, streaming e atualizações.");
        if (netErr != null && down == null) warn.Add("Não foi possível medir a velocidade (speed.cloudflare.com inacessível ou bloqueado).");

        var verdict = bad ? DiskVerdict.Critical : warn.Any(w => !w.StartsWith("O roteador não responde")) ? DiskVerdict.Warning : DiskVerdict.Good;
        string label = verdict switch { DiskVerdict.Critical => "RUIM", DiskVerdict.Warning => "ATENÇÃO", _ => "ESTÁVEL" };
        string reasons = warn.Count > 0 ? string.Join(" ", warn)
            : "Latência baixa, sem perda de pacotes e sem sinais de bufferbloat. Se o jogo ainda engasga, o problema provavelmente não é a conexão: veja o Gargalo e as temperaturas.";

        var m = new List<KeyValuePair<string, string>>();
        foreach (var p in pings) m.Add(new($"{p.Name} ({p.Address})", p.Text));
        if (dnsMs != null) m.Add(new("Resolução de DNS", $"{dnsMs:0} ms"));
        m.Add(new("Download", down != null ? $"{down:0.#} Mbps" : "—"));
        m.Add(new("Upload", up != null ? $"{up:0.#} Mbps" : "—"));
        if (downLoadedMs != null || upLoadedMs != null)
            m.Add(new("Latência sob carga (down / up)", $"{(downLoadedMs != null ? $"{downLoadedMs:0} ms" : "—")} / {(upLoadedMs != null ? $"{upLoadedMs:0} ms" : "—")}"));
        m.Add(new("Adaptador", $"{nic.Name} · {AdapterType(nic.NetworkInterfaceType)} · link {link}"));
        m.Add(new("IP / Gateway / DNS", $"{ip} / {gw} / {dns}"));

        progress("Concluído", 1);
        return new() { new DiskHealthCard
        {
            Title = "Diagnóstico de rede",
            Meta = $"{AdapterType(nic.NetworkInterfaceType)} · testado às {DateTime.Now:HH:mm:ss}",
            Verdict = verdict, Label = label, Reasons = reasons, Metrics = m,
        } };
    }

    private sealed class StreamingUploadContent(byte[] chunk, int repeatCount, Action<int> onChunkSent) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(System.IO.Stream stream, TransportContext? context)
        {
            for (int i = 0; i < repeatCount; i++)
            {
                await stream.WriteAsync(chunk).ConfigureAwait(false);
                onChunkSent(chunk.Length);
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = (long)chunk.Length * repeatCount;
            return true;
        }
    }
}
