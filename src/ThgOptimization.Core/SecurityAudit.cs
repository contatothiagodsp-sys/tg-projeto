using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ThgOptimization.Infrastructure;

namespace ThgOptimization;

/// <summary>
/// SHIELD: diagnóstico de segurança do Windows para quem joga. Antivírus e assinaturas, firewall, SmartScreen,
/// UAC, Windows Update, Secure Boot e TPM (exigidos por anti-cheats como Vanguard e Javelin), criptografia do disco,
/// Integridade de Memória, proteção do LSA, SMBv1, acesso remoto, AutoRun de pendrive, conta Convidado, Wi-Fi aberto,
/// pastas compartilhadas e sinais de malware comuns entre gamers (cheats e "crackers" em Downloads, programas
/// iniciando da pasta Temp). Cada correção automática guarda o valor anterior em TweakBackup com o prefixo "sec.",
/// e "Desfazer" volta tudo.
/// </summary>
public static class SecurityAudit
{
    private const string Area1 = "PROTEÇÃO", Area2 = "SISTEMA", Area3 = "REDE", Area4 = "CONTAS E JOGOS";

    public static List<GamerCheck> Run()
    {
        var list = new List<GamerCheck>();
        bool laptop = GamerAudit.Power().HasBattery;

        void Add(string id, string area, string title, Func<GamerCheck?> build)
        {
            try { if (build() is { } c) list.Add(c); }
            catch (Exception ex)
            {
                list.Add(new GamerCheck { Id = id, Area = area, Title = title, Weight = 0, Level = CheckLevel.Info,
                                          Found = "Não foi possível verificar", Advice = ex.Message });
            }
        }

        List<AvProduct> av = new();
        Defender? defender = null;
        TpmProbe tpm = default;
        DeviceGuardProbe dg = default;
        BitLockerProbe bitlocker = default;
        SharesProbe shares = default;
        GuestProbe guest = default;
        Infrastructure.CryptoVault.VaultHealth? vaultHealth = null;
        string sysDrive = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:";

        Parallel.Invoke(
            () => av = SecurityCenter("AntiVirusProduct"),
            () => defender = DefenderStatus(),
            () => tpm = ReadTpm(),
            () => dg = ReadDeviceGuard(),
            () => bitlocker = ReadBitLockerStatus(sysDrive),
            () => shares = ReadNetworkShares(),
            () => guest = ReadGuestAccount(),
            () => { try { vaultHealth = Infrastructure.CryptoVault.InspectHealth(AppSettings.Folder); } catch (Exception ex) { AppLog.Warn("seguranca", ex); } });

        bool hasThirdPartyAv = av.Any(a => a.On && !a.Name.Contains("Defender", StringComparison.OrdinalIgnoreCase));
        bool defenderIsAv = !hasThirdPartyAv && defender is { AntivirusEnabled: true };

        // ---------------- PROTEÇÃO ----------------
        Add("sec.av", Area1, "Antivírus ativo", () => CheckAntivirus(av, defender));
        if (defenderIsAv)
        {
            Add("sec.sigs", Area1, "Assinaturas de vírus atualizadas", () => CheckSignatures(defender!));
            Add("sec.tamper", Area1, "Proteção contra adulteração", () => CheckTamper(defender!));
            Add("sec.pua", Area1, "Bloqueio de apps potencialmente indesejados", CheckPua);
            Add("sec.exclusions", Area1, "Exclusões perigosas no Defender", CheckDefenderExclusions);
            Add("sec.cfa", Area1, "Proteção contra ransomware (pastas controladas)", CheckControlledFolders);
        }
        Add("sec.smartscreen", Area1, "SmartScreen para apps e arquivos", CheckSmartScreen);
        Add("sec.thgvault", Area1, "Criptografia dos dados locais do tHg", () => CheckVaultEncryption(vaultHealth));
        Add("sec.downloads", Area4, "Cheats e programas de risco em Downloads", CheckDownloads);
        Add("sec.startup", Area4, "Programas iniciando de pastas suspeitas", CheckSuspiciousStartup);

        // ---------------- SISTEMA ----------------
        Add("sec.anticheat", Area4, "Prontidão para anti-cheats modernos", () => CheckAntiCheatReadiness(tpm, dg));
        Add("sec.firewall", Area2, "Firewall ligado em todas as redes", CheckFirewall);
        Add("sec.uac", Area2, "Controle de Conta de Usuário (UAC)", CheckUac);
        Add("sec.update", Area2, "Windows Update em dia", CheckWindowsUpdate);
        Add("sec.secureboot", Area2, "Secure Boot", CheckSecureBoot);
        Add("sec.tpm", Area2, "TPM 2.0", () => CheckTpm(tpm));
        Add("sec.hvci", Area2, "Integridade de Memória", () => CheckHvci(dg));
        Add("sec.driverblock", Area2, "Bloqueio de drivers vulneráveis", CheckDriverBlocklist);
        Add("sec.lsa", Area2, "Proteção das senhas do Windows (LSA)", CheckLsa);
        Add("sec.bitlocker", Area2, "Criptografia do disco", () => CheckBitLocker(laptop, bitlocker));
        Add("sec.restore", Area2, "Proteção do sistema (pontos de restauração)", CheckSystemRestore);
        Add("sec.autorun", Area2, "AutoRun de pendrives e discos", CheckAutorun);

        // ---------------- REDE ----------------
        Add("sec.smb1", Area3, "Protocolo SMBv1 (usado pelo WannaCry)", CheckSmb1);
        Add("sec.rdp", Area3, "Área de Trabalho Remota", CheckRdp);
        Add("sec.assist", Area3, "Assistência Remota", CheckRemoteAssist);
        Add("sec.wifi", Area3, "Segurança do Wi-Fi conectado", CheckWifi);
        Add("sec.shares", Area3, "Pastas compartilhadas na rede", () => CheckShares(shares));

        // ---------------- CONTAS ----------------
        Add("sec.guest", Area4, "Conta Convidado", () => CheckGuest(guest));
        Add("sec.2fa", Area4, "Contas de jogos com verificação em duas etapas", Check2fa);

        return list.OrderBy(c => c.Level switch { CheckLevel.Bad => 0, CheckLevel.Warn => 1, CheckLevel.Info => 3, _ => 2 })
                   .ThenByDescending(c => c.Weight).ToList();
    }

    // ================================================================== antivírus

    private sealed record AvProduct(string Name, bool On, bool UpToDate);

    /// <summary>Produtos registrados na Central de Segurança (productState: dígitos 3-4 = ligado, 5-6 = atualizado).</summary>
    private static List<AvProduct> SecurityCenter(string cls) =>
        Wmi.Query("securityaudit", $"SELECT displayName, productState FROM {cls}", o =>
        {
            uint state = o.UInt("productState") ?? 0u;
            bool on = ((state >> 12) & 0xFF) is 0x10 or 0x11;
            bool upToDate = ((state >> 4) & 0xFF) == 0x00;
            return new AvProduct(o.RawStr("displayName") ?? "?", on, upToDate);
        }, @"\\.\root\SecurityCenter2");

    private sealed record Defender(bool AntivirusEnabled, bool RealTime, int SignatureAge, bool Tamper);

    private static Defender? DefenderStatus() =>
        Wmi.Query("securityaudit",
            "SELECT AntivirusEnabled, RealTimeProtectionEnabled, AntivirusSignatureAge, IsTamperProtected FROM MSFT_MpComputerStatus",
            o => new Defender(o.Bool("AntivirusEnabled") == true, o.Bool("RealTimeProtectionEnabled") == true,
                o.Int("AntivirusSignatureAge") ?? 0, o.Bool("IsTamperProtected") == true),
            @"\\.\root\Microsoft\Windows\Defender").FirstOrDefault();

    private static GamerCheck CheckAntivirus(List<AvProduct> av, Defender? d)
    {
        var active = av.Where(a => a.On).ToList();
        bool hasThirdParty = active.Any(a => !a.Name.Contains("Defender", StringComparison.OrdinalIgnoreCase));
        bool realTimeOff = !hasThirdParty && d is { AntivirusEnabled: true, RealTime: false };
        var c = new GamerCheck
        {
            Id = "sec.av", Area = Area1, Title = "Antivírus ativo", Weight = 10,
            Found = active.Count > 0 ? string.Join(", ", active.Select(a => a.Name)) + (realTimeOff ? " · proteção em tempo real DESLIGADA" : "")
                  : av.Count > 0 ? $"{string.Join(", ", av.Select(a => a.Name))} instalado, mas desligado" : "Nenhum antivírus encontrado",
        };
        if (active.Count == 0 || realTimeOff)
        {
            c.Level = CheckLevel.Bad;
            c.Advice = "Sem proteção em tempo real, qualquer \"cheat\", mod ou instalador pirata roda livre. Os ladrões de conta de Steam e " +
                       "Discord se espalham exatamente assim. O Microsoft Defender (ou um antivírus dedicado leve) garante proteção contínua.";
            if (realTimeOff)
            {
                c.Fix = FixKind.Auto; c.FixLabel = "LIGAR PROTEÇÃO";
                c.AutoFix = _ => Ps("Set-MpPreference -DisableRealtimeMonitoring $false") is var e && e.Length > 0 ? e : "";
            }
            else { c.Fix = FixKind.Settings; c.FixLabel = "ABRIR SEGURANÇA"; c.FixTarget = "windowsdefender:"; }
        }
        else
        {
            c.Level = CheckLevel.Ok;
            c.Advice = hasThirdParty
                ? "Antivírus de terceiros ativo (o Windows mantém o Defender em espera automaticamente para evitar conflito)."
                : active.Count > 1
                    ? "Mais de um antivírus ativo pode deixar o PC lento e causar conflitos. Mantenha só um."
                    : "Protegido em tempo real.";
            if (!hasThirdParty && active.Count > 1) c.Level = CheckLevel.Warn;
        }
        return c;
    }

    private static GamerCheck CheckDefenderExclusions()
    {
        var risky = new List<string>();
        string[] subTrees = { "Paths", "Extensions", "Processes" };
        string[] roots =
        {
            @"SOFTWARE\Microsoft\Windows Defender\Exclusions",
            @"SOFTWARE\Policies\Microsoft\Windows Defender\Exclusions",
        };
        foreach (string root in roots)
        {
            foreach (string sub in subTrees)
            {
                try
                {
                    using var k = Registry.LocalMachine.OpenSubKey($@"{root}\{sub}");
                    if (k == null) continue;
                    foreach (string name in k.GetValueNames())
                    {
                        string v = name.Trim();
                        if (v.Length == 0) continue;
                        if (sub == "Extensions")
                        {
                            string ext = v.TrimStart('.').ToLowerInvariant();
                            if (ext is "exe" or "dll" or "sys" or "ps1" or "bat" or "cmd" or "vbs" or "js" or "*")
                                risky.Add(ext == "*" ? "*" : $".{ext}");
                        }
                        else if (sub == "Processes")
                        {
                            string proc = Path.GetFileName(v);
                            if (proc.Equals("*", StringComparison.Ordinal)
                                || proc.Equals("powershell.exe", StringComparison.OrdinalIgnoreCase)
                                || proc.Equals("pwsh.exe", StringComparison.OrdinalIgnoreCase)
                                || proc.Equals("cmd.exe", StringComparison.OrdinalIgnoreCase)
                                || proc.Equals("wscript.exe", StringComparison.OrdinalIgnoreCase)
                                || proc.Equals("cscript.exe", StringComparison.OrdinalIgnoreCase)
                                || proc.Equals("mshta.exe", StringComparison.OrdinalIgnoreCase)
                                || proc.Equals("rundll32.exe", StringComparison.OrdinalIgnoreCase)
                                || proc.Equals("regsvr32.exe", StringComparison.OrdinalIgnoreCase))
                                risky.Add(v);
                        }
                        else if (sub == "Paths" && (v.Equals(@"C:\", StringComparison.OrdinalIgnoreCase)
                                                    || v.Equals("C:", StringComparison.OrdinalIgnoreCase)
                                                    || v.Equals(Environment.GetEnvironmentVariable("SystemDrive") ?? "C:", StringComparison.OrdinalIgnoreCase)
                                                    || v.Equals((Environment.GetEnvironmentVariable("SystemDrive") ?? "C:") + @"\", StringComparison.OrdinalIgnoreCase)
                                                    || v.Contains(@"\Users", StringComparison.OrdinalIgnoreCase)
                                                    || v.Contains(@"\Downloads", StringComparison.OrdinalIgnoreCase)
                                                    || v.Contains(@"\Temp", StringComparison.OrdinalIgnoreCase)
                                                    || v.Contains(@"\AppData", StringComparison.OrdinalIgnoreCase)
                                                    || v.Contains(@"\ProgramData", StringComparison.OrdinalIgnoreCase)))
                            risky.Add(v);
                    }
                }
                catch (Exception swallowed) { Infrastructure.AppLog.Debug("securityaudit", swallowed); }
            }
        }
        bool any = risky.Count > 0;
        return new GamerCheck
        {
            Id = "sec.exclusions", Area = Area1, Title = "Exclusões perigosas no Defender", Weight = 6,
            Found = any ? $"Exclusões amplas encontradas: {string.Join(", ", risky.Take(4))}" : "Nenhuma exclusão ampla encontrada",
            Level = any ? CheckLevel.Bad : CheckLevel.Ok,
            Advice = any
                ? "Há exclusões amplas no Defender (unidade C:, pasta Users/Downloads ou extensões .exe/.dll). Infostealers costumam adicionar essas exclusões para agir sem alerta."
                : "As exclusões do Defender estão limpas (nenhuma pasta inteira ou extensão executável liberada).",
            Fix = any ? FixKind.Settings : FixKind.None, FixLabel = "REVISAR EXCLUSÕES", FixTarget = "windowsdefender://threatsettings",
        };
    }

    private static GamerCheck CheckAntiCheatReadiness(TpmProbe tpm, DeviceGuardProbe dg)
    {
        bool uefi = GamerAudit.IsUefi;
        bool sb = uefi && ReadLmValue(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled") is 1;
        bool tpm2 = tpm.Present && tpm.Enabled && tpm.Spec.StartsWith("2");
        bool ready = uefi && sb && tpm2;
        string hvciNote = dg.Hvci ? " · HVCI ativo (recomendado para FACEIT/Vanguard)" : " · HVCI desligado (ok para maioria dos jogos; FACEIT/Vanguard podem pedir no Win 11)";
        return new GamerCheck
        {
            Id = "sec.anticheat", Area = Area4, Title = "Prontidão para anti-cheats modernos", Weight = 5,
            Found = (ready ? "Pronto para Vanguard, Javelin, EAC e BattlEye" : $"Falta: {(!uefi ? "UEFI " : "")}{(!sb ? "SecureBoot " : "")}{(!tpm2 ? "TPM2.0" : "")}".Trim()) + hvciNote,
            Level = ready ? CheckLevel.Ok : CheckLevel.Warn,
            Advice = ready
                ? "UEFI, Secure Boot e TPM 2.0 estão ativos. Anti-cheats modernos não vão bloquear a abertura dos jogos."
                : "Jogos competitivos no Windows 11 (Valorant/Vanguard, Battlefield/EA Javelin, FACEIT) exigem UEFI + Secure Boot + TPM 2.0 ligados na BIOS.",
        };
    }

    private static GamerCheck CheckVaultEncryption(Infrastructure.CryptoVault.VaultHealth? h)
    {
        if (h == null)
        {
            return new GamerCheck
            {
                Id = "sec.thgvault", Area = Area1, Title = "Criptografia dos dados locais do tHg", Weight = 2,
                Found = "Não foi possível verificar o cofre local", Level = CheckLevel.Info,
                Advice = "Os dados do tHg são protegidos localmente com AES-256-GCM e DPAPI por usuário.",
            };
        }
        bool ok = h.MasterKeyPresent && h.PlaintextFiles == 0 && h.EncryptedFiles > 0;
        bool warn = h.PlaintextFiles > 0;
        return new GamerCheck
        {
            Id = "sec.thgvault", Area = Area1, Title = "Criptografia dos dados locais do tHg", Weight = 2,
            Found = ok ? $"{h.CipherSuite} ativo ({h.EncryptedFiles} arquivo(s) cifrado(s))"
                  : warn ? $"{h.PlaintextFiles} arquivo(s) ainda sem criptografia"
                  : "Cofre pronto (nenhum arquivo sensível gravado ainda)",
            Level = ok ? CheckLevel.Ok : warn ? CheckLevel.Warn : CheckLevel.Info,
            Advice = ok ? "Configurações, histórico de jogos e sessões do tHg estão cifrados no disco com chave protegida pelo Windows (DPAPI)."
                  : warn ? "Um ou mais arquivos locais ainda estão em texto claro e serão cifrados automaticamente ao gravar."
                  : "A chave mestra do cofre será criada automaticamente na primeira gravação.",
        };
    }

    private static GamerCheck CheckSignatures(Defender d) => new()
    {
        Id = "sec.sigs", Area = Area1, Title = "Assinaturas de vírus atualizadas", Weight = 6,
        Found = d.SignatureAge == 0 ? "Atualizadas hoje" : $"Última atualização há {d.SignatureAge} dia(s)",
        Level = d.SignatureAge > 7 ? CheckLevel.Bad : d.SignatureAge > 2 ? CheckLevel.Warn : CheckLevel.Ok,
        Advice = d.SignatureAge > 2 ? "O Defender só reconhece ameaças que já estão na lista. Com a lista velha, malware novo passa direto."
                                    : "O Defender conhece as ameaças mais recentes.",
        Fix = d.SignatureAge > 2 ? FixKind.Auto : FixKind.None, FixLabel = "ATUALIZAR AGORA",
        AutoFix = _ => Ps("Update-MpSignature -ErrorAction Stop", 180_000),
    };

    private static GamerCheck CheckTamper(Defender d) => new()
    {
        Id = "sec.tamper", Area = Area1, Title = "Proteção contra adulteração", Weight = 5,
        Found = d.Tamper ? "Ligada" : "Desligada",
        Level = d.Tamper ? CheckLevel.Ok : CheckLevel.Warn,
        Advice = d.Tamper ? "Malware não consegue desligar o Defender sozinho."
                          : "Sem ela, um programa malicioso pode desligar o Defender antes de agir. Só é ativada pela tela do Windows (por segurança, nenhum app consegue).",
        Fix = d.Tamper ? FixKind.None : FixKind.Settings, FixLabel = "ABRIR CONFIGURAÇÃO", FixTarget = "windowsdefender://threatsettings",
    };

    private static GamerCheck CheckPua()
    {
        int pua = MpPreference("PUAProtection");
        return new GamerCheck
        {
            Id = "sec.pua", Area = Area1, Title = "Bloqueio de apps potencialmente indesejados", Weight = 5,
            Found = pua == 1 ? "Bloqueando" : pua == 2 ? "Só auditando" : "Desligado",
            Level = pua == 1 ? CheckLevel.Ok : CheckLevel.Warn,
            Advice = pua == 1 ? "Mineradores, adwares e instaladores com \"brindes\" são bloqueados."
                              : "Bloqueia mineradores de criptomoeda escondidos (comuns em cheats e jogos piratas, e que roubam FPS), adware e instaladores com programas extras.",
            Fix = pua == 1 ? FixKind.None : FixKind.Auto, FixLabel = "LIGAR",
            AutoFix = s =>
            {
                s.TweakBackup.TryAdd("sec.pua", pua.ToString());
                return Ps("Set-MpPreference -PUAProtection Enabled");
            },
        };
    }

    private static GamerCheck CheckControlledFolders()
    {
        int cfa = MpPreference("EnableControlledFolderAccess");
        return new GamerCheck
        {
            Id = "sec.cfa", Area = Area1, Title = "Proteção contra ransomware (pastas controladas)", Weight = 0,
            Level = CheckLevel.Info, Found = cfa == 1 ? "Ligada" : "Desligada",
            Advice = "Impede programas desconhecidos de alterar Documentos, Imagens e Área de Trabalho. Protege muito contra ransomware, " +
                     "mas alguns jogos salvam em Documentos e são bloqueados até você liberar cada um. Por isso fica a seu critério.",
            Fix = FixKind.Settings, FixLabel = "VER NO WINDOWS", FixTarget = "windowsdefender://ransomwareprotection",
        };
    }

    private static int MpPreference(string prop) =>
        Wmi.Query("securityaudit", $"SELECT {prop} FROM MSFT_MpPreference", o => o.Int(prop) ?? 0,
            @"\\.\root\Microsoft\Windows\Defender").FirstOrDefault();

    private static GamerCheck CheckSmartScreen()
    {
        const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer";
        const string policyPath = @"SOFTWARE\Policies\Microsoft\Windows\System";
        string? v = ReadLmValue(path, "SmartScreenEnabled") as string;
        int? policy = ReadLmValue(policyPath, "EnableSmartScreen") as int?;
        bool offByPolicy = policy == 0;
        bool off = offByPolicy || string.Equals(v, "Off", StringComparison.OrdinalIgnoreCase);
        return new GamerCheck
        {
            Id = "sec.smartscreen", Area = Area1, Title = "SmartScreen para apps e arquivos", Weight = 6,
            Found = offByPolicy ? "Desligado por política do sistema" : off ? "Desligado" : "Ligado",
            Level = off ? CheckLevel.Bad : CheckLevel.Ok,
            Advice = off ? "O SmartScreen avisa antes de abrir programas baixados que pouca gente usa ou que já foram denunciados como golpe."
                         : "Programas baixados de origem desconhecida pedem confirmação antes de abrir.",
            Fix = off ? FixKind.Auto : FixKind.None, FixLabel = "LIGAR",
            AutoFix = s =>
            {
                if (offByPolicy) SetReg(s, "sec.smartscreen.pol", Registry.LocalMachine, policyPath, "EnableSmartScreen", 1);
                return SetReg(s, "sec.smartscreen", Registry.LocalMachine, path, "SmartScreenEnabled", "Warn");
            },
        };
    }

    /// <summary>Nomes típicos de cheats, crackers e iscas de golpe que circulam entre gamers.</summary>
    private static readonly Regex RiskyName = new(
        @"\b(cheat|hack|aimbot|wallhack|esp[_ -]?menu|injector|spoofer|unlocker|crack|keygen|activator|kms[_ -]?pico|executor|" +
        @"free[_ -]?(robux|vbucks|v-bucks|nitro|skins)|nitro[_ -]?gen|skin[_ -]?changer|mod[_ -]?menu)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    [System.Runtime.InteropServices.DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr ppszPath);

    private static string DownloadsFolder()
    {
        try
        {
            var downloadsGuid = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            if (SHGetKnownFolderPath(ref downloadsGuid, 0, IntPtr.Zero, out IntPtr pPath) == 0 && pPath != IntPtr.Zero)
            {
                try
                {
                    string? path = System.Runtime.InteropServices.Marshal.PtrToStringUni(pPath);
                    if (!string.IsNullOrWhiteSpace(path)) return path;
                }
                finally { System.Runtime.InteropServices.Marshal.FreeCoTaskMem(pPath); }
            }
        }
        catch (Exception swallowed) { Infrastructure.AppLog.Debug("securityaudit", swallowed); }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    private static GamerCheck CheckDownloads()
    {
        string dir = DownloadsFolder();
        var exts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".exe", ".scr", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".msi", ".dll", ".zip", ".rar", ".7z" };
        var found = Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*", new System.IO.EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true })
                       .Where(f => exts.Contains(Path.GetExtension(f)) && RiskyName.IsMatch(Path.GetFileNameWithoutExtension(f)))
                       .Take(30).ToList()
            : new List<string>();
        var c = new GamerCheck
        {
            Id = "sec.downloads", Area = Area4, Title = "Cheats e programas de risco em Downloads", Weight = 6,
            Found = found.Count == 0 ? "Nada suspeito pelo nome" : $"{found.Count} arquivo(s): " + string.Join(", ", found.Take(5).Select(Path.GetFileName)) +
                                                                  (found.Count > 5 ? "…" : ""),
            Level = found.Count == 0 ? CheckLevel.Ok : CheckLevel.Warn,
            Advice = found.Count == 0
                ? "Nenhum arquivo com nome típico de cheat, crack ou gerador de itens."
                : "Cheats, \"geradores\" de Robux/Nitro/skins, spoofers e cracks são a principal porta de entrada de ladrões de conta (Steam, Discord, " +
                  "navegador) entre gamers, e cheats ainda podem dar banimento. Verifique com o Defender e apague o que não reconhecer.",
            Fix = found.Count == 0 ? FixKind.None : FixKind.Auto, FixLabel = "VERIFICAR COM O DEFENDER",
            TurboSkip = "Verificação demorada: rode pelo botão do item.",
        };
        c.AutoFix = _ =>
        {
            string mp = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender", "MpCmdRun.exe");
            if (!File.Exists(mp)) return "Microsoft Defender não encontrado (outro antivírus em uso: verifique a pasta Downloads com ele).";
            string safeDir = dir.Replace("\"", "").TrimEnd('\\');
            if (safeDir.Length == 2 && safeDir[1] == ':') safeDir += "";
            if (string.IsNullOrWhiteSpace(safeDir) || safeDir.IndexOfAny(['\r', '\n', '\0']) >= 0)
                return "Caminho da pasta Downloads inválido.";
            var (code, output) = Run(mp, $"-Scan -ScanType 3 -File \"{safeDir}\" -DisableRemediation", 600_000);
            // 0 = nada encontrado, 2 = ameaças encontradas (com -DisableRemediation nada é apagado: o usuário decide no Defender)
            return code switch
            {
                0 => "",
                2 => "O Defender encontrou ameaças. Abra Segurança do Windows → Proteção contra vírus e ameaças para ver e remover.",
                _ => $"A verificação terminou com o código {code}. {Tail(output)}",
            };
        };
        return c;
    }

    private static GamerCheck CheckSuspiciousStartup()
    {
        string temp = Path.GetTempPath().TrimEnd('\\');
        var bad = StartupManager.List()
            .Where(e => e.Enabled && (e.Command.Contains(temp, StringComparison.OrdinalIgnoreCase)
                                      || Regex.IsMatch(e.Command, @"\\(Temp|AppData\\Local\\Temp)\\", RegexOptions.IgnoreCase)
                                      || Regex.IsMatch(e.Command, @"(powershell|pwsh|mshta|wscript|cscript).*(-enc|-e |http|frombase64)", RegexOptions.IgnoreCase)))
            .ToList();
        return new GamerCheck
        {
            Id = "sec.startup", Area = Area4, Title = "Programas iniciando de pastas suspeitas", Weight = 7,
            Found = bad.Count == 0 ? "Nenhum" : string.Join(", ", bad.Select(e => e.Name)),
            Level = bad.Count == 0 ? CheckLevel.Ok : CheckLevel.Bad,
            Advice = bad.Count == 0 ? "Nada abrindo com o Windows a partir da pasta Temp ou de scripts disfarçados."
                : "Programas legítimos não abrem com o Windows a partir da pasta Temp nem por PowerShell codificado: é o comportamento típico de " +
                  "ladrões de senha e mineradores. Desative na página Inicialização e verifique o PC com o antivírus.",
            Fix = bad.Count == 0 ? FixKind.None : FixKind.Page, FixLabel = "REVISAR", FixTarget = "PageStartup",
        };
    }

    // ================================================================== sistema

    private static readonly (string Key, string Netsh, string Label)[] FirewallProfiles =
    {
        ("DomainProfile", "domainprofile", "Domínio"), ("StandardProfile", "privateprofile", "Privada"), ("PublicProfile", "publicprofile", "Pública"),
    };

    private static GamerCheck CheckFirewall()
    {
        const string root = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\";
        const string policyRoot = @"SOFTWARE\Policies\Microsoft\WindowsFirewall\";
        var off = FirewallProfiles.Where(p =>
            ReadLmValue(root + p.Key, "EnableFirewall") is 0
            || ReadLmValue(policyRoot + p.Key, "EnableFirewall") is 0).ToList();
        var third = SecurityCenter("FirewallProduct").Where(f => f.On).ToList();
        bool ok = off.Count == 0 || third.Count > 0;
        return new GamerCheck
        {
            Id = "sec.firewall", Area = Area2, Title = "Firewall ligado em todas as redes", Weight = 9,
            Found = third.Count > 0 ? $"{string.Join(", ", third.Select(f => f.Name))} ativo"
                  : off.Count == 0 ? "Ligado (Domínio, Privada e Pública)" : $"Desligado em: {string.Join(", ", off.Select(p => p.Label))}",
            Level = ok ? CheckLevel.Ok : CheckLevel.Bad,
            Advice = ok ? "Conexões não pedidas vindas da rede são bloqueadas. Jogos pedem liberação na primeira vez e funcionam normalmente."
                        : "Desligar o firewall não melhora ping nem FPS. Ele só bloqueia conexões que ninguém pediu, que é exatamente o que um invasor tenta.",
            Fix = ok ? FixKind.None : FixKind.Auto, FixLabel = "LIGAR FIREWALL",
            AutoFix = s =>
            {
                foreach (var p in off)
                {
                    s.TweakBackup.TryAdd($"sec.firewall.{p.Netsh}", "off");
                    using var pol = Registry.LocalMachine.OpenSubKey(policyRoot + p.Key, writable: true);
                    if (pol?.GetValue("EnableFirewall") is 0) pol.DeleteValue("EnableFirewall", false);
                }
                var (code, output) = Run(Infrastructure.ProcessRunner.SystemTool("netsh.exe"), "advfirewall set allprofiles state on", 30_000);
                return code == 0 ? "" : Tail(output);
            },
        };
    }

    private static GamerCheck CheckUac()
    {
        const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System";
        using var k = Registry.LocalMachine.OpenSubKey(path);
        int lua = k?.GetValue("EnableLUA") is int l ? l : 1;
        int prompt = k?.GetValue("ConsentPromptBehaviorAdmin") is int p ? p : 5;
        bool ok = lua == 1 && prompt != 0;
        return new GamerCheck
        {
            Id = "sec.uac", Area = Area2, Title = "Controle de Conta de Usuário (UAC)", Weight = 8, NeedsRestart = lua == 0,
            Found = lua == 0 ? "Desativado" : prompt == 0 ? "Nunca notificar" : "Ativo",
            Level = lua == 0 ? CheckLevel.Bad : prompt == 0 ? CheckLevel.Warn : CheckLevel.Ok,
            Advice = ok ? "Programas precisam da sua confirmação para mexer no sistema."
                        : "Sem o aviso do UAC, qualquer programa que você abre ganha poder de administrador em silêncio, inclusive para instalar " +
                          "drivers maliciosos. Não melhora desempenho.",
            Fix = ok ? FixKind.None : FixKind.Auto, FixLabel = "ATIVAR",
            AutoFix = s =>
            {
                string e = SetReg(s, "sec.uac.lua", Registry.LocalMachine, path, "EnableLUA", 1);
                return e.Length > 0 ? e : SetReg(s, "sec.uac.prompt", Registry.LocalMachine, path, "ConsentPromptBehaviorAdmin", 5);
            },
        };
    }

    private static GamerCheck CheckWindowsUpdate()
    {
        using var ux = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\WindowsUpdate\UX\Settings");
        bool paused = ux?.GetValue("PauseUpdatesExpiryTime") is string exp
                      && DateTime.TryParse(exp, null, System.Globalization.DateTimeStyles.RoundtripKind, out var until) && until > DateTime.UtcNow;
        string last = LastUpdateInstall() ?? Ps("$d=(New-Object -ComObject Microsoft.Update.AutoUpdate).Results.LastInstallationSuccessDate; " +
                                                "if ($d) { $d.ToString('yyyy-MM-dd') }", 30_000, returnOutput: true).Trim();
        int days = DateTime.TryParse(last, out var dt) && dt.Year > 2000 ? (int)(DateTime.Now - dt).TotalDays : -1;
        bool rebootPending = LmKeyExists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired");
        var level = paused || days > 60 ? CheckLevel.Bad : days > 35 || rebootPending ? CheckLevel.Warn : days < 0 ? CheckLevel.Info : CheckLevel.Ok;
        return new GamerCheck
        {
            Id = "sec.update", Area = Area2, Title = "Windows Update em dia", Weight = 8,
            Found = (days >= 0 ? $"Última atualização instalada há {days} dia(s)" : "Data da última atualização não informada") +
                    (paused ? " · atualizações PAUSADAS" : "") + (rebootPending ? " · reinício pendente" : ""),
            Level = level,
            Advice = level == CheckLevel.Ok ? "Correções de segurança recentes instaladas."
                : "As atualizações mensais fecham falhas que já estão sendo exploradas. O Modo de Jogo já impede que o Windows atualize ou reinicie " +
                  "no meio da partida, então não é preciso pausar." + (rebootPending ? " Há uma atualização esperando o PC reiniciar." : ""),
            Fix = level == CheckLevel.Ok ? FixKind.None : FixKind.Settings, FixLabel = "ABRIR WINDOWS UPDATE", FixTarget = "ms-settings:windowsupdate",
        };
    }

    /// <summary>Data da última instalação do Windows Update pelo mesmo objeto COM, sem abrir o PowerShell. Null = COM indisponível.</summary>
    private static string? LastUpdateInstall()
    {
        try
        {
            if (Type.GetTypeFromProgID("Microsoft.Update.AutoUpdate") is not Type t || Activator.CreateInstance(t) is not object au) return null;
            try
            {
                object? d = ((dynamic)au).Results.LastInstallationSuccessDate;
                return d is DateTime dt ? dt.ToString("yyyy-MM-dd") : "";
            }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(au); }
        }
        catch { return null; }
    }

    private static GamerCheck? CheckSecureBoot()
    {
        if (!GamerAudit.IsUefi)
            return new GamerCheck
            {
                Id = "sec.secureboot", Area = Area2, Title = "Secure Boot", Weight = 6, Level = CheckLevel.Warn,
                Found = "Windows iniciado em modo legado (BIOS/CSM)",
                Advice = "Sem UEFI não há Secure Boot. Além da proteção contra rootkits, jogos como Valorant (no Windows 11) e Battlefield 6 exigem Secure Boot " +
                         "para o anti-cheat. Converter exige o MBR2GPT da Microsoft e backup antes.",
                Fix = FixKind.Bios, FixLabel = "COMO FAZER",
                FixTarget = "1. Faça backup.\n2. No Prompt de Comando como administrador: mbr2gpt /validate /allowFullOS e, se passar, mbr2gpt /convert /allowFullOS.\n" +
                            "3. Na BIOS: Boot → CSM: Disabled, Boot Mode: UEFI, e então Secure Boot: Enabled (Windows UEFI mode).",
            };
        bool on = ReadLmValue(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled") is 1;
        return new GamerCheck
        {
            Id = "sec.secureboot", Area = Area2, Title = "Secure Boot", Weight = 6,
            Found = on ? "Ligado" : "Desligado", Level = on ? CheckLevel.Ok : CheckLevel.Warn,
            Advice = on ? "Só carregadores de boot assinados ligam o PC: protege contra rootkits e atende aos anti-cheats que exigem."
                        : "Impede rootkits de carregar antes do Windows. Também é exigido por anti-cheats como o Vanguard (Valorant, no Windows 11) " +
                          "e o Javelin (Battlefield 6): sem ele, esses jogos nem abrem.",
            Fix = on ? FixKind.None : FixKind.Bios, FixLabel = "GUIA DA BIOS", FixTarget = on ? null : BiosSecurityGuide("secureboot"),
        };
    }

    private readonly record struct TpmProbe(bool Present, bool Enabled, string Spec, Exception? Error);
    private readonly record struct DeviceGuardProbe(int VbsStatus, bool Hvci, Exception? Error);
    private readonly record struct BitLockerProbe(int Status, Exception? Error);
    private readonly record struct SharesProbe(List<string>? Shares, Exception? Error);
    private readonly record struct GuestProbe(string? Name, bool Disabled, Exception? Error);

    private static TpmProbe ReadTpm()
    {
        var rows = Wmi.Query("securityaudit", "SELECT IsEnabled_InitialValue, SpecVersion FROM Win32_Tpm",
            o => (Enabled: o.Bool("IsEnabled_InitialValue") == true, Spec: (o.RawStr("SpecVersion") ?? "").Split(',')[0].Trim()),
            out var err, @"\\.\root\CIMV2\Security\MicrosoftTpm");
        if (err != null) return new TpmProbe(false, false, "", err);
        return rows.Count > 0 ? new TpmProbe(true, rows[^1].Enabled, rows[^1].Spec, null) : new TpmProbe(false, false, "", null);
    }

    private static DeviceGuardProbe ReadDeviceGuard()
    {
        var rows = Wmi.Query("securityaudit",
            "SELECT VirtualizationBasedSecurityStatus, SecurityServicesRunning FROM Win32_DeviceGuard",
            o => (Vbs: o.Int("VirtualizationBasedSecurityStatus") ?? 0, Hvci: o.As<uint[]>("SecurityServicesRunning")?.Contains(2u) == true),
            out var err, @"\\.\root\Microsoft\Windows\DeviceGuard");
        if (err != null) return new DeviceGuardProbe(0, false, err);
        return rows.Count > 0 ? new DeviceGuardProbe(rows[^1].Vbs, rows[^1].Hvci, null) : new DeviceGuardProbe(0, false, null);
    }

    private static GamerCheck? CheckTpm(TpmProbe p)
    {
        if (p.Error != null) throw p.Error;
        bool v2 = p.Spec.StartsWith("2");
        bool ok = p.Present && p.Enabled && v2;
        return new GamerCheck
        {
            Id = "sec.tpm", Area = Area2, Title = "TPM 2.0", Weight = 4,
            Found = !p.Present ? "Não encontrado (desligado na BIOS?)" : $"TPM {p.Spec}{(p.Enabled ? "" : " desativado")}",
            Level = ok ? CheckLevel.Ok : CheckLevel.Warn,
            Advice = ok ? "Guarda as chaves de criptografia e do Windows Hello em hardware; requisito do Windows 11 e de alguns anti-cheats."
                        : "Quase todo PC desde 2017 tem TPM embutido no processador (AMD fTPM / Intel PTT), mas ele pode vir desligado na BIOS. " +
                          "É requisito do Windows 11, do BitLocker e de anti-cheats como o Vanguard.",
            Fix = ok ? FixKind.None : FixKind.Bios, FixLabel = "GUIA DA BIOS", FixTarget = ok ? null : BiosSecurityGuide("tpm"),
        };
    }

    private static GamerCheck? CheckHvci(DeviceGuardProbe p)
    {
        if (p.Error != null) throw p.Error;
        bool hvci = p.Hvci;
        return new GamerCheck
        {
            Id = "sec.hvci", Area = Area2, Title = "Integridade de Memória", Weight = 4,
            Found = hvci ? "Ligada" : "Desligada", Level = hvci ? CheckLevel.Ok : CheckLevel.Warn,
            Advice = hvci ? "Drivers maliciosos ou vulneráveis não conseguem injetar código no núcleo do Windows."
                          : "Bloqueia drivers maliciosos ou vulneráveis, uma técnica usada por ransomware e por cheats de kernel. Em CPUs a partir do " +
                            "Intel 8ª geração / Ryzen 2000 custa pouco FPS. É a troca entre segurança e desempenho que o TURBO também mostra: a decisão é sua.",
            Fix = hvci ? FixKind.None : FixKind.Settings, FixLabel = "ABRIR CONFIGURAÇÃO", FixTarget = "windowsdefender://coreisolation",
        };
    }

    // ================================================================== drivers vulneráveis

    /// <summary>Nomes de serviço do WinRing0, driver de sensores/OC com falha conhecida (CVE-2020-14979) que o Defender já marca.</summary>
    internal static readonly string[] WinRing0Services = { "WinRing0_1_2_0", "WinRing0x64", "WinRing0", "RTCore64", "DBUtil_2_3", "iqvw64e" };

    private static GamerCheck CheckDriverBlocklist()
    {
        int? value;
        using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CI\Config"))
            value = k?.GetValue("VulnerableDriverBlocklistEnable") as int?;
        var ring0 = WinRing0Services.Where(s =>
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{s}");
            if (k == null) return false;
            // Start == 4 (Disabled) e serviço sem ImagePath não está ativo no kernel.
            return k.GetValue("Start") is not 4 && !string.IsNullOrWhiteSpace(k.GetValue("ImagePath")?.ToString());
        }).ToList();
        var (level, found, advice) = EvaluateDriverBlocklist(value, ring0);
        return new GamerCheck
        {
            Id = "sec.driverblock", Area = Area2, Title = "Bloqueio de drivers vulneráveis", Weight = 3,
            Found = found, Level = level, Advice = advice,
            Fix = level == CheckLevel.Ok ? FixKind.None : FixKind.Settings, FixLabel = "ABRIR CONFIGURAÇÃO", FixTarget = "windowsdefender://coreisolation",
        };
    }

    /// <summary>Valor ausente conta como ligado: é o padrão do Windows 11 22H2 em diante. Só o 0 explícito desliga.</summary>
    internal static (CheckLevel Level, string Found, string Advice) EvaluateDriverBlocklist(int? value, IReadOnlyCollection<string> winRing0)
    {
        if (winRing0.Count > 0)
            return (CheckLevel.Warn, $"WinRing0 instalado ({string.Join(", ", winRing0)})",
                    "Esse driver antigo dá acesso ao hardware para qualquer programa e é usado em ataques. Atualize ou remova o programa que o instalou " +
                    "(monitores de hardware e ferramentas de RGB antigas costumam trazê-lo). O tHg usa o PawnIO, não o WinRing0.");
        if (value == 0)
            return (CheckLevel.Warn, "Desligado",
                    "Ligue \"Lista de bloqueio de drivers vulneráveis da Microsoft\" no Isolamento de Núcleo: impede que drivers assinados, mas com falhas conhecidas, sejam carregados.");
        return (CheckLevel.Ok, "Ligado", "O Windows recusa drivers assinados que têm falhas conhecidas.");
    }

    // ================================================================== anti-cheats de kernel × VBS/HVCI

    /// <summary>
    /// O que os anti-cheats de kernel conferem: Secure Boot, TPM 2.0 e o estado do VBS (segurança baseada em
    /// virtualização) e da Integridade de Memória (HVCI). VbsStatus: 0 desligado, 1 ligado sem rodar, 2 rodando.
    /// </summary>
    public sealed record AntiCheatStatus(bool Uefi, bool SecureBoot, bool TpmPresent, bool TpmEnabled, string TpmSpec, int VbsStatus, bool Hvci)
    {
        public bool Tpm20 => TpmPresent && TpmEnabled && TpmSpec.StartsWith("2");
        /// <summary>Atende ao que Vanguard (Valorant no Windows 11), Javelin (Battlefield 6) e afins exigem para abrir.</summary>
        public bool KernelAcReady => SecureBoot && Tpm20;
    }

    public static AntiCheatStatus AntiCheat()
    {
        bool uefi = GamerAudit.IsUefi;
        bool sb = false;
        try { sb = uefi && ReadLmValue(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled") is 1; } catch (Exception ex) { AppLog.Warn("seguranca", ex); }
        var tpm = ReadTpm();
        var dg = ReadDeviceGuard();
        return new AntiCheatStatus(uefi, sb, tpm.Present, tpm.Enabled, tpm.Spec, dg.VbsStatus, dg.Hvci);
    }

    private static GamerCheck CheckLsa()
    {
        const string path = @"SYSTEM\CurrentControlSet\Control\Lsa";
        using var k = Registry.LocalMachine.OpenSubKey(path);
        bool on = k?.GetValue("RunAsPPL") is 1 or 2 || k?.GetValue("RunAsPPLBoot") is 1 or 2;
        return new GamerCheck
        {
            Id = "sec.lsa", Area = Area2, Title = "Proteção das senhas do Windows (LSA)", Weight = 4, NeedsRestart = true,
            Found = on ? "Ligada" : "Desligada", Level = on ? CheckLevel.Ok : CheckLevel.Warn,
            Advice = on ? "O processo que guarda as credenciais do Windows fica protegido contra leitura por outros programas."
                        : "Impede que programas leiam as senhas e tokens guardados na memória do Windows (técnica de ferramentas como o Mimikatz). " +
                          "Já vem ligada nas instalações novas do Windows 11. Vale depois de reiniciar.",
            Fix = on ? FixKind.None : FixKind.Auto, FixLabel = "LIGAR",
            AutoFix = s => SetReg(s, "sec.lsa", Registry.LocalMachine, path, "RunAsPPL", 2),
        };
    }

    private static BitLockerProbe ReadBitLockerStatus(string drive)
    {
        var rows = Wmi.Query("securityaudit", $"SELECT ProtectionStatus FROM Win32_EncryptableVolume WHERE DriveLetter = '{drive}'",
            o => o.Int("ProtectionStatus") ?? 0, out var err, @"\\.\root\CIMV2\Security\MicrosoftVolumeEncryption");
        if (err != null) return new BitLockerProbe(-1, err);
        return new BitLockerProbe(rows.Count > 0 ? rows[^1] : -1, null);
    }

    private static GamerCheck? CheckBitLocker(bool laptop, BitLockerProbe probe)
    {
        if (probe.Error != null) throw probe.Error;
        int status = probe.Status;
        bool on = status == 1;
        return new GamerCheck
        {
            Id = "sec.bitlocker", Area = Area2, Title = "Criptografia do disco", Weight = laptop ? 6 : 0,
            Found = status < 0 ? "Indisponível nesta edição do Windows" : on ? "BitLocker ligado" : "Desligada",
            Level = on ? CheckLevel.Ok : laptop ? CheckLevel.Warn : CheckLevel.Info,
            Advice = on ? "Se o PC ou o SSD for roubado, ninguém lê seus arquivos sem a sua conta ou a chave de recuperação."
                : laptop ? "Em notebook, criptografia é a proteção contra roubo: sem ela qualquer um tira o SSD e lê tudo, inclusive sessões salvas do navegador. " +
                           "Guarde a chave de recuperação na sua conta Microsoft."
                         : "Em desktop que fica em casa é opcional. Em SSDs modernos o impacto em jogos é desprezível.",
            Fix = on ? FixKind.None : FixKind.Settings, FixLabel = "ABRIR CONFIGURAÇÃO", FixTarget = "ms-settings:deviceencryption",
        };
    }

    private static GamerCheck CheckSystemRestore()
    {
        const string path = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
        const string pol = @"SOFTWARE\Policies\Microsoft\Windows NT\SystemRestore";
        bool srServiceDisabled = ReadLmValue(@"SYSTEM\CurrentControlSet\Services\srservice", "Start") is 4;
        bool disabledByPolicy = ReadLmValue(pol, "DisableSR") is 1 || ReadLmValue(pol, "DisableConfig") is 1;
        bool rpOff = ReadLmValue(path, "RPSessionInterval") is 0;
        int shadowCount = Wmi.Count("securityaudit", "SELECT Volume FROM Win32_ShadowStorage", out var shadowErr);
        bool vssConfigured = shadowErr != null || shadowCount > 0;
        bool off = srServiceDisabled || disabledByPolicy || rpOff || !vssConfigured;
        return new GamerCheck
        {
            Id = "sec.restore", Area = Area2, Title = "Proteção do sistema (pontos de restauração)", Weight = 4,
            Found = off ? "Desligada" : "Ligada", Level = off ? CheckLevel.Warn : CheckLevel.Ok,
            Advice = off ? "Sem pontos de restauração, um driver ou atualização ruim só se resolve formatando. Ocupa poucos GB."
                         : "Dá para voltar o Windows a um ponto anterior se algo der errado.",
            Fix = off ? FixKind.Auto : FixKind.None, FixLabel = "LIGAR",
            AutoFix = s =>
            {
                string sysDrive = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:";
                if (!Regex.IsMatch(sysDrive, @"^[A-Za-z]:$")) sysDrive = "C:";
                s.TweakBackup.TryAdd("sec.restore", "off");
                return Ps($"Enable-ComputerRestore -Drive '{sysDrive}\\' -ErrorAction Stop");
            },
        };
    }

    private static GamerCheck CheckAutorun()
    {
        const string path = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        bool on = ReadLmValue(path, "NoDriveTypeAutoRun") is 255;
        return new GamerCheck
        {
            Id = "sec.autorun", Area = Area2, Title = "AutoRun de pendrives e discos", Weight = 3,
            Found = on ? "Bloqueado em todas as unidades" : "Permitido em algumas unidades",
            Level = on ? CheckLevel.Ok : CheckLevel.Warn,
            Advice = on ? "Pendrives e discos não executam nada sozinhos ao conectar."
                        : "Bloqueia a execução automática ao plugar pendrives, HDs externos e discos: uma forma antiga, mas ainda usada, de espalhar vírus.",
            Fix = on ? FixKind.None : FixKind.Auto, FixLabel = "BLOQUEAR",
            AutoFix = s => SetReg(s, "sec.autorun", Registry.LocalMachine, path, "NoDriveTypeAutoRun", 255),
        };
    }

    // ================================================================== rede

    private static GamerCheck CheckSmb1()
    {
        // Cliente SMBv1 = serviço mrxsmb10 existe e não está desativado (Start 4).
        int? start = ReadLmValue(@"SYSTEM\CurrentControlSet\Services\mrxsmb10", "Start") as int?;
        int? server = ReadLmValue(@"SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters", "SMB1") as int?;
        bool on = (start is int st && st != 4) || server == 1;
        return new GamerCheck
        {
            Id = "sec.smb1", Area = Area3, Title = "Protocolo SMBv1 (usado pelo WannaCry)", Weight = 7, NeedsRestart = true,
            Found = on ? "Instalado" : "Desativado", Level = on ? CheckLevel.Bad : CheckLevel.Ok,
            Advice = on ? "Protocolo de compartilhamento de 1984, sem criptografia, explorado pelo WannaCry. Só é necessário para NAS ou impressoras muito antigos."
                        : "Protocolo antigo e inseguro desativado.",
            Fix = on ? FixKind.Auto : FixKind.None, FixLabel = "DESATIVAR",
            AutoFix = s =>
            {
                s.TweakBackup.TryAdd("sec.smb1", "on");
                return Ps("Disable-WindowsOptionalFeature -Online -FeatureName SMB1Protocol -NoRestart -ErrorAction Stop | Out-Null", 300_000);
            },
        };
    }

    private static GamerCheck CheckRdp()
    {
        const string path = @"SYSTEM\CurrentControlSet\Control\Terminal Server";
        bool on = ReadLmValue(path, "fDenyTSConnections") is 0;
        bool nla = ReadLmValue(path + @"\WinStations\RDP-Tcp", "UserAuthentication") is 1;
        return new GamerCheck
        {
            Id = "sec.rdp", Area = Area3, Title = "Área de Trabalho Remota", Weight = 6,
            Found = on ? $"Ligada{(nla ? "" : " e SEM autenticação em nível de rede")}" : "Desligada",
            Level = !on ? CheckLevel.Ok : nla ? CheckLevel.Warn : CheckLevel.Bad,
            Advice = on ? "Deixa o PC aceitando login remoto na porta 3389, alvo de ataques de força bruta. Desligue se você não acessa este PC de outro lugar."
                        : "O PC não aceita login remoto.",
            Fix = on ? FixKind.Auto : FixKind.None, FixLabel = "DESLIGAR",
            AutoFix = s => SetReg(s, "sec.rdp", Registry.LocalMachine, path, "fDenyTSConnections", 1),
        };
    }

    private static GamerCheck CheckRemoteAssist()
    {
        const string path = @"SYSTEM\CurrentControlSet\Control\Remote Assistance";
        bool on = ReadLmValue(path, "fAllowToGetHelp") is 1;
        return new GamerCheck
        {
            Id = "sec.assist", Area = Area3, Title = "Assistência Remota", Weight = 3,
            Found = on ? "Permitida" : "Bloqueada", Level = on ? CheckLevel.Warn : CheckLevel.Ok,
            Advice = on ? "Golpes de \"suporte técnico\" e de falsos administradores de jogos pedem para você abrir uma conexão remota. Desligue se não usa."
                        : "Ninguém pode pedir controle remoto deste PC pela Assistência Remota.",
            Fix = on ? FixKind.Auto : FixKind.None, FixLabel = "BLOQUEAR",
            AutoFix = s => SetReg(s, "sec.assist", Registry.LocalMachine, path, "fAllowToGetHelp", 0),
        };
    }

    [System.Runtime.InteropServices.DllImport("wlanapi.dll"), System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static extern int WlanOpenHandle(uint dwClientVersion, IntPtr pReserved, out uint pdwNegotiatedVersion, out IntPtr phClientHandle);
    [System.Runtime.InteropServices.DllImport("wlanapi.dll"), System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static extern int WlanCloseHandle(IntPtr hClientHandle, IntPtr pReserved);
    [System.Runtime.InteropServices.DllImport("wlanapi.dll"), System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static extern int WlanEnumInterfaces(IntPtr hClientHandle, IntPtr pReserved, out IntPtr ppInterfaceList);
    [System.Runtime.InteropServices.DllImport("wlanapi.dll"), System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static extern int WlanQueryInterface(IntPtr hClientHandle, ref Guid pInterfaceGuid, int opCode, IntPtr pReserved, out uint pdwDataSize, out IntPtr ppData, IntPtr pWlanOpcodeValueType);
    [System.Runtime.InteropServices.DllImport("wlanapi.dll"), System.Runtime.InteropServices.DefaultDllImportSearchPaths(System.Runtime.InteropServices.DllImportSearchPath.System32)]
    private static extern void WlanFreeMemory(IntPtr pMemory);

    private static GamerCheck? CheckWifi()
    {
        IntPtr client = IntPtr.Zero, listPtr = IntPtr.Zero;
        try
        {
            if (WlanOpenHandle(2, IntPtr.Zero, out _, out client) != 0 || client == IntPtr.Zero) return null;
            if (WlanEnumInterfaces(client, IntPtr.Zero, out listPtr) != 0 || listPtr == IntPtr.Zero) return null;
            int count = System.Runtime.InteropServices.Marshal.ReadInt32(listPtr, 0);
            const int headerSize = 8, itemSize = 532;
            for (int i = 0; i < count; i++)
            {
                IntPtr item = listPtr + headerSize + i * itemSize;
                int state = System.Runtime.InteropServices.Marshal.ReadInt32(item, 528);
                if (state != 1) continue; // wlan_interface_state_connected
                Guid iface = System.Runtime.InteropServices.Marshal.PtrToStructure<Guid>(item);
                if (WlanQueryInterface(client, ref iface, 7 /* wlan_intf_opcode_current_connection */, IntPtr.Zero, out uint size, out IntPtr data, IntPtr.Zero) != 0 || data == IntPtr.Zero || size < 640)
                    continue;
                try
                {
                    // WLAN_CONNECTION_ATTRIBUTES: isState@0(4), wlanConnectionMode@4(4), strProfileName@8(512), wlanAssociationAttributes@520: dot11Ssid(len@520:4, bytes@524:32) ...
                    // Offset de wlanSecurityAttributes = 520 + 88 = 608: bSecurityEnabled@608(4), bOneXEnabled@612(4), dot11AuthAlgorithm@616(4), dot11CipherAlgorithm@620(4)
                    int ssidLen = Math.Clamp(System.Runtime.InteropServices.Marshal.ReadInt32(data, 520), 0, 32);
                    byte[] ssidBytes = new byte[ssidLen];
                    if (ssidLen > 0) System.Runtime.InteropServices.Marshal.Copy(data + 524, ssidBytes, 0, ssidLen);
                    string ssid = Encoding.UTF8.GetString(ssidBytes);
                    if (string.IsNullOrWhiteSpace(ssid)) ssid = "Wi-Fi";
                    bool secEnabled = System.Runtime.InteropServices.Marshal.ReadInt32(data, 608) != 0;
                    int authAlgo = System.Runtime.InteropServices.Marshal.ReadInt32(data, 616);
                    int cipherAlgo = System.Runtime.InteropServices.Marshal.ReadInt32(data, 620);

                    var (level, label, advice) = ClassifyWifi(secEnabled, authAlgo, cipherAlgo);

                    return new GamerCheck
                    {
                        Id = "sec.wifi", Area = Area3, Title = "Segurança do Wi-Fi conectado", Weight = 6,
                        Found = $"{ssid} · {label}",
                        Level = level,
                        Advice = advice,
                    };
                }
                finally { WlanFreeMemory(data); }
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        finally
        {
            if (listPtr != IntPtr.Zero) try { WlanFreeMemory(listPtr); } catch { /* liberação de memória nativa de melhor esforço */ }
            if (client != IntPtr.Zero) try { WlanCloseHandle(client, IntPtr.Zero); } catch { /* fechamento do handle de melhor esforço */ }
        }
        return null;
    }

    private static SharesProbe ReadNetworkShares()
    {
        var shares = Wmi.Query("securityaudit", "SELECT Name, Path, Type FROM Win32_Share", o =>
        {
            string name = o.RawStr("Name") ?? "";
            return !name.EndsWith("$") && (o.UInt("Type") ?? 0u) == 0 ? $"{name} ({o.Raw("Path")})" : null;
        }, out var err).Where(s => s != null).Select(s => s!).ToList();
        return err != null ? new SharesProbe(null, err) : new SharesProbe(shares, null);
    }

    private static GamerCheck CheckShares(SharesProbe probe)
    {
        if (probe.Error != null) throw probe.Error;
        var shares = probe.Shares ?? new List<string>();
        return new GamerCheck
        {
            Id = "sec.shares", Area = Area3, Title = "Pastas compartilhadas na rede", Weight = 0,
            Found = shares.Count == 0 ? "Nenhuma" : string.Join(", ", shares),
            Level = shares.Count == 0 ? CheckLevel.Ok : CheckLevel.Info,
            Advice = shares.Count == 0 ? "Nenhuma pasta deste PC está aberta para a rede."
                : "Essas pastas podem ser abertas por outros aparelhos da rede. Em redes públicas (faculdade, LAN house, hotel) isso expõe seus arquivos. " +
                  "Remova o que não usa: botão direito na pasta → Propriedades → Compartilhamento.",
        };
    }

    // ================================================================== contas

    private static GuestProbe ReadGuestAccount()
    {
        var rows = Wmi.Query("securityaudit", "SELECT Name, Disabled, SID FROM Win32_UserAccount WHERE LocalAccount = TRUE",
            o => (Name: o.RawStr("Name"), Disabled: o.Bool("Disabled") == true, Sid: o.RawStr("SID")), out var err);
        if (err != null) return new GuestProbe(null, true, err);
        string? name = null; bool disabled = true;
        foreach (var row in rows)
            if (row.Sid?.EndsWith("-501") == true) { name = row.Name; disabled = row.Disabled; }
        return new GuestProbe(name, disabled, null);
    }

    private static GamerCheck? CheckGuest(GuestProbe probe)
    {
        if (probe.Error != null) throw probe.Error;
        string? name = probe.Name; bool disabled = probe.Disabled;
        if (name == null) return null;
        return new GamerCheck
        {
            Id = "sec.guest", Area = Area4, Title = "Conta Convidado", Weight = 5,
            Found = disabled ? "Desativada" : $"\"{name}\" ATIVA", Level = disabled ? CheckLevel.Ok : CheckLevel.Bad,
            Advice = disabled ? "Ninguém entra no PC sem conta." : "A conta Convidado não tem senha: qualquer um entra no PC e acessa a rede por ela.",
            Fix = disabled ? FixKind.None : FixKind.Auto, FixLabel = "DESATIVAR",
            AutoFix = s =>
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^[\p{L}\p{N} ._-]{1,20}\z"))
                    return "Nome de conta Convidado inválido.";
                s.TweakBackup.TryAdd("sec.guest", name);
                var (code, output) = Run(Infrastructure.ProcessRunner.SystemTool("net.exe"), $"user \"{name}\" /active:no", 15_000);
                return code == 0 ? "" : Tail(output);
            },
        };
    }

    internal static (CheckLevel Level, string Label, string Advice) ClassifyWifi(bool secEnabled, int authAlgo, int cipherAlgo)
    {
        if (!secEnabled || (authAlgo == 1 /* OPEN */ && cipherAlgo == 0 /* NONE */))
            return (CheckLevel.Bad, "Aberta (sem senha)", "Rede aberta: qualquer pessoa próxima vê seu tráfego que não for criptografado. Evite logar em contas sem VPN.");
        if (authAlgo == 2 /* SHARED */ || cipherAlgo is 1 or 5 or 0x101 /* WEP/WEP40/WEP104 */)
            return (CheckLevel.Bad, "WEP", "WEP é quebrado em minutos. Troque para WPA2 ou WPA3 nas configurações do roteador.");
        if (authAlgo is 3 or 4 or 5 /* WPA/PSK legacy */ || cipherAlgo == 2 /* TKIP */)
            return (CheckLevel.Warn, "WPA/TKIP", "WPA/TKIP é antigo e fraco; troque para WPA2 (AES/CCMP) ou WPA3 no roteador.");
        if (authAlgo == 10 /* OWE */)
            return (CheckLevel.Warn, "OWE (aberta criptografada)", "Rede aberta com OWE: tráfego criptografado no ar, mas sem senha nem autenticação de rede.");
        if (authAlgo is 8 or 9 or 11 /* WPA3/SAE/Enterprise 192 */)
            return (CheckLevel.Ok, "WPA3", "WPA3: o padrão mais seguro.");
        return (CheckLevel.Ok, "WPA2", "Rede protegida por senha (WPA2). Se o roteador oferecer, WPA3 é ainda mais seguro.");
    }

    private static GamerCheck Check2fa() => new()
    {
        Id = "sec.2fa", Area = Area4, Title = "Contas de jogos com verificação em duas etapas", Weight = 0, Level = CheckLevel.Info,
        Found = "Verifique em cada plataforma",
        Advice = "O app não consegue ver suas contas, mas é a proteção que mais evita perder inventário e skins: ative o Steam Guard no celular, " +
                 "a autenticação de dois fatores no Discord, Epic, Riot, Battle.net, EA e Xbox, e use senhas diferentes em cada uma. " +
                 "Desconfie de \"ganhe skins\", \"teste meu jogo\" e links de \"denúncia\" no Discord: são os golpes mais comuns de roubo de conta.",
        Fix = FixKind.Settings, FixLabel = "STEAM GUARD", FixTarget = "https://store.steampowered.com/twofactor/manage",
    };

    // ================================================================== BIOS

    private static string BiosSecurityGuide(string what)
    {
        var (maker, model) = OcCheck.Motherboard();
        bool giga = maker.Contains("Gigabyte", StringComparison.OrdinalIgnoreCase);
        bool asus = maker.Contains("ASUS", StringComparison.OrdinalIgnoreCase);
        bool msi = maker.Contains("Micro-Star", StringComparison.OrdinalIgnoreCase) || maker.Contains("MSI", StringComparison.OrdinalIgnoreCase);
        var l = new List<string> { $"Placa-mãe: {(maker + " " + model).Trim()}", "", "1. Entre na BIOS (botão \"Reiniciar na BIOS\" abaixo, ou Delete/F2 ao ligar). F7 abre o modo avançado." };
        if (what == "secureboot")
        {
            l.Add("2. " + (asus ? "Boot → Secure Boot → OS Type: Windows UEFI mode"
                         : msi ? "Settings → Security → Secure Boot → Secure Boot: Enabled"
                         : giga ? "Boot → CSM Support: Disabled e Secure Boot: Enabled"
                         : "Boot ou Security → Secure Boot: Enabled (com CSM desligado)"));
            l.Add("3. Se pedir, escolha \"Install default Secure Boot keys\" / \"Restore Factory Keys\".");
            l.Add("4. F10 para salvar. O Windows precisa estar instalado em modo UEFI (o diagnóstico avisa se não estiver).");
        }
        else
        {
            l.Add("2. " + (asus ? "Advanced → PCH-FW Configuration → PTT: Enable (Intel) ou Advanced → AMD fTPM configuration → Firmware TPM (AMD)"
                         : msi ? "Settings → Security → Trusted Computing → Security Device Support: Enable · AMD fTPM switch / Intel PTT"
                         : giga ? "Settings → Miscellaneous → Intel Platform Trust Technology (PTT) / AMD CPU fTPM: Enabled"
                         : "procure TPM, fTPM, PTT ou \"Security Device\" nos menus Security/Advanced"));
            l.Add("3. F10 para salvar.");
        }
        return string.Join("\n", l);
    }

    // ================================================================== desfazer

    /// <summary>Volta tudo que o SHIELD mudou (as cópias "sec." em TweakBackup).</summary>
    public static IReadOnlyList<string> RestoreAll(AppSettings s) =>
        RestoreAll(s, RealShieldRestoreOps.Instance);

    internal static IReadOnlyList<string> RestoreAll(AppSettings s, IShieldRestoreOps ops)
    {
        var failed = RestoreAllCore(s, (key, prev) => RestoreOne(key, prev, s, ops));
        s.Save();
        return failed;
    }

    internal interface IShieldRestoreOps
    {
        string? SetFirewallOff(string netshProfile);
        bool IsFirewallOff(string netshProfile);
        string? SetPua(int pua);
        int ReadPua();
        string? EnableSmb1();
        bool IsSmb1EnabledOrPending();
        string? DisableSystemRestore(string sysDrive);
        bool IsSystemRestoreDisabled();
        string? EnableGuest(string accountName);
        bool IsGuestActive(string accountName);
        string? DeleteFirewallRule(string ruleName);
        bool FirewallRuleExists(string ruleName);
    }

    private sealed class RealShieldRestoreOps : IShieldRestoreOps
    {
        public static readonly RealShieldRestoreOps Instance = new();

        public string? SetFirewallOff(string netshProfile) =>
            ExitProblem(Run(Infrastructure.ProcessRunner.SystemTool("netsh.exe"), $"advfirewall set {netshProfile} state off", 30_000));

        public bool IsFirewallOff(string netshProfile)
        {
            string? regKey = FirewallProfiles.FirstOrDefault(p => p.Netsh == netshProfile).Key;
            if (string.IsNullOrEmpty(regKey)) return false;
            const string root = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\";
            const string policyRoot = @"SOFTWARE\Policies\Microsoft\WindowsFirewall\";
            return ReadLmValue(root + regKey, "EnableFirewall") is 0
                || ReadLmValue(policyRoot + regKey, "EnableFirewall") is 0;
        }

        public string? SetPua(int pua) => NullIfEmpty(Ps($"Set-MpPreference -PUAProtection {pua}"));
        public int ReadPua() => MpPreference("PUAProtection");

        public string? EnableSmb1() =>
            NullIfEmpty(Ps("Enable-WindowsOptionalFeature -Online -FeatureName SMB1Protocol -NoRestart -All | Out-Null", 300_000));

        public bool IsSmb1EnabledOrPending()
        {
            int? start = ReadLmValue(@"SYSTEM\CurrentControlSet\Services\mrxsmb10", "Start") as int?;
            int? server = ReadLmValue(@"SYSTEM\CurrentControlSet\Services\LanmanServer\Parameters", "SMB1") as int?;
            if ((start is int st && st != 4) || server == 1) return true;
            string state = Ps("(Get-WindowsOptionalFeature -Online -FeatureName SMB1Protocol -ErrorAction SilentlyContinue).State", 20_000, returnOutput: true).Trim();
            return state.Equals("Enabled", StringComparison.OrdinalIgnoreCase)
                || state.Equals("EnablePending", StringComparison.OrdinalIgnoreCase);
        }

        public string? DisableSystemRestore(string sysDrive) =>
            NullIfEmpty(Ps($"Disable-ComputerRestore -Drive '{sysDrive}\\' -ErrorAction SilentlyContinue"));

        public bool IsSystemRestoreDisabled()
        {
            const string path = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore";
            const string pol = @"SOFTWARE\Policies\Microsoft\Windows NT\SystemRestore";
            return ReadLmValue(@"SYSTEM\CurrentControlSet\Services\srservice", "Start") is 4
                || ReadLmValue(pol, "DisableSR") is 1
                || ReadLmValue(pol, "DisableConfig") is 1
                || ReadLmValue(path, "RPSessionInterval") is 0
                || Wmi.Count("securityaudit", "SELECT Volume FROM Win32_ShadowStorage", out var err) == 0 && err == null;
        }

        public string? EnableGuest(string accountName) =>
            ExitProblem(Run(Infrastructure.ProcessRunner.SystemTool("net.exe"), $"user \"{accountName}\" /active:yes", 15_000));

        public bool IsGuestActive(string accountName)
        {
            var probe = ReadGuestAccount();
            return probe.Error == null && !probe.Disabled && string.Equals(probe.Name, accountName, StringComparison.OrdinalIgnoreCase);
        }

        public string? DeleteFirewallRule(string ruleName) =>
            ExitProblem(Run(Infrastructure.ProcessRunner.SystemTool("netsh.exe"), $"advfirewall firewall delete rule name=\"{ruleName}\"", 15_000));

        public bool FirewallRuleExists(string ruleName)
        {
            var (code, _) = Run(Infrastructure.ProcessRunner.SystemTool("netsh.exe"), $"advfirewall firewall show rule name=\"{ruleName}\"", 15_000);
            return code == 0;
        }
    }

    /// <summary>O laço da restauração, sem gravar o settings.json e com a ação por item à parte (os testes não mexem no Windows).</summary>
    internal static IReadOnlyList<string> RestoreAllCore(AppSettings s, Func<string, string?, string?> restoreOne)
    {
        var failed = new List<string>();
        foreach (var (key, prev) in s.TweakBackup
            .Where(kv => Core.Performance.RecoveryCenter.GroupOf(kv.Key) == Core.Performance.RecoveryCenter.Shield)
            .ToList())
        {
            // A cópia do valor original só sai quando o Windows aceitou e a releitura confirmou: se falhar, fica para outra tentativa.
            string? problem;
            try { problem = restoreOne(key, prev); }
            catch (Exception ex) { problem = $"{ex.GetType().Name}: {ex.Message}"; }
            if (problem == null) { s.TweakBackup.Remove(key); continue; }
            Infrastructure.AppLog.Error("restaurar", $"{key}: {problem}");
            if (RestoreLabel(key) is var label && !failed.Contains(label)) failed.Add(label);
        }
        return failed;
    }

    /// <summary>null = restaurado e confirmado por releitura; texto = o motivo da falha.</summary>
    internal static string? RestoreOne(string key, string? prev, AppSettings s) =>
        RestoreOne(key, prev, s, RealShieldRestoreOps.Instance);

    internal static string? RestoreOne(string key, string? prev, AppSettings s, IShieldRestoreOps ops)
    {
        // Os valores vêm do settings.json: só aceita o formato esperado, nunca texto livre num comando.
        if (key.StartsWith("sec.firewall.", StringComparison.Ordinal))
        {
            string profile = key["sec.firewall.".Length..];
            if (profile is not ("domainprofile" or "privateprofile" or "publicprofile"))
                return $"Perfil de firewall inválido na cópia: {profile}";
            if (ops.SetFirewallOff(profile) is string err) return err;
            return ops.IsFirewallOff(profile) ? null : $"Releitura não confirmou firewall desligado em {profile}.";
        }
        if (key == "sec.pua")
        {
            if (!int.TryParse(prev, out int pua) || pua is < 0 or > 2)
                return $"Valor PUA inválido na cópia: {prev}";
            if (ops.SetPua(pua) is string err) return err;
            return ops.ReadPua() == pua ? null : $"Releitura de PUAProtection não confirmou valor {pua}.";
        }
        if (key == "sec.smb1")
        {
            if (ops.EnableSmb1() is string err) return err;
            return ops.IsSmb1EnabledOrPending() ? null : "Releitura não confirmou reativação do SMBv1.";
        }
        if (key == "sec.restore")
        {
            string sysDrive = Path.GetPathRoot(Environment.SystemDirectory)?.TrimEnd('\\') ?? "C:";
            if (!Regex.IsMatch(sysDrive, @"^[A-Za-z]:$")) sysDrive = "C:";
            if (ops.DisableSystemRestore(sysDrive) is string err) return err;
            return ops.IsSystemRestoreDisabled() ? null : "Releitura não confirmou desativação da Restauração do Sistema.";
        }
        if (key == "sec.guest")
        {
            if (prev == null || !Regex.IsMatch(prev, @"^[\p{L}\p{N} ._-]{1,20}\z"))
                return "Nome de conta Convidado inválido na cópia.";
            if (ops.EnableGuest(prev) is string err) return err;
            return ops.IsGuestActive(prev) ? null : $"Releitura não confirmou conta '{prev}' ativa.";
        }
        if (key.StartsWith("guardian.fw.", StringComparison.Ordinal))
        {
            if (prev == null || !Regex.IsMatch(prev, @"^[A-Za-z0-9._-]{4,80}\z"))
                return "Nome de regra de firewall inválido na cópia.";
            if (ops.DeleteFirewallRule(prev) is string err) return err;
            return !ops.FirewallRuleExists(prev) ? null : $"Releitura confirmou que a regra '{prev}' ainda existe.";
        }
        if (key == "guardian.proxy")
        {
            RestoreReg(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", "ProxyEnable", prev);
            return VerifyReg(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", "ProxyEnable", prev);
        }
        if (key == "guardian.proxy.pac")
        {
            RestoreReg(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", "AutoConfigURL", prev);
            return VerifyReg(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Internet Settings", "AutoConfigURL", prev);
        }
        if (RestoreLegacySchedulerKey(key, s, out string? schedProblem)) return schedProblem;
        if (RegBackups.TryGetValue(key, out var r))
        {
            RestoreReg(r.Hive, r.Path, r.Name, prev);
            return VerifyReg(r.Hive, r.Path, r.Name, prev);
        }
        return $"Chave desconhecida sem restaurador: {key}";
    }

    private static bool RestoreLegacySchedulerKey(string key, AppSettings s, out string? problem)
    {
        problem = null;
        if (key is not ("sec.sched.w32" or "sec.sched.gpu")) return false;
        if (s.TweakBackup.GetValueOrDefault(key) is not { } previous) return false;
        var (sub, name) = key == "sec.sched.w32"
            ? (@"SYSTEM\CurrentControlSet\Control\PriorityControl", "Win32PrioritySeparation")
            : (@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile\Tasks\Games", "GPU Priority");
        if (previous == "<ausente>")
        {
            using var k = Registry.LocalMachine.OpenSubKey(sub, writable: true);
            k?.DeleteValue(name, throwOnMissingValue: false);
        }
        else if (previous.StartsWith("d:", StringComparison.Ordinal) && int.TryParse(previous[2..], out int v))
        {
            using var k = Registry.LocalMachine.CreateSubKey(sub);
            k.SetValue(name, v, RegistryValueKind.DWord);
        }
        else { problem = $"Cópia inválida para {key}"; return true; }
        problem = VerifyReg(Registry.LocalMachine, sub, name, previous);
        return true;
    }

    private static string? NullIfEmpty(string error) => error.Length == 0 ? null : error;

    internal static bool IsKnownBackupKey(string key) =>
        key.StartsWith("sec.firewall.", StringComparison.Ordinal)
        || key.StartsWith("guardian.fw.", StringComparison.Ordinal)
        || key is "sec.pua" or "sec.smb1" or "sec.restore" or "sec.guest"
               or "guardian.proxy" or "guardian.proxy.pac"
               or "sec.sched.w32" or "sec.sched.gpu"
        || RegBackups.ContainsKey(key);

    private static string? ExitProblem((int Code, string Output) r) => r.Code == 0 ? null : $"código {r.Code}: {Tail(r.Output)}";

    internal static string RestoreLabel(string key) => key switch
    {
        _ when key.StartsWith("sec.firewall.") => "Firewall do Windows",
        "sec.pua" => "Proteção contra aplicativos indesejados",
        "sec.smb1" => "SMB 1.0",
        "sec.guest" => "Conta de convidado",
        "sec.smartscreen" or "sec.smartscreen.pol" => "SmartScreen",
        "sec.uac.lua" or "sec.uac.prompt" => "Controle de Conta de Usuário (UAC)",
        "sec.lsa" => "Proteção da LSA",
        _ when key.StartsWith("guardian.fw.") => "Regra de Firewall do Guardião",
        "guardian.proxy" or "guardian.proxy.pac" => "Proxy de usuário",
        _ => key,
    };

    // ================================================================== auxiliares

    private static object? ReadLmValue(string path, string name)
    {
        using var k = Registry.LocalMachine.OpenSubKey(path);
        return k?.GetValue(name);
    }

    private static bool LmKeyExists(string path)
    {
        using var k = Registry.LocalMachine.OpenSubKey(path);
        return k != null;
    }

    private static readonly Dictionary<string, (RegistryKey Hive, string Path, string Name)> RegBackups = new();

    private static string SetReg(AppSettings s, string key, RegistryKey hive, string path, string name, object value)
    {
        RegBackups[key] = (hive, path, name);
        using (var k = hive.OpenSubKey(path))
            if (!s.TweakBackup.ContainsKey(key))
                s.TweakBackup[key] = k?.GetValue(name) switch { null => "<ausente>", int i => $"d:{i}", var o => $"s:{o}" };
        using var w = hive.CreateSubKey(path);
        if (value is int iv) w.SetValue(name, iv, RegistryValueKind.DWord); else w.SetValue(name, value.ToString()!, RegistryValueKind.String);
        s.Save();
        return "";
    }

    private static void RestoreReg(RegistryKey hive, string path, string name, string? prev)
    {
        using var k = hive.CreateSubKey(path);
        if (prev is null or "<ausente>") k.DeleteValue(name, false);
        else if (prev.StartsWith("d:")) k.SetValue(name, int.Parse(prev[2..]), RegistryValueKind.DWord);
        else k.SetValue(name, prev.StartsWith("s:") ? prev[2..] : prev, RegistryValueKind.String);
    }

    private static string? VerifyReg(RegistryKey hive, string path, string name, string? prev)
    {
        using var k = hive.OpenSubKey(path, writable: false);
        object? actual = k?.GetValue(name);
        if (prev is null or "<ausente>")
            return actual == null ? null : $"valor {name} permaneceu presente";
        if (prev.StartsWith("d:", StringComparison.Ordinal))
            return int.TryParse(prev[2..], out int iv) && actual is int av && av == iv ? null : $"valor {name} não voltou para {prev[2..]}";
        string expected = prev.StartsWith("s:", StringComparison.Ordinal) ? prev[2..] : prev;
        return string.Equals(actual?.ToString(), expected, StringComparison.Ordinal) ? null : $"valor {name} não voltou para '{expected}'";
    }

    /// <summary>Registra de antemão onde fica cada valor, para "Desfazer" funcionar mesmo depois de reabrir o app.</summary>
    static SecurityAudit()
    {
        RegBackups["sec.smartscreen"] = (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", "SmartScreenEnabled");
        RegBackups["sec.smartscreen.pol"] = (Registry.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableSmartScreen");
        RegBackups["sec.uac.lua"] = (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA");
        RegBackups["sec.uac.prompt"] = (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "ConsentPromptBehaviorAdmin");
        RegBackups["sec.lsa"] = (Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Lsa", "RunAsPPL");
        RegBackups["sec.autorun"] = (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Explorer", "NoDriveTypeAutoRun");
        RegBackups["sec.rdp"] = (Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Terminal Server", "fDenyTSConnections");
        RegBackups["sec.assist"] = (Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Remote Assistance", "fAllowToGetHelp");
    }

    /// <summary>
    /// Roda um comando PowerShell. Devolve "" se deu certo, ou a mensagem de erro (ou a saída, com returnOutput).
    /// Só a saída padrão é lida como resultado: o PowerShell escreve o progresso (CLIXML "#&lt; CLIXML…") na saída de erro
    /// quando ela está redirecionada, e misturar as duas corrompia o JSON e os "deu certo".
    /// </summary>
    internal static string Ps(string script, int timeoutMs = 60_000, bool returnOutput = false)
    {
        string body = returnOutput ? script : $"try {{ {script}; 'TGOK' }} catch {{ $_.Exception.Message }}";
        string wrapped = "$ProgressPreference='SilentlyContinue'; $WarningPreference='SilentlyContinue'; " +
                         "[Console]::OutputEncoding=[Text.Encoding]::UTF8; " + body;
        var (code, stdout, stderr) = RunSplit(Infrastructure.ProcessRunner.SystemTool("powershell.exe"),
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(wrapped)), timeoutMs);
        if (returnOutput) return stdout;
        string o = stdout.Trim();
        if (o.EndsWith("TGOK")) return "";
        string err = o.Length > 0 ? o : CleanStderr(stderr);
        return err.Length > 0 ? Tail(err) : $"PowerShell terminou com o código {code}";
    }

    /// <summary>Tira o CLIXML de progresso da saída de erro do PowerShell, deixando só mensagens legíveis.</summary>
    private static string CleanStderr(string e)
    {
        if (!e.Contains("CLIXML")) return e.Trim();
        var msgs = Regex.Matches(e, @"<S S=""Error"">(.*?)</S>").Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Replace("_x000D__x000A_", " ")));
        return string.Join(" ", msgs).Trim();
    }

    internal static (int Code, string Output) Run(string exe, string args, int timeoutMs)
    {
        var (code, o, e) = RunSplit(exe, args, timeoutMs);
        return (code, o + e);
    }

    /// <summary>Para quem já roda fora da janela. Não prende a thread da janela numa troca de contexto: RunSplitAsync usa ConfigureAwait(false).</summary>
    internal static (int Code, string Stdout, string Stderr) RunSplit(string exe, string args, int timeoutMs) =>
        RunSplitAsync(exe, args, timeoutMs).GetAwaiter().GetResult();

    /// <summary>
    /// Prazo, encerramento da árvore e leitura das saídas ficam no ProcessRunner. Aqui só o formato que os diagnósticos esperam:
    /// vencido o prazo, o erro é "tempo esgotado" e o código é -1 (ou o real, se o programa em si já tinha terminado).
    /// </summary>
    internal static async Task<(int Code, string Stdout, string Stderr)> RunSplitAsync(string exe, string args, int timeoutMs)
    {
        var encoding = Path.GetFileName(exe).StartsWith("powershell", StringComparison.OrdinalIgnoreCase) ? Encoding.UTF8 : null;
        var r = await Infrastructure.ProcessRunner.RunSplitAsync(exe, args, TimeSpan.FromMilliseconds(timeoutMs), encoding).ConfigureAwait(false);
        return r.TimedOut ? (r.Code, "", "tempo esgotado") : (r.Code, r.Stdout, r.Stderr);
    }

    private static string Tail(string s)
    {
        s = s.Trim();
        return s.Length > 240 ? "…" + s[^240..] : s;
    }
}
