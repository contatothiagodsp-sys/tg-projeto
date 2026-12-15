using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace ThgOptimization.Tests;

public class InstallerStartupTests
{
    private static string Iss() => File.ReadAllText(Path.Combine(RepoText.Root, "installer", "tHgOptimization.iss"));

    private static string Section(string iss, string name)
    {
        var match = Regex.Match(iss, @"\[" + Regex.Escape(name) + @"\](.*?)(?=\r?\n\[|\z)", RegexOptions.Singleline);
        Assert.True(match.Success, "Seção não encontrada: " + name);
        return match.Groups[1].Value;
    }

    private static string Function(string iss, string name)
    {
        var match = Regex.Match(iss,
            @"(?ms)^(?:procedure|function)\s+" + Regex.Escape(name) + @"\b.*?^end;");
        Assert.True(match.Success, "Função não encontrada: " + name);
        return match.Value;
    }

    [Fact]
    public void Installer_nao_recria_mais_a_tarefa_antiga_de_inicializacao()
    {
        string iss = Iss();
        Assert.DoesNotMatch(new Regex(@"/Create /TN ""tHg Optimization"""), iss);
        Assert.Contains("/Create /TN \"\"tHg Optimization Agent\"\"", iss);
    }

    [Fact]
    public void Installer_migra_tarefa_antiga_para_o_valor_run_do_usuario_original()
    {
        string iss = Iss();
        string step = Function(iss, "CurStepChanged");
        Assert.Contains("/Query /TN \"tHg Optimization\"", step);
        Assert.Contains("/Delete /TN \"tHg Optimization\" /F", step);
        Assert.Contains("ExecAsOriginalUser", step);
        Assert.Contains("reg.exe", iss);
        Assert.Contains("HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run", iss);
        Assert.Contains("/v \"tHg Optimization\"", iss);
        Assert.Contains("--tray", step + iss);
        string addParams = Function(iss, "StartupRunAddParams");
        Assert.Contains("ExpandConstant('{app}\\tHgOptimization.exe')", addParams);
        Assert.DoesNotContain("/Create /TN \"tHg Optimization\"", step);
    }

    [Fact]
    public void Installer_desinstalacao_apaga_o_valor_run_do_usuario()
    {
        string iss = Iss();
        string uninstallCode = Function(iss, "CurUninstallStepChanged");
        Assert.Contains("usUninstall", uninstallCode);
        Assert.Contains("DeleteStartupRunValue", uninstallCode);
        string deleteCode = Function(iss, "DeleteStartupRunValue");
        Assert.Contains("HKEY_USERS", deleteCode);
        Assert.Contains("RegGetSubkeyNames", deleteCode);
        Assert.Contains("RegDeleteValue", deleteCode);
        Assert.Contains("Software\\Microsoft\\Windows\\CurrentVersion\\Run", deleteCode);
        Assert.Contains("tHg Optimization", deleteCode);
        Assert.DoesNotContain("runasoriginaluser", Section(iss, "UninstallRun"));
    }
}
