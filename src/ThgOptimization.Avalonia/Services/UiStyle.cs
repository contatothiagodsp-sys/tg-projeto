using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace ThgOptimization.Services;

/// <summary>
/// Helpers centralizados para aplicar classes CSS reativas a tema (Ok, Warn, Bad, AccentPill, AccentText)
/// em vez de chamar <c>FindResource</c> em C#.
/// </summary>
public static class UiStyle
{
    private static readonly string[] ToneClasses = ["Ok", "Warn", "Bad", "AccentPill", "AccentText", "PrimaryFg"];

    public static void SetClass(Control c, string cls, bool on)
    {
        bool has = c.Classes.Contains(cls);
        if (on && !has) c.Classes.Add(cls);
        else if (!on && has) c.Classes.Remove(cls);
    }

    public static void SetTone(Control c, string? toneClass)
    {
        foreach (string cls in ToneClasses)
            SetClass(c, cls, cls == toneClass);
        if (!string.IsNullOrEmpty(toneClass) && !ToneClasses.Contains(toneClass))
            SetClass(c, toneClass, true);
    }

    public static Border MakePill(string text, string bgTone, string? fgTone = null)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeight.SemiBold,
            Classes = { "ToneText" },
        };
        if (!string.IsNullOrEmpty(fgTone)) label.Classes.Add(fgTone);

        var pill = new Border
        {
            Classes = { "Pill" },
            Margin = new Thickness(0, 0, 6, 4),
            Child = label,
        };
        if (!string.IsNullOrEmpty(bgTone)) pill.Classes.Add(bgTone);
        return pill;
    }
}
