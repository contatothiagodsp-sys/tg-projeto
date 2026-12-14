using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ThgOptimization.ViewModels;

/// <summary>O que a aba DDU usa do sistema. Os testes trocam cada peça: nada aqui pode remover driver de verdade num teste.</summary>
public sealed record DduServices(
    Func<IReadOnlyList<GpuInfo>> Gpus,
    Func<VideoVendor, List<DriverPackage>> Packages,
    Func<DduCleaner.SafeModeReadiness> Readiness,
    Func<string, bool> SuspendBitLocker,
    Func<VideoVendor, DduOptions, string> ScheduleSafeMode,
    Func<VideoVendor, DduOptions, int?> RunNow,
    Func<bool> InSafeMode,
    Func<bool> WindowsUpdateBlocked,
    Action UnblockWindowsUpdate,
    Func<string, string, string, string, Task<bool>> Confirm,
    Action<string, string> Toast,
    Func<string, bool>? ResumeBitLocker = null);

/// <summary>
/// Remoção limpa de driver (`Otimizar › DDU`): alvo, opções, lista de pacotes, limpeza no Modo de Segurança (com
/// BitLocker suspenso para a volta) ou agora no Windows. Sem Avalonia: roda nos testes.
/// </summary>
public sealed partial class DduViewModel : ObservableObject
{
    private readonly DduServices _svc;
    private bool _vendorDetected;

    public DduViewModel(DduServices services)
    {
        _svc = services;
        RefreshBanner();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNvidia), nameof(IsAmd), nameof(IsIntel), nameof(IsAllVideo), nameof(IsRealtek))]
    private VideoVendor _vendor = VideoVendor.Nvidia;

    public bool IsNvidia => Vendor == VideoVendor.Nvidia;
    public bool IsAmd => Vendor == VideoVendor.Amd;
    public bool IsIntel => Vendor == VideoVendor.Intel;
    public bool IsAllVideo => Vendor == VideoVendor.AllVideo;
    public bool IsRealtek => Vendor == VideoVendor.Realtek;

    [ObservableProperty] private bool _restorePoint = true;
    [ObservableProperty] private bool _backup;
    [ObservableProperty] private bool _shaderCache = true;
    [ObservableProperty] private bool _leftovers = true;
    [ObservableProperty] private bool _blockWindowsUpdate = true;

    [ObservableProperty] private string _status = "Clique em Listar pacotes para inspecionar os drivers encontrados no Driver Store.";
    [ObservableProperty] private bool _safeMode;
    [ObservableProperty] private bool _wuBlocked;
    [ObservableProperty] private bool _scanning;
    [ObservableProperty] private bool _cleaning;

    public string SafeModeText => SafeMode ? "Modo de Segurança ATIVO" : "Modo normal do Windows";
    partial void OnSafeModeChanged(bool value) => OnPropertyChanged(nameof(SafeModeText));

    public ObservableCollection<DriverPackage> Packages { get; } = new();

    [RelayCommand]
    private void SelectVendor(VideoVendor v) => Vendor = v;

    /// <summary>Alvo inicial pelo fabricante da primeira placa de vídeo, uma vez só (depois vale a escolha do usuário).</summary>
    public void DetectVendor()
    {
        var gpus = _svc.Gpus();
        if (_vendorDetected || gpus.Count == 0) return;
        _vendorDetected = true;
        string v = gpus[0].Vendor;
        Vendor = v.Contains("AMD", StringComparison.OrdinalIgnoreCase) ? VideoVendor.Amd
               : v.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? VideoVendor.Intel
               : VideoVendor.Nvidia;
    }

    public void RefreshBanner()
    {
        SafeMode = _svc.InSafeMode();
        WuBlocked = _svc.WindowsUpdateBlocked();
    }

    internal DduOptions Options(DduFinish finish) => new(
        Backup: Backup,
        BlockWindowsUpdate: BlockWindowsUpdate,
        ShaderCache: ShaderCache,
        Leftovers: Leftovers,
        Monitors: true,
        StoreApps: true,
        RestorePoint: RestorePoint,
        InstallerPath: null,
        Finish: finish);

    [RelayCommand]
    private async Task Scan()
    {
        Scanning = true;
        Packages.Clear();
        var v = Vendor;
        Status = $"Consultando pacotes {DduCleaner.Name(v)} no Driver Store…";
        try
        {
            var pkgs = await Task.Run(() => _svc.Packages(v));
            Status = pkgs.Count > 0
                ? $"{pkgs.Count} pacote(s) encontrado(s) para {DduCleaner.Name(v)}."
                : $"Nenhum pacote de terceiros encontrado para {DduCleaner.Name(v)}.";
            foreach (var p in pkgs) Packages.Add(p);
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Warn("ddu", ex);
            Status = $"Não deu para listar os pacotes: {Infrastructure.FriendlyError.Of(ex)}";
        }
        finally { Scanning = false; }
    }

    [RelayCommand]
    private async Task CleanInSafeMode()
    {
        try { await CleanInSafeModeCore(); }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Error("ddu", ex);
            _svc.Toast("DDU", Infrastructure.FriendlyError.Of(ex));
        }
    }

    private async Task CleanInSafeModeCore()
    {
        var v = Vendor;
        var ready = await Task.Run(_svc.Readiness);
        bool needsBitLockerSuspend = ready.BitLockerActive && !string.IsNullOrEmpty(ready.BitLockerDrive);

        // Recolhe todas as decisões do usuário ANTES de qualquer alteração no sistema.
        if (needsBitLockerSuspend)
        {
            if (!await _svc.Confirm("BitLocker detectado",
                    $"O drive {ready.BitLockerDrive} está protegido por BitLocker.\nSuspender a proteção apenas para o ciclo de ida e volta ao Modo de Segurança?",
                    "Suspender e continuar", "Cancelar"))
                return;
        }
        else if (!string.IsNullOrEmpty(ready.WarningMessage))
        {
            if (!await _svc.Confirm("Aviso antes do Modo de Segurança", ready.WarningMessage, "Entendi, agendar", "Cancelar"))
                return;
        }

        if (!await _svc.Confirm($"Limpar {DduCleaner.What(v)} no Modo de Segurança?",
                "O Windows reiniciará em 5 segundos no Modo de Segurança, executará a limpeza completa e voltará automaticamente ao Windows normal.",
                "Reiniciar e limpar", "Cancelar"))
            return;

        // Preparo + agendamento como transação com compensação em caso de falha.
        bool bitLockerSuspended = false;
        if (needsBitLockerSuspend)
        {
            bitLockerSuspended = await Task.Run(() => _svc.SuspendBitLocker(ready.BitLockerDrive!));
            if (!bitLockerSuspended)
            {
                Status = "Não foi possível suspender o BitLocker automaticamente.";
                _svc.Toast("DDU", Status);
                return;
            }
        }

        var options = Options(DduFinish.Restart);
        string err;
        try
        {
            err = await Task.Run(() => _svc.ScheduleSafeMode(v, options));
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Error("ddu", ex);
            err = Infrastructure.FriendlyError.Of(ex);
        }

        if (!string.IsNullOrEmpty(err))
        {
            if (bitLockerSuspended)
            {
                bool resumed = false;
                if (_svc.ResumeBitLocker != null)
                {
                    try { resumed = await Task.Run(() => _svc.ResumeBitLocker(ready.BitLockerDrive!)); }
                    catch (Exception ex) { Infrastructure.AppLog.Warn("ddu", ex); }
                }
                string comp = resumed
                    ? "A proteção do BitLocker foi reativada."
                    : $"Atenção: o BitLocker de {ready.BitLockerDrive} ficou suspenso e precisa ser reativado.";
                Status = $"{err} {comp}";
                _svc.Toast("DDU", Status);
            }
            else
            {
                Status = err;
                _svc.Toast("DDU", err);
            }
            return;
        }

        Status = $"Limpeza de {DduCleaner.What(v)} agendada para o Modo de Segurança. O Windows reiniciará em instantes.";
    }

    [RelayCommand]
    private async Task CleanNow()
    {
        var v = Vendor;
        if (!await _svc.Confirm($"Limpar {DduCleaner.What(v)} agora?",
                "A tela pode piscar temporariamente enquanto o driver é removido. Deseja iniciar a limpeza em processo isolado?", "Iniciar limpeza", "Cancelar"))
            return;
        Cleaning = true;
        Status = $"Iniciando remoção de {DduCleaner.What(v)}…";
        try
        {
            var options = Options(DduFinish.None);
            int? code = await Task.Run(() => _svc.RunNow(v, options));
            Status = ResultText(v, code);
            RefreshBanner();
        }
        catch (Exception ex) { Status = $"Falha ao iniciar DDU: {ex.Message}"; }
        finally { Cleaning = false; }
    }

    [RelayCommand]
    private void UnblockWindowsUpdate()
    {
        _svc.UnblockWindowsUpdate();
        RefreshBanner();
        _svc.Toast("DDU", "Windows Update liberado novamente para baixar drivers.");
    }

    internal static string ResultText(VideoVendor vendor, int? exitCode) => exitCode switch
    {
        null => $"A limpeza de {DduCleaner.Name(vendor)} ainda está rodando em segundo plano. Acompanhe pelo registro em {DduCleaner.LogPath}.",
        DduCleaner.ExitAborted => $"Nada foi removido: o backup dos drivers ou o ponto de restauração pedidos falharam. Veja o registro em {DduCleaner.LogPath}.",
        DduCleaner.ExitError => $"A limpeza de {DduCleaner.Name(vendor)} parou com erro. Veja o registro em {DduCleaner.LogPath}.",
        0 => $"Nada de {DduCleaner.Name(vendor)} foi removido. Veja o registro em {DduCleaner.LogPath}.",
        int n when n > 0 && n <= 250 => $"Limpeza concluída para {DduCleaner.Name(vendor)}: {n}{(n == 250 ? "+" : "")} item(ns) removido(s). Veja o registro em {DduCleaner.LogPath}.",
        int n => $"A limpeza terminou com o código {n}. Veja o registro em {DduCleaner.LogPath}.",
    };
}
