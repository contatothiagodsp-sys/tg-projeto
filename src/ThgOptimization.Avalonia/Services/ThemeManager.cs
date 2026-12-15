using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Microsoft.Win32;

namespace ThgOptimization;

/// <summary>
/// Gerenciador de temas do Avalonia (Sistema, Escuro, Claro e Obsidian OLED).
/// Atualiza os SolidColorBrush registrados nos recursos da aplicação em tempo real.
/// </summary>
public static class ThemeManager
{
    public const string System = ThemeModes.System, Dark = ThemeModes.Dark, Light = ThemeModes.Light, Obsidian = ThemeModes.Obsidian;

    public static bool IsLight { get; private set; }
    public static string Mode { get; private set; } = System;

    public static event Action? Changed;

    private static readonly (string Key, string Dark, string Light)[] Palette =
    {
        ("Bg0Brush", "#0A0E14", "#F4F6F9"),
        ("Bg1Brush", "#11171F", "#FFFFFF"),
        ("Bg2Brush", "#1A2230", "#E9EEF5"),
        ("Border0Brush", "#1F2937", "#D1D9E4"),
        ("Border1Brush", "#2A3548", "#8A95A5"),
        ("Fg0Brush", "#E5E7EB", "#111827"),
        ("Fg1Brush", "#9CA3AF", "#3F4A5A"),
        ("Fg2Brush", "#8B95A5", "#526072"),
        ("AccentBrush", "#00E5FF", "#00798C"),
        ("AccentDimBrush", "#00B8D4", "#005F6E"),
        ("OkBrush", "#00FF88", "#0E8A55"),
        ("WarnBrush", "#FFB020", "#A86400"),
        ("DangerBrush", "#FF3860", "#C9302C"),
        ("HeroGlow", "#0F3A47", "#D6F0F4"),
        ("Bg", "#0A0E14", "#F4F6F9"),
        ("Panel", "#0A0E14", "#EFF2F6"),
        ("Card", "#11171F", "#FFFFFF"),
        ("Hover", "#1A2230", "#E9EEF5"),
        ("Line", "#1F2937", "#D1D9E4"),
        ("LineStrong", "#2A3548", "#8A95A5"),
        ("Fg", "#E5E7EB", "#111827"),
        ("Muted", "#9CA3AF", "#3F4A5A"),
        ("Faint", "#8B95A5", "#526072"),
        ("Ink", "#0A0E14", "#FFFFFF"),
        ("Accent", "#00E5FF", "#00798C"),
        ("AccentSoft", "#0A2A33", "#DDF3F6"),
        ("OnAccent", "#0A0E14", "#FFFFFF"),
        ("Good", "#00FF88", "#0E8A55"),
        ("GoodText", "#00FF88", "#0A6B42"),
        ("GoodSoft", "#06291C", "#E3F6EC"),
        ("Warn", "#FFB020", "#A86400"),
        ("WarnSoft", "#2E2210", "#FBF0DC"),
        ("Bad", "#FF3860", "#C9302C"),
        ("BadSoft", "#33121C", "#FBE4E3"),
    };

    private static readonly Dictionary<string, string> ObsidianOverrides = new()
    {
        ["Bg0Brush"] = "#05070A",
        ["Bg1Brush"] = "#0B0F14",
        ["Bg2Brush"] = "#131A22",
        ["Border0Brush"] = "#1A232E",
        ["Border1Brush"] = "#24303F",
        ["Fg0Brush"] = "#E2E8F0",
        ["Fg1Brush"] = "#94A3B8",
        ["Fg2Brush"] = "#7C8EA3",
        ["AccentBrush"] = "#38BDF8",
        ["AccentDimBrush"] = "#0284C7",
        ["OkBrush"] = "#22C55E",
        ["WarnBrush"] = "#F59E0B",
        ["DangerBrush"] = "#F43F5E",
        ["HeroGlow"] = "#0C2D48",
        ["Bg"] = "#05070A",
        ["Panel"] = "#05070A",
        ["Card"] = "#0B0F14",
        ["Hover"] = "#131A22",
        ["Line"] = "#1A232E",
        ["LineStrong"] = "#24303F",
        ["Fg"] = "#E2E8F0",
        ["Muted"] = "#94A3B8",
        ["Faint"] = "#7C8EA3",
        ["Ink"] = "#05070A",
        ["Accent"] = "#38BDF8",
        ["AccentSoft"] = "#082F49",
        ["OnAccent"] = "#05070A",
        ["Good"] = "#22C55E",
        ["GoodText"] = "#22C55E",
        ["GoodSoft"] = "#052E16",
        ["Warn"] = "#F59E0B",
        ["WarnSoft"] = "#451A03",
        ["Bad"] = "#F43F5E",
        ["BadSoft"] = "#4C0519",
    };

    public static void SetMode(string mode)
    {
        Mode = mode is Dark or Light or Obsidian ? mode : System;
        Apply(Mode == Light || (Mode == System && SystemPrefersLight()));
    }

    public static void Toggle() => SetMode(Mode switch
    {
        Dark => Obsidian,
        Obsidian => Light,
        Light => System,
        _ => Dark
    });

    public static bool SystemPrefersLight()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is 1;
        }
        catch { return false; }
    }

    public static string Label(string mode) => mode switch
    {
        Dark => "Escuro",
        Obsidian => "Obsidian (OLED)",
        Light => "Claro",
        _ => "Igual ao Windows",
    };

    private static (bool Light, string Mode)? _applied;

    private static void Apply(bool light)
    {
        // Ao focar a janela no modo "Igual ao Windows" isto roda de novo: sem mudança real, nada de recriar pincéis.
        if (_applied == (light, Mode) && Application.Current != null) return;
        if (Application.Current != null) _applied = (light, Mode);
        IsLight = light;
        var app = Application.Current;
        if (app != null)
        {
            app.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
            bool obsidian = !light && Mode == Obsidian;
            foreach (var (key, darkHex, lightHex) in Palette)
            {
                string hex = light ? lightHex : obsidian && ObsidianOverrides.TryGetValue(key, out var ov) ? ov : darkHex;
                if (Color.TryParse(hex, out var col))
                    app.Resources[key] = new SolidColorBrush(col);
            }
        }
        Changed?.Invoke();
    }
}
