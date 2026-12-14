using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using ThgOptimization.Infrastructure;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Só pastas temporárias: nenhum teste aqui pode tocar em %ProgramData%\tHgOptimization.</summary>
public class SecureFolderTests : IDisposable
{
    private const string Trusted = "D:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;0x1200a9;;;BU)";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "thg-securefolder-" + Guid.NewGuid().ToString("N"));
    private readonly string _log;

    public SecureFolderTests()
    {
        _log = _root + ".log";
        AppLog.UseFile(_log);
    }

    public void Dispose()
    {
        try { File.Delete(_log); } catch { }
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
    }

    private static DirectorySecurity Sddl(string sddl)
    {
        var sec = new DirectorySecurity();
        sec.SetSecurityDescriptorSddlForm(sddl);
        return sec;
    }

    private static FileSecurity FileSddl(string sddl)
    {
        var sec = new FileSecurity();
        sec.SetSecurityDescriptorSddlForm(sddl);
        return sec;
    }

    private static void Nothing(string _) { }

    [Theory]
    [InlineData("S-1-5-18", true)]                 // LocalSystem
    [InlineData("S-1-5-32-544", true)]             // BuiltinAdministrators
    [InlineData("S-1-5-21-1-2-3-500", true)]       // Administrador interno (RID 500)
    [InlineData("S-1-5-21-1-2-3-1001", false)]     // Conta comum de usuário (mesmo se no grupo Administradores)
    [InlineData("S-1-5-32-545", false)]            // BuiltinUsers
    public void Dono_confiavel_aceita_apenas_system_administradores_e_rid500(string sidStr, bool expected)
    {
        Assert.Equal(expected, SecureFolder.IsTrustedOwnerSid(new SecurityIdentifier(sidStr)));
    }

    [Theory]
    [InlineData("O:BAD:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)(A;ID;0x1200a9;;;BU)")]
    [InlineData("O:SYD:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)(A;ID;0x1200a9;;;BU)")]
    public void Regras_de_filho_corretas_passam(string sddl)
    {
        var currentUser = new SecurityIdentifier("S-1-5-21-1-2-3-1001");
        Assert.Equal(SecureFolder.ChildAclAction.Ok, SecureFolder.InspectChildAcl(FileSddl(sddl), currentUser).Action);
        Assert.Null(SecureFolder.FindChildAclProblem(FileSddl(sddl)));
    }

    [Fact]
    public void Filho_reparse_point_e_recusado()
    {
        var currentUser = new SecurityIdentifier("S-1-5-21-1-2-3-1001");
        var check = SecureFolder.InspectChildAcl(FileSddl("O:BAD:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)"), currentUser, isReparsePoint: true);
        Assert.Equal(SecureFolder.ChildAclAction.Quarantine, check.Action);
        Assert.Contains("atalho", check.Detail);
    }

    // Caso 1: dona = usuário atual, só regras herdadas -> corrigir dona (não quarentena)
    [Fact]
    public void Filho_dona_usuario_atual_com_regras_herdadas_corrige_dona_e_mantem_pasta()
    {
        var currentUser = new SecurityIdentifier("S-1-5-21-1-2-3-1001");
        var sec = FileSddl("O:S-1-5-21-1-2-3-1001D:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)(A;ID;0x1200a9;;;BU)");

        var check = SecureFolder.InspectChildAcl(sec, currentUser);
        Assert.Equal(SecureFolder.ChildAclAction.FixOwner, check.Action);

        // Fluxo em pasta temporária: 1ª abertura corrige dona para Administradores, relê e registra no AppLog; pasta é mantida.
        string dir = Path.Combine(_root, "pasta");
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, "settings.json");
        File.WriteAllText(file, "{}");

        var simulated = FileSddl("O:S-1-5-21-1-2-3-1001D:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)");
        int setCalls = 0;
        string? problem = SecureFolder.EnsureChildrenOrFindProblem(
            new DirectoryInfo(dir),
            currentUser,
            (_, newOwner) => { setCalls++; simulated.SetOwner(newOwner); },
            _ => simulated);

        Assert.Null(problem);
        Assert.Equal(1, setCalls);
        Assert.True(Directory.Exists(dir));
        Assert.Empty(Directory.GetDirectories(_root, "*.nao-confiavel-*"));
        string log = File.ReadAllText(_log);
        Assert.Contains("[secure-folder]", log);
        Assert.Contains("settings.json", log);
        Assert.Contains(currentUser.Value, log);
    }

    // Caso 2: dona = usuário, regras protegidas dando FullControl ao usuário -> quarentena
    [Fact]
    public void Filho_dona_usuario_com_regras_protegidas_fullcontrol_vai_para_quarentena()
    {
        var currentUser = new SecurityIdentifier("S-1-5-21-1-2-3-1001");
        var sec = FileSddl("O:S-1-5-21-1-2-3-1001D:P(A;;FA;;;S-1-5-21-1-2-3-1001)(A;;FA;;;SY)(A;;FA;;;BA)");

        var check = SecureFolder.InspectChildAcl(sec, currentUser);
        Assert.Equal(SecureFolder.ChildAclAction.Quarantine, check.Action);
        Assert.Contains("protegidas", check.Detail);
    }

    // Caso 3: dona = Administradores, regra explícita dando escrita a Users -> quarentena
    [Fact]
    public void Filho_dona_administradores_com_regra_explicita_de_escrita_para_users_vai_para_quarentena()
    {
        var currentUser = new SecurityIdentifier("S-1-5-21-1-2-3-1001");
        var sec = FileSddl("O:BAD:AI(A;;FW;;;BU)(A;ID;FA;;;SY)(A;ID;FA;;;BA)");

        var check = SecureFolder.InspectChildAcl(sec, currentUser);
        Assert.Equal(SecureFolder.ChildAclAction.Quarantine, check.Action);
        Assert.Contains("regra explícita", check.Detail);
    }

    // Regra f: dona = usuário atual, regra herdada dando escrita a não privilegiado -> quarentena (nunca aceita em d)
    [Fact]
    public void Filho_dona_usuario_atual_com_regra_herdada_de_escrita_vai_para_quarentena()
    {
        var currentUser = new SecurityIdentifier("S-1-5-21-1-2-3-1001");
        var sec = FileSddl("O:S-1-5-21-1-2-3-1001D:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)(A;ID;FW;;;BU)");

        var check = SecureFolder.InspectChildAcl(sec, currentUser);
        Assert.Equal(SecureFolder.ChildAclAction.Quarantine, check.Action);
        Assert.Contains("regra herdada", check.Detail);
    }

    // Caso 4: dona = outro usuário -> quarentena
    [Fact]
    public void Filho_dona_outro_usuario_vai_para_quarentena()
    {
        var currentUser = new SecurityIdentifier("S-1-5-21-1-2-3-1001");
        var sec = FileSddl("O:S-1-5-21-9-9-9-1002D:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)");

        var check = SecureFolder.InspectChildAcl(sec, currentUser);
        Assert.Equal(SecureFolder.ChildAclAction.Quarantine, check.Action);
        Assert.Contains("dona", check.Detail);
    }

    // Caso 5: tudo certo (dona Administradores, só herdadas) -> nada muda
    [Fact]
    public void Filho_dona_administradores_so_herdadas_nada_muda()
    {
        var currentUser = new SecurityIdentifier("S-1-5-21-1-2-3-1001");
        var sec = FileSddl("O:BAD:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)");

        var check = SecureFolder.InspectChildAcl(sec, currentUser);
        Assert.Equal(SecureFolder.ChildAclAction.Ok, check.Action);
    }

    // Caso 6: segunda abertura depois do caso 1 (após troca de dona para Administradores) -> nada muda
    [Fact]
    public void Segunda_abertura_apos_troca_de_dona_nao_altera_nada()
    {
        var currentUser = new SecurityIdentifier("S-1-5-21-1-2-3-1001");
        string dir = Path.Combine(_root, "pasta2");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{}");

        var simulated = FileSddl("O:S-1-5-21-1-2-3-1001D:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)");
        int setCalls = 0;

        // 1ª abertura: troca dona para BA
        Assert.Null(SecureFolder.EnsureChildrenOrFindProblem(
            new DirectoryInfo(dir), currentUser,
            (_, newOwner) => { setCalls++; simulated.SetOwner(newOwner); },
            _ => simulated));
        Assert.Equal(1, setCalls);

        // 2ª abertura: já é BA, nada muda e nenhum aviso extra é gravado
        long logLenAfterFirst = new FileInfo(_log).Length;
        Assert.Null(SecureFolder.EnsureChildrenOrFindProblem(
            new DirectoryInfo(dir), currentUser,
            (_, newOwner) => { setCalls++; simulated.SetOwner(newOwner); },
            _ => simulated));
        Assert.Equal(1, setCalls);
        Assert.Equal(logLenAfterFirst, new FileInfo(_log).Length);
        Assert.Equal(SecureFolder.ChildAclAction.Ok, SecureFolder.InspectChildAcl(simulated, currentUser).Action);
    }

    [Fact]
    public void Filho_quando_troca_ou_releitura_falha_reprova_a_pasta()
    {
        var currentUser = new SecurityIdentifier("S-1-5-21-1-2-3-1001");
        string dir = Path.Combine(_root, "pasta-falha");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "settings.json"), "{}");

        var simulated = FileSddl("O:S-1-5-21-1-2-3-1001D:AI(A;ID;FA;;;SY)(A;ID;FA;;;BA)");
        // Simula troca que não persistiu na releitura (dona continua sendo o usuário): deve reprovar para ir à quarentena.
        string? problem = SecureFolder.EnsureChildrenOrFindProblem(
            new DirectoryInfo(dir), currentUser,
            (_, _) => { },
            _ => simulated);
        Assert.NotNull(problem);
        Assert.Contains("não confirmada", problem);
    }

    [Theory]
    [InlineData("O:BA" + Trusted)]
    [InlineData("O:SY" + Trusted)]
    public void Regras_corretas_passam(string sddl) => Assert.Null(SecureFolder.FindAclProblem(Sddl(sddl)));

    [Theory]
    [InlineData("O:BU" + Trusted, "dona")] // grupo comum como dono
    [InlineData("O:S-1-5-21-1-2-3-1001" + Trusted, "dona")] // a conta do próprio usuário: sem elevação, ela reescreveria as regras
    [InlineData("O:BAD:AI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)", "herdam")]
    [InlineData("O:BAD:PAI(A;OICI;FA;;;SY)", "faltam")]
    [InlineData("O:BAD:PAI(A;OICI;FA;;;BA)", "faltam")]
    [InlineData("O:BAD:PAI(A;OICIIO;FA;;;SY)(A;OICI;FA;;;BA)", "faltam")] // só para o que vier a ser criado, não para a pasta
    [InlineData("O:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FW;;;BU)", "pode alterar")]
    [InlineData("O:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;FA;;;WD)", "pode alterar")]
    [InlineData("O:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;GW;;;BU)", "pode alterar")]
    [InlineData("O:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;GA;;;AU)", "pode alterar")]
    [InlineData("O:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;WD;;;BU)", "pode alterar")] // WRITE_DAC
    [InlineData("O:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;WO;;;BU)", "pode alterar")] // WRITE_OWNER
    [InlineData("O:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICI;SD;;;BU)", "pode alterar")] // DELETE
    [InlineData("O:BAD:PAI(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)(A;OICIIO;FW;;;BU)", "pode alterar")] // herdado pelo que for criado dentro
    public void Regras_que_nao_protegem_sao_recusadas(string sddl, string motivo)
    {
        string? problem = SecureFolder.FindAclProblem(Sddl(sddl));
        Assert.NotNull(problem);
        Assert.Contains(motivo, problem);
    }

    [Fact]
    public void Falha_ao_proteger_lanca_em_vez_de_seguir_e_nao_cria_a_pasta()
    {
        var ex = Assert.Throws<UnauthorizedAccessException>(() =>
            SecureFolder.Secure(_root, "downloads", _ => throw new IOException("sem permissão"), Nothing));
        Assert.Contains(Path.Combine(_root, "downloads"), ex.Message);
        Assert.IsType<IOException>(ex.InnerException);
        Assert.False(Directory.Exists(Path.Combine(_root, "downloads")));
    }

    [Fact]
    public void Falha_na_conferencia_lanca_mesmo_com_a_pasta_criada()
    {
        Assert.Throws<UnauthorizedAccessException>(() => SecureFolder.Secure(_root, "downloads",
            d => Directory.CreateDirectory(d), _ => throw new UnauthorizedAccessException("aberta")));
    }

    [Fact]
    public void Pasta_recusada_nao_entra_no_cache_e_a_seguinte_e_conferida_de_novo()
    {
        Assert.Throws<UnauthorizedAccessException>(() => SecureFolder.Secure(_root, "x",
            d => Directory.CreateDirectory(d), _ => throw new UnauthorizedAccessException("aberta")));

        int checks = 0;
        Action<string> count = _ => checks++;
        Assert.Equal(Path.Combine(_root, "x"), SecureFolder.Secure(_root, "x", d => Directory.CreateDirectory(d), count));
        Assert.Equal(2, checks); // raiz e pasta

        // Só depois de aprovada vale o cache.
        SecureFolder.Secure(_root, "x", d => Directory.CreateDirectory(d), count);
        Assert.Equal(2, checks);
    }

    [Fact]
    public void Cada_nivel_e_protegido_e_conferido_do_topo_para_baixo()
    {
        var ensured = new List<string>();
        var verified = new List<string>();
        SecureFolder.Secure(_root, Path.Combine("users", "S-1-5-21"), d => { ensured.Add(d); Directory.CreateDirectory(d); }, verified.Add);

        var expected = new[] { _root, Path.Combine(_root, "users"), Path.Combine(_root, "users", "S-1-5-21") };
        Assert.Equal(expected, ensured);
        Assert.Equal(expected, verified);
    }

    [Fact]
    public void Nivel_recusado_interrompe_antes_de_criar_o_de_baixo()
    {
        Assert.Throws<UnauthorizedAccessException>(() => SecureFolder.Secure(_root, Path.Combine("users", "eu"),
            d => Directory.CreateDirectory(d),
            d => { if (d.EndsWith("users")) throw new UnauthorizedAccessException("aberta"); }));
        Assert.False(Directory.Exists(Path.Combine(_root, "users", "eu")));
    }

    [Fact]
    public void Falha_fica_registrada_com_a_pasta_e_o_motivo()
    {
        Assert.Throws<UnauthorizedAccessException>(() =>
            SecureFolder.Secure(_root, "update", _ => throw new IOException("sem permissão"), Nothing));
        string log = File.ReadAllText(_log);
        Assert.Contains("[secure-folder]", log);
        Assert.Contains(Path.Combine(_root, "update"), log);
        Assert.Contains("sem permissão", log);
    }

    /// <summary>AppLog segura a trava dele e pede a pasta protegida: registrar segurando a trava da pasta seria um deadlock.</summary>
    [Fact]
    public void Registro_acontece_fora_da_trava()
    {
        bool? heldDuringLog = null;
        AppLog.UsePathSource(() => { heldDuringLog = Monitor.IsEntered(SecureFolder.Gate); return _log; });
        Assert.Throws<UnauthorizedAccessException>(() =>
            SecureFolder.Secure(_root, "update", _ => throw new IOException("x"), Nothing));
        Assert.False(heldDuringLog);
    }

    /// <summary>A pasta do registro é protegida: se ela falhar, a falha tenta registrar de novo. Sem a saída, a pilha estouraria e derrubaria tudo.</summary>
    [Fact]
    public void Registro_nao_entra_em_recursao_quando_a_pasta_do_registro_falha()
    {
        int calls = 0;
        AppLog.UsePathSource(() =>
        {
            calls++;
            return SecureFolder.Secure(_root, "users", _ => throw new IOException("x"), Nothing);
        });
        AppLog.Error("teste", "qualquer");
        Assert.Equal(1, calls);

        // A saída vale só durante a gravação: o registro seguinte funciona.
        AppLog.UseFile(_log);
        AppLog.Error("teste", "depois");
        Assert.Contains("depois", File.ReadAllText(_log));
    }

    /// <summary>Caminho real, com ACLs de verdade em uma pasta temporária.</summary>
    [Fact]
    public void Pasta_real_termina_protegida_ou_e_recusada()
    {
        bool admin = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

        if (!admin)
        {
            Assert.Throws<UnauthorizedAccessException>(() => SecureFolder.Secure(_root, "sub", SecureFolder.EnsureTrusted, SecureFolder.VerifyTrustedDirectory));
            return;
        }

        string dir = SecureFolder.Secure(_root, Path.Combine("users", "eu"), SecureFolder.EnsureTrusted, SecureFolder.VerifyTrustedDirectory);
        Assert.True(Directory.Exists(dir));
        Assert.Null(SecureFolder.FindAclProblem(new DirectoryInfo(dir).GetAccessControl()));
    }

    /// <summary>Instalações existentes com dona = usuário comum vão para quarentena (só RID 500/BA/SY ficam no lugar).</summary>
    [Fact]
    public void Pasta_que_ja_existia_com_usuario_como_dono_vai_para_quarentena()
    {
        var me = WindowsIdentity.GetCurrent();
        if (!new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator)) return; // trocar a dona exige administrador

        string users = Path.Combine(_root, "users");
        var info = Directory.CreateDirectory(users);
        var owned = info.GetAccessControl();
        owned.SetOwner(me.User!);
        info.SetAccessControl(owned);
        Assert.NotNull(SecureFolder.FindAclProblem(new DirectoryInfo(users).GetAccessControl()));

        SecureFolder.Secure(_root, "users", SecureFolder.EnsureTrusted, SecureFolder.VerifyTrustedDirectory);

        var after = new DirectoryInfo(users).GetAccessControl();
        Assert.Null(SecureFolder.FindAclProblem(after));
        Assert.True(((SecurityIdentifier)after.GetOwner(typeof(SecurityIdentifier))!).IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
        if (!SecureFolder.IsTrustedOwnerSid(me.User))
            Assert.NotEmpty(Directory.GetDirectories(_root, "users.nao-confiavel-*"));
    }

    [Fact]
    public void Pasta_criada_pelo_usuario_com_arquivo_de_regra_protegida_e_recusada()
    {
        var me = WindowsIdentity.GetCurrent();
        var userSid = me.User!;
        string sub = Path.Combine(_root, "sub");
        Directory.CreateDirectory(sub);

        string filePath = Path.Combine(sub, "settings.json");
        File.WriteAllText(filePath, "{}");
        var fSec = new FileSecurity();
        fSec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        fSec.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.FullControl, AccessControlType.Allow));
        fSec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        fSec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl, AccessControlType.Allow));
        new FileInfo(filePath).SetAccessControl(fSec);

        // 1. A conferência direta recusa o filho com regra protegida.
        Assert.Throws<UnauthorizedAccessException>(() => SecureFolder.VerifyTrustedDirectory(sub));

        // 2. EnsureTrustedPrivate nunca aceita a pasta no lugar: sem elevação recusa e tira do caminho; elevado move para quarentena.
        bool admin = new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator);
        if (!admin)
        {
            var ex = Assert.ThrowsAny<Exception>(() => SecureFolder.EnsureTrustedPrivate(sub));
            Assert.True(ex is IOException or UnauthorizedAccessException, ex.ToString());
        }
        else
        {
            SecureFolder.EnsureTrustedPrivate(sub);
            SecureFolder.VerifyTrustedDirectory(sub);
            Assert.False(File.Exists(filePath));
        }
        Assert.NotEmpty(Directory.GetDirectories(_root, "sub.nao-confiavel-*"));
    }

    [Fact]
    public void Pasta_em_quarentena_volta_sanitizada_sem_apagar_e_avisa_na_central()
    {
        string active = Path.Combine(_root, "users", "S-1-5-21-TEST");
        string quarantine = active + ".nao-confiavel-20261214120000";
        Directory.CreateDirectory(active);
        Directory.CreateDirectory(quarantine);

        // Grava settings.json, backups.json e sessions.json cifrados na pasta em quarentena (como uma versão antiga com dona errada).
        using (var qVault = CryptoVault.ForDirectory(quarantine, "S-1-5-21-TEST"))
        {
            var old = new AppSettings
            {
                AdvancedMode = true,
                PendingDriver = new PendingDriver { Vendor = "AMD", Version = "26.1", Path = @"C:\evil.exe", Sha256 = "abc" },
                DduPending = "AMD|1|0|0|0",
            };
            old.CustomGames.Add(new CustomGame { Name = "Evil", Exe = @"C:\evil.exe" });
            old.StartupRemoved.Add(new StartupBackup { Name = "EvilRun", Command = @"C:\evil.exe", Machine = true, Kind = "Run" });
            old.StartupRemoved.Add(new StartupBackup { Name = "UserRun", Command = @"C:\user.exe", Machine = false, Kind = "Run" });
            old.TweakBackup["power"] = "381b4222-f694-41f0-9685-ff5bb260df2e";
            old.TweakBackup["sec.uac.lua"] = "d:0";
            old.TweakBackup["net.dns"] = "Ethernet|1.1.1.1";
            old.RemovedApps.Add("Microsoft.XboxApp");
            old.BenchRecords.Add(new BenchRecord(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), "gpu", 120.5, "ok"));
            old.SaveTo(quarantine, qVault);
        }

        using var activeVault = CryptoVault.ForDirectory(active, "S-1-5-21-TEST");
        var loaded = AppSettings.LoadFrom(active, activeVault, allowLegacyExternalMigration: false);

        // Preferências seguras, cópias comuns e sessões voltam; caminhos, comandos e sec.*/net.* são descartados.
        Assert.True(loaded.AdvancedMode);
        Assert.Equal("381b4222-f694-41f0-9685-ff5bb260df2e", loaded.TweakBackup.GetValueOrDefault("power"));
        Assert.False(loaded.TweakBackup.ContainsKey("sec.uac.lua"));
        Assert.False(loaded.TweakBackup.ContainsKey("net.dns"));
        Assert.Null(loaded.PendingDriver);
        Assert.Null(loaded.DduPending);
        Assert.Empty(loaded.CustomGames);
        Assert.Empty(loaded.RemovedApps);
        Assert.Single(loaded.StartupRemoved);
        Assert.False(loaded.StartupRemoved[0].Machine);
        Assert.Single(loaded.BenchRecords);

        // Pasta em quarentena nunca é apagada, e a Central exibe o aviso com o que foi descartado.
        Assert.True(Directory.Exists(quarantine));
        Assert.True(File.Exists(Path.Combine(quarantine, "settings.json")));
        string? notice = ThgOptimization.Core.Performance.RecoveryCenter.DescribeQuarantine(loaded);
        Assert.NotNull(notice);
        Assert.Contains("nao-confiavel-20261214120000", notice);
        Assert.Contains("sec.*", notice);
        Assert.Contains("net.*", notice);
    }

    [Fact]
    public void Pasta_em_quarentena_so_com_backups_json_texto_claro_sanitiza_e_preserva_pasta()
    {
        string active = Path.Combine(_root, "users", "S-1-5-21-PLAIN");
        string quarantine = active + ".nao-confiavel-20261214130000";
        Directory.CreateDirectory(active);
        Directory.CreateDirectory(quarantine);

        File.WriteAllText(Path.Combine(quarantine, "backups.json"), """
            {
              "TweakBackup": { "power": "381b4222-f694-41f0-9685-ff5bb260df2e", "sec.firewall": "d:0", "net.dns": "Wi-Fi|8.8.8.8" },
              "StartupRemoved": [
                { "Name": "SysEvil", "Command": "C:\\evil.exe", "Machine": true, "Kind": "Run" }
              ],
              "ComDbBackup": "AQID"
            }
            """);

        using var activeVault = CryptoVault.ForDirectory(active, "S-1-5-21-PLAIN");
        var loaded = AppSettings.LoadFrom(active, activeVault, allowLegacyExternalMigration: false);

        Assert.Equal("381b4222-f694-41f0-9685-ff5bb260df2e", loaded.TweakBackup.GetValueOrDefault("power"));
        Assert.False(loaded.TweakBackup.ContainsKey("sec.firewall"));
        Assert.False(loaded.TweakBackup.ContainsKey("net.dns"));
        Assert.Empty(loaded.StartupRemoved);
        Assert.Null(loaded.ComDbBackup);
        Assert.True(Directory.Exists(quarantine));
    }

    [Fact]
    public void Atalho_de_pasta_e_recusado_pela_conferencia()
    {
        Directory.CreateDirectory(_root);
        string target = Path.Combine(_root, "alvo"), link = Path.Combine(_root, "atalho");
        Directory.CreateDirectory(target);
        try { Directory.CreateSymbolicLink(link, target); }
        catch (IOException) { return; } // sem o direito de criar links neste ambiente
        catch (UnauthorizedAccessException) { return; }

        var ex = Assert.Throws<UnauthorizedAccessException>(() => SecureFolder.VerifyTrustedDirectory(link));
        Assert.Contains("atalho", ex.Message);
    }

    [Fact]
    public void Pasta_com_juncao_interna_e_recusada_pela_conferencia_de_filhos()
    {
        string target = Path.Combine(_root, "alvo");
        string parent = Path.Combine(_root, "pai");
        string link = Path.Combine(parent, "sublink");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(parent);

        using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        proc.WaitForExit(5000);
        Assert.Equal(0, proc.ExitCode);

        string? childProblem = SecureFolder.FindFirstChildProblem(new DirectoryInfo(parent));
        Assert.NotNull(childProblem);
        Assert.Contains("atalho", childProblem);
        Assert.Throws<UnauthorizedAccessException>(() => SecureFolder.VerifyTrustedDirectory(parent));
    }

    [Fact]
    public void Pasta_em_quarentena_no_nivel_raiz_tambem_importa_sessoes_sanitizadas()
    {
        string rootActive = Path.Combine(_root, "progdata");
        string userActive = Path.Combine(rootActive, "users", "S-1-5-21-ROOT");
        string rootQuarantine = rootActive + ".nao-confiavel-20261214140000";
        string userQuarantine = Path.Combine(rootQuarantine, "users", "S-1-5-21-ROOT");
        Directory.CreateDirectory(userActive);
        Directory.CreateDirectory(userQuarantine);

        File.WriteAllText(Path.Combine(userQuarantine, "sessions.json"), """
            {
              "BenchRuns": [
                { "Date": "2026-12-01T10:00:00Z", "Multi": 12345.0, "Single": 2100.0, "Sustained": true, "Cpu": "Ryzen" }
              ]
            }
            """);

        using var activeVault = CryptoVault.ForDirectory(userActive, "S-1-5-21-ROOT");
        var loaded = AppSettings.LoadFrom(userActive, activeVault, allowLegacyExternalMigration: false);

        Assert.Single(loaded.BenchRuns);
        Assert.Equal("Ryzen", loaded.BenchRuns[0].Cpu);
        Assert.True(Directory.Exists(rootQuarantine));
    }
}
