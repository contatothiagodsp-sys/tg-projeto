using System.Diagnostics;
using System.IO;
using System.Text;
using LibreHardwareMonitor.Hardware;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Core.Diagnostics;

public sealed class WindowsSelfTestProvider : ISelfTestProvider
{
    private SelfTestSensorResults? _sensors;
    private Dictionary<string, Tweak>? _tweakMap;
    private IReadOnlyList<SelfTestTweakInfo>? _tweaks;
    private AppSettings? _settings;
    private readonly Dictionary<string, Dictionary<string, string?>> _roundTripBackupSnapshot = new(StringComparer.Ordinal);

    /// <summary>Instância da janela injetada; sem ela (linha de comando --autoteste), carrega a pasta como antes.</summary>
    public WindowsSelfTestProvider(AppSettings? settings = null) => _settings = settings;

    private AppSettings Settings => _settings ??= AppSettings.Load();

    public SelfTestSensorResults ReadSensors() => _sensors ??= ReadSensorsCore();

    public SelfTestAgentResult ReadAgent()
    {
        try
        {
            AgentResponse? response = AgentClient.GetStatusAsync().GetAwaiter().GetResult();
            if (response is null)
                return new SelfTestAgentResult(SelfTestProbeResult.Unavailable("Agente não respondeu (não está ativo ou não está instalado)."), null);
            if (!response.Ok)
                return new SelfTestAgentResult(SelfTestProbeResult.Failed("Agente respondeu com erro: " + response.Message), null);
            return new SelfTestAgentResult(SelfTestProbeResult.Ok("Agente respondeu."), response.Status?.Version);
        }
        catch (Exception ex)
        {
            return new SelfTestAgentResult(SelfTestProbeResult.Failed("Falha ao consultar o agente: " + FriendlyError.Of(ex)), null);
        }
    }

    public SelfTestProbeResult CheckFrameEtw()
    {
        if (!SecureFolder.IsElevated)
            return SelfTestProbeResult.Unavailable("A sessão ETW de frames exige administrador.");
        try
        {
            using var monitor = new FrameMonitor();
            monitor.Start();
            var waited = Stopwatch.StartNew();
            while (waited.ElapsedMilliseconds < 500 && !monitor.Running && monitor.Error is null)
                Thread.Sleep(10);
            if (monitor.Error is string error)
                return SelfTestProbeResult.Failed("Não foi possível abrir a sessão ETW de frames: " + error);
            if (!monitor.Running)
                return SelfTestProbeResult.Failed("A sessão ETW de frames não ficou ativa.");
            monitor.Stop();
            if (monitor.Running)
                return SelfTestProbeResult.Failed("A sessão ETW de frames não fechou.");
            return SelfTestProbeResult.Ok("Sessão ETW de frames abriu e fechou.");
        }
        catch (Exception ex)
        {
            return SelfTestProbeResult.Failed("Não foi possível abrir a sessão ETW de frames: " + FriendlyError.Of(ex));
        }
    }

    public SelfTestProbeResult CheckPresentMon()
    {
        try
        {
            string path = PresentMonPath();
            if (!File.Exists(path))
                return SelfTestProbeResult.Unavailable("PresentMon não está salvo neste PC.");
            string hash = BinaryTrust.Sha256(path);
            return string.Equals(hash, PresentMonTool.Sha256, StringComparison.OrdinalIgnoreCase)
                ? SelfTestProbeResult.Ok("PresentMon salvo confere com o SHA-256 fixado.")
                : SelfTestProbeResult.Failed("O PresentMon salvo não confere com o SHA-256 fixado.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SelfTestProbeResult.Failed("Não foi possível ler o PresentMon salvo.");
        }
    }

    public SelfTestProbeResult CheckVault()
    {
        try
        {
            string folder = SecureFolder.UserPathOnly();
            if (!File.Exists(Path.Combine(folder, "vault.key")))
                return SelfTestProbeResult.Unavailable("Cofre ainda não tem chave local neste usuário.");
            byte[] plain = Encoding.UTF8.GetBytes("autoteste-cofre");
            byte[] encrypted = CryptoVault.Default.EncryptBytes(plain, VaultPurpose.Secrets, "autoteste");
            byte[] decrypted = CryptoVault.Default.DecryptBytes(encrypted, VaultPurpose.Secrets, "autoteste");
            bool same = decrypted.AsSpan().SequenceEqual(plain);
            Array.Clear(decrypted);
            return same
                ? SelfTestProbeResult.Ok("Cofre abriu a chave e decifrou o texto de teste.")
                : SelfTestProbeResult.Failed("O texto decifrado pelo cofre não confere com o original.");
        }
        catch (Exception ex)
        {
            return SelfTestProbeResult.Failed("Não foi possível abrir e decifrar o cofre: " + FriendlyError.Of(ex));
        }
    }

    public IReadOnlyList<SelfTestTweakInfo> Tweaks
    {
        get
        {
            EnsureTweaks();
            return _tweaks!;
        }
    }

    public SelfTestProbeResult ReadTweak(SelfTestTweakInfo tweak)
    {
        SelfTestTweakState state = ReadTweakState(tweak);
        return state.Status switch
        {
            SelfTestStatus.Ok => SelfTestProbeResult.Ok(state.Detail),
            SelfTestStatus.Unavailable => SelfTestProbeResult.Unavailable(state.Detail),
            _ => SelfTestProbeResult.Failed(state.Detail),
        };
    }

    public SelfTestTweakState ReadTweakState(SelfTestTweakInfo tweak)
    {
        ArgumentNullException.ThrowIfNull(tweak);
        EnsureTweaks();
        if (_tweakMap is null || !_tweakMap.TryGetValue(tweak.Id, out Tweak? real))
            return SelfTestTweakState.Failed("Ajuste não encontrado no catálogo.");
        try
        {
            bool? value = real.Read();
            if (value is bool on)
                return SelfTestTweakState.Ok(on, on ? "Valor lido: ligado." : "Valor lido: desligado.");
            return SelfTestTweakState.Unavailable("A leitura do ajuste não retornou valor.");
        }
        catch (Exception ex)
        {
            return SelfTestTweakState.Failed("A leitura do ajuste lançou exceção: " + FriendlyError.Of(ex));
        }
    }

    public SelfTestProbeResult ApplyTweak(SelfTestTweakInfo tweak)
    {
        ArgumentNullException.ThrowIfNull(tweak);
        EnsureTweaks();
        if (_tweakMap is null || !_tweakMap.TryGetValue(tweak.Id, out Tweak? real))
            return SelfTestProbeResult.Failed("Ajuste não encontrado no catálogo.");
        return ApplyTweakCore(real);
    }

    internal SelfTestProbeResult ApplyTweakCore(Tweak real)
    {
        ArgumentNullException.ThrowIfNull(real);
        try
        {
            AppSettings s = Settings;
            bool hasBackup = s.Read(x => x.TweakBackup.Keys.Any(k => WindowsTweaks.BackupMatchesTweak(k, real.Id)));
            if (hasBackup)
                return SelfTestProbeResult.Skipped("Ajuste já tem valor original guardado na Central de Restauração; ida e volta não foi executada.");
            SnapshotBackup(real.Id, s);
            real.PrepareBackup?.Invoke(s);
            real.Write(true, s);
            s.Save();
            return SelfTestProbeResult.Ok("Ajuste aplicado.");
        }
        catch (Exception ex)
        {
            return SelfTestProbeResult.Failed("Não foi possível aplicar o ajuste: " + FriendlyError.Of(ex));
        }
    }

    public SelfTestProbeResult UndoTweak(SelfTestTweakInfo tweak)
    {
        ArgumentNullException.ThrowIfNull(tweak);
        EnsureTweaks();
        if (_tweakMap is null || !_tweakMap.TryGetValue(tweak.Id, out Tweak? real))
            return SelfTestProbeResult.Failed("Ajuste não encontrado no catálogo.");
        try
        {
            AppSettings s = Settings;
            real.Restore(s);
            s.Save();
            return SelfTestProbeResult.Ok("Ajuste desfeito.");
        }
        catch (Exception ex)
        {
            return SelfTestProbeResult.Failed("Não foi possível desfazer o ajuste: " + FriendlyError.Of(ex));
        }
    }

    public void AcceptRoundTrip(SelfTestTweakInfo tweak)
    {
        ArgumentNullException.ThrowIfNull(tweak);
        EnsureTweaks();
        if (_tweakMap is null || !_tweakMap.TryGetValue(tweak.Id, out Tweak? real)) return;
        if (!_roundTripBackupSnapshot.TryGetValue(real.Id, out var before)) return;
        AppSettings s = Settings;
        var added = new List<string>();
        s.Mutate(() =>
        {
            added = s.TweakBackup.Keys
                .Where(k => WindowsTweaks.BackupMatchesTweak(k, real.Id) && !before.ContainsKey(k))
                .ToList();
            foreach (string key in added) s.TweakBackup.Remove(key);
        });
        _roundTripBackupSnapshot.Remove(real.Id);
        if (added.Count > 0) s.Save();
    }

    public void LeaveRoundTripPending(SelfTestTweakInfo tweak, string reason)
    {
        ArgumentNullException.ThrowIfNull(tweak);
        EnsureTweaks();
        if (_tweakMap is null || !_tweakMap.TryGetValue(tweak.Id, out _)) return;
        try { Settings.Save(); }
        catch (Exception ex) { AppLog.Debug("autoteste", ex); }
    }

    private void SnapshotBackup(string id, AppSettings s)
    {
        var snapshot = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var kv in s.Read(x => x.TweakBackup.Where(kv => WindowsTweaks.BackupMatchesTweak(kv.Key, id)).ToList()))
            snapshot[kv.Key] = kv.Value;
        _roundTripBackupSnapshot[id] = snapshot;
    }

    public SelfTestProbeResult CheckGpuApi(SelfTestGpuApi api) => api switch
    {
        SelfTestGpuApi.Adlx => AmdAdlxBridge.IsAvailable
            ? SelfTestProbeResult.Ok("ADLX presente.")
            : SelfTestProbeResult.Unavailable("ADLX ausente (normal em PC sem AMD)."),
        SelfTestGpuApi.Nvml => Nvml.Available
            ? SelfTestProbeResult.Ok("NVML presente.")
            : SelfTestProbeResult.Unavailable("NVML ausente (normal em PC sem NVIDIA)."),
        SelfTestGpuApi.Nvapi => NvDriverProfiles.Init() is null
            ? SelfTestProbeResult.Ok("NVAPI presente.")
            : SelfTestProbeResult.Unavailable("NVAPI ausente (normal em PC sem NVIDIA)."),
        _ => SelfTestProbeResult.Failed("API de GPU desconhecida."),
    };

    public SelfTestProbeResult CheckGameLibrary()
    {
        try
        {
            var games = GameLibrary.Scan(Array.Empty<CustomGame>());
            return SelfTestProbeResult.Ok($"{games.Count} jogo(s) encontrado(s).");
        }
        catch (Exception ex)
        {
            return SelfTestProbeResult.Failed("Não foi possível ler a biblioteca de jogos: " + FriendlyError.Of(ex));
        }
    }

    public SelfTestProbeResult CheckPowerPlan()
    {
        string? scheme = PowerApi.ActiveScheme();
        return string.IsNullOrWhiteSpace(scheme)
            ? SelfTestProbeResult.Failed("Não foi possível ler o plano de energia ativo.")
            : SelfTestProbeResult.Ok("Plano de energia ativo lido.");
    }

    private void EnsureTweaks()
    {
        if (_tweakMap is not null) return;
        var all = WindowsTweaks.All();
        var map = new Dictionary<string, Tweak>(StringComparer.Ordinal);
        var list = new List<SelfTestTweakInfo>(all.Count);
        foreach (var tweak in all)
        {
            if (!map.TryAdd(tweak.Id, tweak)) continue;
            list.Add(new SelfTestTweakInfo(tweak.Id, tweak.Title)
            {
                NeedsRestart = tweak.NeedsRestart,
                Safety = tweak.Safety,
            });
        }
        _tweakMap = map;
        _tweaks = list;
    }

    private static SelfTestSensorResults ReadSensorsCore()
    {
        var computer = new Computer
        {
            IsCpuEnabled = true,
            IsGpuEnabled = true,
            IsMemoryEnabled = true,
            IsMotherboardEnabled = true,
            IsStorageEnabled = false,
            IsNetworkEnabled = false,
            IsControllerEnabled = false,
        };
        try
        {
            computer.Open();
            return new SelfTestSensorResults(
                ProbeHardware(computer, h => h.HardwareType == HardwareType.Cpu, missingIsUnavailable: false, "CPU"),
                ProbeHardware(computer, h => h.HardwareType is HardwareType.GpuAmd or HardwareType.GpuNvidia or HardwareType.GpuIntel, missingIsUnavailable: true, "GPU"),
                ProbeHardware(computer, h => h.HardwareType == HardwareType.Motherboard, missingIsUnavailable: true, "Placa-mãe"),
                ProbePawnIo());
        }
        catch (Exception ex)
        {
            var failed = SelfTestProbeResult.Failed("Não foi possível abrir os sensores: " + FriendlyError.Of(ex));
            return new SelfTestSensorResults(failed, failed, failed, ProbePawnIo());
        }
        finally
        {
            try { computer.Close(); }
            catch (Exception ex) { AppLog.Debug("autoteste", ex); }
        }
    }

    private static SelfTestProbeResult ProbeHardware(Computer computer, Func<IHardware, bool> match, bool missingIsUnavailable, string label)
    {
        var devices = computer.Hardware.Where(match).ToList();
        if (devices.Count == 0)
            return missingIsUnavailable
                ? SelfTestProbeResult.Unavailable($"{label}: hardware não encontrado.")
                : SelfTestProbeResult.Failed($"{label}: hardware não encontrado.");
        int valid = 0, errors = 0;
        foreach (var hw in devices) valid += ReadHardware(hw, ref errors);
        if (valid > 0) return SelfTestProbeResult.Ok($"{label}: {valid} sensor(es) responderam.");
        if (errors > 0) return SelfTestProbeResult.Failed($"{label}: a leitura dos sensores falhou.");
        return missingIsUnavailable
            ? SelfTestProbeResult.Unavailable($"{label}: sem sensores disponíveis neste PC.")
            : SelfTestProbeResult.Failed($"{label}: os sensores não entregaram leitura.");
    }

    private static int ReadHardware(IHardware hw, ref int errors)
    {
        try { hw.Update(); }
        catch (Exception) { errors++; }
        int valid = 0;
        try
        {
            foreach (var sensor in hw.Sensors)
            {
                try
                {
                    if (sensor.Value is float value && float.IsFinite(value)) valid++;
                }
                catch (Exception) { errors++; }
            }
        }
        catch (Exception) { errors++; }
        try
        {
            foreach (var sub in hw.SubHardware) valid += ReadHardware(sub, ref errors);
        }
        catch (Exception) { errors++; }
        return valid;
    }

    private static SelfTestProbeResult ProbePawnIo()
    {
        try
        {
            bool active = ServiceStatus.IsRunning("PawnIO") == true || NativeCpuSensors.DeviceResponds(@"\\.\PawnIO");
            return active
                ? SelfTestProbeResult.Ok("Driver PawnIO ativo.")
                : SelfTestProbeResult.Unavailable("Driver PawnIO não encontrado ou parado.");
        }
        catch (Exception ex)
        {
            return SelfTestProbeResult.Failed("Não foi possível verificar o PawnIO: " + FriendlyError.Of(ex));
        }
    }

    private static string PresentMonPath()
    {
        string fileName = $"PresentMon-{PresentMonTool.Version}-x64.exe";
        string common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "tHgOptimization", "PresentMon");
        if (SecureFolder.IsElevated) return Path.Combine(common, fileName);
        if (Directory.Exists(common)) return Path.Combine(common, fileName);
        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "tHgOptimization", "PresentMon");
        return Path.Combine(local, fileName);
    }
}
