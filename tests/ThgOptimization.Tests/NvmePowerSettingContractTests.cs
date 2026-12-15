using Xunit;

namespace ThgOptimization.Tests;

public sealed class NvmePowerSettingContractTests
{
    private const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string SubDisk = "0012ee47-9041-4b5d-9b77-535fba8b1442";
    private const string DiskIdle = "6738e2c4-e8a5-4a42-b16a-e040e769756e";
    private const string PrimaryNvmeIdle = "d639518a-e56d-4345-8af2-b9f32fb26109";
    private const string PrimaryNvmeTolerance = "fc95af4d-40e7-4b6d-835a-56d131dbc80e";

    /// <summary>Amostra somente leitura de `powercfg /qh scheme_current sub_disk` (Windows/StorNVMe, sem tocar no PC nos testes).</summary>
    private static readonly IReadOnlyDictionary<string, string> PowerCfgDiskSample = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [SubDisk] = "Disco rígido (SUB_DISK)",
        [DiskIdle] = "Desligar o disco rígido após (DISKIDLE)",
        [PrimaryNvmeIdle] = "Primary NVMe Idle Timeout (NVMEPRIMARYIDLETIMEOUT)",
        [PrimaryNvmeTolerance] = "Primary NVMe Power State Transition Latency Tolerance",
    };

    private sealed class FakePowerIo : WindowsTweaks.IPowerBackupIo
    {
        public readonly Dictionary<(string Scheme, string Sub, string Setting), int?> AcValues = new();
        public readonly List<(string Scheme, string Sub, string Setting, int Value)> Writes = new();

        public string? ActiveScheme() => BalancedGuid;
        public bool IsGamingPlan(string? guid) => false;
        public string ActivateBest() => "";
        public void SetActiveSchemeChecked(string guid) { }
        public int? ReadAc(string scheme, string sub, string setting) => AcValues.GetValueOrDefault((scheme, sub, setting));

        public void WriteAc(string scheme, string sub, string setting, int value)
        {
            Writes.Add((scheme, sub, setting, value));
            AcValues[(scheme, sub, setting)] = value;
        }

        public void RefreshActiveScheme(string? activeScheme) { }
    }

    [Fact]
    public void L051_catalogo_aponta_para_tempos_e_tolerancia_conforme_amostra_powercfg()
    {
        // A amostra separa tempo ocioso do disco, tempo ocioso primário do NVMe e tolerância de latência de transição.
        Assert.Contains("Disco", PowerCfgDiskSample[DiskIdle], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Primary NVMe Idle Timeout", PowerCfgDiskSample[PrimaryNvmeIdle], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Tolerance", PowerCfgDiskSample[PrimaryNvmeTolerance], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Tolerance", PowerCfgDiskSample[PrimaryNvmeIdle], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("NVMe", PowerCfgDiskSample[DiskIdle], StringComparison.OrdinalIgnoreCase);

        var defs = WindowsTweaks.Definitions().ToDictionary(t => t.Id, StringComparer.Ordinal);
        var disk = defs["nvmepm"];
        var nvme = defs["nvmeapst"];

        Assert.Equal(SubDisk, disk.PowerSettingSubgroupId);
        Assert.Equal(DiskIdle, disk.PowerSettingId);
        Assert.Equal(SubDisk, nvme.PowerSettingSubgroupId);
        Assert.Equal(PrimaryNvmeIdle, nvme.PowerSettingId);

        // Nenhum dos dois ajustes controla a tolerância de latência de transição (fc95af4d...).
        Assert.NotEqual(PrimaryNvmeTolerance, disk.PowerSettingId);
        Assert.NotEqual(PrimaryNvmeTolerance, nvme.PowerSettingId);
    }

    [Fact]
    public void L051_textos_separam_disco_tempo_nvme_e_tolerancia_sem_prometer_ganho()
    {
        var defs = WindowsTweaks.Definitions().ToDictionary(t => t.Id, StringComparer.Ordinal);
        var disk = defs["nvmepm"];
        var nvme = defs["nvmeapst"];

        string diskText = $"{disk.Title} {disk.Description} {disk.Effect}";
        Assert.Contains("disco", disk.Title, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("NVMe", disk.Title, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("APST", disk.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Disk Idle Timeout", diskText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("tempo ocioso do disco", disk.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("não altera o tempo ocioso do NVMe", disk.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("tolerância", diskText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("APST reduzido", diskText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hibernação ociosa", diskText, StringComparison.OrdinalIgnoreCase);

        string nvmeText = $"{nvme.Title} {nvme.Description} {nvme.Effect}";
        Assert.Contains("Primary NVMe Idle Timeout", nvme.Title, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("APST", nvme.Title, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Latência mínima", nvme.Title, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("tempo ocioso do NVMe", nvmeText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("tolerância", nvmeText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("APST Primary Timeout", nvmeText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Reduz os timers ocultos", nvmeText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("transição de energia autônoma", nvmeText, StringComparison.OrdinalIgnoreCase);

        foreach (var text in new[] { diskText, nvmeText })
        {
            Assert.DoesNotContain("DirectStorage", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("não é garantido", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void L051_constante_morta_removida_ids_e_restauracao_dos_originais_preservados()
    {
        string source = RepoText.File("WindowsTweaks.cs");
        Assert.DoesNotContain("NvmeSecondaryIdleTimeout", source);
        Assert.DoesNotContain(PrimaryNvmeTolerance, source, StringComparison.OrdinalIgnoreCase);

        var ids = WindowsTweaks.Definitions().Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("nvmepm", ids);
        Assert.Contains("nvmeapst", ids);
        Assert.True(WindowsTweaks.BackupMatchesTweak($"nvmepm.{BalancedGuid}", "nvmepm"));
        Assert.True(WindowsTweaks.BackupMatchesTweak($"nvmeapst.{BalancedGuid}", "nvmeapst"));

        var s = new AppSettings();
        s.TweakBackup[$"nvmepm.{BalancedGuid}"] = "1200";
        s.TweakBackup[$"nvmeapst.{BalancedGuid}"] = "200";

        var io = new FakePowerIo();
        WindowsTweaks.RestorePowerSettingWithIo("nvmepm", SubDisk, DiskIdle, s, io);
        WindowsTweaks.RestorePowerSettingWithIo("nvmeapst", SubDisk, PrimaryNvmeIdle, s, io);

        Assert.Contains((BalancedGuid, SubDisk, DiskIdle, 1200), io.Writes);
        Assert.Contains((BalancedGuid, SubDisk, PrimaryNvmeIdle, 200), io.Writes);
        Assert.Contains($"nvmepm.{BalancedGuid}", WindowsTweaks.VerifyPowerSettingRestoredWithIo("nvmepm", SubDisk, DiskIdle, s, io));
        Assert.Contains($"nvmeapst.{BalancedGuid}", WindowsTweaks.VerifyPowerSettingRestoredWithIo("nvmeapst", SubDisk, PrimaryNvmeIdle, s, io));
    }
}
