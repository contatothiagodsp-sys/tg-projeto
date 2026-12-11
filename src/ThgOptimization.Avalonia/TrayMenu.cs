namespace ThgOptimization;

/// <summary>Partes do menu da bandeja que não dependem da janela (testáveis sem tela).</summary>
internal static class TrayMenu
{
    /// <summary>Atalhos de "Ir para": rótulo e área do NavigateTo.</summary>
    public static readonly (string Label, string Area)[] Areas =
    {
        ("Início", "Dash"),
        ("Jogos", "Games"),
        ("Otimizar e Proteger", "Optimize"),
        ("Auditoria TURBO", "Optimize:Turbo"),
        ("Meu PC (sensores e fans)", "Hardware"),
        ("Testes", "Bench"),
        ("Periféricos", "Peripherals"),
        ("Configurações", "Settings"),
    };

    /// <summary>Dica do ícone. O Windows corta em 127 caracteres; esta fica bem abaixo.</summary>
    public static string Tooltip(double? cpuC, double? gpuC, bool boost)
    {
        string t = "tHg Optimization";
        if (boost) t += " · GAME BOOST ligado";
        if (cpuC is double c) t += $"\nCPU {c:0} °C";
        if (gpuC is double g) t += (cpuC is null ? "\n" : " · ") + $"GPU {g:0} °C";
        return t;
    }
}
