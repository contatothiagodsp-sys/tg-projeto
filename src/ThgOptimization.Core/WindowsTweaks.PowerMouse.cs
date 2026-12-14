using Microsoft.Win32;

namespace ThgOptimization;

public static partial class WindowsTweaks
{
    internal interface IPowerBackupIo
    {
        string? ActiveScheme();
        bool IsGamingPlan(string? guid);
        string ActivateBest();
        void SetActiveSchemeChecked(string guid);
        int? ReadAc(string scheme, string sub, string setting);
        void WriteAc(string scheme, string sub, string setting, int value);
        void RefreshActiveScheme(string? activeScheme);
    }

    internal interface IMouseBackupIo
    {
        string? ReadField(string name);
        void ApplyFields(string[] values);
    }

    private sealed class RealPowerBackupIo : IPowerBackupIo
    {
        public static readonly RealPowerBackupIo Instance = new();
        public string? ActiveScheme() => WindowsTweaks.ActiveScheme();
        public bool IsGamingPlan(string? guid) => PowerPlan.IsGamingPlan(guid);
        public string ActivateBest() => PowerPlan.ActivateBest();
        public void SetActiveSchemeChecked(string guid) => PowerCfgChecked($"/setactive {guid}");
        public int? ReadAc(string scheme, string sub, string setting) => AcIndex(scheme, sub, setting);
        public void WriteAc(string scheme, string sub, string setting, int value)
        {
            if (!Infrastructure.PowerApi.WriteAc(scheme, sub, setting, (uint)value))
            {
                PowerCfgChecked($"/setacvalueindex {scheme} {sub} {setting} {value}");
                PowerCfgChecked("/setactive scheme_current");
            }
        }
        public void RefreshActiveScheme(string? activeScheme)
        {
            if (!Infrastructure.PowerApi.SetActiveScheme(activeScheme ?? ""))
                PowerCfgChecked("/setactive scheme_current");
        }
    }

    private sealed class RealMouseBackupIo : IMouseBackupIo
    {
        public static readonly RealMouseBackupIo Instance = new();
        public string? ReadField(string name) => ReadString(Registry.CurrentUser, @"Control Panel\Mouse", name);
        public void ApplyFields(string[] values) => ApplyMouse(values);
    }

    private static string? StrictGuid(string? s) =>
        Guid.TryParse(s, out var g) ? g.ToString("D") : null;

    internal static void CaptureAndPersistBackup(AppSettings s, Action save, params (string Key, string? Value)[] entries)
    {
        var previous = new Dictionary<string, (bool HadKey, string? OldValue)>(StringComparer.Ordinal);
        bool changed = false;

        lock (AppSettings.SaveLock)
        {
            foreach (var (key, value) in entries)
            {
                if (!s.TweakBackup.ContainsKey(key))
                {
                    previous[key] = (false, null);
                    s.TweakBackup[key] = value;
                    changed = true;
                }
            }
        }

        if (!changed) return;

        try
        {
            save();
        }
        catch
        {
            lock (AppSettings.SaveLock)
            {
                foreach (var (key, state) in previous)
                {
                    if (!state.HadKey) s.TweakBackup.Remove(key);
                    else s.TweakBackup[key] = state.OldValue;
                }
            }
            throw;
        }
    }

    private static void ReplaceAndPersistBackup(AppSettings s, Action save, string key, string value)
    {
        bool hadKey;
        string? oldValue;
        lock (AppSettings.SaveLock)
        {
            hadKey = s.TweakBackup.TryGetValue(key, out oldValue);
            s.TweakBackup[key] = value;
        }
        try
        {
            save();
        }
        catch
        {
            lock (AppSettings.SaveLock)
            {
                if (hadKey) s.TweakBackup[key] = oldValue;
                else s.TweakBackup.Remove(key);
            }
            throw;
        }
    }

    internal static string PreparePowerBackup(AppSettings s, IPowerBackupIo io, Action save)
    {
        if (s.TweakBackup.TryGetValue("power", out var existing) && StrictGuid(existing) is string existingGuid)
            return existingGuid;

        if (StrictGuid(io.ActiveScheme()) is not string currentGuid)
            throw new InvalidOperationException("Não foi possível ler o GUID do plano de energia ativo antes de alterar.");

        if (s.TweakBackup.ContainsKey("power"))
            ReplaceAndPersistBackup(s, save, "power", currentGuid);
        else
            CaptureAndPersistBackup(s, save, ("power", currentGuid));

        return currentGuid;
    }

    internal static void WritePowerWithIo(bool on, AppSettings s, IPowerBackupIo io, Action save)
    {
        string backupGuid = PreparePowerBackup(s, io, save);
        if (on)
        {
            string err = io.ActivateBest();
            if (err.Length > 0) throw new InvalidOperationException(err);
        }
        else if (!io.IsGamingPlan(backupGuid))
        {
            io.SetActiveSchemeChecked(backupGuid);
        }
        else
        {
            io.SetActiveSchemeChecked(PowerPlan.Balanced);
        }
    }

    internal static void RestorePowerWithIo(AppSettings s, IPowerBackupIo io)
    {
        if (SafeGuid(s.TweakBackup.GetValueOrDefault("power")) is string prev)
            io.SetActiveSchemeChecked(prev);
    }

    internal static IReadOnlyList<string> VerifyPowerRestoredWithIo(AppSettings s, IPowerBackupIo io) =>
        SafeGuid(s.TweakBackup.GetValueOrDefault("power")) is string prev
        && string.Equals(io.ActiveScheme(), prev, StringComparison.OrdinalIgnoreCase)
            ? new[] { "power" }
            : Array.Empty<string>();

    private static readonly string[] MouseFieldNames = { "MouseSpeed", "MouseThreshold1", "MouseThreshold2" };

    internal static void PrepareMouseBackup(AppSettings s, IMouseBackupIo io, Action save)
    {
        var missing = new List<(string Key, string? Value)>();
        foreach (var n in MouseFieldNames)
        {
            string bk = $"mouse.{n}";
            if (s.TweakBackup.ContainsKey(bk)) continue;
            missing.Add((bk, io.ReadField(n)));
        }
        if (missing.Count > 0)
            CaptureAndPersistBackup(s, save, missing.ToArray());
    }

    internal static void WriteMouseWithIo(bool on, AppSettings s, IMouseBackupIo io, Action save)
    {
        PrepareMouseBackup(s, io, save);
        var v = on ? new[] { "0", "0", "0" } : MouseRestoreValues(s.TweakBackup);
        io.ApplyFields(v);
    }

    internal static void RestoreMouseWithIo(AppSettings s, IMouseBackupIo io)
    {
        if (!s.TweakBackup.ContainsKey("mouse.MouseSpeed")) return;
        io.ApplyFields(MouseRestoreValues(s.TweakBackup));
    }

    internal static IReadOnlyList<string> VerifyMouseRestoredWithIo(AppSettings s, IMouseBackupIo io)
    {
        if (!s.TweakBackup.ContainsKey("mouse.MouseSpeed")) return Array.Empty<string>();
        string[] expected = MouseRestoreValues(s.TweakBackup);
        for (int i = 0; i < MouseFieldNames.Length; i++)
            if (io.ReadField(MouseFieldNames[i]) != expected[i])
                return Array.Empty<string>();
        return s.TweakBackup.Keys.Where(k => k.StartsWith("mouse.", StringComparison.Ordinal)).ToList();
    }

    internal static string PreparePowerSettingBackup(string id, string sub, string setting, AppSettings s, IPowerBackupIo io, Action save)
    {
        if (StrictGuid(io.ActiveScheme()) is not string scheme)
            throw new InvalidOperationException($"Não foi possível ler o plano de energia ativo antes de alterar '{id}'.");

        string bk = $"{id}.{scheme}";
        if (s.TweakBackup.TryGetValue(bk, out var existing) && int.TryParse(existing, out _))
            return scheme;

        if (io.ReadAc(scheme, sub, setting) is not int cur)
            throw new InvalidOperationException($"Não foi possível ler o valor atual de '{id}' no plano {scheme} antes de alterar.");

        if (s.TweakBackup.ContainsKey(bk))
            ReplaceAndPersistBackup(s, save, bk, cur.ToString());
        else
            CaptureAndPersistBackup(s, save, (bk, cur.ToString()));

        return scheme;
    }

    internal static void WritePowerSettingWithIo(string id, string sub, string setting, int on, bool enable, AppSettings s, IPowerBackupIo io, Action save)
    {
        string scheme = PreparePowerSettingBackup(id, sub, setting, s, io, save);
        string bk = $"{id}.{scheme}";
        int value = enable ? on : (int.TryParse(s.TweakBackup.GetValueOrDefault(bk), out int prev) && prev != on ? prev : DefaultOff(on));
        io.WriteAc(scheme, sub, setting, value);
    }

    internal static void RestorePowerSettingWithIo(string id, string sub, string setting, AppSettings s, IPowerBackupIo io)
    {
        var matches = s.TweakBackup.Where(kv => kv.Key.StartsWith(id + ".", StringComparison.Ordinal)).ToList();
        if (matches.Count == 0) return;
        foreach (var (key, prev) in matches)
        {
            if (prev is null) continue;
            if (SafeGuid(key[(id.Length + 1)..]) is not string scheme || !int.TryParse(prev, out int v)) continue;
            io.WriteAc(scheme, sub, setting, v);
        }
        io.RefreshActiveScheme(io.ActiveScheme());
    }

    internal static IReadOnlyList<string> VerifyPowerSettingRestoredWithIo(string id, string sub, string setting, AppSettings s, IPowerBackupIo io)
    {
        var ok = new List<string>();
        foreach (var (key, prev) in s.TweakBackup.Where(kv => kv.Key.StartsWith(id + ".", StringComparison.Ordinal)).ToList())
        {
            if (prev is null) continue;
            if (SafeGuid(key[(id.Length + 1)..]) is not string scheme || !int.TryParse(prev, out int v)) continue;
            if (io.ReadAc(scheme, sub, setting) == v) ok.Add(key);
        }
        return ok;
    }
}
