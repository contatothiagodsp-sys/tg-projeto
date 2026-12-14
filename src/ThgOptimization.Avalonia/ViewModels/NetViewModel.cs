using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ThgOptimization.ViewModels;

/// <summary>O que a parte de rede usa do sistema. Os testes trocam cada peça.</summary>
public sealed record NetServices(
    Func<CancellationToken, Task<List<ServerPing>>> PingServers,
    Func<CancellationToken, Task<List<DnsResult>>> BenchmarkDns,
    Func<string, string, string> SetDns,
    Func<string> RestoreDns,
    Func<bool> HasDnsBackup,
    Func<bool> QosEnabled,
    Func<bool, string> SetQos,
    Func<bool> IsAdmin);

public sealed record DnsRow(DnsResult Result, bool CanUse)
{
    public string Name => Result.Name;
    public string Server => Result.Server;
    public string Value => Result.Value;
}

/// <summary>
/// Rede para jogos (`Hardware › Rede &amp; Latência`): tempo até datacenters de jogos (TCP), comparação de DNS com troca
/// reversível e a marca de prioridade (QoS DSCP 46) para os executáveis dos jogos. Sem nada de Avalonia: roda nos testes.
/// </summary>
public partial class NetViewModel : ObservableObject
{
    private readonly NetServices _svc;

    public ObservableCollection<ServerPing> Servers { get; } = new();
    public ObservableCollection<DnsRow> Dns { get; } = new();

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Idle))] private bool _busy;
    [ObservableProperty] private string _statusText = "Mede o tempo até servidores onde ficam jogos online e compara servidores DNS. Leva uns 20 segundos.";
    [ObservableProperty] private bool _canRestoreDns;
    [ObservableProperty] private string _qosText = "";
    [ObservableProperty] private bool _qosOn;

    public bool Idle => !Busy;

    public NetViewModel(NetServices services)
    {
        _svc = services;
        CanRestoreDns = Safe(services.HasDnsBackup);
    }

    private static bool Safe(Func<bool> f)
    {
        try { return f(); } catch (Exception ex) when (ex is not OutOfMemoryException) { Infrastructure.AppLog.Debug("rede", ex); return false; }
    }

    public async Task LoadAsync()
    {
        CanRestoreDns = Safe(_svc.HasDnsBackup);
        bool on = await Task.Run(() => Safe(_svc.QosEnabled));
        QosOn = on;
        QosText = on ? $"Ativo: {NetExtra.QosGames.Length} jogos marcados com prioridade (DSCP 46)."
                     : "Desligado: os pacotes dos jogos saem sem marca de prioridade. Só ajuda se o roteador respeitar a marca.";
    }

    [RelayCommand]
    private async Task Measure()
    {
        if (Busy) return;
        Busy = true;
        StatusText = "Medindo servidores e DNS…";
        try
        {
            Servers.Clear();
            foreach (var s in await _svc.PingServers(CancellationToken.None)) Servers.Add(s);
            var dns = await _svc.BenchmarkDns(CancellationToken.None);
            Dns.Clear();
            foreach (var d in dns) Dns.Add(new DnsRow(d, !d.Current && d.Ms != null && NetExtra.PublicDns.Any(p => p.Primary == d.Server)));
            StatusText = Verdict(dns);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            StatusText = "Não foi possível medir: " + Infrastructure.FriendlyError.Of(ex);
        }
        finally { Busy = false; }
    }

    internal static string Verdict(IReadOnlyList<DnsResult> dns)
    {
        var best = dns.Where(d => d.Ms != null).OrderBy(d => d.Ms).FirstOrDefault();
        var cur = dns.FirstOrDefault(d => d.Current);
        if (best == null) return "Nenhum DNS respondeu: confira a conexão.";
        if (cur?.Ms is double c && best.Ms is double b && c - b > 5 && !best.Current)
            return $"O DNS {best.Name} respondeu {c - b:0} ms mais rápido que o seu. Isso acelera a entrada em partidas e sites, não o ping dentro do jogo.";
        return "O DNS que você usa já está entre os mais rápidos.";
    }

    [RelayCommand]
    private async Task UseDns(DnsRow? row)
    {
        if (row == null || Busy) return;
        if (!_svc.IsAdmin()) { StatusText = "Abra o tHg Optimization como administrador para trocar o DNS."; return; }
        var pub = NetExtra.PublicDns.FirstOrDefault(p => p.Primary == row.Server);
        if (pub.Primary == null) { StatusText = "Esse já é o DNS do seu roteador ou provedor. Use \"Voltar ao DNS anterior\" para retornar a ele."; return; }
        Busy = true;
        StatusText = $"Aplicando DNS {pub.Name}…";
        try
        {
            string err = await Task.Run(() => _svc.SetDns(pub.Primary, pub.Secondary));
            StatusText = err.Length == 0 ? $"DNS {pub.Name} em uso ({pub.Primary} e {pub.Secondary}). \"Voltar ao DNS anterior\" desfaz." : "Não foi possível trocar: " + err;
            CanRestoreDns = Safe(_svc.HasDnsBackup);
        }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task RestoreDns()
    {
        if (Busy) return;
        if (!_svc.IsAdmin()) { StatusText = "Abra o tHg Optimization como administrador para trocar o DNS."; return; }
        Busy = true;
        try
        {
            string err = await Task.Run(_svc.RestoreDns);
            StatusText = err.Length == 0 ? "O DNS voltou a ser como antes." : err;
            CanRestoreDns = Safe(_svc.HasDnsBackup);
        }
        finally { Busy = false; }
    }

    [RelayCommand]
    private async Task ToggleQos()
    {
        if (Busy) return;
        if (!_svc.IsAdmin()) { QosText = "Abra o tHg Optimization como administrador para mudar a prioridade dos jogos."; return; }
        Busy = true;
        try
        {
            string err = await Task.Run(() => _svc.SetQos(!QosOn));
            if (err.Length > 0) { QosText = "Não foi possível alterar: " + err; return; }
        }
        finally { Busy = false; }
        await LoadAsync();
    }
}
