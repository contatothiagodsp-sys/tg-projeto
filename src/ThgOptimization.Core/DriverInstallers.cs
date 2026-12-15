using System.Diagnostics;
using System.IO;

namespace ThgOptimization;

/// <summary>Instalador de driver baixado pelo app, lembrado entre reinícios (ex.: baixado antes da DDU).</summary>
public sealed class PendingDriver
{
    public string Path { get; set; } = "";
    public string Vendor { get; set; } = "";
    public string Version { get; set; } = "";
    public string Gpu { get; set; } = "";
    /// <summary>Versão do driver instalada quando o instalador foi baixado ("" = sem driver).</summary>
    public string InstalledAtDownload { get; set; } = "";
    public DateTime Downloaded { get; set; } = DateTime.Now;
    /// <summary>SHA-256 conferido ao baixar: na hora de executar, o arquivo tem de ser exatamente o mesmo.</summary>
    public string Sha256 { get; set; } = "";
    public bool Launched { get; set; }
}

/// <summary>
/// Ciclo do instalador do driver: guarda o que foi baixado, oferece instalar quando a placa está sem driver (depois da
/// DDU) e, quando o driver novo já está instalado, apaga o instalador e as pastas que o instalador extraiu
/// (C:\AMD, C:\NVIDIA), que costumam ocupar de 1 a 3 GB.
/// </summary>
public static class DriverInstallers
{
    public static string OwnFolder => System.IO.Path.Combine(AppSettings.Folder, "drivers");

    public static void Register(AppSettings st, string path, GpuDriverStatus g)
    {
        // Fora da pasta temporária: precisa sobreviver às reinicializações da DDU e à limpeza de temporários do Windows.
        Directory.CreateDirectory(OwnFolder);
        string dest = System.IO.Path.Combine(OwnFolder, System.IO.Path.GetFileName(path));
        if (!string.Equals(System.IO.Path.GetFullPath(path), System.IO.Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(path, dest, overwrite: true);
            try { File.Delete(path); } catch { /* limpeza de melhor esforço: o arquivo ou pasta pode já ter sumido */ }
        }
        st.PendingDriver = new PendingDriver
        {
            Path = dest, Vendor = g.Vendor, Version = g.Latest, Gpu = g.GpuName, InstalledAtDownload = g.NoDriver ? "" : g.Installed,
            Sha256 = Infrastructure.BinaryTrust.Sha256(dest),
        };
        st.Save();
    }

    public static PendingDriver? Ready(AppSettings st) =>
        st.PendingDriver is { } p && File.Exists(p.Path) ? p : null;

    /// <summary>Costuras de teste: a conferência da assinatura do fabricante e a abertura do instalador.</summary>
    internal static Action<string, string> PublisherCheck = DriverManager.VerifyPublisher;
    internal static Action<string> Starter = path =>
    {
        using var started = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true, WorkingDirectory = System.IO.Path.GetDirectoryName(path)! });
    };

    /// <summary>
    /// Confere e abre o instalador guardado, com o arquivo travado da conferência até o processo nascer: entre conferir e
    /// executar ninguém troca nem altera o arquivo. "" se abriu; senão o motivo (e, se a conferência recusou, o arquivo é apagado).
    /// </summary>
    public static string Launch(AppSettings st)
    {
        if (Ready(st) is not { } p) return "O instalador baixado não está mais no PC. Baixe de novo.";
        var (error, discarded) = LaunchVerified(p);
        if (discarded) st.PendingDriver = null;
        else if (error.Length == 0) p.Launched = true;
        if (discarded || error.Length == 0) st.Save();
        return error;
    }

    /// <summary>A abertura em si, sem tocar nas configurações. Discarded: a conferência recusou e o arquivo foi apagado.</summary>
    internal static (string Error, bool Discarded) LaunchVerified(PendingDriver p)
    {
        try
        {
            Infrastructure.VerifiedLaunch.Run(
                p.Path,
                (hold, canonical) => VerifyHeld(p, hold, canonical),
                canonical => { Starter(canonical); return true; });
            return ("", false);
        }
        catch (Infrastructure.LaunchRefusedException ex) when (ex.Locked)
        {
            return (ex.Message, false); // nada foi conferido nem apagado: dá para tentar de novo
        }
        catch (Infrastructure.LaunchRefusedException ex)
        {
            Infrastructure.AppLog.Warn("driver", "Instalador guardado recusado: " + ex.Message);
            return (ex.Message + " Baixe de novo.", true);
        }
        catch (Exception ex) { return (ex.Message, false); }
    }

    private static string Publisher(PendingDriver p) => p.Vendor switch
    {
        "AMD" => "Advanced Micro Devices",
        "Intel" => "Intel Corporation",
        _ => "NVIDIA",
    };

    private static void VerifyHeld(PendingDriver p, FileStream hold, string path)
    {
        // Baixado por uma versão anterior (sem SHA-256 guardado): vale só a assinatura do fabricante.
        if (p.Sha256.Length > 0)
            Infrastructure.VerifiedLaunch.CheckSha256(hold, p.Sha256, "O instalador mudou depois de baixado (SHA-256 diferente).");
        PublisherCheck(path, Publisher(p));
    }

    /// <summary>
    /// Confere o instalador guardado (a pasta e o registro dele ficam no perfil do usuário): o SHA-256 gravado ao baixar e a
    /// assinatura do fabricante. "" se está tudo certo; senão apaga e diz o motivo. Para executar, use <see cref="Launch"/>,
    /// que confere e abre sem intervalo entre as duas coisas.
    /// </summary>
    public static string Verify(AppSettings st)
    {
        if (Ready(st) is not { } p) return "O instalador baixado não está mais no PC. Baixe de novo.";
        try
        {
            if (p.Sha256.Length > 0 && !Infrastructure.BinaryTrust.Sha256(p.Path).Equals(p.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("O instalador mudou depois de baixado (SHA-256 diferente).");
            PublisherCheck(p.Path, Publisher(p));
        }
        catch (Exception ex)
        {
            try { File.Delete(p.Path); }
            catch (Exception del) when (del is IOException or UnauthorizedAccessException) { Infrastructure.AppLog.Warn("driver", del); }
            st.PendingDriver = null; st.Save();
            return ex.Message + " Baixe de novo.";
        }
        return "";
    }

    /// <summary>Pastas que podem ser apagadas: instaladores baixados pelo app e arquivos extraídos pelos instaladores.</summary>
    public static List<string> Leftovers()
    {
        string sys = System.IO.Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        // Só os caminhos: listar e apagar não dependem de conseguir travar a pasta, e DeleteTree não atravessa atalhos.
        return new[] { OwnFolder, System.IO.Path.Combine(SecureFolder.Root, DriverManager.DownloadFolderName), System.IO.Path.Combine(SecureFolder.Root, "DriverDownloads" /* pasta da instalação silenciosa (removida na 3.1) */), System.IO.Path.Combine(sys, "AMD"), System.IO.Path.Combine(sys, "NVIDIA") }
               .Where(Directory.Exists).ToList();
    }

    public static long Size(IEnumerable<string> dirs) => dirs.Sum(d =>
    {
        try { return new DirectoryInfo(d).EnumerateFiles("*", new System.IO.EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).Sum(f => f.Length); }
        catch { return 0L; }
    });

    /// <summary>Um instalador de driver está rodando agora (não apagar no meio)?</summary>
    public static bool InstallerRunning() => AnyRunningFrom(Leftovers());

    /// <summary>
    /// Algum processo roda de uma destas pastas? ProcessUtil.ImagePath abre só com QUERY_LIMITED_INFORMATION: processo protegido
    /// devolve null em vez da Win32Exception que o MainModule lançava mais de 100 vezes a cada chamada. Valorant e Vanguard
    /// nem são abertos (regra Vanguard-safe); o nome vem da lista do sistema, sem abrir o processo.
    /// </summary>
    internal static bool AnyRunningFrom(IReadOnlyCollection<string> roots)
    {
        bool found = false;
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (found || CompetitiveProfiles.IsVanguardProtected(p.ProcessName)) continue;
                string? path = Infrastructure.ProcessUtil.ImagePath(p);
                found = path != null && roots.Any(r =>
                {
                    string prefix = r.TrimEnd('\\') + @"\";
                    return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
                });
            }
            catch (Exception swallowed) { Infrastructure.AppLog.Debug("driverinstallers", swallowed); }
            finally { p.Dispose(); }
        }
        return found;
    }

    /// <summary>Apaga instaladores e pastas extraídas. Devolve os bytes liberados.</summary>
    public static long Clean(AppSettings st)
    {
        long freed = 0;
        foreach (var dir in Leftovers())
        {
            // C:\AMD e C:\NVIDIA podem ser criadas por qualquer usuário: atalhos de pasta (junctions) não são atravessados.
            freed += DduCleaner.DeleteTree(dir, _ => { }, _ => { }).Bytes;
        }
        st.PendingDriver = null;
        st.Save();
        return freed;
    }

    /// <summary>
    /// Depois da instalação: se o driver da marca do instalador já está instalado (e diferente do que havia ao baixar,
    /// ou o app abriu o instalador) e nenhum instalador está rodando, apaga tudo. Devolve os bytes liberados, ou 0.
    /// </summary>
    public static long CleanupIfInstalled(AppSettings st, List<GpuDriverStatus> gpus)
    {
        if (st.PendingDriver is not { } p) return 0;
        var g = gpus.FirstOrDefault(x => x.Vendor == p.Vendor && !x.NoDriver && x.Installed.Length > 0);
        if (g == null) return 0;
        bool installed = p.Launched || g.Installed != p.InstalledAtDownload;
        if (!installed || InstallerRunning()) return 0;
        return Clean(st);
    }
}
