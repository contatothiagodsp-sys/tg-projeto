namespace ThgOptimization;

/// <summary>O que cada atalho global faz. O número entra no id do RegisterHotKey: não reordenar.</summary>
public enum HotkeyAction
{
    Overlay = 0,
    Boost = 1,
    PurgeRam = 2,
    ShowWindow = 3,
    Measure = 4,
}

/// <summary>Atalho já resolvido (padrão aplicado). Mods em MOD_* do Win32; Vk é o código virtual da tecla.</summary>
public readonly record struct HotkeyBinding(uint Mods, uint Vk)
{
    public bool Disabled => Vk == GlobalHotkeys.DisabledVk;
}

/// <summary>
/// Atalhos globais (RegisterHotKey): funcionam com o jogo em primeiro plano e com o tHg na bandeja. Esta parte não toca o
/// Windows: guarda, resolve o padrão, valida e escreve o nome do atalho. Quem registra é a janela.
/// Convenção das configurações (a mesma da 1.x, para quem já tinha escolhido um atalho): Mods 0 = padrão, 0x8000 = nenhum
/// modificador; Vk 0 = padrão, 0xFFFF = desligado.
/// </summary>
public static class GlobalHotkeys
{
    public const uint ModAlt = 0x0001, ModCtrl = 0x0002, ModShift = 0x0004, ModWin = 0x0008, ModNoRepeat = 0x4000;
    public const uint NoModsMarker = 0x8000, DisabledVk = 0xFFFF;
    public const int WmHotkey = 0x0312;
    private const int IdBase = 0x5448; // "TH"

    public static readonly HotkeyAction[] All =
        { HotkeyAction.Overlay, HotkeyAction.Boost, HotkeyAction.PurgeRam, HotkeyAction.ShowWindow, HotkeyAction.Measure };

    public static int Id(HotkeyAction a) => IdBase + (int)a;

    public static HotkeyAction? FromId(int id)
    {
        int n = id - IdBase;
        return n >= 0 && n < All.Length ? (HotkeyAction)n : null;
    }

    public static string Title(HotkeyAction a) => a switch
    {
        HotkeyAction.Overlay => "Overlay de FPS",
        HotkeyAction.Boost => "GAME BOOST",
        HotkeyAction.PurgeRam => "Limpar memória RAM",
        HotkeyAction.ShowWindow => "Mostrar ou esconder o tHg",
        HotkeyAction.Measure => "Medir o jogo (PresentMon, 30 s)",
        _ => a.ToString(),
    };

    public static string Description(HotkeyAction a) => a switch
    {
        HotkeyAction.Overlay => "Liga e desliga o overlay, inclusive dentro do jogo e com o tHg na bandeja.",
        HotkeyAction.Boost => "Liga ou desliga o GAME BOOST sem sair do jogo.",
        HotkeyAction.PurgeRam => "Limpa a memória em espera (pelo agente, quando ele roda como administrador).",
        HotkeyAction.ShowWindow => "Traz a janela do tHg para a frente, ou esconde na bandeja se ela já está à vista.",
        HotkeyAction.Measure => "Mede 30 s do jogo em primeiro plano. Um bipe marca o início e outro o fim, porque em tela cheia o aviso não aparece.",
        _ => "",
    };

    public static HotkeyBinding Default(HotkeyAction a) => a switch
    {
        HotkeyAction.Overlay => new(ModCtrl | ModShift, 0x4F),     // O
        HotkeyAction.Boost => new(ModCtrl | ModShift, 0x78),       // F9
        HotkeyAction.PurgeRam => new(ModCtrl | ModShift, 0x77),    // F8
        HotkeyAction.ShowWindow => new(ModCtrl | ModShift, 0x76),  // F7
        HotkeyAction.Measure => new(ModCtrl | ModShift, 0x79),     // F10
        _ => new(0, DisabledVk),
    };

    private static (uint Mods, uint Vk) Raw(AppSettings s, HotkeyAction a) => a switch
    {
        HotkeyAction.Overlay => (s.OverlayHotkeyMods, s.OverlayHotkeyVk),
        HotkeyAction.Boost => (s.BoostHotkeyMods, s.BoostHotkeyVk),
        HotkeyAction.PurgeRam => (s.RamHotkeyMods, s.RamHotkeyVk),
        HotkeyAction.ShowWindow => (s.ShowHotkeyMods, s.ShowHotkeyVk),
        HotkeyAction.Measure => (s.BenchLabHotkeyMods, s.BenchLabHotkeyVk),
        _ => (0, DisabledVk),
    };

    /// <summary>O atalho em uso, com o padrão aplicado onde a configuração está em 0.</summary>
    public static HotkeyBinding Get(AppSettings s, HotkeyAction a)
    {
        var (mods, vk) = Raw(s, a);
        if (vk == DisabledVk) return new(0, DisabledVk);
        var def = Default(a);
        if (vk == 0) return def;
        uint m = mods switch { 0 => def.Mods, NoModsMarker => 0u, _ => mods };
        return new(m, vk);
    }

    /// <summary>Grava o atalho. mods 0 vira o marcador "nenhum modificador"; o padrão volta com <see cref="Reset"/>.</summary>
    public static void Set(AppSettings s, HotkeyAction a, uint mods, uint vk)
    {
        uint stored = vk == DisabledVk ? 0u : mods == 0 ? NoModsMarker : mods & (ModAlt | ModCtrl | ModShift | ModWin);
        s.Mutate(() => Write(s, a, stored, vk));
    }

    public static void Reset(AppSettings s, HotkeyAction a) => s.Mutate(() => Write(s, a, 0, 0));
    public static void Disable(AppSettings s, HotkeyAction a) => s.Mutate(() => Write(s, a, 0, DisabledVk));

    private static void Write(AppSettings s, HotkeyAction a, uint mods, uint vk)
    {
        switch (a)
        {
            case HotkeyAction.Overlay: s.OverlayHotkeyMods = mods; s.OverlayHotkeyVk = vk; break;
            case HotkeyAction.Boost: s.BoostHotkeyMods = mods; s.BoostHotkeyVk = vk; break;
            case HotkeyAction.PurgeRam: s.RamHotkeyMods = mods; s.RamHotkeyVk = vk; break;
            case HotkeyAction.ShowWindow: s.ShowHotkeyMods = mods; s.ShowHotkeyVk = vk; break;
            case HotkeyAction.Measure: s.BenchLabHotkeyMods = mods; s.BenchLabHotkeyVk = vk; break;
        }
    }

    public static bool IsFunctionKey(uint vk) => vk is >= 0x70 and <= 0x87;

    /// <summary>
    /// Motivo para recusar o atalho, ou null se ele serve. Sem modificador só teclas F (o jogo usa as letras). F12 é reservada
    /// pelo Windows para o depurador, e Win + tecla costuma ser do próprio Windows.
    /// </summary>
    public static string? Validate(uint mods, uint vk)
    {
        if (vk is 0 or DisabledVk) return "Escolha uma tecla.";
        if (vk == 0x7B) return "F12 é reservada pelo Windows. Escolha outra tecla.";
        if ((mods & ModWin) != 0) return "Atalhos com a tecla Windows costumam ser do próprio Windows. Use Ctrl, Alt ou Shift.";
        if (KeyName(vk) == null) return "Essa tecla não pode ser usada como atalho. Use uma letra, um número ou uma tecla F.";
        if ((mods & (ModAlt | ModCtrl | ModShift)) == 0 && !IsFunctionKey(vk))
            return "Junte Ctrl, Alt ou Shift com a tecla (ou use uma tecla F sozinha).";
        if (mods == ModShift && !IsFunctionKey(vk))
            return "Shift sozinho com letra ou número atrapalha a digitação. Junte Ctrl ou Alt.";
        if (mods == ModAlt && vk == 0x73) return "Alt + F4 fecha janelas. Escolha outro atalho.";
        return null;
    }

    /// <summary>Outra ação do tHg que já usa este atalho, ou null.</summary>
    public static HotkeyAction? ConflictWith(AppSettings s, HotkeyAction self, uint mods, uint vk)
    {
        foreach (var a in All)
        {
            if (a == self) continue;
            var b = Get(s, a);
            if (!b.Disabled && b.Vk == vk && b.Mods == mods) return a;
        }
        return null;
    }

    public static string Text(HotkeyBinding b) => b.Disabled ? "Desligado" : Text(b.Mods, b.Vk);

    public static string Text(uint mods, uint vk)
    {
        var parts = new List<string>(4);
        if ((mods & ModCtrl) != 0) parts.Add("Ctrl");
        if ((mods & ModAlt) != 0) parts.Add("Alt");
        if ((mods & ModShift) != 0) parts.Add("Shift");
        if ((mods & ModWin) != 0) parts.Add("Win");
        parts.Add(KeyName(vk) ?? $"0x{vk:X2}");
        return string.Join(" + ", parts);
    }

    /// <summary>Nome da tecla, ou null para as que não aceitamos como atalho.</summary>
    public static string? KeyName(uint vk) => vk switch
    {
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x60 and <= 0x69 => "Num " + (vk - 0x60),
        >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
        0x2D => "Insert",
        0x2E => "Delete",
        0x24 => "Home",
        0x23 => "End",
        0x21 => "PgUp",
        0x22 => "PgDn",
        0x13 => "Pause",
        0x91 => "Scroll Lock",
        0xC0 => "'",
        _ => null,
    };
}
