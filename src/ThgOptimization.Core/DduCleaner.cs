using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace ThgOptimization;

/// <summary>O que a DDU remove: o driver de vídeo de uma marca, todos os de vídeo, ou drivers de áudio (como o modo "Audio" do DDU).
/// Os valores novos ficam no fim para não mudar os números de uma limpeza já agendada.</summary>
public enum VideoVendor { Nvidia, Amd, Intel, AllVideo, Realtek, Creative, AllAudio }

/// <summary>Pacote de driver no repositório do Windows (Driver Store).</summary>
public sealed record DriverPackage(string Oem, string Original, string Provider, string Class, string Version)
{
    public string Display => $"{Original} · {Class} · {Version}";
}

/// <summary>Como terminar, como no DDU: limpar e reiniciar (recomendado), limpar sem reiniciar, limpar e desligar (para trocar a placa).</summary>
public enum DduFinish { Restart, None, Shutdown }

/// <summary>Opções da limpeza. InstallerPath: instalador do driver novo para abrir sozinho no fim (ou no próximo login).</summary>
public sealed record DduOptions(bool Backup, bool BlockWindowsUpdate, bool ShaderCache, bool Leftovers,
                                bool Monitors = false, bool StoreApps = true, bool RestorePoint = true,
                                string? InstallerPath = null, DduFinish Finish = DduFinish.Restart);

public sealed record DduJob(VideoVendor Vendor, DduOptions Options);

/// <summary>
/// DDU do tHg: remoção completa do driver de vídeo, no princípio do Display Driver Uninstaller. Remove os dispositivos
/// de vídeo e de áudio HDMI da marca, apaga do Driver Store todos os pacotes do driver (pnputil /delete-driver
/// /uninstall /force), para os serviços do painel, apaga pastas e caches que sobram e, se pedido, impede o Windows Update
/// de reinstalar um driver sozinho antes de você instalar o novo. Pode rodar no Modo de Segurança, como o DDU
/// recomenda: o app agenda, reinicia, limpa e volta para o Windows normal sozinho.
///
/// Diferenças conscientes do DDU: não apaga chaves de registro "na mão" (o pnputil remove o que pertence a cada pacote)
/// e, na AMD e na Intel, só toca no que é de vídeo, nunca nos drivers de chipset, rede ou áudio da placa-mãe.
/// </summary>
public static class DduCleaner
{
    public static string LogPath => Path.Combine(AppSettings.Folder, "ddu-log.txt");
    public static string BackupRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "tHgOptimization-DDU");

    public static string Name(VideoVendor v) => v switch
    {
        VideoVendor.Nvidia => "NVIDIA", VideoVendor.Amd => "AMD", VideoVendor.Intel => "Intel",
        VideoVendor.AllVideo => "todos os drivers de vídeo", VideoVendor.Realtek => "Realtek (áudio)",
        VideoVendor.Creative => "Creative / Sound Blaster", _ => "todos os drivers de áudio",
    };
    private static string PciVendor(VideoVendor v) => v switch { VideoVendor.Nvidia => "10DE", VideoVendor.Amd => "1002", VideoVendor.Creative => "1102", VideoVendor.Realtek => "10EC", _ => "8086" };

    /// <summary>Texto para frases: "o driver NVIDIA", "todos os drivers de vídeo", "o driver de áudio Realtek"…</summary>
    public static string What(VideoVendor v) => v switch
    {
        VideoVendor.AllVideo or VideoVendor.AllAudio => Name(v),
        VideoVendor.Realtek => "o driver de áudio Realtek",
        VideoVendor.Creative => "o driver de áudio Creative / Sound Blaster",
        _ => $"o driver {Name(v)}",
    };

    public static bool IsAudio(VideoVendor v) => v is VideoVendor.Realtek or VideoVendor.Creative or VideoVendor.AllAudio;

    /// <summary>Marcas que um alvo "todos" junta.</summary>
    private static VideoVendor[] Members(VideoVendor v) => v switch
    {
        VideoVendor.AllVideo => new[] { VideoVendor.Nvidia, VideoVendor.Amd, VideoVendor.Intel },
        VideoVendor.AllAudio => new[] { VideoVendor.Realtek, VideoVendor.Creative },
        _ => new[] { v },
    };

    public static bool InSafeMode => GetSystemMetrics(67 /* SM_CLEANBOOT */) != 0;

    // ================================================================== o que existe

    /// <summary>Pacotes de vídeo da marca no Driver Store (Get-WindowsDriver: nomes de campos iguais em qualquer idioma do Windows).</summary>
    public static List<DriverPackage> Packages(VideoVendor v)
    {
        var all = new List<DriverPackage>();
        try { all = PackagesFromDism(); } catch (Exception ex) { Infrastructure.AppLog.Warn("ddu", $"Pacotes pelo DISM: {ex.Message}"); }
        if (all.Count == 0) all = PackagesFromWmi(); // reserva: só os pacotes ligados a algum dispositivo
        return all.Where(p => Matches(v, p)).GroupBy(p => p.Oem, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
                  .OrderBy(p => p.Class).ToList();
    }

    private static List<DriverPackage> PackagesFromDism()
    {
        string raw = SecurityAudit.Ps("Get-WindowsDriver -Online | Select-Object Driver,OriginalFileName,ProviderName,ClassName,Version | ConvertTo-Json -Compress",
                                      240_000, returnOutput: true);
        // Só o trecho JSON (qualquer texto antes ou depois é ignorado).
        int a = raw.IndexOfAny(new[] { '[', '{' });
        int b = Math.Max(raw.LastIndexOf(']'), raw.LastIndexOf('}'));
        var all = new List<DriverPackage>();
        if (a < 0 || b <= a) return all;
        string json = raw[a..(b + 1)];
        using var doc = JsonDocument.Parse(json.StartsWith("[") ? json : $"[{json}]");
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            string S(string n) => e.TryGetProperty(n, out var p) ? (p.ValueKind == JsonValueKind.String ? p.GetString() ?? "" : p.ToString()) : "";
            all.Add(new DriverPackage(S("Driver"), Path.GetFileName(S("OriginalFileName")), S("ProviderName"), S("ClassName"), S("Version")));
        }
        return all;
    }

    private static List<DriverPackage> PackagesFromWmi()
    {
        var list = new List<DriverPackage>();
        try
        {
            using var s = new ManagementObjectSearcher("SELECT InfName, DriverProviderName, DeviceClass, DriverVersion FROM Win32_PnPSignedDriver");
            using var all = s.Get();
            foreach (ManagementObject o in all)
            using (o) // cada objeto WMI segura um COM: libera na hora, não no próximo GC
            {
                string inf = o["InfName"]?.ToString() ?? "";
                if (!inf.StartsWith("oem", StringComparison.OrdinalIgnoreCase)) continue;
                string cls = (o["DeviceClass"]?.ToString() ?? "") switch { "DISPLAY" => "Display", "MEDIA" => "MEDIA", "SOFTWARECOMPONENT" => "SoftwareComponent", "EXTENSION" => "Extension", var c => c };
                list.Add(new DriverPackage(inf, OriginalInf(inf), o["DriverProviderName"]?.ToString() ?? "", cls, o["DriverVersion"]?.ToString() ?? ""));
            }
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("ddu", $"Pacotes pelo WMI: {ex.Message}"); }
        return list;
    }

    /// <summary>Nome original do .inf (o oemNN.inf aponta para ele na primeira linha "; Original INF"); senão, o próprio oemNN.</summary>
    private static string OriginalInf(string oem)
    {
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", oem);
            foreach (var line in File.ReadLines(path).Take(40))
                if (line.Contains(".inf", StringComparison.OrdinalIgnoreCase) && line.TrimStart().StartsWith(";") && !line.Contains(oem, StringComparison.OrdinalIgnoreCase))
                {
                    var m = System.Text.RegularExpressions.Regex.Match(line, @"[\w\-]+\.inf", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (m.Success) return m.Value;
                }
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("dducleaner", swallowed); }
        return oem;
    }

    private static bool Matches(VideoVendor v, DriverPackage p) => v switch
    {
        VideoVendor.AllVideo => Members(v).Any(m => IsVideoPackage(m, p)),
        // Todo o áudio de terceiros: qualquer pacote da classe de som (inclui o áudio HDMI das placas de vídeo e headsets USB)
        // e os componentes/extensões de áudio das marcas conhecidas. O Windows volta com o driver de áudio genérico.
        VideoVendor.AllAudio => p.Class.Equals("MEDIA", StringComparison.OrdinalIgnoreCase) || Members(v).Any(m => IsAudioPackage(m, p)),
        VideoVendor.Realtek or VideoVendor.Creative => IsAudioPackage(v, p),
        _ => IsVideoPackage(v, p),
    };

    /// <summary>Áudio da Realtek ou da Creative. A Realtek também faz drivers de rede e leitor de cartão: esses ficam (outra classe).</summary>
    private static bool IsAudioPackage(VideoVendor v, DriverPackage p)
    {
        string prov = p.Provider, orig = p.Original.ToLowerInvariant(), cls = p.Class;
        bool media = cls.Equals("MEDIA", StringComparison.OrdinalIgnoreCase);
        bool comp = cls.Equals("SoftwareComponent", StringComparison.OrdinalIgnoreCase) || cls.Equals("Extension", StringComparison.OrdinalIgnoreCase)
                    || cls.Equals("AudioProcessingObject", StringComparison.OrdinalIgnoreCase);
        return v switch
        {
            VideoVendor.Realtek => prov.Contains("Realtek", StringComparison.OrdinalIgnoreCase)
                                   && (media || (comp && (orig.Contains("hdx") || orig.Contains("audio") || orig.Contains("apo") || orig.Contains("realtekservice") || orig.Contains("realtekhsa")))),
            VideoVendor.Creative => prov.Contains("Creative", StringComparison.OrdinalIgnoreCase) && (media || comp),
            _ => false,
        };
    }

    /// <summary>Só o que é do vídeo. AMD e Intel também fazem drivers de chipset, rede e áudio: esses ficam.</summary>
    private static bool IsVideoPackage(VideoVendor v, DriverPackage p)
    {
        string prov = p.Provider, orig = p.Original.ToLowerInvariant(), cls = p.Class;
        switch (v)
        {
            case VideoVendor.Nvidia:
                return prov.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
                       && (cls.Equals("Display", StringComparison.OrdinalIgnoreCase)
                           || cls.Equals("MEDIA", StringComparison.OrdinalIgnoreCase)
                           || cls.Equals("SoftwareComponent", StringComparison.OrdinalIgnoreCase)
                           || cls.Equals("Extension", StringComparison.OrdinalIgnoreCase)
                           || (cls.Equals("System", StringComparison.OrdinalIgnoreCase) && orig.StartsWith("nv")));
            case VideoVendor.Amd:
                if (!(prov.Contains("Advanced Micro Devices", StringComparison.OrdinalIgnoreCase) || prov.Equals("AMD", StringComparison.OrdinalIgnoreCase)
                      || prov.Contains("ATI Technologies", StringComparison.OrdinalIgnoreCase))) return false;
                return cls.Equals("Display", StringComparison.OrdinalIgnoreCase)
                       || (cls.Equals("MEDIA", StringComparison.OrdinalIgnoreCase) && orig.StartsWith("atihd"))
                       || (cls.Equals("SoftwareComponent", StringComparison.OrdinalIgnoreCase) && (orig.StartsWith("amdfendr") || orig.StartsWith("amdxe") || orig.StartsWith("u0")))
                       || (cls.Equals("Extension", StringComparison.OrdinalIgnoreCase) && (orig.StartsWith("u0") || orig.Contains("amdwddmg")));
            default:
                if (!prov.Contains("Intel", StringComparison.OrdinalIgnoreCase)) return false;
                return cls.Equals("Display", StringComparison.OrdinalIgnoreCase)
                       || ((cls.Equals("SoftwareComponent", StringComparison.OrdinalIgnoreCase) || cls.Equals("Extension", StringComparison.OrdinalIgnoreCase))
                           && (orig.StartsWith("iigd") || orig.StartsWith("igdlh") || orig.StartsWith("cui_") || orig.StartsWith("igcc") || orig.Contains("gfx")));
        }
    }

    /// <summary>Dispositivos da marca: placa de vídeo e o áudio HDMI/DisplayPort dela.</summary>
    public static List<(string Id, string Name)> Devices(VideoVendor v)
    {
        var list = new List<(string, string)>();
        using var s = new ManagementObjectSearcher("SELECT PNPDeviceID, Name, PNPClass FROM Win32_PnPEntity");
        using var all = s.Get();
        foreach (ManagementObject o in all)
        using (o)
        {
            string id = o["PNPDeviceID"]?.ToString() ?? "", cls = o["PNPClass"]?.ToString() ?? "";
            if (IsDevice(v, id, cls)) list.Add((id, o["Name"]?.ToString() ?? id));
        }
        return list;
    }

    private static bool IsDevice(VideoVendor v, string id, string cls)
    {
        bool media = cls.Equals("MEDIA", StringComparison.OrdinalIgnoreCase);
        switch (v)
        {
            case VideoVendor.AllVideo:
                return Members(v).Any(m => IsDevice(m, id, cls));
            case VideoVendor.AllAudio:
                // Placas e chips de som reais da placa-mãe/PCI (HD Audio e PCI); DACs USB e webcams são preservados.
                return media && (id.StartsWith(@"HDAUDIO\", StringComparison.OrdinalIgnoreCase) || id.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase));
            case VideoVendor.Realtek or VideoVendor.Creative:
                string ven = PciVendor(v);
                return media && (id.StartsWith($@"HDAUDIO\FUNC_01&VEN_{ven}", StringComparison.OrdinalIgnoreCase)
                                 || id.StartsWith($@"PCI\VEN_{ven}", StringComparison.OrdinalIgnoreCase));
            default:
                string gv = PciVendor(v);
                bool gpu = cls == "Display" && id.StartsWith($@"PCI\VEN_{gv}", StringComparison.OrdinalIgnoreCase);
                bool hdmiAudio = v != VideoVendor.Intel && id.StartsWith($@"HDAUDIO\FUNC_01&VEN_{gv}", StringComparison.OrdinalIgnoreCase);
                return gpu || hdmiAudio;
        }
    }

    // ================================================================== limpeza

    /// <summary>
    /// Faz a limpeza com registro completo (como o "registro estendido" do DDU): cada pacote, dispositivo, serviço, pasta,
    /// arquivo e valor do registro, com o resultado. Na tela vai um item por linha; no arquivo de registro vai também
    /// cada arquivo apagado. Cada etapa que falhar é registrada e a limpeza continua. Devolve quantos itens foram removidos.
    /// </summary>
    /// <summary>Devolvido por <see cref="Run"/> quando a proteção pedida falhou e nada foi removido.</summary>
    public const int Aborted = -1;

    /// <summary>Código de saída do processo separado: limpeza recusada porque a proteção pedida falhou.</summary>
    public const int ExitAborted = 251;

    /// <summary>Código de saída do processo separado: erro inesperado durante a limpeza.</summary>
    public const int ExitError = 252;

    public static int Run(VideoVendor v, DduOptions o, AppSettings st, Action<string> log)
    {
        Directory.CreateDirectory(AppSettings.Folder);
        var file = new System.Text.StringBuilder();
        void Write(string m) { file.Append($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {m}\r\n"); if (file.Length > 4096) Flush(); }
        void Flush() { try { File.AppendAllText(LogPath, file.ToString()); } catch { } file.Clear(); }
        void L(string m) { log(m); Write(m); Flush(); }  // tela + arquivo, gravado na hora (a janela acompanha pelo arquivo)
        void D(string m) => Write("    " + m);           // só arquivo (detalhe: cada arquivo apagado)
        void Step(string what, Action a) { try { a(); } catch (Exception ex) { L($"  ✗ falha em \"{what}\": {ex.Message} (seguindo com o resto)"); } }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int removed = 0;

        L("");
        L($"════════ DDU {Name(v)} · {(InSafeMode ? "Modo de Segurança" : "Windows normal")} · {DateTime.Now:dd/MM/yyyy HH:mm:ss} ════════");
        L($"Windows {Environment.OSVersion.Version} · tHg Optimization {AppUpdater.Current}");
        L($"Opções: backup={Yes(o.Backup)} · bloquear Windows Update={Yes(o.BlockWindowsUpdate)} · serviços e pastas={Yes(o.Leftovers)} · " +
          $"painel da Store={Yes(o.StoreApps)} · monitores={Yes(o.Monitors)} · cache de shaders={Yes(o.ShaderCache)} · " +
          $"ponto de restauração={Yes(o.RestorePoint)} · fim={o.Finish} · driver novo={(o.InstallerPath != null ? Path.GetFileName(o.InstallerPath) : "nenhum")}");

        // ---------------- 1. O que existe
        L("");
        L("[1/8] Procurando o driver");
        var pkgs = new List<DriverPackage>();
        var devs = new List<(string Id, string Name)>();
        Step("procurar os pacotes", () => pkgs = Packages(v));
        Step("procurar os dispositivos", () => devs = Devices(v));
        L($"  {devs.Count} dispositivo(s):");
        foreach (var (id, name) in devs) L($"    • {name}  [{id}]");
        L($"  {pkgs.Count} pacote(s) no Driver Store:");
        foreach (var p in pkgs) L($"    • {p.Oem} = {p.Original} · {p.Class} · {p.Provider} · versão {p.Version}");
        if (pkgs.Count == 0 && devs.Count == 0)
        {
            L("  Nada da " + Name(v) + " para remover. Nenhuma alteração foi feita.");
            Flush();
            return 0;
        }

        // ---------------- 2. Segurança antes de apagar
        L("");
        L("[2/8] Antes de apagar");
        bool restorePointOk = false, backupOk = !(o.Backup && pkgs.Count > 0);
        if (o.RestorePoint && !InSafeMode)
            Step("ponto de restauração", () =>
            {
                L("  … Criando ponto de restauração do Windows (pode levar até 90 segundos)");
                var t0 = System.Diagnostics.Stopwatch.StartNew();
                string rp = GamerAudit.CreateRestorePointAsync("tHg DDU", 90).GetAwaiter().GetResult();
                restorePointOk = rp.Length == 0;
                L(restorePointOk ? $"  ✓ Ponto de restauração criado ({t0.Elapsed.TotalSeconds:N0} s)" : $"  – Sem ponto de restauração ({t0.Elapsed.TotalSeconds:N0} s): {rp}.");
            });
        else if (o.RestorePoint) L("  – Ponto de restauração: indisponível no Modo de Segurança");
        if (o.Backup && pkgs.Count > 0)
            Step("backup", () =>
            {
                string dir = Path.Combine(BackupRoot, $"{Name(v)}-{DateTime.Now:yyyyMMdd-HHmm}");
                Directory.CreateDirectory(dir);
                if (PassesThroughReparse(dir))
                    throw new UnauthorizedAccessException($"A pasta de backup {dir} passa por um atalho/reparse point.");
                L($"  … Copiando {pkgs.Count} pacote(s) para {dir}");
                int failed = 0;
                foreach (var p in pkgs)
                {
                    if (!IsValidOemInf(p.Oem))
                    {
                        L($"  ✗ Pacote ignorado (nome inválido): {p.Oem}");
                        continue;
                    }
                    var (code, output) = SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("pnputil.exe"), $"/export-driver {p.Oem} \"{dir}\"", 120_000);
                    if (code != 0) failed++;
                    L(code == 0 ? $"  ✓ Backup de {p.Oem} ({p.Original})" : $"  ✗ Backup de {p.Oem} falhou (código {code}) {Short(output)}");
                }
                L($"  Pasta do backup: {dir}");
                backupOk = failed == 0;
            });

        // Proteção pedida e não obtida: não apaga nada. O backup dos drivers basta para voltar atrás; sem backup pedido,
        // o ponto de restauração é a única volta e precisa existir.
        bool restorePointWanted = o.RestorePoint && !InSafeMode;
        bool safe = o.Backup && pkgs.Count > 0 ? backupOk : !restorePointWanted || restorePointOk;
        if (!safe)
        {
            L("  ✗ A proteção pedida não foi criada (backup dos drivers ou ponto de restauração). Nada foi removido.");
            L("    Desmarque a opção ou resolva o problema e tente de novo.");
            Flush();
            return Aborted;
        }

        // ---------------- 3. Windows Update
        L("");
        L("[3/8] Windows Update");
        if (o.BlockWindowsUpdate)
            Step("bloquear o Windows Update", () =>
            {
                BlockWindowsUpdate(st);
                L($"  ✓ HKLM\\{WuPolicy}\\ExcludeWUDriversInQualityUpdate = 1 (antes: {st.TweakBackup.GetValueOrDefault("ddu.wu.policy")})");
                L($"  ✓ HKLM\\{DriverSearch}\\SearchOrderConfig = 0 (antes: {st.TweakBackup.GetValueOrDefault("ddu.wu.search")})");
            });
        else L("  – Não alterado");

        // Encerra os processos/serviços do painel antes de apagar o Driver Store, senão o container trava arquivos do driver.
        void ClosePanelProcesses()
        {
            foreach (var proc in Processes(v))
                Infrastructure.ProcessUtil.ForEach(proc, p => { p.Kill(true); p.WaitForExit(3000); L($"  ✓ Programa fechado: {proc}.exe (PID {p.Id})"); });
        }
        if (o.Leftovers)
        {
            Step("parar serviços do painel", () =>
            {
                ClosePanelProcesses();
                foreach (var svc in Services(v))
                {
                    var (qc, _) = SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("sc.exe"), $"query \"{svc}\"", 15_000);
                    if (qc != 0) continue;
                    SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("sc.exe"), $"stop \"{svc}\"", 30_000);
                    Infrastructure.ServiceStatus.WaitStopped(svc, TimeSpan.FromSeconds(5));
                }
            });
        }

        // ---------------- 4. Dispositivos
        L("");
        L("[4/8] Removendo os dispositivos (a tela passa para o vídeo básico da Microsoft)");
        foreach (var (id, name) in devs)
            Step($"remover {name}", () =>
            {
                if (!IsValidPnpId(id))
                {
                    L($"  ✗ {name}: ID de dispositivo inválido recusado.");
                    return;
                }
                var (code, output) = SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("pnputil.exe"), $"/remove-device \"{id}\"", 60_000);
                if (code is 0 or 3010) { removed++; L($"  ✓ {name}"); }
                else L($"  ✗ {name}: código {code}. {Short(output)}");
                D($"pnputil /remove-device \"{id}\" → {code}: {Short(output)}");
            });
        if (devs.Count == 0) L("  – Nenhum dispositivo conectado");

        // ---------------- 5. Pacotes
        L("");
        L("[5/8] Apagando os pacotes do Driver Store");
        foreach (var p in pkgs)
            Step($"apagar {p.Oem}", () =>
            {
                if (!IsValidOemInf(p.Oem))
                {
                    L($"  ✗ Pacote ignorado (nome inválido): {p.Oem}");
                    return;
                }
                var (code, output) = SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("pnputil.exe"), $"/delete-driver {p.Oem} /uninstall /force", 120_000);
                if (code is 0 or 3010) { removed++; L($"  ✓ {p.Oem} ({p.Original}, {p.Class}){(code == 3010 ? " · termina de sair ao reiniciar" : "")}"); }
                else L($"  ✗ {p.Oem} ({p.Original}): código {code}. {Short(output)}");
                D($"pnputil /delete-driver {p.Oem} /uninstall /force → {code}: {Short(output)}");
            });

        // ---------------- 6. Serviços, processos e pastas do painel
        L("");
        L("[6/8] Serviços, programas e pastas do painel");
        if (o.Leftovers)
            Step("serviços e pastas", () =>
            {
                ClosePanelProcesses();
                foreach (var svc in Services(v))
                {
                    var (qc, _) = SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("sc.exe"), $"query \"{svc}\"", 15_000);
                    if (qc != 0) { D($"serviço {svc}: não existe"); continue; }
                    SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("sc.exe"), $"stop \"{svc}\"", 30_000);
                    if (!Infrastructure.ServiceStatus.WaitStopped(svc, TimeSpan.FromSeconds(5))) D($"serviço {svc}: ainda parando depois de 5 s");
                    var (dc, dout) = SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("sc.exe"), $"delete \"{svc}\"", 30_000);
                    if (dc == 0) { removed++; L($"  ✓ Serviço removido: {svc}"); } else L($"  ✗ Serviço {svc}: código {dc}. {Short(dout)}");
                }
                // O Windows religa o serviço cujo processo foi fechado (NVDisplay.Container, por exemplo): agora que ele saiu, fecha o que voltou.
                ClosePanelProcesses();
                var trusted = TrustedRoots();
                foreach (var dir in Folders(v))
                {
                    if (!Directory.Exists(dir)) { D($"pasta {dir}: não existe"); continue; }
                    if (HasReparseAncestor(dir, trusted)) { L($"  – Pasta ignorada (o caminho passa por um atalho de pasta): {dir}"); continue; }
                    if (v == VideoVendor.Nvidia && IsNvidiaRootWithToolkits(dir))
                    {
                        foreach (var sub in Directory.EnumerateDirectories(dir))
                        {
                            string subName = Path.GetFileName(sub);
                            if (IsPreservedNvidiaSubdir(subName))
                            {
                                L($"  – Pasta preservada (SDK/Broadcast/PhysX): {sub}");
                                continue;
                            }
                            if (HasReparseAncestor(sub, trusted)) continue;
                            var (sf, sb, sl) = DeleteTree(sub, f => D($"apagado: {f}"), f => D($"em uso, ficou: {f}"));
                            removed++;
                            L($"  ✓ Pasta NVIDIA limpa: {sub} ({sf} arquivos, {sb / 1048576.0:N0} MB{(sl > 0 ? $", {sl} em uso" : "")})");
                        }
                        continue;
                    }
                    var (files, bytes, left) = DeleteTree(dir, f => D($"apagado: {f}"), f => D($"em uso, ficou: {f}"));
                    removed++;
                    L(left == 0 ? $"  ✓ Pasta apagada: {dir} ({files} arquivos, {bytes / 1048576.0:N0} MB)"
                                : $"  – Pasta limpa em parte: {dir} ({files} apagados, {left} em uso, {bytes / 1048576.0:N0} MB)");
                }
            });
        else L("  – Não alterado");

        // ---------------- 7. Painel da Store e monitores
        L("");
        L("[7/8] Painel da Microsoft Store e monitores");
        if (o.StoreApps)
            Step("painel da Microsoft Store", () =>
            {
                foreach (var app in StoreApps(v))
                {
                    string found = SecurityAudit.Ps($"Get-AppxPackage -AllUsers -Name '*{app}*' | ForEach-Object {{ $_.PackageFullName }}", 60_000, returnOutput: true).Trim();
                    if (found.Length == 0) { D($"app da Store {app}: não instalado"); continue; }
                    string r = SecurityAudit.Ps($"Get-AppxPackage -AllUsers -Name '*{app}*' | Remove-AppxPackage -AllUsers -ErrorAction Stop", 120_000);
                    foreach (var full in found.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        L(r.Length == 0 ? $"  ✓ App removido: {full}" : $"  ✗ App {full}: {r}");
                    if (r.Length == 0) removed++;
                }
            });
        if (o.Monitors && !IsAudio(v))
            Step("monitores", () =>
            {
                string raw = SecurityAudit.Ps("Get-PnpDevice -Class Monitor -ErrorAction SilentlyContinue | ForEach-Object { $_.InstanceId + '|' + $_.FriendlyName + '|' + $_.Status }",
                                              60_000, returnOutput: true);
                var parsed = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                                .Select(line => line.Split('|'))
                                .Select(parts => (Id: parts[0], Name: parts.Length > 1 ? parts[1] : parts[0], Ok: parts.Length > 2 && parts[2] == "OK"))
                                .ToList();
                // Em notebook com 1 tela interna ativa, evita remover o painel eDP ativo para não correr risco de tela preta.
                bool hasBattery = GetSystemPowerStatus(out var sps) && (sps.BatteryFlag & 128) == 0 && sps.BatteryFlag != 255;
                bool keepSingleActive = hasBattery && parsed.Count(m => m.Ok) == 1;
                foreach (var (id, name, ok) in parsed)
                {
                    if (keepSingleActive && ok) { L($"  – Monitor interno preservado: {name}"); continue; }
                    if (!IsValidPnpId(id)) { L($"  ✗ Monitor {name}: ID inválido recusado."); continue; }
                    string state = ok ? "conectado" : "antigo";
                    var (code, _) = SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("pnputil.exe"), $"/remove-device \"{id}\"", 30_000);
                    L(code is 0 or 3010 ? $"  ✓ Monitor ({state}): {name}" : $"  ✗ Monitor {name}: código {code}");
                }
            });
        if (!o.StoreApps && !o.Monitors) L("  – Não alterado");

        // ---------------- 8. Cache de shaders
        L("");
        L("[8/8] Cache de shaders");
        if (o.ShaderCache && !IsAudio(v))
            Step("cache de shaders", () =>
            {
                var trusted = TrustedRoots();
                foreach (var dir in ShaderCache.Folders())
                {
                    if (HasReparseAncestor(dir, trusted)) { L($"  – Pasta ignorada (o caminho passa por um atalho de pasta): {dir}"); continue; }
                    var (files, bytes, left) = DeleteTree(dir, f => D($"apagado: {f}"), f => D($"em uso, ficou: {f}"), keepRoot: true);
                    L($"  ✓ {dir}: {files} arquivos, {bytes / 1048576.0:N0} MB{(left > 0 ? $" ({left} em uso ficaram)" : "")}");
                }
            });
        else L(IsAudio(v) ? "  – Não se aplica a áudio" : "  – Não alterado");

        L("");
        L(removed > 0 ? $"Concluído em {clock.Elapsed.TotalSeconds:N0} s: {removed} item(ns) removido(s). Instale o driver novo depois de reiniciar."
                      : $"Concluído em {clock.Elapsed.TotalSeconds:N0} s, mas nenhum dispositivo ou pacote foi removido. Veja as mensagens acima.");
        L($"Registro completo (com cada arquivo apagado): {LogPath}");
        Flush();
        st.Save();
        return removed;
    }

    private static bool IsValidOemInf(string? oem) =>
        !string.IsNullOrEmpty(oem) && System.Text.RegularExpressions.Regex.IsMatch(oem, @"^oem\d+\.inf\z", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private static bool IsValidPnpId(string? id) =>
        !string.IsNullOrEmpty(id) && id.Length <= 260 && System.Text.RegularExpressions.Regex.IsMatch(id, @"^[A-Za-z0-9\\&_\-\{\}\.]+\z");

    private static string Yes(bool b) => b ? "sim" : "não";

    private static string Short(string s)
    {
        s = string.Join(" ", s.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).TakeLast(2));
        return s.Length > 160 ? s[..160] + "…" : s;
    }

    private static string[] Services(VideoVendor v) => Members(v).Length > 1 ? Members(v).SelectMany(Services).Distinct().ToArray() : v switch
    {
        VideoVendor.Realtek => new[] { "RtkAudioUniversalService", "RtkAudioService" },
        VideoVendor.Creative => new[] { "CTAudSvcService" },
        VideoVendor.Nvidia => new[] { "NVDisplay.ContainerLocalSystem", "NvContainerLocalSystem", "NvContainerNetworkService", "NvTelemetryContainer", "nvagent" },
        VideoVendor.Amd => new[] { "AMD External Events Utility", "AMD Crash Defender Service", "amdfendr", "amdfendrmgr", "AUEPLauncher", "AMD Log Utility" },
        _ => new[] { "igccservice", "cplspcon", "IntelGraphicsSoftwareService" },
    };

    private static string[] StoreApps(VideoVendor v) => Members(v).Length > 1 ? Members(v).SelectMany(StoreApps).Distinct().ToArray() : v switch
    {
        VideoVendor.Realtek => new[] { "RealtekAudioControl", "RealtekSemiconductorCorp.RealtekAudioControl" },
        VideoVendor.Creative => new[] { "CreativeTechnologyLtd" },
        VideoVendor.Nvidia => new[] { "NVIDIAControlPanel" },
        VideoVendor.Amd => new[] { "AMDRadeonSoftware", "AdvancedMicroDevicesInc-RSXCM", "AdvancedMicroDevicesInc-2.AMDLink" },
        _ => new[] { "IntelGraphicsCommandCenter", "IntelGraphicsExperience", "IntelGraphicsControlPanel", "IntelArcSoftware" },
    };

    private static string[] Processes(VideoVendor v) => Members(v).Length > 1 ? Members(v).SelectMany(Processes).Distinct().ToArray() : v switch
    {
        VideoVendor.Realtek => new[] { "RtkAudUService64", "RAVBg64", "RAVCpl64", "RtkNGUI64" },
        VideoVendor.Creative => new[] { "CTAudSvc", "SBCommand" },
        VideoVendor.Nvidia => new[] { "NVIDIA app", "NVIDIA Share", "nvcontainer", "NVDisplay.Container", "nvsphelper64", "NVIDIA Overlay" },
        VideoVendor.Amd => new[] { "RadeonSoftware", "AMDRSServ", "AMDRSSrcExt", "amdow", "atieclxx", "cncmd" },
        _ => new[] { "IntelGraphicsSoftware", "igfxEM", "IGCC" },
    };

    internal static bool IsPreservedNvidiaSubdir(string folderName) =>
        folderName.Contains("CUDA", StringComparison.OrdinalIgnoreCase)
        || folderName.Contains("Broadcast", StringComparison.OrdinalIgnoreCase)
        || folderName.Contains("PhysX", StringComparison.OrdinalIgnoreCase)
        || folderName.Contains("Nsight", StringComparison.OrdinalIgnoreCase)
        || folderName.Contains("RTX Voice", StringComparison.OrdinalIgnoreCase);

    private static bool IsNvidiaRootWithToolkits(string dir) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(dir)).Equals("NVIDIA Corporation", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> Folders(VideoVendor v)
    {
        if (Members(v).Length > 1) return Members(v).SelectMany(Folders).Distinct();
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roam = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string sys = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        return v switch
        {
            VideoVendor.Realtek => new[] { Path.Combine(pf, @"Realtek\Audio"), Path.Combine(pf86, @"Realtek\Audio") },
            VideoVendor.Creative => new[] { Path.Combine(pf86, "Creative"), Path.Combine(pf, "Creative") },
            VideoVendor.Nvidia => new[]
            {
                Path.Combine(pf, "NVIDIA Corporation"), Path.Combine(pf86, "NVIDIA Corporation"), Path.Combine(pd, "NVIDIA Corporation"),
                Path.Combine(pd, "NVIDIA"), Path.Combine(local, "NVIDIA"), Path.Combine(local, "NVIDIA Corporation"), Path.Combine(roam, "NVIDIA"),
                Path.Combine(sys, "NVIDIA"),
            },
            // Só as pastas do Adrenalin e do instalador: AMD Chipset e Ryzen Master ficam.
            VideoVendor.Amd => new[] { Path.Combine(sys, "AMD"), Path.Combine(pf, @"AMD\CNext"), Path.Combine(local, @"AMD\CN"), Path.Combine(local, @"AMD\DxCache") },
            _ => new[] { Path.Combine(local, @"Intel\IntelGraphicsSoftware") },
        };
    }

    /// <summary>
    /// Apaga a pasta arquivo por arquivo (para registrar cada um). Devolve (apagados, bytes, em uso).
    /// Boa parte destas pastas fica no perfil do usuário, onde um programa sem privilégio pode criar um atalho de pasta
    /// (junction) apontando para o que quiser. O tHg roda como administrador: seguir o atalho apagaria o alvo. Por isso um
    /// ponto de reparse nunca é atravessado, só removido (ele mesmo, não o que está do outro lado).
    /// </summary>
    internal static (int Files, long Bytes, int Left) DeleteTree(string dir, Action<string> deleted, Action<string> inUse, bool keepRoot = false)
    {
        // Pelo handle, nunca pelo caminho: conferir e depois apagar deixaria uma janela para trocar a subpasta por um atalho.
        var r = Infrastructure.SafeDelete.Tree(dir, deleted, inUse, keepRoot);
        return (r.Files, r.Bytes, r.Left);
    }

    /// <summary>A própria pasta, ou algo no caminho até ela, é um ponto de reparse.</summary>
    internal static bool PassesThroughReparse(string dir) =>
        new DirectoryInfo(dir).Attributes.HasFlag(FileAttributes.ReparsePoint) || HasReparseAncestor(dir, TrustedRoots());

    /// <summary>Pastas-base do Windows e do perfil: a partir delas para cima, um atalho é escolha do administrador (perfil movido de disco, por exemplo).</summary>
    private static List<string> TrustedRoots()
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), local,
            Path.GetDirectoryName(local) ?? local, // %LocalAppData%\.. (AppData): base de LocalLow
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\",
        };
    }

    /// <summary>
    /// Alguma pasta entre dir e a pasta-base mais próxima é um ponto de reparse? Com %LocalAppData%\NVIDIA virando atalho, a
    /// pasta %LocalAppData%\NVIDIA\DXCache parece normal, mas fica em outro lugar: o DeleteTree não teria como perceber.
    /// </summary>
    internal static bool HasReparseAncestor(string dir, IEnumerable<string> trustedRoots)
    {
        var roots = new HashSet<string>(trustedRoots.Select(Path.TrimEndingDirectorySeparator), StringComparer.OrdinalIgnoreCase);
        for (var d = new DirectoryInfo(dir).Parent; d != null; d = d.Parent)
        {
            if (roots.Contains(Path.TrimEndingDirectorySeparator(d.FullName))) return false;
            if (d.Exists && d.Attributes.HasFlag(FileAttributes.ReparsePoint)) return true;
        }
        return false;
    }

    // ================================================================== processo separado

    public static string JobPath => Path.Combine(AppSettings.Folder, "ddu-job.json");
    private static readonly JsonSerializerOptions JobJsonOptions = Infrastructure.ThgJson.Options();

    internal static void SaveJob(string path, DduJob job, Infrastructure.CryptoVault? vault = null) =>
        (vault ?? Infrastructure.CryptoVault.Default).WriteJsonAtomic(path, job, Infrastructure.VaultPurpose.Guardian, JobJsonOptions, keepBackup: false);

    internal static DduJob? LoadJob(string path, Infrastructure.CryptoVault? vault = null)
    {
        try
        {
            var read = (vault ?? Infrastructure.CryptoVault.Default).ReadJsonCompat<DduJob>(path, Infrastructure.VaultPurpose.Guardian, JobJsonOptions, allowLegacyPlaintext: false);
            if (read.Tampered)
            {
                Infrastructure.AppLog.Error("seguranca", $"Adulteração detectada ao ler {Path.GetFileName(path)}: {read.Error}");
                return null;
            }
            return read.Value;
        }
        catch { return null; }
    }

    /// <summary>
    /// Inicia a limpeza num processo separado (o próprio tHg com --ddu-worker, sem janela). Quando a placa de vídeo é
    /// removida, o Windows troca o driver da tela e uma janela aberta pode fechar; o processo separado continua até o fim.
    /// Com finish = true, ele mesmo reinicia/desliga no fim se algo foi removido.
    /// </summary>
    public static System.Diagnostics.Process StartWorker(VideoVendor v, DduOptions o, bool finish)
    {
        Directory.CreateDirectory(AppSettings.Folder);
        SaveJob(JobPath, new DduJob(v, o));
        return System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!, finish ? "--ddu-worker --finish" : "--ddu-worker")
        {
            UseShellExecute = false, CreateNoWindow = true,
        })!;
    }

    /// <summary>Entrada do processo separado. Código de saída = itens removidos (0 = nada, até 250),
    /// <see cref="ExitAborted"/> ou <see cref="ExitError"/>.</summary>
    public static int WorkerMain(bool finish)
    {
        var st = AppSettings.Load();
        DduJob? job = LoadJob(JobPath);
        if (job == null)
        {
            if (InSafeMode) SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("bcdedit.exe"), "/deletevalue {current} safeboot", 30_000);
            return 0;
        }
        int removed = 0;
        bool error = false;
        try
        {
            // Em Task.Run, fora da thread da janela: um .GetResult() de algo assíncrono trava para sempre.
            removed = Task.Run(() => Run(job.Vendor, job.Options, st, _ => { })).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            error = true;
            try { File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  Erro: {ex.Message}\r\n"); } catch { }
        }
        finally
        {
            try { File.Delete(JobPath); } catch { }
            // Garante saída do Modo de Segurança mesmo em erro/nenhuma remoção quando finish == true ou InSafeMode.
            if (finish && removed > 0)
                Task.Run(() => Finish(job.Options, st, m => { try { File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {m}\r\n"); } catch { } })).Wait();
            else if (InSafeMode)
                SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("bcdedit.exe"), "/deletevalue {current} safeboot", 30_000);
        }
        return error ? ExitError : removed == Aborted ? ExitAborted : Math.Min(removed, 250);
    }

    /// <summary>Linhas novas do registro desde a posição informada (para a janela acompanhar o processo separado).</summary>
    public static (List<string> Lines, long Pos) ReadLogFrom(long pos)
    {
        var lines = new List<string>();
        try
        {
            using var fs = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length < pos) pos = 0;
            fs.Seek(pos, SeekOrigin.Begin);
            using var r = new StreamReader(fs);
            string all = r.ReadToEnd();
            int cut = all.LastIndexOf('\n');
            if (cut < 0) return (lines, pos);
            foreach (var l in all[..cut].Split('\n'))
            {
                string t = l.TrimEnd('\r');
                if (t.Length > 21 && !t[21..].StartsWith("    ")) lines.Add(t[21..]); // sem data e sem os detalhes por arquivo
            }
            pos += System.Text.Encoding.UTF8.GetByteCount(all[..(cut + 1)]);
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("dducleaner", swallowed); }
        return (lines, pos);
    }

    /// <summary>Há uma limpeza rodando agora em outro processo (o app foi reaberto no meio dela)?</summary>
    public static System.Diagnostics.Process? RunningWorker()
    {
        if (!File.Exists(JobPath)) return null;
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        System.Diagnostics.Process? other = null;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName(me.ProcessName))
        {
            if (other == null && p.Id != me.Id && SafeStart(p) > DateTime.Now.AddHours(-1)) other = p; // devolvido: quem chama descarta
            else p.Dispose();
        }
        if (other == null) { try { File.Delete(JobPath); } catch { } } // sobrou de uma limpeza que já acabou
        return other;
    }

    private static DateTime SafeStart(System.Diagnostics.Process p) { try { return p.StartTime; } catch { return DateTime.MinValue; } }

    public static long LogLength() { try { return new FileInfo(LogPath).Length; } catch { return 0; } }

    // ================================================================== Windows Update

    private const string WuPolicy = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";
    private const string DriverSearch = @"SOFTWARE\Microsoft\Windows\CurrentVersion\DriverSearching";

    public static bool WindowsUpdateBlocked(AppSettings st) => st.TweakBackup.ContainsKey("ddu.wu.policy");

    private static void BlockWindowsUpdate(AppSettings st)
    {
        Backup(st, "ddu.wu.policy", WuPolicy, "ExcludeWUDriversInQualityUpdate");
        Backup(st, "ddu.wu.search", DriverSearch, "SearchOrderConfig");
        using (var k = Registry.LocalMachine.CreateSubKey(WuPolicy)) k.SetValue("ExcludeWUDriversInQualityUpdate", 1, RegistryValueKind.DWord);
        using (var k = Registry.LocalMachine.CreateSubKey(DriverSearch)) k.SetValue("SearchOrderConfig", 0, RegistryValueKind.DWord);
        st.Save();
    }

    /// <summary>Volta o Windows Update a instalar drivers como antes.</summary>
    public static void UnblockWindowsUpdate(AppSettings st)
    {
        Restore(st, "ddu.wu.policy", WuPolicy, "ExcludeWUDriversInQualityUpdate");
        Restore(st, "ddu.wu.search", DriverSearch, "SearchOrderConfig");
        st.Save();
    }

    private static void Backup(AppSettings st, string key, string path, string name)
    {
        if (st.TweakBackup.ContainsKey(key)) return;
        using var k = Registry.LocalMachine.OpenSubKey(path);
        st.TweakBackup[key] = k?.GetValue(name) is int i ? i.ToString() : "<ausente>";
    }

    private static void Restore(AppSettings st, string key, string path, string name)
    {
        if (st.TweakBackup.GetValueOrDefault(key) is not string prev) return;
        using var k = Registry.LocalMachine.CreateSubKey(path);
        if (prev == "<ausente>") k.DeleteValue(name, false);
        else if (int.TryParse(prev, out int val)) k.SetValue(name, val, RegistryValueKind.DWord);
        st.TweakBackup.Remove(key);
    }

    // ================================================================== Modo de Segurança

    public sealed record SafeModeReadiness(bool BitLockerActive, string? BitLockerDrive, string? WarningMessage);

    private const string RecoveryTaskName = "tHgSafeExitRecovery";

    /// <summary>Detecta indícios de Windows Hello PIN ativo (o PIN falha no Modo de Segurança sem rede).</summary>
    public static bool HasWindowsHelloPin()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI\NgcPin\Credentials");
            if (k != null && k.SubKeyCount > 0) return true;
            string ngcDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                @"ServiceProfiles\LocalService\AppData\Local\Microsoft\Ngc");
            return Directory.Exists(ngcDir) && Directory.EnumerateDirectories(ngcDir).Any();
        }
        catch { return true; }
    }

    /// <summary>
    /// Verifica riscos antes de agendar boot no Modo de Segurança: BitLocker ativo (exigiria chave de recuperação de 48 dígitos
    /// após o bcdedit safeboot) e uso de PIN do Windows Hello em vez de senha.
    /// </summary>
    public static SafeModeReadiness CheckSafeModeReadiness()
    {
        string sysDrive = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
        if (!System.Text.RegularExpressions.Regex.IsMatch(sysDrive, @"^[A-Za-z]:$")) sysDrive = "C:";
        bool blActive = false;
        try
        {
            var scope = new System.Management.ManagementScope(@"\\.\root\CIMV2\Security\MicrosoftVolumeEncryption");
            using var s = new System.Management.ManagementObjectSearcher(scope,
                new System.Management.ObjectQuery($"SELECT ProtectionStatus FROM Win32_EncryptableVolume WHERE DriveLetter='{sysDrive}'"));
            using var res = s.Get();
            foreach (System.Management.ManagementObject mo in res)
                using (mo)
                    if (Convert.ToInt32(mo["ProtectionStatus"] ?? 0) == 1)
                        blActive = true;
        }
        catch (Exception ex) { Infrastructure.AppLog.Warn("ddu", $"Estado do BitLocker não lido: {ex.Message}"); }

        bool hasPin = HasWindowsHelloPin();
        string pinNote = hasPin
            ? "Detectamos PIN do Windows Hello ativo: ele NÃO funciona no Modo de Segurança — confirme que sabe a senha da conta Microsoft ou local."
            : "Lembrete: o PIN do Windows Hello não funciona no Modo de Segurança; tenha a senha da conta em mãos.";
        string msg = blActive
            ? $"O BitLocker está ativo na unidade {sysDrive}. Entrar no Modo de Segurança com o BitLocker ligado pode exigir a chave de recuperação de 48 dígitos na inicialização.\n\n{pinNote}"
            : pinNote;
        return new SafeModeReadiness(blActive, blActive ? sysDrive : null, msg);
    }

    public static bool SuspendBitLockerOneReboot(string drive)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(drive, @"^[A-Za-z]:$")) return false;
        // A ida para o Modo de Segurança conta como 1 reboot e a volta ao Windows normal como 2: 2 garante que o Windows não peça chave na volta.
        var (code, _) = SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("manage-bde.exe"), $"-protectors -disable {drive} -RebootCount 2", 15_000);
        return code == 0;
    }

    private const string RunOnce = @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce";

    /// <summary>
    /// Agenda a limpeza no Modo de Segurança e reinicia. Além do RunOnce, cria tarefa agendada SYSTEM ONSTART de emergência
    /// que remove o safeboot caso o boot/login falhe.
    /// </summary>
    public static string ScheduleSafeMode(VideoVendor v, DduOptions o, AppSettings st)
    {
        st.DduPending = JsonSerializer.Serialize(new DduJob(v, o));
        st.Save();
        var (code, output) = SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("bcdedit.exe"), "/set {current} safeboot minimal", 30_000);
        if (code != 0) { st.DduPending = null; st.Save(); return $"O Windows não aceitou iniciar no Modo de Segurança: {output.Trim()}"; }
        // Tarefa SYSTEM ONSTART de recuperação: garante remoção do safeboot mesmo sem login de usuário.
        SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("schtasks.exe"),
            $"/Create /F /SC ONSTART /RU SYSTEM /RL HIGHEST /TN \"{RecoveryTaskName}\" /TR \"\\\"{Environment.SystemDirectory}\\bcdedit.exe\\\" /deletevalue {{current}} safeboot\"",
            15_000);
        using (var k = Registry.LocalMachine.CreateSubKey(RunOnce))
        {
            k.SetValue("*tHgSafeExit", $"\"{Environment.SystemDirectory}\\bcdedit.exe\" /deletevalue {{current}} safeboot");
            k.SetValue("*tHgDDU", $"\"{Environment.ProcessPath}\" --ddu");
        }
        SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("shutdown.exe"), "/r /t 5 /c \"tHg Optimization: reiniciando no Modo de Segurança para limpar o driver de vídeo\"", 15_000);
        return "";
    }

    public static DduJob? Pending(AppSettings st)
    {
        if (string.IsNullOrEmpty(st.DduPending)) return null;
        try { return JsonSerializer.Deserialize<DduJob>(st.DduPending); } catch { return null; }
    }

    /// <summary>
    /// Fim da limpeza: agenda o instalador do driver novo para o próximo login (ou abre já, sem reiniciar) e
    /// reinicia, desliga ou não faz nada. No Modo de Segurança, sempre tira o PC dele antes.
    /// </summary>
    public static void Finish(DduOptions o, AppSettings st, Action<string>? log = null)
    {
        bool safe = InSafeMode;
        st.DduPending = null; st.Save();
        if (safe) SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("bcdedit.exe"), "/deletevalue {current} safeboot", 30_000);
        SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("schtasks.exe"), $"/Delete /F /TN \"{RecoveryTaskName}\"", 10_000);

        bool installer = o.InstallerPath is string path && File.Exists(path);
        // Só abre (ou agenda) o instalador guardado se ele ainda for o mesmo arquivo baixado e assinado pelo fabricante.
        if (installer && (st.PendingDriver?.Path is not string pending
                          || !string.Equals(Path.GetFullPath(pending), Path.GetFullPath(o.InstallerPath!), StringComparison.OrdinalIgnoreCase)))
        {
            log?.Invoke("O instalador indicado não é o que o tHg baixou e conferiu, e não será aberto. Baixe de novo pelo tHg.");
            installer = false;
        }
        var finish = safe && o.Finish == DduFinish.None ? DduFinish.Restart : o.Finish; // do Modo de Segurança sempre sai
        if (installer && finish == DduFinish.None)
        {
            log?.Invoke("Abrindo o instalador do driver novo…");
            // Confere e abre com o arquivo travado: o que executa é o que foi conferido.
            if (DriverInstallers.Launch(st) is { Length: > 0 } notOpened)
                log?.Invoke("O instalador do driver novo não foi aberto: " + notOpened);
        }
        else if (installer && DriverInstallers.Verify(st) is { Length: > 0 } bad)
        {
            log?.Invoke("O instalador do driver novo não passou na conferência de assinatura/SHA-256 e não será aberto: " + bad);
        }
        else if (installer)
        {
            using var k = Registry.LocalMachine.CreateSubKey(RunOnce);
            k.SetValue("tHgDriverInstall", $"\"{o.InstallerPath}\"");
            if (st.PendingDriver != null) { st.PendingDriver.Launched = true; st.Save(); }
            log?.Invoke("O instalador do driver novo abre sozinho depois que você entrar no Windows.");
        }

        if (finish == DduFinish.Restart)
            SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("shutdown.exe"), "/r /t 10 /c \"tHg Optimization: limpeza concluída, reiniciando\"", 15_000);
        else if (finish == DduFinish.Shutdown)
            SecurityAudit.Run(Infrastructure.ProcessRunner.SystemTool("shutdown.exe"), "/s /t 10 /c \"tHg Optimization: limpeza concluída, desligando para a troca da placa\"", 15_000);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS { public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag; public int BatteryLifeTime, BatteryFullLifeTime; }
    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS status);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
}
