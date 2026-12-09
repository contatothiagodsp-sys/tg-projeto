using System.IO;
using System.IO.Compression;
using System.Text;
using ThgOptimization.Core.Software;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Tests;

public sealed class Milestone3PerfTests
{
    [Fact]
    public void ProcessPolicyDb_protects_discord_spotify_rgb_fans_from_suspend_and_ecoqos()
    {
        // Discord, Spotify, OBS e daemons de RGB/Fans nunca entram em EcoQoS nem em Suspend.
        foreach (string proc in new[] { "Discord", "Spotify", "obs64", "voicemeeter", "L-Connect 3", "LConnectService", "SignalRgb", "OpenRGB", "iCUE" })
        {
            Assert.True(ProcessPolicyDb.IsNeverSuspend(proc), $"{proc} deve ser NeverSuspend");
            Assert.True(ProcessPolicyDb.IsNeverEcoQos(proc), $"{proc} deve ser NeverEcoQos");
            Assert.False(ProcessPolicyDb.EcoQosTargets.Contains(proc), $"{proc} não pode estar em EcoQosTargets");
        }

        // Anti-cheats modernos reconhecidos
        foreach (string ac in new[] { "vgc", "EasyAntiCheat_EOS", "BEService", "FACEIT", "faceitservice", "EAAntiCheat.GameService", "GameMon64", "SGuard64" })
            Assert.True(ProcessPolicyDb.IsAntiCheat(ac), $"{ac} deve ser AntiCheat");

        // CS2 só vira anti-cheat protegido quando FACEIT está ativo
        Assert.False(ProcessPolicyDb.IsAntiCheatGame("cs2.exe", null, new[] { "steam", "Discord" }));
        Assert.True(ProcessPolicyDb.IsAntiCheatGame("cs2.exe", null, new[] { "steam", "faceitservice" }));
    }

    [Fact]
    public void WlanBoost_uses_opcode_2_background_scan_and_implements_IDisposable()
    {
        Assert.Equal(2u, WlanBoost.WlanIntfOpcodeBackgroundScanEnabled);
        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(WlanBoost)));
    }

    [Fact]
    public void VrrDetector_parses_EDID_range_limits_0xFD_descriptor()
    {
        byte[] edid = new byte[128];
        edid[24] = 0x01; // Continuous timings
        // Descritor 0 no offset 54: 00 00 00 FD flags minV maxV
        edid[54 + 3] = 0xFD;
        edid[54 + 5] = 48;  // 48 Hz min
        edid[54 + 6] = 165; // 165 Hz max
        var res = VrrDetector.ParseEdidVrr(edid);
        Assert.True(res.Supported);
        Assert.Equal(48, res.MinHz);
        Assert.Equal(165, res.MaxHz);

        // Sem descriptor 0xFD / faixa fixa não dá falso positivo
        byte[] fixedEdid = new byte[128];
        Assert.False(VrrDetector.ParseEdidVrr(fixedEdid).Supported);
    }

    [Fact]
    public void AmdSnapshot_Norm_strips_repeated_AMD_Radeon_prefixes_and_Portuguese_Qualidade()
    {
        Assert.Equal("anti-lag", AmdSnapshot.Norm("AMD Radeon™ Anti-Lag"));
        Assert.Equal("radeon chill", "radeon chill");
        Assert.Equal("chill", AmdSnapshot.Norm("Radeon® Chill"));

        string dir = Path.Combine(Path.GetTempPath(), "thg-amd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string inputZip = Path.Combine(dir, "in.zip");
            string outputZip = Path.Combine(dir, "out.zip");
            string json = """
                [
                  {"Name":"AMD Radeon Anti-Lag","Value":"FALSE"},
                  {"Name":"Texture Filtering Quality","Value":"Qualidade","FeatureListIndex":2}
                ]
                """;
            using (var fs = File.Create(inputZip))
            using (var za = new ZipArchive(fs, ZipArchiveMode.Create))
            using (var sw = new StreamWriter(za.CreateEntry("rssettings.json").Open(), Encoding.UTF8))
                sw.Write(json);

            var changes = AmdSnapshot.Generate(inputZip, outputZip);
            Assert.Contains(changes, c => c.Contains("Anti-Lag", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(changes, c => c.Contains("filtragem de textura", StringComparison.OrdinalIgnoreCase));

            using var outZip = ZipFile.OpenRead(outputZip);
            using var sr = new StreamReader(outZip.GetEntry("rssettings.json")!.Open());
            string outJson = sr.ReadToEnd();
            Assert.Contains("\"Desempenho\"", outJson);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void NvDriverProfiles_picks_generation_aware_DLSS_and_Reflex_VRR_cap()
    {
        var cp2077 = NvDriverProfiles.Catalog.First(g => g.Name == "Cyberpunk 2077");
        var rtx40 = NvDriverProfiles.Recipe(cp2077, vrr: true, refreshHz: 144, allowDlss: true, gpuSeries: 40);
        var rtx30 = NvDriverProfiles.Recipe(cp2077, vrr: true, refreshHz: 144, allowDlss: true, gpuSeries: 30);

        uint preset40 = rtx40.First(x => x.Id == 0x10E41DF3).Value;
        uint preset30 = rtx30.First(x => x.Id == 0x10E41DF3).Value;
        Assert.Equal(0x00FFFFFFu, preset40); // Latest Transformer
        Assert.Equal(0x00000005u, preset30); // CNN Preset E

        // Reflex cap para 144 Hz = 144 - ceil(144^2 / 3600) = 144 - 6 = 138
        Assert.Equal(138, NvDriverProfiles.VrrCap(144, reflex: true));
    }

    [Fact]
    public void WindowsTweaks_RecommendBestIrqCore_skips_cpu0_and_smt_sibling()
    {
        var cpus = new List<LogicalCpu>
        {
            new(256, 0, 0, 0, 0, 1),
            new(257, 0, 1, 0, 0, 1), // irmão SMT do núcleo 0
            new(258, 0, 2, 1, 0, 1), // primeiro candidato válido (núcleo físico 1)
            new(259, 0, 3, 1, 0, 1),
        };
        var topo = new CpuTopologySnapshot(cpus, new[] { new CacheDomain(0, 32UL << 20) });
        Assert.Equal(2, WindowsTweaks.RecommendBestIrqCore(topo));
    }
}
