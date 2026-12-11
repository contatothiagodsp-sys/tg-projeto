namespace ThgOptimization;

/// <summary>Especificações de referência que o hardware não reporta (como o banco de dados do GPU-Z).</summary>
public record GpuSpec(
    string Chip, string Arch, string Process, int DieMm2, double TransistorsBi,
    int Shaders, int Rops, int Tmus, string MemType, int BaseMHz, int BoostMHz, int TdpW,
    string Release, string? NameMatch = null);

public static class GpuSpecDb
{
    /// <summary>Chave: "VVVV:DDDD" (vendor:device PCI). Mesma ID com variantes → NameMatch desempata.</summary>
    private static readonly Dictionary<string, GpuSpec[]> Db = new(StringComparer.OrdinalIgnoreCase)
    {
        // ---- NVIDIA Blackwell (RTX 50) ----
        ["10DE:2B85"] = new[] { new GpuSpec("GB202", "Blackwell", "TSMC 4N (5 nm)", 750, 92.2, 21760, 176, 680, "GDDR7", 2017, 2407, 575, "30/01/2025") },
        ["10DE:2C02"] = new[] { new GpuSpec("GB203", "Blackwell", "TSMC 4N (5 nm)", 378, 45.6, 10752, 112, 336, "GDDR7", 2295, 2617, 360, "30/01/2025") },
        ["10DE:2C05"] = new[] { new GpuSpec("GB203", "Blackwell", "TSMC 4N (5 nm)", 378, 45.6, 8960, 96, 280, "GDDR7", 2295, 2452, 300, "20/02/2025") },
        ["10DE:2F04"] = new[] { new GpuSpec("GB205", "Blackwell", "TSMC 4N (5 nm)", 263, 31.1, 6144, 80, 192, "GDDR7", 2325, 2512, 250, "05/03/2025") },
        ["10DE:2D04"] = new[] { new GpuSpec("GB206", "Blackwell", "TSMC 4N (5 nm)", 181, 21.9, 4608, 48, 144, "GDDR7", 2407, 2572, 180, "16/04/2025") },
        ["10DE:2D05"] = new[] { new GpuSpec("GB206", "Blackwell", "TSMC 4N (5 nm)", 181, 21.9, 3840, 48, 120, "GDDR7", 2280, 2497, 145, "19/05/2025") },
        ["10DE:2D18"] = new[] { new GpuSpec("GB207", "Blackwell", "TSMC 4N (5 nm)", 149, 16.9, 2560, 32, 80, "GDDR6", 2317, 2572, 130, "01/07/2025") },
        ["10DE:2C18"] = new[] { new GpuSpec("GB203M", "Blackwell", "TSMC 4N (5 nm)", 378, 45.6, 10496, 96, 328, "GDDR7", 1500, 2160, 175, "01/03/2025") },
        ["10DE:2C19"] = new[] { new GpuSpec("GB203M", "Blackwell", "TSMC 4N (5 nm)", 378, 45.6, 7680, 96, 240, "GDDR7", 1500, 2000, 150, "01/03/2025") },
        ["10DE:2D19"] = new[] { new GpuSpec("GB207M", "Blackwell", "TSMC 4N (5 nm)", 149, 16.9, 2560, 32, 80, "GDDR7", 1600, 2235, 115, "01/05/2025") },

        // ---- NVIDIA Ada Lovelace (RTX 40) ----
        ["10DE:2684"] = new[] { new GpuSpec("AD102", "Ada Lovelace", "TSMC 4N (5 nm)", 609, 76.3, 16384, 176, 512, "GDDR6X", 2235, 2520, 450, "12/10/2022") },
        ["10DE:2702"] = new[] { new GpuSpec("AD103", "Ada Lovelace", "TSMC 4N (5 nm)", 379, 45.9, 10240, 112, 320, "GDDR6X", 2295, 2550, 320, "31/01/2024") },
        ["10DE:2704"] = new[] { new GpuSpec("AD103", "Ada Lovelace", "TSMC 4N (5 nm)", 379, 45.9, 9728, 112, 304, "GDDR6X", 2205, 2505, 320, "16/11/2022") },
        ["10DE:2705"] = new[] { new GpuSpec("AD103", "Ada Lovelace", "TSMC 4N (5 nm)", 379, 45.9, 8448, 96, 264, "GDDR6X", 2340, 2610, 285, "24/01/2024") },
        ["10DE:2782"] = new[] { new GpuSpec("AD104", "Ada Lovelace", "TSMC 4N (5 nm)", 295, 35.8, 7680, 80, 240, "GDDR6X", 2310, 2610, 285, "05/01/2023") },
        ["10DE:2783"] = new[] { new GpuSpec("AD104", "Ada Lovelace", "TSMC 4N (5 nm)", 295, 35.8, 7168, 80, 224, "GDDR6X", 1980, 2475, 220, "17/01/2024") },
        ["10DE:2786"] = new[] { new GpuSpec("AD104", "Ada Lovelace", "TSMC 4N (5 nm)", 295, 35.8, 5888, 64, 184, "GDDR6X", 1920, 2475, 200, "13/04/2023") },
        ["10DE:2709"] = new[] { new GpuSpec("AD103", "Ada Lovelace", "TSMC 4N (5 nm)", 379, 45.9, 5888, 64, 184, "GDDR6", 1920, 2475, 200, "01/03/2024") },
        ["10DE:2803"] = new[] { new GpuSpec("AD106", "Ada Lovelace", "TSMC 4N (5 nm)", 190, 22.9, 4352, 48, 136, "GDDR6", 2310, 2535, 160, "24/05/2023") },
        ["10DE:2805"] = new[] { new GpuSpec("AD106", "Ada Lovelace", "TSMC 4N (5 nm)", 190, 22.9, 4352, 48, 136, "GDDR6", 2310, 2535, 165, "18/07/2023") },
        ["10DE:2882"] = new[] { new GpuSpec("AD107", "Ada Lovelace", "TSMC 4N (5 nm)", 159, 18.9, 3072, 48, 96, "GDDR6", 1830, 2460, 115, "29/06/2023") },
        ["10DE:28E0"] = new[] { new GpuSpec("AD107M", "Ada Lovelace", "TSMC 4N (5 nm)", 159, 18.9, 3072, 48, 96, "GDDR6", 1890, 2370, 115, "22/02/2023") },
        ["10DE:28E1"] = new[] { new GpuSpec("AD107M", "Ada Lovelace", "TSMC 4N (5 nm)", 159, 18.9, 2560, 32, 80, "GDDR6", 1605, 2130, 95, "22/02/2023") },
        ["10DE:2860"] = new[] { new GpuSpec("AD106M", "Ada Lovelace", "TSMC 4N (5 nm)", 190, 22.9, 4608, 48, 144, "GDDR6", 1695, 2175, 140, "22/02/2023") },
        ["10DE:27A0"] = new[] { new GpuSpec("AD104M", "Ada Lovelace", "TSMC 4N (5 nm)", 295, 35.8, 7424, 80, 232, "GDDR6", 1860, 2280, 150, "08/02/2023") },
        ["10DE:2717"] = new[] { new GpuSpec("AD103M", "Ada Lovelace", "TSMC 4N (5 nm)", 379, 45.9, 9728, 112, 304, "GDDR6", 1695, 2040, 175, "08/02/2023") },

        // ---- NVIDIA Ampere (RTX 30) ----
        ["10DE:2203"] = new[] { new GpuSpec("GA102", "Ampere", "Samsung 8 nm", 628, 28.3, 10752, 112, 336, "GDDR6X", 1560, 1860, 450, "29/03/2022") },
        ["10DE:2204"] = new[] { new GpuSpec("GA102", "Ampere", "Samsung 8 nm", 628, 28.3, 10496, 112, 328, "GDDR6X", 1395, 1695, 350, "24/09/2020") },
        ["10DE:2208"] = new[] { new GpuSpec("GA102", "Ampere", "Samsung 8 nm", 628, 28.3, 10240, 112, 320, "GDDR6X", 1365, 1665, 350, "03/06/2021") },
        ["10DE:2206"] = new[] { new GpuSpec("GA102", "Ampere", "Samsung 8 nm", 628, 28.3, 8704, 96, 272, "GDDR6X", 1440, 1710, 320, "17/09/2020") },
        ["10DE:2216"] = new[] { new GpuSpec("GA102", "Ampere", "Samsung 8 nm", 628, 28.3, 8704, 96, 272, "GDDR6X", 1440, 1710, 320, "18/05/2021") },
        ["10DE:2482"] = new[] { new GpuSpec("GA104", "Ampere", "Samsung 8 nm", 392, 17.4, 6144, 96, 192, "GDDR6X", 1575, 1770, 290, "10/06/2021") },
        ["10DE:2484"] = new[] { new GpuSpec("GA104", "Ampere", "Samsung 8 nm", 392, 17.4, 5888, 96, 184, "GDDR6", 1500, 1725, 220, "29/10/2020") },
        ["10DE:2488"] = new[] { new GpuSpec("GA104", "Ampere", "Samsung 8 nm", 392, 17.4, 5888, 96, 184, "GDDR6", 1500, 1725, 220, "18/05/2021") },
        ["10DE:2486"] = new[] { new GpuSpec("GA104", "Ampere", "Samsung 8 nm", 392, 17.4, 4864, 80, 152, "GDDR6", 1410, 1665, 200, "02/12/2020") },
        ["10DE:2489"] = new[] { new GpuSpec("GA104", "Ampere", "Samsung 8 nm", 392, 17.4, 4864, 80, 152, "GDDR6", 1410, 1665, 200, "18/05/2021") },
        ["10DE:2487"] = new[] { new GpuSpec("GA104", "Ampere", "Samsung 8 nm", 392, 17.4, 3584, 48, 112, "GDDR6", 1320, 1777, 170, "01/09/2022") },
        ["10DE:2503"] = new[] { new GpuSpec("GA106", "Ampere", "Samsung 8 nm", 276, 12.0, 3584, 48, 112, "GDDR6", 1320, 1777, 170, "25/02/2021") },
        ["10DE:2504"] = new[] { new GpuSpec("GA106", "Ampere", "Samsung 8 nm", 276, 12.0, 3584, 48, 112, "GDDR6", 1320, 1777, 170, "18/05/2021") },
        ["10DE:2507"] = new[] { new GpuSpec("GA106", "Ampere", "Samsung 8 nm", 276, 12.0, 2560, 32, 80, "GDDR6", 1552, 1777, 130, "27/01/2022") },
        ["10DE:2582"] = new[] { new GpuSpec("GA107", "Ampere", "Samsung 8 nm", 200, 8.7, 2560, 32, 80, "GDDR6", 1552, 1777, 115, "18/12/2022") },
        ["10DE:2584"] = new[] { new GpuSpec("GA107", "Ampere", "Samsung 8 nm", 200, 8.7, 2304, 32, 72, "GDDR6", 1042, 1470, 70, "02/02/2024") },
        ["10DE:25A2"] = new[] { new GpuSpec("GA107M", "Ampere", "Samsung 8 nm", 200, 8.7, 2048, 32, 64, "GDDR6", 1500, 1740, 80, "11/05/2021") },
        ["10DE:2520"] = new[] { new GpuSpec("GA106M", "Ampere", "Samsung 8 nm", 276, 12.0, 3840, 48, 120, "GDDR6", 1425, 1703, 115, "26/01/2021") },
        ["10DE:249D"] = new[] { new GpuSpec("GA104M", "Ampere", "Samsung 8 nm", 392, 17.4, 5120, 80, 160, "GDDR6", 1290, 1620, 140, "26/01/2021") },
        ["10DE:249C"] = new[] { new GpuSpec("GA104M", "Ampere", "Samsung 8 nm", 392, 17.4, 6144, 96, 192, "GDDR6", 1245, 1545, 150, "26/01/2021") },

        // ---- NVIDIA Turing (RTX 20 / GTX 16) ----
        ["10DE:1E04"] = new[] { new GpuSpec("TU102", "Turing", "TSMC 12 nm FFN", 754, 18.6, 4352, 88, 272, "GDDR6", 1350, 1545, 250, "27/09/2018") },
        ["10DE:1E07"] = new[] { new GpuSpec("TU102", "Turing", "TSMC 12 nm FFN", 754, 18.6, 4352, 88, 272, "GDDR6", 1350, 1545, 250, "27/09/2018") },
        ["10DE:1E81"] = new[] { new GpuSpec("TU104", "Turing", "TSMC 12 nm FFN", 545, 13.6, 3072, 64, 192, "GDDR6", 1650, 1815, 250, "23/07/2019") },
        ["10DE:1E82"] = new[] { new GpuSpec("TU104", "Turing", "TSMC 12 nm FFN", 545, 13.6, 2944, 64, 184, "GDDR6", 1515, 1710, 215, "20/09/2018") },
        ["10DE:1E87"] = new[] { new GpuSpec("TU104", "Turing", "TSMC 12 nm FFN", 545, 13.6, 2944, 64, 184, "GDDR6", 1515, 1710, 215, "20/09/2018") },
        ["10DE:1E84"] = new[] { new GpuSpec("TU104", "Turing", "TSMC 12 nm FFN", 545, 13.6, 2560, 64, 160, "GDDR6", 1605, 1770, 215, "09/07/2019") },
        ["10DE:1F02"] = new[] { new GpuSpec("TU106", "Turing", "TSMC 12 nm FFN", 445, 10.8, 2304, 64, 144, "GDDR6", 1410, 1620, 175, "17/10/2018") },
        ["10DE:1F07"] = new[] { new GpuSpec("TU106", "Turing", "TSMC 12 nm FFN", 445, 10.8, 2304, 64, 144, "GDDR6", 1410, 1620, 175, "17/10/2018") },
        ["10DE:1F06"] = new[] { new GpuSpec("TU106", "Turing", "TSMC 12 nm FFN", 445, 10.8, 2176, 64, 136, "GDDR6", 1470, 1650, 175, "09/07/2019") },
        ["10DE:1F08"] = new[] { new GpuSpec("TU106", "Turing", "TSMC 12 nm FFN", 445, 10.8, 1920, 48, 120, "GDDR6", 1365, 1680, 160, "15/01/2019") },
        ["10DE:1F03"] = new[] { new GpuSpec("TU104", "Turing", "TSMC 12 nm FFN", 545, 13.6, 1920, 48, 120, "GDDR6", 1365, 1680, 160, "10/01/2020") },
        ["10DE:2182"] = new[] { new GpuSpec("TU116", "Turing", "TSMC 12 nm FFN", 284, 6.6, 1536, 48, 96, "GDDR6", 1500, 1770, 120, "22/02/2019") },
        ["10DE:21C4"] = new[] { new GpuSpec("TU116", "Turing", "TSMC 12 nm FFN", 284, 6.6, 1408, 48, 88, "GDDR6", 1530, 1785, 125, "29/10/2019") },
        ["10DE:2184"] = new[] { new GpuSpec("TU116", "Turing", "TSMC 12 nm FFN", 284, 6.6, 1408, 48, 88, "GDDR5", 1530, 1785, 120, "14/03/2019") },
        ["10DE:2187"] = new[] { new GpuSpec("TU116", "Turing", "TSMC 12 nm FFN", 284, 6.6, 1280, 32, 80, "GDDR6", 1530, 1725, 100, "22/11/2019") },
        ["10DE:1F82"] = new[] { new GpuSpec("TU117", "Turing", "TSMC 12 nm FFN", 200, 4.7, 896, 32, 56, "GDDR5", 1485, 1665, 75, "23/04/2019") },
        ["10DE:1F91"] = new[] { new GpuSpec("TU117M", "Turing", "TSMC 12 nm FFN", 200, 4.7, 1024, 32, 64, "GDDR5", 1395, 1560, 50, "23/04/2019") },
        ["10DE:1F95"] = new[] { new GpuSpec("TU117M", "Turing", "TSMC 12 nm FFN", 200, 4.7, 1024, 32, 64, "GDDR6", 1350, 1485, 55, "02/04/2020") },
        ["10DE:2191"] = new[] { new GpuSpec("TU116M", "Turing", "TSMC 12 nm FFN", 284, 6.6, 1536, 48, 96, "GDDR6", 1455, 1590, 80, "23/04/2019") },
        ["10DE:2188"] = new[] { new GpuSpec("TU116", "Turing", "TSMC 12 nm FFN", 284, 6.6, 896, 32, 56, "GDDR6", 1410, 1590, 75, "28/06/2020") },

        // ---- NVIDIA Pascal / Maxwell (GTX 10 / 900) ----
        ["10DE:1B06"] = new[] { new GpuSpec("GP102", "Pascal", "TSMC 16 nm", 471, 11.8, 3584, 88, 224, "GDDR5X", 1480, 1582, 250, "10/03/2017") },
        ["10DE:1B80"] = new[] { new GpuSpec("GP104", "Pascal", "TSMC 16 nm", 314, 7.2, 2560, 64, 160, "GDDR5X", 1607, 1733, 180, "27/05/2016") },
        ["10DE:1B82"] = new[] { new GpuSpec("GP104", "Pascal", "TSMC 16 nm", 314, 7.2, 2432, 64, 152, "GDDR5", 1607, 1683, 180, "02/11/2017") },
        ["10DE:1B81"] = new[] { new GpuSpec("GP104", "Pascal", "TSMC 16 nm", 314, 7.2, 1920, 64, 120, "GDDR5", 1506, 1683, 150, "10/06/2016") },
        ["10DE:1C03"] = new[] { new GpuSpec("GP106", "Pascal", "TSMC 16 nm", 200, 4.4, 1280, 48, 80, "GDDR5", 1506, 1708, 120, "19/07/2016") },
        ["10DE:1C02"] = new[] { new GpuSpec("GP106", "Pascal", "TSMC 16 nm", 200, 4.4, 1152, 48, 72, "GDDR5", 1506, 1708, 120, "18/08/2016") },
        ["10DE:1C82"] = new[] { new GpuSpec("GP107", "Pascal", "Samsung 14 nm", 132, 3.3, 768, 32, 48, "GDDR5", 1290, 1392, 75, "25/10/2016") },
        ["10DE:1C81"] = new[] { new GpuSpec("GP107", "Pascal", "Samsung 14 nm", 132, 3.3, 640, 32, 40, "GDDR5", 1354, 1455, 75, "25/10/2016") },
        ["10DE:17C8"] = new[] { new GpuSpec("GM200", "Maxwell", "TSMC 28 nm", 601, 8.0, 2816, 96, 176, "GDDR5", 1000, 1075, 250, "01/06/2015") },
        ["10DE:13C0"] = new[] { new GpuSpec("GM204", "Maxwell", "TSMC 28 nm", 398, 5.2, 2048, 64, 128, "GDDR5", 1126, 1216, 165, "19/09/2014") },
        ["10DE:13C2"] = new[] { new GpuSpec("GM204", "Maxwell", "TSMC 28 nm", 398, 5.2, 1664, 56, 104, "GDDR5", 1050, 1178, 145, "19/09/2014") },
        ["10DE:1401"] = new[] { new GpuSpec("GM206", "Maxwell", "TSMC 28 nm", 228, 2.9, 1024, 32, 64, "GDDR5", 1127, 1178, 120, "22/01/2015") },
        ["10DE:1380"] = new[] { new GpuSpec("GM107", "Maxwell", "TSMC 28 nm", 148, 1.9, 640, 16, 40, "GDDR5", 1020, 1085, 60, "18/02/2014") },

        // ---- AMD RDNA 4 / 3 / 2 / 1 / Polaris / Vega ----
        ["1002:7550"] = new[]
        {
            new GpuSpec("Navi 48", "RDNA 4", "TSMC N4P (4 nm)", 357, 53.9, 4096, 128, 256, "GDDR6", 2400, 2970, 304, "06/03/2025", "9070 XT"),
            new GpuSpec("Navi 48", "RDNA 4", "TSMC N4P (4 nm)", 357, 53.9, 3584, 128, 224, "GDDR6", 2070, 2520, 220, "06/03/2025", "9070"),
        },
        ["1002:7590"] = new[] { new GpuSpec("Navi 44", "RDNA 4", "TSMC N4P (4 nm)", 199, 29.7, 2048, 64, 128, "GDDR6", 2220, 3130, 160, "05/06/2025") },
        ["1002:744C"] = new[]
        {
            new GpuSpec("Navi 31", "RDNA 3", "TSMC 5 nm + 6 nm", 529, 57.7, 6144, 192, 384, "GDDR6", 1855, 2499, 355, "13/12/2022", "XTX"),
            new GpuSpec("Navi 31", "RDNA 3", "TSMC 5 nm + 6 nm", 529, 57.7, 5376, 192, 336, "GDDR6", 1500, 2394, 315, "13/12/2022", "7900 XT"),
            new GpuSpec("Navi 31", "RDNA 3", "TSMC 5 nm + 6 nm", 529, 57.7, 5120, 160, 320, "GDDR6", 1880, 2245, 260, "27/02/2024", "GRE"),
        },
        ["1002:747E"] = new[]
        {
            new GpuSpec("Navi 32", "RDNA 3", "TSMC 5 nm + 6 nm", 346, 28.1, 3840, 96, 240, "GDDR6", 1295, 2430, 263, "06/09/2023", "7800"),
            new GpuSpec("Navi 32", "RDNA 3", "TSMC 5 nm + 6 nm", 346, 28.1, 3456, 96, 216, "GDDR6", 1435, 2544, 245, "06/09/2023", "7700"),
        },
        ["1002:7480"] = new[]
        {
            new GpuSpec("Navi 33", "RDNA 3", "TSMC 6 nm", 204, 13.3, 2048, 64, 128, "GDDR6", 1980, 2755, 190, "24/01/2024", "7600 XT"),
            new GpuSpec("Navi 33", "RDNA 3", "TSMC 6 nm", 204, 13.3, 2048, 64, 128, "GDDR6", 1720, 2655, 165, "25/05/2023"),
        },
        ["1002:7483"] = new[] { new GpuSpec("Navi 33M", "RDNA 3", "TSMC 6 nm", 204, 13.3, 1792, 64, 112, "GDDR6", 1600, 2320, 90, "04/01/2023") },
        ["1002:73A5"] = new[] { new GpuSpec("Navi 21", "RDNA 2", "TSMC 7 nm", 520, 26.8, 5120, 128, 320, "GDDR6", 1890, 2310, 335, "10/05/2022") },
        ["1002:73AF"] = new[] { new GpuSpec("Navi 21", "RDNA 2", "TSMC 7 nm", 520, 26.8, 5120, 128, 320, "GDDR6", 1825, 2250, 300, "08/12/2020") },
        ["1002:73BF"] = new[]
        {
            new GpuSpec("Navi 21", "RDNA 2", "TSMC 7 nm", 520, 26.8, 4608, 128, 288, "GDDR6", 1825, 2250, 300, "18/11/2020", "6800 XT"),
            new GpuSpec("Navi 21", "RDNA 2", "TSMC 7 nm", 520, 26.8, 3840, 96, 240, "GDDR6", 1700, 2105, 250, "18/11/2020", "6800"),
        },
        ["1002:73DF"] = new[]
        {
            new GpuSpec("Navi 22", "RDNA 2", "TSMC 7 nm", 335, 17.2, 2560, 64, 160, "GDDR6", 2150, 2600, 250, "10/05/2022", "6750"),
            new GpuSpec("Navi 22", "RDNA 2", "TSMC 7 nm", 335, 17.2, 2560, 64, 160, "GDDR6", 2321, 2581, 230, "18/03/2021", "6700 XT"),
            new GpuSpec("Navi 22", "RDNA 2", "TSMC 7 nm", 335, 17.2, 2304, 64, 144, "GDDR6", 1941, 2450, 175, "09/06/2022", "6700"),
        },
        ["1002:73EF"] = new[] { new GpuSpec("Navi 23", "RDNA 2", "TSMC 7 nm", 237, 11.1, 2048, 64, 128, "GDDR6", 2055, 2635, 180, "10/05/2022") },
        ["1002:73FF"] = new[]
        {
            new GpuSpec("Navi 23", "RDNA 2", "TSMC 7 nm", 237, 11.1, 2048, 64, 128, "GDDR6", 1968, 2589, 160, "11/08/2021", "6600 XT"),
            new GpuSpec("Navi 23", "RDNA 2", "TSMC 7 nm", 237, 11.1, 1792, 64, 112, "GDDR6", 1626, 2491, 132, "13/10/2021", "6600"),
        },
        ["1002:743F"] = new[]
        {
            new GpuSpec("Navi 24", "RDNA 2", "TSMC 6 nm", 107, 5.4, 1024, 32, 64, "GDDR6", 2310, 2815, 107, "19/01/2022", "6500"),
            new GpuSpec("Navi 24", "RDNA 2", "TSMC 6 nm", 107, 5.4, 768, 32, 48, "GDDR6", 1923, 2321, 53, "19/01/2022", "6400"),
        },
        ["1002:731F"] = new[]
        {
            new GpuSpec("Navi 10", "RDNA 1", "TSMC 7 nm", 251, 10.3, 2560, 64, 160, "GDDR6", 1605, 1905, 225, "07/07/2019", "5700 XT"),
            new GpuSpec("Navi 10", "RDNA 1", "TSMC 7 nm", 251, 10.3, 2304, 64, 144, "GDDR6", 1375, 1560, 150, "21/01/2020", "5600"),
            new GpuSpec("Navi 10", "RDNA 1", "TSMC 7 nm", 251, 10.3, 2304, 64, 144, "GDDR6", 1465, 1725, 180, "07/07/2019", "5700"),
        },
        ["1002:7340"] = new[] { new GpuSpec("Navi 14", "RDNA 1", "TSMC 7 nm", 158, 6.4, 1408, 32, 88, "GDDR6", 1607, 1845, 130, "12/12/2019") },
        ["1002:67DF"] = new[]
        {
            new GpuSpec("Polaris 30", "Polaris", "GF 12 nm", 232, 5.7, 2304, 32, 144, "GDDR5", 1469, 1545, 225, "15/11/2018", "590"),
            new GpuSpec("Polaris 20", "Polaris", "GF 14 nm", 232, 5.7, 2304, 32, 144, "GDDR5", 1257, 1340, 185, "18/04/2017", "580"),
            new GpuSpec("Polaris 20", "Polaris", "GF 14 nm", 232, 5.7, 2048, 32, 128, "GDDR5", 1168, 1244, 150, "18/04/2017", "570"),
            new GpuSpec("Polaris 10", "Polaris", "GF 14 nm", 232, 5.7, 2304, 32, 144, "GDDR5", 1120, 1266, 150, "29/06/2016", "480"),
            new GpuSpec("Polaris 10", "Polaris", "GF 14 nm", 232, 5.7, 2048, 32, 128, "GDDR5", 926, 1206, 120, "04/08/2016", "470"),
        },
        ["1002:6FDF"] = new[] { new GpuSpec("Polaris 20 XL", "Polaris", "GF 14 nm", 232, 5.7, 2048, 32, 128, "GDDR5", 1168, 1284, 150, "15/10/2018") },
        ["1002:699F"] = new[]
        {
            new GpuSpec("Polaris 21", "Polaris", "GF 14 nm", 123, 3.0, 1024, 16, 64, "GDDR5", 1175, 1275, 75, "18/04/2017", "560"),
            new GpuSpec("Polaris 12", "Polaris", "GF 14 nm", 103, 2.2, 512, 16, 32, "GDDR5", 1100, 1183, 50, "20/04/2017", "550"),
        },
        ["1002:687F"] = new[]
        {
            new GpuSpec("Vega 10", "Vega", "GF 14 nm", 486, 12.5, 4096, 64, 256, "HBM2", 1247, 1546, 295, "14/08/2017", "64"),
            new GpuSpec("Vega 10", "Vega", "GF 14 nm", 486, 12.5, 3584, 64, 224, "HBM2", 1156, 1471, 210, "28/08/2017", "56"),
        },
        ["1002:164E"] = new[] { new GpuSpec("Raphael (iGPU)", "RDNA 2", "TSMC 6 nm", 122, 3.4, 128, 4, 8, "Memória do sistema (DDR5)", 400, 2200, 0, "27/09/2022") },
        ["1002:13C0"] = new[] { new GpuSpec("Granite Ridge (iGPU)", "RDNA 2", "TSMC 6 nm", 122, 3.4, 128, 4, 8, "Memória do sistema (DDR5)", 400, 2200, 0, "08/08/2024") },
        ["1002:15BF"] = new[] { new GpuSpec("Phoenix (iGPU)", "RDNA 3", "TSMC 4 nm", 178, 25.0, 768, 16, 48, "Memória do sistema (DDR5/LPDDR5)", 800, 2700, 0, "01/05/2023") },
        ["1002:150E"] = new[] { new GpuSpec("Strix Point (iGPU)", "RDNA 3.5", "TSMC 4 nm", 232, 0, 1024, 32, 64, "Memória do sistema (DDR5/LPDDR5X)", 1000, 2900, 0, "15/07/2024") },
        ["1002:1586"] = new[] { new GpuSpec("Strix Halo (iGPU)", "RDNA 3.5", "TSMC 4 nm", 307, 0, 2560, 64, 160, "Memória do sistema (LPDDR5X-8000)", 1000, 2900, 0, "06/01/2025") },
        ["1002:1681"] = new[] { new GpuSpec("Rembrandt (iGPU)", "RDNA 2", "TSMC 6 nm", 210, 13.1, 768, 16, 48, "Memória do sistema (DDR5/LPDDR5)", 600, 2200, 0, "17/02/2022") },
        ["1002:1638"] = new[] { new GpuSpec("Cezanne (iGPU)", "Vega", "TSMC 7 nm", 180, 10.7, 512, 8, 32, "Memória do sistema (DDR4)", 400, 2000, 0, "13/04/2021") },
        ["1002:15D8"] = new[] { new GpuSpec("Picasso (iGPU)", "Vega", "GF 12 nm", 210, 4.9, 512, 8, 32, "Memória do sistema (DDR4)", 400, 1400, 0, "09/07/2019") },

        // ---- Intel Arc Battlemage / Alchemist / Lunar & Meteor Lake ----
        ["8086:E20B"] = new[] { new GpuSpec("BMG-G21", "Xe2-HPG", "TSMC N5", 272, 19.6, 2560, 80, 160, "GDDR6", 2670, 2850, 190, "13/12/2024") },
        ["8086:E20C"] = new[] { new GpuSpec("BMG-G21", "Xe2-HPG", "TSMC N5", 272, 19.6, 2304, 72, 144, "GDDR6", 2500, 2750, 150, "16/01/2025") },
        ["8086:56A0"] = new[] { new GpuSpec("ACM-G10", "Xe-HPG", "TSMC N6", 406, 21.7, 4096, 128, 256, "GDDR6", 2100, 2400, 225, "12/10/2022") },
        ["8086:56A1"] = new[] { new GpuSpec("ACM-G10", "Xe-HPG", "TSMC N6", 406, 21.7, 3584, 112, 224, "GDDR6", 2050, 2400, 225, "12/10/2022") },
        ["8086:56A2"] = new[] { new GpuSpec("ACM-G10", "Xe-HPG", "TSMC N6", 406, 21.7, 3072, 96, 192, "GDDR6", 1700, 2400, 185, "01/10/2023") },
        ["8086:56A5"] = new[] { new GpuSpec("ACM-G11", "Xe-HPG", "TSMC N6", 157, 7.2, 1024, 32, 64, "GDDR6", 2000, 2450, 75, "17/06/2022") },
        ["8086:56A6"] = new[] { new GpuSpec("ACM-G11", "Xe-HPG", "TSMC N6", 157, 7.2, 768, 24, 48, "GDDR6", 2000, 2000, 75, "28/09/2023") },
        ["8086:64A0"] = new[] { new GpuSpec("Lunar Lake (iGPU)", "Xe2-LPG", "TSMC N3B", 0, 0, 1024, 32, 64, "Memória do sistema (LPDDR5X)", 400, 2050, 0, "03/09/2024") },
        ["8086:7D55"] = new[] { new GpuSpec("Meteor Lake (iGPU)", "Xe-LPG", "TSMC N5", 0, 0, 1024, 32, 64, "Memória do sistema (LPDDR5/DDR5)", 400, 2250, 0, "14/12/2023") },
        ["8086:7D67"] = new[] { new GpuSpec("Arrow Lake-S (iGPU)", "Xe-LPG", "TSMC N5", 0, 0, 512, 16, 32, "Memória do sistema (DDR5)", 300, 2000, 0, "24/10/2024") },
    };

    /// <summary>Recursos por arquitetura, para a linha "Tecnologias".</summary>
    public static readonly Dictionary<string, string> ArchFeatures = new()
    {
        ["Blackwell"] = "DLSS 4 (Multi Frame Generation) · Ray Tracing 4ª ger. · Tensor 5ª ger. · Reflex 2 · NVENC 9ª ger.",
        ["Ada Lovelace"] = "DLSS 3 (Frame Generation) · Ray Tracing 3ª ger. · Tensor 4ª ger. · Reflex · NVENC AV1",
        ["Ampere"] = "DLSS 2 · Ray Tracing 2ª ger. · Tensor 3ª ger. · Reflex · Resizable BAR",
        ["Turing"] = "Mesh Shaders · Variable Rate Shading · NVENC 7ª ger. · DirectX 12 Ultimate",
        ["Pascal"] = "Fast Sync · Simultaneous Multi-Projection · DirectX 12 (12_1)",
        ["Maxwell"] = "MFAA · Dynamic Super Resolution · DirectX 12 (12_1)",
        ["Kepler"] = "TXAA · ShadowPlay legado · DirectX 12 (11_0)",
        ["RDNA 4"] = "FSR 4 · Ray Accelerators 3ª ger. · AI Accelerators · Anti-Lag 2 · AV1",
        ["RDNA 3"] = "FSR 3 · Ray Accelerators 2ª ger. · AI Accelerators · Anti-Lag+ · AV1",
        ["RDNA 2"] = "FSR 2/3 · Ray Accelerators 1ª ger. · Smart Access Memory · DirectX 12 Ultimate",
        ["RDNA 1"] = "FSR 2/3 · Radeon Image Sharpening · Anti-Lag · DirectX 12 (12_1)",
        ["Polaris"] = "FSR 1/2/3 · Radeon FreeSync · DirectX 12 (12_0)",
        ["Vega"] = "FSR 1/2/3 · Rapid Packed Math · HBM2 · DirectX 12 (12_1)",
        ["Xe2-HPG"] = "XeSS 2 (Frame Generation + XeLL) · Ray Tracing 2ª ger. · XMX · AV1",
        ["Xe-HPG"] = "XeSS · Ray Tracing Hardware · XMX · AV1 · Resizable BAR obrigatório",
    };

    /// <summary>Ficha de uma placa pelo nome comercial, para comparar com a sua (como a busca do GPU-Z). Null se o banco não conhece.</summary>
    public static string? Describe(string name)
    {
        string q = string.Join(' ', name.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (q.Length < 3) return null;
        // O nome mais curto que contém o pedido: "RTX 4070" acha a 4070, não a 4070 SUPER nem a Ti.
        var hit = PciNames.Where(kv => kv.Value.Display.Contains(q, StringComparison.OrdinalIgnoreCase))
                          .OrderBy(kv => kv.Value.Display.Length).FirstOrDefault();
        GpuSpec? spec = null;
        string title = q;
        if (hit.Key != null)
        {
            var parts = hit.Key.Split(':');
            title = hit.Value.Display;
            spec = Db.TryGetValue(hit.Key, out var specs)
                ? specs.FirstOrDefault(s => s.NameMatch != null && title.Contains(s.NameMatch, StringComparison.OrdinalIgnoreCase)) ?? specs[0]
                : Find(parts[0], parts[1], hit.Value.Lookup);
        }
        spec ??= LookupByName(q);
        if (spec is not GpuSpec s) return null;
        double opsPerClock = s.Arch is "RDNA 3" or "RDNA 3.5" ? 4.0 : 2.0;
        var lines = new List<string>
        {
            title,
            $"{s.Chip} · {s.Arch} · {s.Process}" + (s.DieMm2 > 0 ? $" · {s.DieMm2} mm² · {s.TransistorsBi:0.#} bilhões de transistores" : ""),
            $"{s.Shaders} shaders · {s.Rops} ROPs · {s.Tmus} TMUs",
            $"Clock {s.BaseMHz} a {s.BoostMHz} MHz · {s.Shaders * opsPerClock * s.BoostMHz / 1e6:0.0} TFLOPS (FP32)",
            $"Memória {s.MemType}" + (s.TdpW > 0 ? $" · {s.TdpW} W" : ""),
            $"Lançamento {s.Release}",
        };
        if (ArchFeatures.TryGetValue(s.Arch, out var f)) lines.Add(f);
        return string.Join("\n", lines);
    }

    public static GpuSpec? Find(string vendorId, string deviceId, string name)
    {
        if (Db.TryGetValue($"{vendorId}:{deviceId}", out var specs))
            return specs.FirstOrDefault(s => s.NameMatch != null && name.Contains(s.NameMatch, StringComparison.OrdinalIgnoreCase))
                   ?? specs[0];
        return LookupByName(name);
    }

    /// <summary>Fallback pelo nome comercial quando o PCI Device ID é uma variante OEM/Laptop não listada diretamente.</summary>
    public static GpuSpec? LookupByName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        bool has(string token) => name.Contains(token, StringComparison.OrdinalIgnoreCase);

        if (has("9070 XT")) return Db["1002:7550"][0];
        if (has("9070")) return Db["1002:7550"][1];
        if (has("9060 XT")) return Db["1002:7590"][0];
        if (has("7900 XTX")) return Db["1002:744C"][0];
        if (has("7900 XT")) return Db["1002:744C"][1];
        if (has("7900 GRE")) return Db["1002:744C"][2];
        if (has("7600M")) return Db["1002:7483"][0];
        if (has("7600 XT")) return Db["1002:7480"][0];
        if (has("8060S") || has("8050S")) return Db["1002:1586"][0];
        if (has("890M") || has("880M")) return Db["1002:150E"][0];
        if (has("780M") || has("760M")) return Db["1002:15BF"][0];
        if (has("680M") || has("660M")) return Db["1002:1681"][0];
        if (has("Arc B580")) return Db["8086:E20B"][0];
        if (has("Arc B570")) return Db["8086:E20C"][0];
        if (has("Arc A770")) return Db["8086:56A0"][0];
        if (has("Arc A750")) return Db["8086:56A1"][0];
        if (has("Arc A580")) return Db["8086:56A2"][0];
        if (has("Arc A380")) return Db["8086:56A5"][0];
        if (has("Arc A310")) return Db["8086:56A6"][0];
        if (has("Arc 140V") || has("Arc 130V")) return Db["8086:64A0"][0];
        if (has("RX 590")) return Db["1002:67DF"][0];
        if (has("RX 580")) return Db["1002:67DF"][1];
        if (has("RX 570")) return Db["1002:67DF"][2];
        if (has("RX 560")) return Db["1002:699F"][0];
        if (has("RX 550")) return Db["1002:699F"][1];
        if (has("GTX 980 Ti")) return Db["10DE:17C8"][0];
        if (has("GTX 980")) return Db["10DE:13C0"][0];
        if (has("GTX 1060")) return Db["10DE:1C03"][0];
        if (has("GTX 1050 Ti")) return Db["10DE:1C82"][0];
        if (has("GTX 1650 Ti") && (has("Laptop") || has("Mobile"))) return Db["10DE:1F95"][0];
        if (has("GTX 1650")) return Db["10DE:1F82"][0];
        if (has("GTX 1660 Ti") && (has("Laptop") || has("Mobile") || has("Max-Q"))) return Db["10DE:2191"][0];
        if (has("GTX 1660 SUPER")) return Db["10DE:21C4"][0];
        if (has("GTX 1660 Ti")) return Db["10DE:2182"][0];
        if (has("RTX 2060 SUPER")) return Db["10DE:1F06"][0];
        if (has("RTX 2060")) return Db["10DE:1F08"][0];
        if (has("RTX 3080") && (has("Laptop") || has("Mobile"))) return Db["10DE:249C"][0];
        if (has("RTX 3070") && (has("Laptop") || has("Mobile"))) return Db["10DE:249D"][0];
        if (has("RTX 3060 Ti")) return Db["10DE:2486"][0];
        if (has("RTX 3060") && (has("Laptop") || has("Mobile"))) return Db["10DE:2520"][0];
        if (has("RTX 3060")) return Db["10DE:2503"][0];
        if (has("RTX 3050 6GB") || has("RTX 3050 6 GB")) return Db["10DE:2584"][0];
        if (has("RTX 3050") && (has("Laptop") || has("Mobile"))) return Db["10DE:25A2"][0];
        if (has("RTX 3050")) return Db["10DE:2507"][0];
        if (has("RTX 4080") && (has("Laptop") || has("Mobile"))) return Db["10DE:2717"][0];
        if (has("RTX 4070") && (has("Laptop") || has("Mobile"))) return Db["10DE:27A0"][0];
        if (has("RTX 4060") && (has("Laptop") || has("Mobile"))) return Db["10DE:28E0"][0];
        if (has("RTX 4060 Ti")) return Db["10DE:2803"][0];
        if (has("RTX 4060")) return Db["10DE:2882"][0];
        if (has("RTX 4050") && (has("Laptop") || has("Mobile"))) return Db["10DE:28E1"][0];
        if (has("RTX 5080") && (has("Laptop") || has("Mobile"))) return Db["10DE:2C18"][0];
        if (has("RTX 5070") && (has("Laptop") || has("Mobile"))) return Db["10DE:2C19"][0];
        if (has("RTX 5060") && (has("Laptop") || has("Mobile"))) return Db["10DE:2D19"][0];
        return null;
    }

    public static (string Display, string Lookup)? ByPciId(string vendorId, string deviceId, string rev = "")
    {
        string key = $"{vendorId}:{deviceId}".ToUpperInvariant();
        rev = rev.ToUpperInvariant();
        if (key == "1002:7550")
            return rev == "C0" ? ("AMD Radeon RX 9070 XT", "AMD Radeon RX 9070 XT") : ("AMD Radeon RX 9070 / 9070 GRE", "AMD Radeon RX 9070");
        return PciNames.TryGetValue(key, out var n) ? n : null;
    }

    private static readonly Dictionary<string, (string Display, string Lookup)> PciNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1002:7590"] = ("AMD Radeon RX 9060 XT", "AMD Radeon RX 9060 XT"),
        ["1002:744C"] = ("AMD Radeon RX 7900 XTX / XT / GRE", "AMD Radeon RX 7900 XTX"),
        ["1002:747E"] = ("AMD Radeon RX 7800 XT / 7700 XT", "AMD Radeon RX 7800 XT"),
        ["1002:7480"] = ("AMD Radeon RX 7600 / 7600 XT", "AMD Radeon RX 7600"),
        ["1002:7483"] = ("AMD Radeon RX 7600M", "AMD Radeon RX 7600M"),
        ["1002:150E"] = ("AMD Radeon 890M / 880M (Strix Point)", "AMD Radeon 890M"),
        ["1002:1586"] = ("AMD Radeon 8060S / 8050S (Strix Halo)", "AMD Radeon 8060S"),
        ["1002:1681"] = ("AMD Radeon 680M / 660M (Rembrandt)", "AMD Radeon 680M"),
        ["1002:73A5"] = ("AMD Radeon RX 6950 XT", "AMD Radeon RX 6950 XT"),
        ["1002:73AF"] = ("AMD Radeon RX 6900 XT", "AMD Radeon RX 6900 XT"),
        ["1002:73BF"] = ("AMD Radeon RX 6800 / 6800 XT / 6900 XT", "AMD Radeon RX 6800 XT"),
        ["1002:73DF"] = ("AMD Radeon RX 6700 XT / 6750 XT / 6700", "AMD Radeon RX 6700 XT"),
        ["1002:73EF"] = ("AMD Radeon RX 6650 XT / 6600 XT", "AMD Radeon RX 6650 XT"),
        ["1002:73FF"] = ("AMD Radeon RX 6600 / 6600 XT", "AMD Radeon RX 6600"),
        ["1002:743F"] = ("AMD Radeon RX 6500 XT / 6400", "AMD Radeon RX 6500 XT"),
        ["1002:731F"] = ("AMD Radeon RX 5700 XT / 5700 / 5600 XT", "AMD Radeon RX 5700 XT"),
        ["1002:7340"] = ("AMD Radeon RX 5500 XT / 5500", "AMD Radeon RX 5500 XT"),
        ["1002:67DF"] = ("AMD Radeon RX 580 / 570 / 480 / 470", "AMD Radeon RX 580"),
        ["1002:6FDF"] = ("AMD Radeon RX 580 2048SP", "AMD Radeon RX 580"),
        ["1002:699F"] = ("AMD Radeon RX 550 / 560", "AMD Radeon RX 550"),
        ["1002:687F"] = ("AMD Radeon RX Vega 56 / 64", "AMD Radeon RX Vega 64"),
        ["1002:164E"] = ("AMD Radeon Graphics (vídeo integrado Ryzen 7000/9000)", "AMD Radeon Graphics"),
        ["1002:13C0"] = ("AMD Radeon Graphics (vídeo integrado Ryzen 9000)", "AMD Radeon Graphics"),
        ["1002:15BF"] = ("AMD Radeon 780M / 760M (vídeo integrado Ryzen 7040/8040)", "AMD Radeon Graphics"),
        ["1002:1638"] = ("AMD Radeon Graphics (vídeo integrado Ryzen 5000G)", "AMD Radeon Graphics"),
        ["1002:15D8"] = ("AMD Radeon Vega (vídeo integrado Ryzen 3000G/4000)", "AMD Radeon Graphics"),
        ["8086:E20B"] = ("Intel Arc B580", "Intel Arc B580"),
        ["8086:E20C"] = ("Intel Arc B570", "Intel Arc B570"),
        ["8086:56A0"] = ("Intel Arc A770", "Intel Arc A770"),
        ["8086:56A1"] = ("Intel Arc A750", "Intel Arc A750"),
        ["8086:56A2"] = ("Intel Arc A580", "Intel Arc A580"),
        ["8086:56A5"] = ("Intel Arc A380", "Intel Arc A380"),
        ["8086:56A6"] = ("Intel Arc A310", "Intel Arc A310"),
        ["8086:64A0"] = ("Intel Arc 140V / 130V (Lunar Lake)", "Intel Arc 140V"),
        ["8086:7D55"] = ("Intel Arc Graphics (Meteor Lake)", "Intel Arc Graphics"),
        ["8086:7D67"] = ("Intel Graphics (Arrow Lake-S)", "Intel Graphics (Arrow Lake-S)"),
        ["10DE:2B85"] = ("NVIDIA GeForce RTX 5090", "GeForce RTX 5090"), ["10DE:2C02"] = ("NVIDIA GeForce RTX 5080", "GeForce RTX 5080"),
        ["10DE:2C05"] = ("NVIDIA GeForce RTX 5070 Ti", "GeForce RTX 5070 Ti"), ["10DE:2F04"] = ("NVIDIA GeForce RTX 5070", "GeForce RTX 5070"),
        ["10DE:2D04"] = ("NVIDIA GeForce RTX 5060 Ti", "GeForce RTX 5060 Ti"), ["10DE:2D05"] = ("NVIDIA GeForce RTX 5060", "GeForce RTX 5060"),
        ["10DE:2D18"] = ("NVIDIA GeForce RTX 5050", "GeForce RTX 5050"),
        ["10DE:2C18"] = ("NVIDIA GeForce RTX 5080 Laptop GPU", "GeForce RTX 5080 Laptop GPU"),
        ["10DE:2C19"] = ("NVIDIA GeForce RTX 5070 Laptop GPU", "GeForce RTX 5070 Laptop GPU"),
        ["10DE:2D19"] = ("NVIDIA GeForce RTX 5060 Laptop GPU", "GeForce RTX 5060 Laptop GPU"),
        ["10DE:2684"] = ("NVIDIA GeForce RTX 4090", "GeForce RTX 4090"), ["10DE:2702"] = ("NVIDIA GeForce RTX 4080 SUPER", "GeForce RTX 4080 SUPER"),
        ["10DE:2704"] = ("NVIDIA GeForce RTX 4080", "GeForce RTX 4080"), ["10DE:2705"] = ("NVIDIA GeForce RTX 4070 Ti SUPER", "GeForce RTX 4070 Ti SUPER"),
        ["10DE:2782"] = ("NVIDIA GeForce RTX 4070 Ti", "GeForce RTX 4070 Ti"), ["10DE:2783"] = ("NVIDIA GeForce RTX 4070 SUPER", "GeForce RTX 4070 SUPER"),
        ["10DE:2786"] = ("NVIDIA GeForce RTX 4070", "GeForce RTX 4070"), ["10DE:2709"] = ("NVIDIA GeForce RTX 4070", "GeForce RTX 4070"),
        ["10DE:2803"] = ("NVIDIA GeForce RTX 4060 Ti", "GeForce RTX 4060 Ti"), ["10DE:2805"] = ("NVIDIA GeForce RTX 4060 Ti", "GeForce RTX 4060 Ti"),
        ["10DE:2882"] = ("NVIDIA GeForce RTX 4060", "GeForce RTX 4060"),
        ["10DE:28E0"] = ("NVIDIA GeForce RTX 4060 Laptop GPU", "GeForce RTX 4060 Laptop GPU"),
        ["10DE:28E1"] = ("NVIDIA GeForce RTX 4050 Laptop GPU", "GeForce RTX 4050 Laptop GPU"),
        ["10DE:2860"] = ("NVIDIA GeForce RTX 4070 Laptop GPU", "GeForce RTX 4070 Laptop GPU"),
        ["10DE:27A0"] = ("NVIDIA GeForce RTX 4080 Laptop GPU", "GeForce RTX 4080 Laptop GPU"),
        ["10DE:2717"] = ("NVIDIA GeForce RTX 4090 Laptop GPU", "GeForce RTX 4090 Laptop GPU"),
        ["10DE:2204"] = ("NVIDIA GeForce RTX 3090", "GeForce RTX 3090"), ["10DE:2203"] = ("NVIDIA GeForce RTX 3090 Ti", "GeForce RTX 3090 Ti"),
        ["10DE:2208"] = ("NVIDIA GeForce RTX 3080 Ti", "GeForce RTX 3080 Ti"), ["10DE:2206"] = ("NVIDIA GeForce RTX 3080", "GeForce RTX 3080"),
        ["10DE:2216"] = ("NVIDIA GeForce RTX 3080", "GeForce RTX 3080"), ["10DE:2482"] = ("NVIDIA GeForce RTX 3070 Ti", "GeForce RTX 3070 Ti"),
        ["10DE:2484"] = ("NVIDIA GeForce RTX 3070", "GeForce RTX 3070"), ["10DE:2488"] = ("NVIDIA GeForce RTX 3070", "GeForce RTX 3070"),
        ["10DE:2486"] = ("NVIDIA GeForce RTX 3060 Ti", "GeForce RTX 3060 Ti"), ["10DE:2489"] = ("NVIDIA GeForce RTX 3060 Ti", "GeForce RTX 3060 Ti"),
        ["10DE:2503"] = ("NVIDIA GeForce RTX 3060", "GeForce RTX 3060"), ["10DE:2504"] = ("NVIDIA GeForce RTX 3060", "GeForce RTX 3060"),
        ["10DE:2487"] = ("NVIDIA GeForce RTX 3060", "GeForce RTX 3060"), ["10DE:2507"] = ("NVIDIA GeForce RTX 3050", "GeForce RTX 3050"),
        ["10DE:2582"] = ("NVIDIA GeForce RTX 3050", "GeForce RTX 3050"),
        ["10DE:2584"] = ("NVIDIA GeForce RTX 3050 6GB", "GeForce RTX 3050 6GB"),
        ["10DE:25A2"] = ("NVIDIA GeForce RTX 3050 Laptop GPU", "GeForce RTX 3050 Laptop GPU"),
        ["10DE:2520"] = ("NVIDIA GeForce RTX 3060 Laptop GPU", "GeForce RTX 3060 Laptop GPU"),
        ["10DE:249D"] = ("NVIDIA GeForce RTX 3070 Laptop GPU", "GeForce RTX 3070 Laptop GPU"),
        ["10DE:249C"] = ("NVIDIA GeForce RTX 3080 Laptop GPU", "GeForce RTX 3080 Laptop GPU"),
        ["10DE:1E04"] = ("NVIDIA GeForce RTX 2080 Ti", "GeForce RTX 2080 Ti"), ["10DE:1E07"] = ("NVIDIA GeForce RTX 2080 Ti", "GeForce RTX 2080 Ti"),
        ["10DE:1E81"] = ("NVIDIA GeForce RTX 2080 SUPER", "GeForce RTX 2080 SUPER"), ["10DE:1E82"] = ("NVIDIA GeForce RTX 2080", "GeForce RTX 2080"),
        ["10DE:1E87"] = ("NVIDIA GeForce RTX 2080", "GeForce RTX 2080"), ["10DE:1E84"] = ("NVIDIA GeForce RTX 2070 SUPER", "GeForce RTX 2070 SUPER"),
        ["10DE:1F02"] = ("NVIDIA GeForce RTX 2070", "GeForce RTX 2070"), ["10DE:1F07"] = ("NVIDIA GeForce RTX 2070", "GeForce RTX 2070"),
        ["10DE:1F06"] = ("NVIDIA GeForce RTX 2060 SUPER", "GeForce RTX 2060 SUPER"), ["10DE:1F08"] = ("NVIDIA GeForce RTX 2060", "GeForce RTX 2060"),
        ["10DE:1F03"] = ("NVIDIA GeForce RTX 2060", "GeForce RTX 2060"), ["10DE:2182"] = ("NVIDIA GeForce GTX 1660 Ti", "GeForce GTX 1660 Ti"),
        ["10DE:21C4"] = ("NVIDIA GeForce GTX 1660 SUPER", "GeForce GTX 1660 SUPER"), ["10DE:2184"] = ("NVIDIA GeForce GTX 1660", "GeForce GTX 1660"),
        ["10DE:2187"] = ("NVIDIA GeForce GTX 1650 SUPER", "GeForce GTX 1650 SUPER"), ["10DE:1F82"] = ("NVIDIA GeForce GTX 1650", "GeForce GTX 1650"),
        ["10DE:1F91"] = ("NVIDIA GeForce GTX 1650", "GeForce GTX 1650"), ["10DE:1F95"] = ("NVIDIA GeForce GTX 1650 Ti Mobile", "GeForce GTX 1650 Ti Mobile"),
        ["10DE:2191"] = ("NVIDIA GeForce GTX 1660 Ti Mobile", "GeForce GTX 1660 Ti Mobile"), ["10DE:2188"] = ("NVIDIA GeForce GTX 1650", "GeForce GTX 1650"),
        ["10DE:1B06"] = ("NVIDIA GeForce GTX 1080 Ti", "GeForce GTX 1080 Ti"), ["10DE:1B80"] = ("NVIDIA GeForce GTX 1080", "GeForce GTX 1080"),
        ["10DE:1B81"] = ("NVIDIA GeForce GTX 1070", "GeForce GTX 1070"), ["10DE:1B82"] = ("NVIDIA GeForce GTX 1070 Ti", "GeForce GTX 1070 Ti"),
        ["10DE:1C03"] = ("NVIDIA GeForce GTX 1060 6GB", "GeForce GTX 1060"), ["10DE:1C02"] = ("NVIDIA GeForce GTX 1060 3GB", "GeForce GTX 1060"),
        ["10DE:1C82"] = ("NVIDIA GeForce GTX 1050 Ti", "GeForce GTX 1050 Ti"), ["10DE:1C81"] = ("NVIDIA GeForce GTX 1050", "GeForce GTX 1050"),
        ["10DE:17C8"] = ("NVIDIA GeForce GTX 980 Ti", "GeForce GTX 980 Ti"), ["10DE:13C0"] = ("NVIDIA GeForce GTX 980", "GeForce GTX 980"),
        ["10DE:13C2"] = ("NVIDIA GeForce GTX 970", "GeForce GTX 970"), ["10DE:1401"] = ("NVIDIA GeForce GTX 960", "GeForce GTX 960"),
        ["10DE:1380"] = ("NVIDIA GeForce GTX 750 Ti", "GeForce GTX 750 Ti"),
    };

    public static string SubvendorName(string id) => id.ToUpperInvariant() switch
    {
        "1043" => "ASUS", "1458" => "Gigabyte", "1462" => "MSI", "3842" => "EVGA", "19DA" => "Zotac",
        "196E" => "PNY", "10DE" => "NVIDIA", "1002" => "AMD", "1DA2" => "Sapphire", "1682" => "XFX",
        "148C" => "PowerColor", "1849" => "ASRock", "7377" => "Colorful", "1569" => "Palit", "10B0" => "Gainward",
        "1B4C" => "Galax / KFA2", "8086" => "Intel", "1028" => "Dell", "103C" => "HP", "17AA" => "Lenovo",
        "1025" => "Acer", "144D" => "Samsung", "1D05" => "Tongfang",
        _ => $"Desconhecido ({id})"
    };
}
