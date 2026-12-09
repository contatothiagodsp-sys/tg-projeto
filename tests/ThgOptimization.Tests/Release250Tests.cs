using System.IO;
using System.Text;
using System.Text.Json;
using ThgOptimization.Core.Intelligence;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

/// <summary>2.5.0: fix do auto-update, agente em 2 processos (IPC Named Pipe), instalação não-singlefile, AES-256-GCM ponta a ponta e motor nativo .NET 10.</summary>
public class Release250Tests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("thg-r250-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Installer_script_waits_for_app_stops_agent_and_supports_SourceDir()
    {
        string iss = File.ReadAllText(Path.Combine(RepoText.Root, "installer", "tHgOptimization.iss"));
        Assert.DoesNotContain("AppMutex=", iss);
        // O agente da tarefa agendada fica vivo depois que a UI fecha: o instalador o encerra antes de copiar, sem esperar.
        Assert.Contains("function PrepareToInstall", iss);
        Assert.Contains("/F /IM ThgAgent.exe", iss);
        Assert.DoesNotContain("CheckForMutexes(AgentMutex)", iss);
        // Tarefa do agente: grupo Usuários, na bateria e sem limite de tempo; o schtasks antigo só de reserva.
        Assert.Contains("-GroupId ''S-1-5-32-545''", iss);
        Assert.Contains("-AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero)", iss);
        Assert.Contains("HasAgent and AgentTaskMissing", iss);
        // winget fica em pasta gravável pelo usuário: nunca roda elevado pelo instalador.
        Assert.Matches(@"WingetPath\}"";[^\r\n]*\\\r?\n[^\r\n]*runasoriginaluser", iss);
        Assert.Contains("WaitAppClosed(45)", iss);
        Assert.Contains("if Result then Sleep(500);", iss);
        Assert.Contains("#ifdef SourceDir", iss);
        Assert.Contains("IsUpdate", iss);
        Assert.Contains("--after-update", iss);
    }

    [Fact]
    public void AppUpdater_logs_installer_next_to_binary_in_silent_update()
    {
        string path = Path.Combine(@"C:\ProgramData\tHgOptimization\update", "tHgOptimization-Setup-2.5.0.exe");
        string log = AppUpdater.InstallLogPath(path);
        Assert.EndsWith("instalacao.log", log);
        Assert.Equal(Path.GetDirectoryName(path), Path.GetDirectoryName(log));

        string args = AppUpdater.InstallerArgs(log);
        Assert.Contains("/VERYSILENT", args);
        Assert.Contains("/SUPPRESSMSGBOXES", args);
        Assert.Contains("/UPDATE", args);
        Assert.Contains($"\"/LOG={log}\"", args);
    }

    [Fact]
    public void Workflows_publish_versioned_installer_agent_and_test_iss_changes()
    {
        string publicar = File.ReadAllText(Path.Combine(RepoText.Root, ".github", "workflows", "publicar.yml"));
        int versionedIdx = publicar.IndexOf("dist/tHgOptimization-Setup-$env:APPVER.exe", StringComparison.Ordinal);
        int fixedIdx = publicar.IndexOf("'dist/tHgOptimization-Setup.exe'", StringComparison.Ordinal);
        Assert.True(versionedIdx >= 0 && fixedIdx > versionedIdx);
        Assert.Contains("src/ThgOptimization.Avalonia/ThgOptimization.Avalonia.csproj", publicar);
        Assert.Contains("agent-rs/Cargo.toml", publicar);
        Assert.Contains("Directory.Build.props", publicar);
        Assert.Contains("ThgOptimization.Avalonia.Tests.csproj", publicar);
        Assert.Contains("\"/DSourceDir=..\\dist-app\"", publicar);

        string instalador = File.ReadAllText(Path.Combine(RepoText.Root, ".github", "workflows", "instalador.yml"));
        Assert.Contains("installer/tHgOptimization.iss", instalador);
        Assert.Contains("src/ThgOptimization.Avalonia/ThgOptimization.Avalonia.csproj", instalador);
        Assert.Contains("ThgAgent.exe", instalador);
    }

    [Theory]
    [InlineData("Windows 10 Pro", 26100, "Windows 11 Pro")]
    [InlineData("Windows 10 Home", 22000, "Windows 11 Home")]
    [InlineData("Windows 10 Pro", 19045, "Windows 10 Pro")]
    [InlineData(null, 22631, "Windows 11")]
    [InlineData("", 19045, "Windows 10")]
    public void NativeSystemInfo_normalizes_windows_11_caption_from_build(string? raw, int build, string expected)
    {
        Assert.Equal(expected, NativeSystemInfo.NormalizeWindowsCaption(raw, build));
    }

    [Fact]
    public void NativeSystemInfo_prefers_discrete_gpu_driver_and_matches_adapter()
    {
        var entries = new[]
        {
            new NativeSystemInfo.GpuDriverEntry("AMD Radeon(TM) Graphics", "32.0.1000.1"),
            new NativeSystemInfo.GpuDriverEntry("NVIDIA GeForce RTX 4080", "32.0.15.6636"),
            new NativeSystemInfo.GpuDriverEntry("Microsoft Basic Display Adapter", "10.0.1.0"),
        };

        Assert.Equal("32.0.15.6636", NativeSystemInfo.SelectPrimaryGpuDriver(entries));
        Assert.Equal("32.0.15.6636", NativeSystemInfo.MatchGpuDriver(entries, "NVIDIA GeForce RTX 4080"));
        Assert.Equal("32.0.1000.1", NativeSystemInfo.MatchGpuDriver(entries, "AMD Radeon(TM) Graphics (TM)"));
        Assert.Null(NativeSystemInfo.MatchGpuDriver(entries, "Microsoft Basic Display Adapter"));
    }

    [Fact]
    public void NativeSystemInfo_reads_live_memory_os_and_cpu()
    {
        var mem = NativeSystemInfo.ReadMemoryStatus();
        Assert.NotNull(mem);
        Assert.True(mem!.Value.TotalPhys > 0);
        Assert.True(mem.Value.AvailPhys <= mem.Value.TotalPhys);

        var os = NativeSystemInfo.ReadOsInfo();
        Assert.NotNull(os);
        Assert.False(string.IsNullOrWhiteSpace(os!.Value.Caption));
        Assert.False(string.IsNullOrWhiteSpace(os.Value.Build));

        string? cpu = NativeSystemInfo.ReadCpuName();
        Assert.False(string.IsNullOrWhiteSpace(cpu));
    }

    [Fact]
    public void CryptoVault_zero_alloc_aad_roundtrip_tamper_and_inspect_health()
    {
        using var vault = CryptoVault.ForDirectory(_dir, "S-1-5-21-R250");
        string encryptedPath = Path.Combine(_dir, "settings.json");
        string plaintextPath = Path.Combine(_dir, "ddu-job.json");

        vault.WriteJsonAtomic(encryptedPath, new { ok = true, count = 42 }, VaultPurpose.Settings, new JsonSerializerOptions());
        File.WriteAllText(plaintextPath, "{\"Vendor\":0}");

        var health = CryptoVault.InspectHealth(_dir);
        Assert.True(health.MasterKeyPresent);
        Assert.Equal(1, health.EncryptedFiles);
        Assert.Equal(1, health.PlaintextFiles);

        byte[] blob = File.ReadAllBytes(encryptedPath);
        Assert.True(CryptoVault.IsVaultBlob(blob));
        blob[^1] ^= 0xFF; // adulteração do ciphertext/tag
        File.WriteAllBytes(encryptedPath, blob);

        var read = vault.ReadJsonCompat<Dictionary<string, object>>(encryptedPath, VaultPurpose.Settings, new JsonSerializerOptions());
        Assert.True(read.Tampered);
    }

    [Fact]
    public void DduCleaner_encrypts_job_on_disk_and_rejects_tampered_payload()
    {
        using var vault = CryptoVault.ForDirectory(_dir, "S-1-5-21-DDU");
        string jobPath = Path.Combine(_dir, "ddu-job.json");
        var job = new DduJob(VideoVendor.Nvidia, new DduOptions(Backup: true, BlockWindowsUpdate: true, ShaderCache: false, Leftovers: true));

        DduCleaner.SaveJob(jobPath, job, vault);
        byte[] raw = File.ReadAllBytes(jobPath);
        Assert.True(CryptoVault.IsVaultBlob(raw));

        var loaded = DduCleaner.LoadJob(jobPath, vault);
        Assert.NotNull(loaded);
        Assert.Equal(VideoVendor.Nvidia, loaded!.Vendor);
        Assert.True(loaded.Options.BlockWindowsUpdate);

        // Adulteração no payload deve falhar na autenticação e devolver null
        raw[^2] ^= 0x55;
        File.WriteAllBytes(jobPath, raw);
        Assert.Null(DduCleaner.LoadJob(jobPath, vault));

        // Tentativa de downgrade para arquivo JSON em texto claro deve ser recusada (sem bypass de AEAD)
        File.WriteAllText(jobPath, JsonSerializer.Serialize(job));
        var legacy = DduCleaner.LoadJob(jobPath, vault);
        Assert.Null(legacy);
    }

    [Fact]
    public void IntelligenceStore_auto_seals_legacy_plaintext_file_on_load()
    {
        string intelDir = Path.Combine(_dir, "intel");
        Directory.CreateDirectory(intelDir);
        string intelPath = Path.Combine(intelDir, "intelligence.json");
        var legacy = new IntelligenceData
        {
            Version = IntelligenceData.CurrentVersion,
            History = new() { new DiagnosisEntry { At = DateTime.UtcNow, GameKey = "cs2", GameName = "CS2", Headline = "GPU" } },
        };
        File.WriteAllText(intelPath, JsonSerializer.Serialize(legacy));
        Assert.False(CryptoVault.IsVaultBlob(File.ReadAllBytes(intelPath)));

        using var store = new IntelligenceStore(intelPath);
        Assert.True(CryptoVault.IsVaultBlob(File.ReadAllBytes(intelPath)));
        Assert.Equal(1, store.Read(d => d.History.Count));
    }

    [Fact]
    public async Task AgentIpc_named_pipe_server_and_client_exchange_commands()
    {
        string pipe = "thg-test-pipe-" + Guid.NewGuid().ToString("N");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var server = new AgentServer(pipe, (req, _) =>
        {
            if (req.Command == "ping") return Task.FromResult(new AgentResponse(true, "pong"));
            if (req.Command == "status")
            {
                var payload = new AgentStatusPayload(1234, 18, 12, 5, 32768, 24000, "2.5.0");
                return Task.FromResult(new AgentResponse(true, "ok", payload));
            }
            if (req.Command == "shutdown")
            {
                cts.CancelAfter(20);
                return Task.FromResult(new AgentResponse(true, "encerrando"));
            }
            return Task.FromResult(new AgentResponse(false, "desconhecido"));
        });

        var runTask = server.RunAsync(cts.Token);

        var ping = await AgentClient.PingAsync(pipe, cts.Token);
        Assert.NotNull(ping);
        Assert.True(ping!.Ok);
        Assert.Equal("pong", ping.Message);

        var status = await AgentClient.GetStatusAsync(pipe, cts.Token);
        Assert.NotNull(status);
        Assert.NotNull(status!.Status);
        Assert.Equal(1234, status.Status!.Pid);

        var shutdown = await AgentClient.ShutdownAsync(pipe, 1000, cts.Token);
        Assert.NotNull(shutdown);
        Assert.True(shutdown!.Ok);

        await runTask;
    }

    [Fact]
    public void CompetitiveProfiles_vanguard_frozenset_and_whatsnew_250_work()
    {
        Assert.True(CompetitiveProfiles.IsVanguardProtected("vgc"));
        Assert.True(CompetitiveProfiles.IsVanguardProtected("VALORANT-Win64-Shipping"));
        Assert.False(CompetitiveProfiles.IsVanguardProtected("cs2"));

        Assert.True(WhatsNew.ShouldShow("2.2.0", "2.5.0"));
        Assert.False(WhatsNew.ShouldShow("2.5.0", "2.5.0"));
        Assert.False(string.IsNullOrWhiteSpace(WhatsNew.NotesFor("2.5.0")));
    }
}
