using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ThgOptimization.Infrastructure;

namespace ThgOptimization.Core.Security;

public enum GuardianRiskLevel
{
    Clean,
    Attention,
    Alert,
}

public enum GuardianActionKind
{
    None,
    ScanWithDefender,
    BlockOutbound,
    OpenWindowsSecurity,
    DisableUserProxy,
}

public sealed record GuardianFinding(
    string Id,
    string NistFunction,
    GuardianRiskLevel Level,
    string Title,
    string PlainExplanation,
    string RecommendedAction,
    string TechnicalDetail,
    GuardianActionKind Action = GuardianActionKind.None,
    string? FilePath = null,
    int? ProcessId = null,
    string? ActionTarget = null);

public sealed record GuardianReport(
    DateTime ScannedAt,
    GuardianRiskLevel OverallLevel,
    int RiskScore,
    string Headline,
    string Summary,
    IReadOnlyList<GuardianFinding> Findings,
    int ActiveExternalConnections,
    int AuditedProcesses);

/// <summary>
/// Guardião de Ameaças local alinhado ao NIST CSF 2.0 (Identificar · Proteger · Detectar · Responder · Recuperar).
/// Roda sob demanda (0 MB em repouso), sem driver de kernel e 100% em linguagem amigável para usuários comuns.
/// </summary>
public static class NistThreatGuardian
{
    private static readonly string[] CriticalHostsDomains =
    {
        "microsoft.com", "windowsupdate.com", "update.microsoft.com", "defender", "kaspersky",
        "malwarebytes", "bitdefender", "avast", "avg.com", "eset", "steampowered.com",
        "steamcommunity.com", "discordapp.com", "discord.com", "riotgames.com", "epicgames.com",
        "github.com", "virustotal.com",
    };

    private static readonly HashSet<string> LolBins = new(StringComparer.OrdinalIgnoreCase)
    {
        "powershell.exe", "pwsh.exe", "mshta.exe", "certutil.exe",
        "rundll32.exe", "regsvr32.exe", "wscript.exe", "cscript.exe", "bitsadmin.exe",
    };

    public static Task<GuardianReport> ScanAsync(CancellationToken ct = default) =>
        Task.Run(() => Scan(ct), ct);

    public static GuardianReport Scan(CancellationToken ct = default)
    {
        var findings = new List<GuardianFinding>();
        int procsCount = 0;
        int extConnCount = 0;

        try
        {
            CheckDefenderExclusions(findings);
            ct.ThrowIfCancellationRequested();

            CheckDefenderTamperAndByovd(findings);
            ct.ThrowIfCancellationRequested();

            CheckHostsAndProxyAndIfeo(findings);
            ct.ThrowIfCancellationRequested();

            CheckRunPersistence(findings);
            ct.ThrowIfCancellationRequested();

            (procsCount, extConnCount) = CheckProcessesAndConnections(findings, ct);
            ct.ThrowIfCancellationRequested();

            CheckRecentSecurityEvents(findings);
            ct.ThrowIfCancellationRequested();

            CheckSelfIntegrity(findings);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppLog.Warn("guardian", ex);
        }

        int score = ComputeRiskScore(findings);
        var level = findings.Any(f => f.Level == GuardianRiskLevel.Alert) ? GuardianRiskLevel.Alert
                  : findings.Any(f => f.Level == GuardianRiskLevel.Attention) ? GuardianRiskLevel.Attention
                  : GuardianRiskLevel.Clean;

        string headline = level switch
        {
            GuardianRiskLevel.Clean => "Nenhum sinal de invasor ou adulteração encontrado",
            GuardianRiskLevel.Attention => "Encontramos pontos que merecem atenção",
            _ => "Comportamento suspeito detectado no sistema",
        };

        string summary = level switch
        {
            GuardianRiskLevel.Clean => $"Verificamos {procsCount} processos, {extConnCount} conexões externas ativas, exclusões do antivírus, arquivo hosts, persistência e integridade do tHg.",
            GuardianRiskLevel.Attention => $"{findings.Count} ponto(s) de atenção identificado(s). Revise cada item abaixo e clique na ação recomendada.",
            _ => $"{findings.Count} alerta(s) encontrado(s). Você pode bloquear a saída na rede ou verificar o arquivo no antivírus com 1 clique.",
        };

        var ordered = findings
            .OrderByDescending(f => f.Level)
            .ThenBy(f => f.NistFunction, StringComparer.Ordinal)
            .ToList();

        return new GuardianReport(DateTime.Now, level, score, headline, summary, ordered, extConnCount, procsCount);
    }

    internal static int ComputeRiskScore(IEnumerable<GuardianFinding> findings)
    {
        int total = 0;
        foreach (var f in findings)
            total += f.Level == GuardianRiskLevel.Alert ? 35 : f.Level == GuardianRiskLevel.Attention ? 15 : 0;
        return Math.Clamp(total, 0, 100);
    }

    // ================================================================== 1. Exclusões perigosas do Defender

    private static void CheckDefenderExclusions(List<GuardianFinding> findings)
    {
        var dangerous = new List<string>();
        void ScanKey(string subKey, string kind)
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\Microsoft\Windows Defender\Exclusions\{subKey}");
                if (k == null) return;
                foreach (var valName in k.GetValueNames())
                {
                    if (IsDangerousDefenderExclusion(valName))
                        dangerous.Add($"{kind}: {valName}");
                }
            }
            catch { }
        }

        ScanKey("Paths", "Pasta");
        ScanKey("Extensions", "Extensão");
        ScanKey("Processes", "Processo");

        if (dangerous.Count == 0) return;
        findings.Add(new GuardianFinding(
            "nist.defender.exclusions",
            "Proteger (PR.PS)",
            GuardianRiskLevel.Alert,
            "Exclusões amplas no Microsoft Defender",
            "Programas maliciosos costumam adicionar pastas inteiras (como C:\\, Temp ou AppData) ou extensões (.exe/.dll) na lista de exceções do antivírus para rodar escondidos.",
            "Abra a Segurança do Windows → Proteção contra vírus e ameaças → Gerenciar configurações → Exclusões e remova as que você não criou.",
            string.Join(" | ", dangerous.Take(8)),
            GuardianActionKind.OpenWindowsSecurity,
            ActionTarget: "windowsdefender://threatsettings"));
    }

    private static readonly string[] KnownByovdServices =
    {
        "WinRing0", "WinRing0_1_2_0", "RTCore64", "DBUtil_2_3", "iqvw64e", "NalDrv",
    };

    private static void CheckDefenderTamperAndByovd(List<GuardianFinding> findings)
    {
        try
        {
            using var feat = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows Defender\Features");
            if (feat?.GetValue("TamperProtection") is int tp && (tp == 0 || tp == 4))
            {
                findings.Add(new GuardianFinding(
                    "nist.defender.tamper",
                    "Proteger (PR.PS)",
                    GuardianRiskLevel.Attention,
                    "Proteção contra violações do Defender desligada",
                    "Sem a proteção contra violações (Tamper Protection), aplicativos ou scripts locais conseguem desligar o antivírus em silêncio.",
                    "Ative a Proteção contra violações em Segurança do Windows → Proteção contra vírus e ameaças → Gerenciar configurações.",
                    $"HKLM\\...\\Windows Defender\\Features\\TamperProtection={tp}",
                    GuardianActionKind.OpenWindowsSecurity,
                    ActionTarget: "windowsdefender://threatsettings"));
            }
        }
        catch { }

        var foundDrivers = new List<string>();
        foreach (var svc in KnownByovdServices)
        {
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{svc}");
                if (k != null) foundDrivers.Add(svc);
            }
            catch { }
        }
        if (foundDrivers.Count > 0)
        {
            findings.Add(new GuardianFinding(
                "nist.byovd.drivers",
                "Identificar (ID.RA)",
                GuardianRiskLevel.Attention,
                "Driver de hardware vulnerável detectado (risco BYOVD)",
                $"O(s) serviço(s) de driver {string.Join(", ", foundDrivers)} dão acesso direto ao kernel e são explorados por invasores (BYOVD). Utilitários antigos de RGB/OC costumam deixá-los instalados.",
                "Ative o Isolamento de Núcleo (Integridade da Memória) na Segurança do Windows e remova utilitários antigos que dependem de WinRing0.",
                "Serviços registrados em HKLM\\SYSTEM\\CurrentControlSet\\Services: " + string.Join(", ", foundDrivers),
                GuardianActionKind.OpenWindowsSecurity,
                ActionTarget: "windowsdefender://coreisolation"));
        }
    }

    internal static bool IsDangerousDefenderExclusion(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        string v = value.Trim().TrimEnd('\\').ToLowerInvariant();
        if (v is "c:" or "d:" or "c:\\users" or "c:\\programdata" or "c:\\windows" or "*" or "*.*") return true;
        if (v is ".exe" or "exe" or ".dll" or "dll" or ".ps1" or "ps1" or ".bat" or "bat" or ".vbs" or "vbs") return true;
        if (v is "powershell.exe" or "cmd.exe" or "mshta.exe" or "wscript.exe" or "cscript.exe" or "rundll32.exe") return true;
        return v.Contains(@"\temp") || v.Contains(@"\appdata") || v.Contains(@"\users\public") || v.Contains(@"\downloads");
    }

    // ================================================================== 2. Hosts, Proxy e IFEO

    private static void CheckHostsAndProxyAndIfeo(List<GuardianFinding> findings)
    {
        try
        {
            string hostsPath = Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");
            if (File.Exists(hostsPath))
            {
                var hits = AnalyzeHostsLines(File.ReadLines(hostsPath).Take(5000));
                if (hits.Count > 0)
                {
                    findings.Add(new GuardianFinding(
                        "nist.tamper.hosts",
                        "Detectar (DE.CM)",
                        GuardianRiskLevel.Alert,
                        "Arquivo hosts redirecionando sites de segurança ou jogos",
                        "O arquivo hosts do Windows está desviando endereços de antivírus, atualizações do Windows ou plataformas de jogos. Isso pode impedir atualizações de defesa ou roubar logins.",
                        "Revise o arquivo C:\\Windows\\System32\\drivers\\etc\\hosts e remova linhas suspeitas que não foram adicionadas por você.",
                        string.Join(" | ", hits.Take(6)),
                        GuardianActionKind.None,
                        hostsPath));
                }
            }
        }
        catch { }

        try
        {
            using var inet = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            bool proxyOn = inet?.GetValue("ProxyEnable") is int pe && pe == 1;
            string? server = inet?.GetValue("ProxyServer") as string;
            string? pac = inet?.GetValue("AutoConfigURL") as string;
            if ((proxyOn && !string.IsNullOrWhiteSpace(server)) || !string.IsNullOrWhiteSpace(pac))
            {
                findings.Add(new GuardianFinding(
                    "nist.tamper.proxy",
                    "Detectar (DE.CM)",
                    GuardianRiskLevel.Attention,
                    "Proxy de rede configurado no Windows",
                    "O tráfego de internet deste usuário está configurado para passar por um proxy ou script automático (PAC). Se você não usa proxy corporativo ou ferramenta específica, alguém pode estar interceptando conexões.",
                    "Desative o proxy do usuário em 1 clique ou revise em Configurações do Windows → Rede e Internet → Proxy.",
                    $"ProxyEnable={proxyOn}; ProxyServer={server ?? "-"}; AutoConfigURL={pac ?? "-"}",
                    GuardianActionKind.DisableUserProxy));
            }
        }
        catch { }

        try
        {
            const string ifeoRoot = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
            using var k = Registry.LocalMachine.OpenSubKey(ifeoRoot);
            if (k != null)
            {
                var suspicious = new List<string>();
                foreach (var subName in k.GetSubKeyNames())
                {
                    using var sub = k.OpenSubKey(subName);
                    if (sub?.GetValue("Debugger") is string dbg && !string.IsNullOrWhiteSpace(dbg))
                    {
                        // Ignora ferramentas conhecidas de diagnóstico do Windows/VS se houver; destaca qualquer Debugger em executáveis críticos.
                        if (!dbg.Contains("vsjitdebugger.exe", StringComparison.OrdinalIgnoreCase))
                            suspicious.Add($"{subName} -> {dbg}");
                    }
                }
                if (suspicious.Count > 0)
                {
                    findings.Add(new GuardianFinding(
                        "nist.persist.ifeo",
                        "Detectar (DE.CM)",
                        GuardianRiskLevel.Alert,
                        "Interceptação de execução (IFEO Debugger) ativa",
                        "Um programa configurou o Windows para abrir outro arquivo escondido no lugar de aplicativos comuns. Essa é uma técnica clássica de persistência.",
                        "Abra o Editor de Registro em Image File Execution Options ou rode uma verificação completa do antivírus.",
                        string.Join(" | ", suspicious.Take(5))));
                }
            }
        }
        catch { }
    }

    internal static List<string> AnalyzeHostsLines(IEnumerable<string> lines)
    {
        var hits = new List<string>();
        foreach (var raw in lines)
        {
            string line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            int hash = line.IndexOf('#');
            if (hash >= 0) line = line[..hash].Trim();
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            for (int i = 1; i < parts.Length; i++)
            {
                string host = parts[i].ToLowerInvariant();
                if (host is "localhost" or "broadcasthost" or "local") continue;
                if (CriticalHostsDomains.Any(d => host.Contains(d, StringComparison.OrdinalIgnoreCase)))
                    hits.Add($"{parts[0]} -> {host}");
            }
        }
        return hits;
    }

    private static void CheckRunPersistence(List<GuardianFinding> findings)
    {
        var risky = new List<string>();
        void ScanRun(RegistryKey hive, string subPath, string scope)
        {
            try
            {
                using var k = hive.OpenSubKey(subPath);
                if (k == null) return;
                foreach (var name in k.GetValueNames())
                {
                    if (k.GetValue(name) is not string cmd || string.IsNullOrWhiteSpace(cmd)) continue;
                    bool encodedPs = cmd.Contains("powershell", StringComparison.OrdinalIgnoreCase)
                                     && Regex.IsMatch(cmd, @"\s-(?:enc|encodedcommand)\b", RegexOptions.IgnoreCase);
                    string exe = ExtractExePath(cmd);
                    bool inRisk = exe.Length > 0 && IsRiskyExecutionPath(exe);
                    if (!encodedPs && !inRisk) continue;
                    if (!encodedPs && File.Exists(exe) && BinaryTrust.Inspect(exe).State == SignatureState.Valid) continue;
                    risky.Add($"{scope}\\{name}: {cmd}");
                }
            }
            catch { }
        }
        ScanRun(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Run", "HKCU\\Run");
        ScanRun(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\RunOnce", "HKCU\\RunOnce");
        ScanRun(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", "HKLM\\Run");
        ScanRun(Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce", "HKLM\\RunOnce");

        if (risky.Count > 0)
        {
            findings.Add(new GuardianFinding(
                "nist.persist.run",
                "Detectar (DE.CM)",
                GuardianRiskLevel.Attention,
                "Entrada de inicialização automática em local incomum",
                "Há um comando configurado para iniciar com o Windows a partir de uma pasta temporária/pública sem assinatura confiável.",
                "Revise os itens de inicialização em OTIMIZA → Inicialização ou verifique com o antivírus.",
                string.Join(" | ", risky.Take(5)),
                GuardianActionKind.OpenWindowsSecurity,
                ActionTarget: "windowsdefender://threat"));
        }
    }

    private static string ExtractExePath(string command)
    {
        string c = command.Trim();
        if (c.StartsWith('"'))
        {
            int end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : "";
        }
        int exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? c[..(exe + 4)] : c.Split(' ', 2)[0];
    }

    // ================================================================== 3. Processos + Conexões TCP ativas (Vanguard-safe)

    private static (int Procs, int ExternalConns) CheckProcessesAndConnections(List<GuardianFinding> findings, CancellationToken ct)
    {
        var procs = ProcessUtil.Snapshot();
        var tcpByPid = ReadExternalTcpConnections(out int externalCount);
        var sigCache = new Dictionary<string, SignatureState>(StringComparer.OrdinalIgnoreCase);
        var flaggedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var proc in procs)
        {
            ct.ThrowIfCancellationRequested();
            if (!tcpByPid.TryGetValue(proc.Pid, out var remotes) || remotes.Count == 0) continue;

            // Nunca abre handle para anti-cheats ou processos protegidos do sistema.
            string nameWithExt = proc.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? proc.Name : proc.Name + ".exe";
            if (Core.Software.SoftwareKnowledgeDb.IsNeverOpenHandle(proc.Name)) continue;

            string? path = TryImagePathByPid(proc.Pid);
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) continue;

            bool isLolBin = LolBins.Contains(nameWithExt);
            bool inRiskFolder = IsRiskyExecutionPath(path);
            if (!isLolBin && !inRiskFolder) continue;

            if (!sigCache.TryGetValue(path, out var sigState))
            {
                sigState = BinaryTrust.Inspect(path).State;
                sigCache[path] = sigState;
            }

            if (isLolBin)
            {
                bool inSystem = path.StartsWith(Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase);
                findings.Add(new GuardianFinding(
                    $"nist.net.lolbin.{proc.Pid}",
                    "Detectar (DE.AE)",
                    inSystem ? GuardianRiskLevel.Attention : GuardianRiskLevel.Alert,
                    $"Ferramenta de script do sistema ({nameWithExt}) acessando a internet",
                    $"O programa nativo {nameWithExt} está mantendo uma conexão externa ativa agora. Ferramentas administrativas raramente ficam conectadas à internet em PCs comuns.",
                    inSystem
                        ? "Se você não está rodando um script ou instalação conhecida agora, verifique com o Defender ou encerre o processo."
                        : "Se você não reconhece essa execução fora da pasta do Windows, bloqueie a conexão ou verifique o processo.",
                    $"PID={proc.Pid}; Caminho={path}; Destinos={string.Join(", ", remotes.Take(4))}",
                    inSystem ? GuardianActionKind.ScanWithDefender : GuardianActionKind.BlockOutbound,
                    path,
                    proc.Pid));
            }
            else if (sigState is SignatureState.Unsigned or SignatureState.Invalid && flaggedPaths.Add(path))
            {
                string why = sigState == SignatureState.Invalid
                    ? "tem assinatura digital inválida/adulterada"
                    : "não possui assinatura digital de fabricante confiável";
                findings.Add(new GuardianFinding(
                    $"nist.net.unsigned.{proc.Pid}",
                    "Detectar (DE.AE)",
                    GuardianRiskLevel.Alert,
                    $"Programa sem assinatura em pasta temporária conectado à internet ({Path.GetFileName(path)})",
                    $"O arquivo {Path.GetFileName(path)} está rodando de uma pasta de usuário/temporária, {why} e possui conexão externa ativa. Esse é o padrão mais comum de ladrões de conta (infostealers).",
                    "Verifique o arquivo com o Microsoft Defender ou bloqueie a saída dele na internet.",
                    $"PID={proc.Pid}; Assinatura={sigState}; Caminho={path}; Destinos={string.Join(", ", remotes.Take(4))}",
                    GuardianActionKind.ScanWithDefender,
                    path,
                    proc.Pid));
            }
        }

        return (procs.Count, externalCount);
    }

    internal static bool IsRiskyExecutionPath(string path)
    {
        string p = path.ToLowerInvariant();
        return p.Contains(@"\appdata\local\temp\")
            || p.Contains(@"\appdata\roaming\")
            || p.Contains(@"\programdata\")
            || p.Contains(@"\windows\temp\")
            || p.Contains(@"\users\public\")
            || p.Contains(@"\$recycle.bin\")
            || p.Contains(@"\downloads\");
    }

    private static string? TryImagePathByPid(int pid) => pid <= 4 ? null : ProcessUtil.ImagePath(pid);

    // ================================================================== 4. Eventos Críticos Recentes (72h)

    private static void CheckRecentSecurityEvents(List<GuardianFinding> findings)
    {
        DateTime since = DateTime.UtcNow.AddHours(-72);
        string iso = since.ToString("yyyy-MM-ddTHH:mm:ss.000Z");

        // Defender desativado (5001)
        if (CountEvents("Microsoft-Windows-Windows Defender/Operational", $"*[System[(EventID=5001) and TimeCreated[@SystemTime>='{iso}']]]", 5) > 0)
        {
            findings.Add(new GuardianFinding(
                "nist.ev.defenderoff",
                "Detectar (DE.CM)",
                GuardianRiskLevel.Attention,
                "Proteção em tempo real do Defender foi desligada recentemente",
                "Nos últimos 3 dias houve registro de desativação da proteção em tempo real do antivírus.",
                "Confirme no escudo acima se a proteção em tempo real está ligada agora.",
                "Canal Microsoft-Windows-Windows Defender/Operational · EventID 5001 (últimas 72h)",
                GuardianActionKind.OpenWindowsSecurity,
                ActionTarget: "windowsdefender://threat"));
        }

        // Log de auditoria limpo (1102)
        if (CountEvents("Security", $"*[System[(EventID=1102) and TimeCreated[@SystemTime>='{iso}']]]", 5) > 0)
        {
            findings.Add(new GuardianFinding(
                "nist.ev.logcleared",
                "Detectar (DE.AE)",
                GuardianRiskLevel.Alert,
                "Histórico de eventos de segurança do Windows foi apagado",
                "O registro de segurança do Windows foi limpo nos últimos 3 dias. Isso raramente acontece por uso normal e pode indicar tentativa de apagar rastros.",
                "Rode uma verificação completa com seu antivírus e revise acessos remotos ou contas novas.",
                "Canal Security · EventID 1102 (últimas 72h)",
                GuardianActionKind.OpenWindowsSecurity,
                ActionTarget: "windowsdefender://threatsettings"));
        }

        // Rajada de falhas de logon (4625)
        int failedLogins = CountEvents("Security", $"*[System[(EventID=4625) and TimeCreated[@SystemTime>='{iso}']]]", 20);
        if (failedLogins >= 10)
        {
            findings.Add(new GuardianFinding(
                "nist.ev.bruteforce",
                "Detectar (DE.CM)",
                GuardianRiskLevel.Attention,
                $"{failedLogins}+ tentativas de login com senha incorreta nos últimos 3 dias",
                "Muitas falhas seguidas de autenticação podem indicar tentativas automáticas de adivinhar a senha (especialmente se a Área de Trabalho Remota estiver ligada).",
                "Mantenha a Área de Trabalho Remota desligada e use senha forte ou Windows Hello.",
                $"Canal Security · EventID 4625 · {failedLogins} evento(s) em 72h"));
        }
    }

    private static int CountEvents(string channel, string xpath, int max)
    {
        try
        {
            var query = new EventLogQuery(channel, PathType.LogName, xpath) { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            int count = 0;
            while (count < max && reader.ReadEvent() is { } ev)
            {
                ev.Dispose();
                count++;
            }
            return count;
        }
        catch { return 0; }
    }

    // ================================================================== 5. Auto-integridade do tHg ("Olhar para dentro")

    private static void CheckSelfIntegrity(List<GuardianFinding> findings)
    {
        var untrustedMods = new List<string>();
        try
        {
            string appDir = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\') + "\\";
            string winDir = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.Windows)).TrimEnd('\\') + "\\";
            string pfDotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet").TrimEnd('\\') + "\\";
            string secureRoot = Path.GetFullPath(SecureFolder.Root).TrimEnd('\\') + "\\";

            using var me = Process.GetCurrentProcess();
            foreach (ProcessModule m in me.Modules)
            {
                string? fn = m.FileName;
                if (string.IsNullOrEmpty(fn)) continue;
                string full = Path.GetFullPath(fn);
                if (full.StartsWith(appDir, StringComparison.OrdinalIgnoreCase)
                    || full.StartsWith(winDir, StringComparison.OrdinalIgnoreCase)
                    || full.StartsWith(pfDotnet, StringComparison.OrdinalIgnoreCase)
                    || full.StartsWith(secureRoot, StringComparison.OrdinalIgnoreCase))
                    continue;

                // Se veio de outro lugar (ex.: Temp/Downloads/Users), checa assinatura rápida (cache only).
                if (BinaryTrust.Classify(CorsairSdkInstaller.WinVerifyTrustFile(full, cacheOnlyRevocation: true)) != SignatureState.Valid)
                    untrustedMods.Add(full);
            }
        }
        catch { }

        if (untrustedMods.Count > 0)
        {
            findings.Add(new GuardianFinding(
                "nist.self.modules",
                "Proteger (PR.DS)",
                GuardianRiskLevel.Alert,
                "Módulo externo não assinado carregado dentro do tHg",
                "Uma biblioteca DLL de fora das pastas do Windows e do tHg foi carregada na memória do aplicativo.",
                "Feche aplicativos que injetam overlays desconhecidos ou verifique o sistema com o antivírus.",
                string.Join(" | ", untrustedMods.Take(6))));
        }
    }

    // ================================================================== Ações de Contenção Seguras (NIST Responder / Recuperar)

    public static async Task<string> VerifyWithDefenderAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return "O arquivo não existe mais no disco.";
        string mp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
        if (!File.Exists(mp))
            return "Microsoft Defender não encontrado neste Windows (verifique o arquivo usando seu antivírus ativo).";
        var res = await ProcessRunner.RunSplitAsync(mp, $"-Scan -ScanType 3 -File \"{filePath}\" -DisableRemediation", TimeSpan.FromMinutes(3));
        return res.Code switch
        {
            0 => "O Microsoft Defender verificou este arquivo e não encontrou ameaça conhecida.",
            2 => "ATENÇÃO: O Microsoft Defender identificou uma ameaça neste arquivo! Abra a Segurança do Windows para removê-lo.",
            _ => $"A verificação terminou com o código {res.Code}.",
        };
    }

    internal static string FirewallRuleName(string filePath)
    {
        string full = Path.GetFullPath(filePath).ToLowerInvariant();
        string hex = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..8];
        return $"tHg-SHIELD-Block-{hex}";
    }

    public static async Task<string> BlockOutboundFirewallAsync(string filePath, AppSettings settings)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return "Não foi possível localizar o executável para bloquear.";
        string full = Path.GetFullPath(filePath);
        if (full.StartsWith(Environment.SystemDirectory, StringComparison.OrdinalIgnoreCase))
            return "Por segurança do Windows, binários nativos de System32 não recebem bloqueio permanente automático.";
        string ruleName = FirewallRuleName(full);
        string args = $"advfirewall firewall add rule name=\"{ruleName}\" dir=out action=block program=\"{full}\" enable=yes profile=any";
        var res = await ProcessRunner.RunSplitAsync(ProcessRunner.SystemTool("netsh.exe"), args, TimeSpan.FromSeconds(15));
        if (res.Code != 0)
            return $"O Firewall recusou criar a regra (código {res.Code}).";
        settings.TweakBackup[$"guardian.fw.{ruleName}"] = ruleName;
        settings.Save();
        return $"Saída de rede bloqueada no Firewall do Windows ({ruleName}). Você pode reverter em Desfazer.";
    }

    public static string DisableUserProxy(AppSettings settings)
    {
        const string path = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
        using var k = Registry.CurrentUser.CreateSubKey(path);
        if (!settings.TweakBackup.ContainsKey("guardian.proxy"))
            settings.TweakBackup["guardian.proxy"] = k.GetValue("ProxyEnable") is int prev ? $"d:{prev}" : "<ausente>";
        if (!settings.TweakBackup.ContainsKey("guardian.proxy.pac"))
            settings.TweakBackup["guardian.proxy.pac"] = k.GetValue("AutoConfigURL") is string pac && !string.IsNullOrWhiteSpace(pac) ? $"s:{pac}" : "<ausente>";
        k.SetValue("ProxyEnable", 0, RegistryValueKind.DWord);
        k.DeleteValue("AutoConfigURL", throwOnMissingValue: false);
        settings.Save();
        return "Proxy e script automático (PAC) do usuário desativados (backup salvo: use Desfazer se precisar restaurar).";
    }

    // ================================================================== iphlpapi GetExtendedTcpTable (Zero WMI / Zero processo externo)

    private const int AfInet = 2;
    private const int AfInet6 = 23;
    private const int TcpTableOwnerPidAll = 5;
    private const int ErrorInsufficientBuffer = 122;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int dwOutBufLen, bool sort, int ipVersion, int tblClass, uint reserved);

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint State;
        public uint LocalAddr;
        public uint LocalPort;
        public uint RemoteAddr;
        public uint RemotePort;
        public uint OwningPid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct MibTcp6RowOwnerPid
    {
        public fixed byte LocalAddr[16];
        public uint LocalScopeId;
        public uint LocalPort;
        public fixed byte RemoteAddr[16];
        public uint RemoteScopeId;
        public uint RemotePort;
        public uint State;
        public uint OwningPid;
    }

    private static Dictionary<int, List<string>> ReadExternalTcpConnections(out int externalCount)
    {
        externalCount = 0;
        var map = new Dictionary<int, List<string>>();
        ReadTcp4(map, ref externalCount);
        ReadTcp6(map, ref externalCount);
        return map;
    }

    private static void ReadTcp4(Dictionary<int, List<string>> map, ref int externalCount)
    {
        int len = 0;
        uint err = GetExtendedTcpTable(IntPtr.Zero, ref len, false, AfInet, TcpTableOwnerPidAll, 0);
        if ((err != ErrorInsufficientBuffer && err != 0) || len <= 4 || len > 16 * 1024 * 1024) return;

        byte[] buf = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            var handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
            try
            {
                IntPtr ptr = handle.AddrOfPinnedObject();
                int actualLen = len;
                if (GetExtendedTcpTable(ptr, ref actualLen, false, AfInet, TcpTableOwnerPidAll, 0) != 0) return;

                int count = Marshal.ReadInt32(ptr);
                int rowSize = Marshal.SizeOf<MibTcpRowOwnerPid>();
                if (count <= 0 || actualLen < 4 || (long)count * rowSize > actualLen - 4) return;

                var rows = MemoryMarshal.Cast<byte, MibTcpRowOwnerPid>(buf.AsSpan(4, count * rowSize));
                foreach (ref readonly var row in rows)
                {
                    if (row.State is not (5 or 3)) continue;
                    if (!IsPublicIpv4(row.RemoteAddr)) continue;

                    externalCount++;
                    int pid = (int)row.OwningPid;
                    int port = ((int)(row.RemotePort & 0xFF) << 8) | (int)((row.RemotePort >> 8) & 0xFF);
                    string ip = new IPAddress(row.RemoteAddr).ToString();
                    if (!map.TryGetValue(pid, out var list)) map[pid] = list = new List<string>(2);
                    if (list.Count < 6) list.Add($"{ip}:{port}");
                }
            }
            finally { handle.Free(); }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
    }

    private static unsafe void ReadTcp6(Dictionary<int, List<string>> map, ref int externalCount)
    {
        int len = 0;
        uint err = GetExtendedTcpTable(IntPtr.Zero, ref len, false, AfInet6, TcpTableOwnerPidAll, 0);
        if ((err != ErrorInsufficientBuffer && err != 0) || len <= 4 || len > 16 * 1024 * 1024) return;

        byte[] buf = ArrayPool<byte>.Shared.Rent(len);
        try
        {
            var handle = GCHandle.Alloc(buf, GCHandleType.Pinned);
            try
            {
                IntPtr ptr = handle.AddrOfPinnedObject();
                int actualLen = len;
                if (GetExtendedTcpTable(ptr, ref actualLen, false, AfInet6, TcpTableOwnerPidAll, 0) != 0) return;

                int count = Marshal.ReadInt32(ptr);
                int rowSize = Marshal.SizeOf<MibTcp6RowOwnerPid>();
                if (count <= 0 || actualLen < 4 || (long)count * rowSize > actualLen - 4) return;

                var rows = MemoryMarshal.Cast<byte, MibTcp6RowOwnerPid>(buf.AsSpan(4, count * rowSize));
                Span<byte> addrBytes = stackalloc byte[16];
                foreach (ref readonly var row in rows)
                {
                    if (row.State is not (5 or 3)) continue;
                    for (int k = 0; k < 16; k++) addrBytes[k] = row.RemoteAddr[k];
                    if (!IsPublicIpv6(addrBytes)) continue;

                    externalCount++;
                    int pid = (int)row.OwningPid;
                    int port = ((int)(row.RemotePort & 0xFF) << 8) | (int)((row.RemotePort >> 8) & 0xFF);
                    string ip = new IPAddress(addrBytes).ToString();
                    if (!map.TryGetValue(pid, out var list)) map[pid] = list = new List<string>(2);
                    if (list.Count < 6) list.Add($"[{ip}]:{port}");
                }
            }
            finally { handle.Free(); }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
        }
    }

    internal static bool IsPublicIpv6(ReadOnlySpan<byte> addr)
    {
        if (addr.Length != 16) return false;
        // IPv4-mapped IPv6 (::ffff:a.b.c.d): classifica usando as regras reais de IPv4.
        bool isV4Mapped = true;
        for (int i = 0; i < 10; i++) if (addr[i] != 0) { isV4Mapped = false; break; }
        if (isV4Mapped && addr[10] == 0xFF && addr[11] == 0xFF)
        {
            uint v4 = (uint)(addr[12] | (addr[13] << 8) | (addr[14] << 16) | (addr[15] << 24));
            return IsPublicIpv4(v4);
        }
        bool allZeroExceptLast = true;
        for (int i = 0; i < 15; i++) if (addr[i] != 0) { allZeroExceptLast = false; break; }
        if (allZeroExceptLast && addr[15] <= 1) return false; // :: e ::1
        if (addr[0] == 0xFE && (addr[1] & 0xC0) == 0x80) return false; // fe80::/10 link-local
        if ((addr[0] & 0xFE) == 0xFC) return false; // fc00::/7 ULA
        if (addr[0] == 0xFF) return false; // multicast
        return true;
    }

    /// <summary>Retorna true quando o IPv4 (network byte order) é endereço roteável público.</summary>
    internal static bool IsPublicIpv4(uint netOrderIp)
    {
        if (netOrderIp == 0) return false;
        byte b0 = (byte)(netOrderIp & 0xFF);
        byte b1 = (byte)((netOrderIp >> 8) & 0xFF);
        if (b0 is 0 or 10 or 127) return false;
        if (b0 == 172 && b1 is >= 16 and <= 31) return false;
        if (b0 == 192 && b1 == 168) return false;
        if (b0 == 169 && b1 == 254) return false;
        if (b0 == 100 && b1 is >= 64 and <= 127) return false; // CGNAT
        if (b0 >= 224) return false; // Multicast / reservado
        return true;
    }
}
