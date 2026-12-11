using System.Globalization;
using ThgOptimization.Infrastructure;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>
/// Confere que os dados básicos coletados por API nativa ou Registro batem com o WMI na própria máquina.
/// </summary>
public class NativeSystemInfoTests
{
    [Fact]
    public void Sistema_e_bios_nativos_batem_com_WMI()
    {
        string? wmiSysMaker = Wmi.Query("teste", "SELECT Manufacturer, Model FROM Win32_ComputerSystem",
            r => (Maker: r.Str("Manufacturer"), Model: r.Str("Model"))).FirstOrDefault().Maker;
        string? wmiSysModel = Wmi.Query("teste", "SELECT Model FROM Win32_ComputerSystem",
            r => r.Str("Model")).FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(wmiSysMaker))
            Assert.Equal(wmiSysMaker.Trim(), NativeSystemInfo.ReadSystemManufacturer()?.Trim());
        if (!string.IsNullOrWhiteSpace(wmiSysModel))
            Assert.Equal(wmiSysModel.Trim(), NativeSystemInfo.ReadSystemModel()?.Trim());

        var board = NativeSystemInfo.ReadMotherboardAndBios();
        Assert.NotNull(board);

        var bb = Wmi.Query("teste", "SELECT Manufacturer, Product FROM Win32_BaseBoard",
            r => (Maker: r.Str("Manufacturer"), Model: r.Str("Product"))).FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(bb.Maker))
            Assert.Equal(bb.Maker.Trim(), board!.Value.BoardMaker.Trim());
        if (!string.IsNullOrWhiteSpace(bb.Model))
            Assert.Equal(bb.Model.Trim(), board!.Value.BoardModel.Trim());

        var bios = Wmi.Query("teste", "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS",
            r => (Maker: r.Str("Manufacturer"), Ver: r.Str("SMBIOSBIOSVersion"), RawDate: r.Str("ReleaseDate"))).FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(bios.Maker))
            Assert.Equal(bios.Maker.Trim(), board!.Value.BiosMaker.Trim());
        if (!string.IsNullOrWhiteSpace(bios.Ver))
            Assert.Equal(bios.Ver.Trim(), board!.Value.BiosVersion.Trim());
        if (!string.IsNullOrWhiteSpace(bios.RawDate) && bios.RawDate.Length >= 8
            && !string.IsNullOrWhiteSpace(board!.Value.BiosDate)
            && DateTime.TryParseExact(board.Value.BiosDate.Trim(), "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var regDate))
        {
            // Win32_BIOS.ReleaseDate vem em DMTF (UTC/offset local); compara na faixa de ±1 dia com BIOSReleaseDate (SMBIOS).
            var wmiDate = DateTime.ParseExact(bios.RawDate[..8], "yyyyMMdd", CultureInfo.InvariantCulture);
            Assert.True(Math.Abs((regDate - wmiDate).TotalDays) <= 1, $"BIOS date reg={regDate:yyyy-MM-dd} wmi={wmiDate:yyyy-MM-dd}");
        }
    }

    [Fact]
    public void Processador_nativo_bate_com_WMI()
    {
        var cpu = NativeSystemInfo.ReadCpuInfo();
        Assert.False(string.IsNullOrWhiteSpace(cpu.Name));
        Assert.True(cpu.BaseClockMhz is > 0);
        Assert.True(cpu.PhysicalCores > 0);
        Assert.True(cpu.LogicalProcessors >= cpu.PhysicalCores);

        var procs = Wmi.Query("teste", "SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor",
            r => (Name: r.Str("Name"), Cores: r.Int("NumberOfCores") ?? 0, Logical: r.Int("NumberOfLogicalProcessors") ?? 0));
        Assert.NotEmpty(procs);
        if (!string.IsNullOrWhiteSpace(procs[0].Name))
            Assert.Equal(procs[0].Name!.Trim(), cpu.Name!.Trim());
        Assert.Equal(procs.Sum(p => p.Cores), cpu.PhysicalCores);
        Assert.Equal(procs.Sum(p => p.Logical), cpu.LogicalProcessors);
    }

    [Fact]
    public void Memoria_total_nativa_bate_com_WMI_ate_1_por_cento()
    {
        var (totalNative, availNative) = Optimizer.MemoryStatus();
        Assert.True(totalNative > 0);
        Assert.InRange(availNative, 1, totalNative);

        ulong wmiTotal = Wmi.Query("teste", "SELECT TotalPhysicalMemory FROM Win32_ComputerSystem",
            r => r.ULong("TotalPhysicalMemory") ?? 0UL).FirstOrDefault();
        Assert.True(wmiTotal > 0);
        double diffRatio = Math.Abs((double)totalNative - wmiTotal) / wmiTotal;
        Assert.True(diffRatio <= 0.01, $"Diferença entre GlobalMemoryStatusEx ({totalNative}) e WMI ({wmiTotal}): {diffRatio:P2}");
    }

    [Fact]
    public void Tempo_ligado_nativo_positivo()
    {
        Assert.True(NativeSystemInfo.ReadUptime() > TimeSpan.Zero);
    }
}
