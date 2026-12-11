using ThgOptimization.Infrastructure;

namespace ThgOptimization;

/// <summary>Coleta informações estáticas do sistema (Win32/Registro primeiro, WMI só quando necessário).</summary>
public static partial class SystemInfoCollector
{
    public static List<InfoNode> Collect()
    {
        var nodes = new InfoNode[6];
        Parallel.Invoke(
            () => nodes[0] = Build("Sistema operacional", CollectOs),
            () => nodes[1] = Build("Placa-mãe e BIOS", CollectBoard),
            () => nodes[2] = Build("Processador", CollectCpu),
            () => nodes[3] = Build("Memória RAM", CollectRam),
            () => nodes[4] = Build("Placa de vídeo", CollectGpu),
            () => nodes[5] = Build("Armazenamento", CollectDisks));
        return nodes.ToList();
    }

    private static InfoNode Build(string title, Action<InfoNode> fill)
    {
        var node = new InfoNode { Header = title };
        try { fill(node); }
        catch (Exception ex) { node.Add("Erro ao ler", ex.Message); }
        return node;
    }

    private static string S(string? v) => string.IsNullOrWhiteSpace(v) ? "—" : v.Trim();

    private static string Bytes(object? v)
    {
        if (v == null) return "—";
        double b = Convert.ToDouble(v);
        string[] u = { "B", "KB", "MB", "GB", "TB" };
        int i = 0;
        while (b >= 1024 && i < u.Length - 1) { b /= 1024; i++; }
        return $"{b:0.##} {u[i]}";
    }

    private static void CollectOs(InfoNode n)
    {
        if (NativeSystemInfo.ReadOsInfo() is { } osInfo)
        {
            n.Add("Nome", osInfo.Caption);
            n.Add("Versão", osInfo.Version);
            n.Add("Build", osInfo.Build);
            n.Add("Arquitetura", osInfo.Architecture);
            n.Add("Nome do computador", Environment.MachineName);
            return;
        }
        foreach (var os in Wmi.Query("sistema", "SELECT Caption, Version, BuildNumber, OSArchitecture FROM Win32_OperatingSystem",
                     r => (Caption: S(r.Str("Caption")), Version: S(r.Str("Version")), Build: S(r.Str("BuildNumber")), Arch: S(r.Str("OSArchitecture")))))
        {
            n.Add("Nome", os.Caption);
            n.Add("Versão", os.Version);
            n.Add("Build", os.Build);
            n.Add("Arquitetura", os.Arch);
            n.Add("Nome do computador", Environment.MachineName);
        }
    }

    private static void CollectBoard(InfoNode n)
    {
        var board = n.Add("Placa-mãe");
        var bios = n.Add("BIOS");
        if (NativeSystemInfo.ReadMotherboardAndBios() is { } info &&
            (info.BoardMaker.Length > 0 || info.BoardModel.Length > 0) &&
            info.BiosVersion.Length > 0)
        {
            board.Add("Fabricante", info.BoardMaker.Length > 0 ? info.BoardMaker : "—");
            board.Add("Modelo", info.BoardModel.Length > 0 ? info.BoardModel : "—");
            board.Add("Versão", info.BoardVersion.Length > 0 ? info.BoardVersion : "—");
            bios.Add("Fabricante", info.BiosMaker.Length > 0 ? info.BiosMaker : "—");
            bios.Add("Versão", info.BiosVersion);
            if (info.BiosDate.Length > 0) bios.Add("Data", info.BiosDate);
            return;
        }
        foreach (var b in Wmi.Query("sistema", "SELECT Manufacturer, Product, Version, SerialNumber FROM Win32_BaseBoard",
                     r => (Maker: S(r.Str("Manufacturer")), Model: S(r.Str("Product")), Version: S(r.Str("Version")), Serial: S(r.Str("SerialNumber")))))
        {
            board.Add("Fabricante", b.Maker);
            board.Add("Modelo", b.Model);
            board.Add("Versão", b.Version);
            board.Add("Nº de série", b.Serial);
        }
        foreach (var b in Wmi.Query("sistema", "SELECT Manufacturer, SMBIOSBIOSVersion, ReleaseDate FROM Win32_BIOS",
                     r => (Maker: S(r.Str("Manufacturer")), Version: S(r.Str("SMBIOSBIOSVersion")), Date: r.Date("ReleaseDate"))))
        {
            bios.Add("Fabricante", b.Maker);
            bios.Add("Versão", b.Version);
            if (b.Date is DateTime dt) bios.Add("Data", dt.ToString("dd/MM/yyyy"));
        }
    }

    private static void CollectCpu(InfoNode n)
    {
        var nat = NativeSystemInfo.ReadCpuInfo();
        foreach (var c in Wmi.Query("sistema",
                     "SELECT Name, Manufacturer, SocketDesignation, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed, L2CacheSize, L3CacheSize, VirtualizationFirmwareEnabled FROM Win32_Processor",
                     r => (
                         Name: S(r.Str("Name")),
                         Maker: S(r.Str("Manufacturer")),
                         Socket: S(r.Str("SocketDesignation")),
                         Cores: r.Int("NumberOfCores"),
                         Logical: r.Int("NumberOfLogicalProcessors"),
                         MaxMhz: r.Int("MaxClockSpeed"),
                         L2: r.Str("L2CacheSize"),
                         L3: r.Str("L3CacheSize"),
                         Virt: r.RawStr("VirtualizationFirmwareEnabled")
                     )))
        {
            var cpu = n.Add(string.IsNullOrWhiteSpace(nat.Name) ? c.Name : nat.Name!);
            cpu.Add("Fabricante", c.Maker);
            cpu.Add("Soquete", c.Socket);
            int cores = nat.PhysicalCores > 0 ? nat.PhysicalCores : c.Cores ?? 0;
            int logical = nat.LogicalProcessors > 0 ? nat.LogicalProcessors : c.Logical ?? 0;
            int? maxMhz = c.MaxMhz ?? nat.BaseClockMhz;
            cpu.Add("Núcleos físicos", cores > 0 ? cores.ToString() : "—");
            cpu.Add("Threads (lógicos)", logical > 0 ? logical.ToString() : "—");
            cpu.Add("Clock base/máx. declarado", maxMhz is int m ? $"{m} MHz" : "—");
            // Caches pelo próprio Windows (GetLogicalProcessorInformationEx): L1 aparece, e o tamanho por instância é exato.
            var caches = CpuInfo.Caches();
            if (caches.Count > 0) foreach (var (k, v) in caches) cpu.Add(k, v);
            else
            {
                cpu.Add("Cache L2", S(c.L2) + " KB");
                cpu.Add("Cache L3", S(c.L3) + " KB");
            }
            var (_, _, _, micro) = CpuInfo.Registry0();
            cpu.Add("Revisão do microcódigo", micro ?? "—");
            cpu.Add("Virtualização habilitada", S(c.Virt));
        }
    }

    private static string RamType(object? smbios, object? typeLegacy)
    {
        return Convert.ToInt32(smbios ?? 0) switch
        {
            20 => "DDR", 21 => "DDR2", 24 => "DDR3", 26 => "DDR4",
            27 => "LPDDR", 28 => "LPDDR2", 29 => "LPDDR3", 30 => "LPDDR4",
            34 => "DDR5", 35 => "LPDDR5",
            _ => "Desconhecido"
        };
    }

    private static string RamForm(object? ff) => Convert.ToInt32(ff ?? 0) switch
    {
        8 => "DIMM", 12 => "SO-DIMM", 13 => "Micro-DIMM", 15 => "FB-DIMM", 9 => "RIMM", 11 => "SRIMM", 6 => "Proprietário", 0 => "—",
        _ => "Outro"
    };

    // Velocidades que costumam aparecer no part number do módulo (ex.: CMK32GX5M2B6000C30, F5-6000J3038F16GX2).
    [System.Text.RegularExpressions.GeneratedRegex(
        @"(?<!\d)(2133|2400|2666|2933|3000|3200|3466|3600|3733|3800|4000|4133|4266|4400|4800|5200|5600|5800|6000|6200|6400|6600|6800|7000|7200|7400|7600|7800|8000|8200|8400|8800)(?!\d)")]
    private static partial System.Text.RegularExpressions.Regex SpeedInPartRegex();

    [System.Text.RegularExpressions.GeneratedRegex(
        @"(?:channel|chan|ch)[\s_-]*([A-H0-9])|dimm[\s_-]*([A-H])\d|(?:^|[^A-Za-z])([A-H])[12](?:$|[^0-9])",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex ChannelInLocatorRegex();

    private static string? ChannelOf(string locator)
    {
        var m = ChannelInLocatorRegex().Match(locator);
        if (!m.Success) return null;
        for (int g = 1; g <= 3; g++) if (m.Groups[g].Success) return m.Groups[g].Value.ToUpperInvariant();
        return null;
    }

    private static string Volt(object? mv)
    {
        if (mv == null) return "—";
        double v = Convert.ToDouble(mv);
        return v > 0 ? $"{v / 1000:0.00#} V" : "—";
    }

    private static void CollectRam(InfoNode n)
    {
        var mods = Wmi.Query("sistema",
            "SELECT BankLabel, DeviceLocator, Capacity, SMBIOSMemoryType, MemoryType, FormFactor, Speed, ConfiguredClockSpeed, Manufacturer, PartNumber, SerialNumber, DataWidth, TotalWidth, Attributes, ConfiguredVoltage, MinVoltage, MaxVoltage FROM Win32_PhysicalMemory",
            m =>
            {
                int attr = (m.Int("Attributes") ?? 0) & 0x0F;
                string rank = attr switch { 1 => "1 (single)", 2 => "2 (dual)", 3 => "3", 4 => "4 (quad)", _ => "—" };
                object? minV = m.Raw("MinVoltage"), maxV = m.Raw("MaxVoltage");
                string range = minV != null && maxV != null ? $"{Volt(minV)} – {Volt(maxV)}" : "—";
                return (
                    Bank: S(m.Str("BankLabel")),
                    Loc: S(m.Str("DeviceLocator")),
                    Cap: m.ULong("Capacity") ?? 0UL,
                    Type: RamType(m.Raw("SMBIOSMemoryType"), m.Raw("MemoryType")),
                    Form: RamForm(m.Raw("FormFactor")),
                    Rated: m.Int("Speed") ?? 0,
                    Conf: m.Int("ConfiguredClockSpeed") ?? 0,
                    Maker: S(m.Str("Manufacturer")),
                    Part: S(m.Str("PartNumber")),
                    Serial: S(m.Str("SerialNumber")),
                    DataW: m.Int("DataWidth") ?? 0,
                    TotalW: m.Int("TotalWidth") ?? 0,
                    Rank: rank,
                    VoltCfg: Volt(m.Raw("ConfiguredVoltage")),
                    VoltRange: range
                );
            });

        ulong total = 0;
        foreach (var m in mods) total += m.Cap;

        int slots = 0; ulong maxBytes = 0;
        foreach (var a in Wmi.Query("sistema", "SELECT MemoryDevices, MaxCapacity, MaxCapacityEx FROM Win32_PhysicalMemoryArray",
                     a => (Devices: a.Int("MemoryDevices") ?? 0, Kb: a.ULong("MaxCapacityEx") ?? a.ULong("MaxCapacity") ?? 0UL)))
        {
            slots += a.Devices;
            maxBytes += a.Kb * 1024;
        }

        n.Add("Total instalado", Bytes(total));

        // ---- Resumo ----
        var sum = n.Add("Resumo");
        sum.Add("Módulos instalados", slots > 0 ? $"{mods.Count} de {slots} slots" : mods.Count.ToString());
        if (maxBytes > 0) sum.Add("Capacidade máxima suportada pela placa", Bytes(maxBytes));
        if (mods.Count > 0)
        {
            var types = mods.Select(m => m.Type).Distinct().ToList();
            sum.Add("Tipo", string.Join(" / ", types));

            int conf = mods.Where(m => m.Conf > 0).Select(m => m.Conf).DefaultIfEmpty(0).Min();
            int rated = mods.Select(m => m.Rated).DefaultIfEmpty(0).Max();
            sum.Add("Velocidade em uso", conf > 0 ? $"{conf} MT/s" : "—");
            sum.Add("Velocidade nominal reportada pelo módulo", rated > 0 ? $"{rated} MT/s" : "—");

            // Perfil EXPO/XMP: o Windows não diz se está ligado; estimamos pela velocidade escrita no part number.
            int label = 0;
            foreach (var m in mods)
            {
                var mt = SpeedInPartRegex().Match(m.Part);
                if (mt.Success) label = Math.Max(label, int.Parse(mt.Value));
            }
            string profile;
            if (conf <= 0) profile = "Não foi possível ler a velocidade em uso.";
            else if (label > 0 && conf < label * 0.95)
                profile = $"Provavelmente DESLIGADO: a RAM roda a {conf} MT/s, mas o part number indica {label} MT/s. Ative EXPO/XMP na BIOS.";
            else if (label > 0)
                profile = $"Provavelmente ATIVO: roda a {conf} MT/s (part number indica {label} MT/s).";
            else if (rated > 0 && conf < rated)
                profile = $"Roda abaixo da velocidade nominal ({conf} de {rated} MT/s). Confira EXPO/XMP na BIOS.";
            else
                profile = "Sem como estimar (o part number não traz a velocidade). Confira na BIOS.";
            sum.Add("Perfil EXPO/XMP (estimado)", profile);

            // Canais: deduzidos pelos nomes dos slots (ex.: DIMM_A2 + DIMM_B2 = dois canais).
            var chans = mods.Select(m => ChannelOf(m.Loc) ?? ChannelOf(m.Bank)).ToList();
            string chText;
            if (mods.Count == 1) chText = "Canal único (1 módulo). Com 2 módulos iguais a RAM roda em dual channel e fica bem mais rápida.";
            else if (chans.All(c => c != null))
            {
                int distinct = chans.Distinct().Count();
                chText = distinct >= 2 ? $"{distinct} canais (dual channel ou mais)" : "Canal único: os módulos estão no mesmo canal. Mude para os slots recomendados no manual da placa.";
            }
            else chText = $"Não deu para identificar pelos nomes dos slots ({string.Join(", ", mods.Select(m => m.Loc))}). Veja o manual da placa.";
            sum.Add("Canais (estimado)", chText);

            bool ecc = mods.Any(m => m.TotalW > m.DataW && m.DataW > 0);
            sum.Add("ECC", ecc ? "Sim (correção de erros)" : "Não");

            var volts = mods.Select(m => m.VoltCfg).Where(v => v != "—").Distinct().ToList();
            if (volts.Count > 0) sum.Add("Tensão em uso", string.Join(" / ", volts));
        }
        sum.Add("Timings (CL, tRCD, tRP...)", "O Windows não expõe. Veja na BIOS ou com o CPU-Z (aba Memory/SPD).");

        if (NativeSystemInfo.ReadMemoryStatus() is { } ms)
        {
            ulong usedPhys = ms.TotalPhys > ms.AvailPhys ? ms.TotalPhys - ms.AvailPhys : 0;
            ulong usedVirt = ms.TotalPageFile > ms.AvailPageFile ? ms.TotalPageFile - ms.AvailPageFile : 0;
            sum.Add("Em uso (no momento da leitura)", $"{Bytes(usedPhys)} de {Bytes(ms.TotalPhys)} ({(double)usedPhys / ms.TotalPhys:P0})");
            sum.Add("Memória virtual em uso (RAM + arquivo de paginação)", $"{Bytes(usedVirt)} de {Bytes(ms.TotalPageFile)}");
        }

        // ---- Módulos ----
        foreach (var m in mods)
        {
            var slot = n.Add($"Módulo — {m.Bank} / {m.Loc}");
            slot.Add("Capacidade", Bytes(m.Cap));
            slot.Add("Tipo", m.Type);
            slot.Add("Formato", m.Form);
            slot.Add("Ranks", m.Rank);
            slot.Add("Velocidade em uso", m.Conf > 0 ? $"{m.Conf} MT/s" : "—");
            slot.Add("Velocidade nominal", m.Rated > 0 ? $"{m.Rated} MT/s" : "—");
            slot.Add("Tensão em uso", m.VoltCfg);
            slot.Add("Faixa de tensão do módulo", m.VoltRange);
            slot.Add("Largura de dados / total", m.DataW > 0 ? $"{m.DataW} / {m.TotalW} bits" : "—");
            slot.Add("Fabricante", m.Maker);
            slot.Add("Part number", m.Part);
            slot.Add("Nº de série", m.Serial);
        }
    }

    private static void CollectGpu(InfoNode n)
    {
        foreach (var g in Wmi.Query("sistema",
                     "SELECT Name, DriverVersion, AdapterRAM, CurrentHorizontalResolution, CurrentVerticalResolution, CurrentRefreshRate FROM Win32_VideoController",
                     r => (
                         Name: S(r.Str("Name")),
                         Driver: S(r.Str("DriverVersion")),
                         Ram: r.Raw("AdapterRAM"),
                         Res: $"{S(r.Str("CurrentHorizontalResolution"))}x{S(r.Str("CurrentVerticalResolution"))} @ {S(r.Str("CurrentRefreshRate"))} Hz"
                     )))
        {
            var gpu = n.Add(g.Name);
            gpu.Add("Versão do driver", g.Driver);
            gpu.Add("Memória (WMI, limitada a 4 GB)", Bytes(g.Ram));
            gpu.Add("Resolução atual", g.Res);
        }
    }

    /// <summary>Relê os discos físicos (ex.: depois de conectar um pendrive ou HD externo).</summary>
    public static void RefreshDisks(InfoNode n)
    {
        n.Children.Clear();
        try { CollectDisks(n); }
        catch (Exception ex) { n.Add("Erro ao ler", ex.Message); }
    }

    private static void CollectDisks(InfoNode n)
    {
        foreach (var d in Wmi.Query("sistema",
                     "SELECT Model, Size, InterfaceType, SerialNumber, FirmwareRevision FROM Win32_DiskDrive",
                     r => (
                         Model: S(r.Str("Model")),
                         Size: r.Raw("Size"),
                         Iface: S(r.Str("InterfaceType")),
                         Serial: S(r.Str("SerialNumber")),
                         Fw: S(r.Str("FirmwareRevision"))
                     )))
        {
            var disk = n.Add(d.Model);
            disk.Add("Capacidade", Bytes(d.Size));
            disk.Add("Interface", d.Iface);
            disk.Add("Nº de série", d.Serial);
            disk.Add("Firmware", d.Fw);
        }
    }
}
