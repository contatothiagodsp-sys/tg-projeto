using System.IO;
using ThgOptimization.Core.Performance;
using Xunit;

namespace ThgOptimization.Tests;

public class PowerAndMouseBackupTests
{
    private const string BalancedGuid = "381b4222-f694-41f0-9685-ff5bb260df2e";
    private const string UltimateGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";

    private sealed class FakePowerIo : WindowsTweaks.IPowerBackupIo
    {
        public string? Scheme = BalancedGuid;
        public readonly Dictionary<(string Scheme, string Sub, string Setting), int?> AcValues = new();
        public readonly List<string> Events = new();

        public string? ActiveScheme()
        {
            Events.Add("power.read_scheme");
            return Scheme;
        }

        public bool IsGamingPlan(string? guid) => string.Equals(guid, UltimateGuid, StringComparison.OrdinalIgnoreCase);

        public string ActivateBest()
        {
            Events.Add("power.activate_best");
            Scheme = UltimateGuid;
            return "";
        }

        public void SetActiveSchemeChecked(string guid)
        {
            Events.Add($"power.set_active:{guid}");
            Scheme = guid;
        }

        public int? ReadAc(string scheme, string sub, string setting)
        {
            Events.Add($"ac.read:{scheme}:{setting}");
            return AcValues.GetValueOrDefault((scheme, sub, setting));
        }

        public void WriteAc(string scheme, string sub, string setting, int value)
        {
            Events.Add($"ac.write:{scheme}:{setting}={value}");
            AcValues[(scheme, sub, setting)] = value;
        }

        public void RefreshActiveScheme(string? activeScheme) => Events.Add($"power.refresh:{activeScheme}");
    }

    private sealed class FakeMouseIo : WindowsTweaks.IMouseBackupIo
    {
        public readonly Dictionary<string, string?> Fields = new()
        {
            ["MouseSpeed"] = "2",
            ["MouseThreshold1"] = "8",
            ["MouseThreshold2"] = "12",
        };
        public readonly List<string> Events = new();
        public string? FailReadOn;
        public bool FailMidWrite;

        public string? ReadField(string name)
        {
            Events.Add($"mouse.read:{name}");
            if (name == FailReadOn) throw new UnauthorizedAccessException("sem leitura");
            return Fields.GetValueOrDefault(name);
        }

        public void ApplyFields(string[] values)
        {
            Events.Add("mouse.apply");
            Fields["MouseSpeed"] = values[0];
            if (FailMidWrite) throw new IOException("falha entre campos do mouse");
            Fields["MouseThreshold1"] = values[1];
            Fields["MouseThreshold2"] = values[2];
        }
    }

    [Fact]
    public void L010_boost_apply_does_not_remember_id_when_original_capture_fails()
    {
        var tweak = new Tweak
        {
            Id = "power",
            Title = "Plano de energia",
            Weight = 6,
            Read = () => false,
            Write = (_, _) => throw new InvalidOperationException("sem leitura do plano ativo"),
            Restore = _ => { },
        };

        var s = new AppSettings();
        var res = GameBoostSession.Apply(s, new[] { tweak }, "AMD Ryzen 7 9800X3D", isLaptop: false);

        Assert.Equal(1, res.Failed);
        Assert.DoesNotContain("power", s.BoostSessionTweaks);
        Assert.False(GameBoostSession.HasPendingSession(s));

        // Com PrepareBackup: captura e salva o original antes de Remember; falha após Remember mantém ambos pendentes.
        var order = new List<string>();
        var preparedTweak = new Tweak
        {
            Id = "mouse",
            Title = "Mouse",
            Weight = 3,
            Read = () => false,
            PrepareBackup = st =>
            {
                order.Add("prepare");
                st.TweakBackup["mouse.MouseSpeed"] = "2";
            },
            Write = (_, _) =>
            {
                order.Add("write");
                throw new IOException("falha no meio do mouse");
            },
            Restore = _ => { },
        };
        var s2 = new AppSettings();
        var res2 = GameBoostSession.Apply(s2, new[] { preparedTweak }, "AMD Ryzen 7 9800X3D", isLaptop: false);
        Assert.Equal(new[] { "prepare", "write" }, order);
        Assert.Equal(1, res2.Failed);
        Assert.Equal("2", s2.TweakBackup["mouse.MouseSpeed"]);
        Assert.Contains("mouse", s2.BoostSessionTweaks);
    }

    [Fact]
    public void L010_power_mouse_and_powersetting_capture_and_persist_before_writing()
    {
        var powerIo = new FakePowerIo();
        powerIo.AcValues[(BalancedGuid, "sub", "usb")] = 1;
        var s = new AppSettings();

        WindowsTweaks.WritePowerWithIo(true, s, powerIo, () => powerIo.Events.Add("save.power"));
        Assert.Equal(new[] { "power.read_scheme", "save.power", "power.activate_best" }, powerIo.Events);
        Assert.Equal(BalancedGuid, s.TweakBackup["power"]);

        powerIo.Events.Clear();
        powerIo.Scheme = BalancedGuid;
        WindowsTweaks.WritePowerSettingWithIo("usbsuspend", "sub", "usb", on: 0, enable: true, s, powerIo, () => powerIo.Events.Add("save.usb"));
        Assert.Equal(new[] { "power.read_scheme", $"ac.read:{BalancedGuid}:usb", "save.usb", $"ac.write:{BalancedGuid}:usb=0" }, powerIo.Events);
        Assert.Equal("1", s.TweakBackup[$"usbsuspend.{BalancedGuid}"]);

        var mouseIo = new FakeMouseIo();
        WindowsTweaks.WriteMouseWithIo(true, s, mouseIo, () => mouseIo.Events.Add("save.mouse"));
        Assert.Equal(new[] { "mouse.read:MouseSpeed", "mouse.read:MouseThreshold1", "mouse.read:MouseThreshold2", "save.mouse", "mouse.apply" }, mouseIo.Events);
        Assert.Equal("2", s.TweakBackup["mouse.MouseSpeed"]);
        Assert.Equal("8", s.TweakBackup["mouse.MouseThreshold1"]);
        Assert.Equal("12", s.TweakBackup["mouse.MouseThreshold2"]);
    }

    [Fact]
    public void L010_capture_or_persistence_failure_blocks_system_write_and_rolls_back_memory()
    {
        // Falha na captura: plano nulo, AcIndex nulo e leitura do mouse com exceção -> zero saves e zero escritas.
        var powerIo = new FakePowerIo { Scheme = null };
        int saves = 0;
        var s = new AppSettings();

        Assert.Throws<InvalidOperationException>(() =>
            WindowsTweaks.WritePowerWithIo(true, s, powerIo, () => saves++));
        Assert.Equal(0, saves);
        Assert.Empty(s.TweakBackup);
        Assert.DoesNotContain(powerIo.Events, e => e.Contains("activate") || e.Contains("set_active"));

        powerIo.Scheme = BalancedGuid; // AcValues não tem ("sub", "usb") -> ReadAc retorna null
        Assert.Throws<InvalidOperationException>(() =>
            WindowsTweaks.WritePowerSettingWithIo("usbsuspend", "sub", "usb", on: 0, enable: true, s, powerIo, () => saves++));
        Assert.Equal(0, saves);
        Assert.Empty(s.TweakBackup);
        Assert.DoesNotContain(powerIo.Events, e => e.Contains("ac.write"));

        var mouseIo = new FakeMouseIo { FailReadOn = "MouseThreshold2" };
        Assert.Throws<UnauthorizedAccessException>(() =>
            WindowsTweaks.WriteMouseWithIo(true, s, mouseIo, () => saves++));
        Assert.Equal(0, saves);
        Assert.Empty(s.TweakBackup);
        Assert.DoesNotContain(mouseIo.Events, e => e == "mouse.apply");

        // Falha na persistência (save lança) -> remove da memória e não altera o sistema.
        mouseIo.FailReadOn = null;
        powerIo.AcValues[(BalancedGuid, "sub", "usb")] = 1;

        Assert.Throws<IOException>(() =>
            WindowsTweaks.WritePowerWithIo(true, s, powerIo, () => throw new IOException("disco cheio")));
        Assert.False(s.TweakBackup.ContainsKey("power"));
        Assert.Equal(BalancedGuid, powerIo.Scheme);

        Assert.Throws<IOException>(() =>
            WindowsTweaks.WritePowerSettingWithIo("usbsuspend", "sub", "usb", on: 0, enable: true, s, powerIo, () => throw new IOException("disco cheio")));
        Assert.False(s.TweakBackup.ContainsKey($"usbsuspend.{BalancedGuid}"));
        Assert.Equal(1, powerIo.AcValues[(BalancedGuid, "sub", "usb")]);

        Assert.Throws<IOException>(() =>
            WindowsTweaks.WriteMouseWithIo(true, s, mouseIo, () => throw new IOException("disco cheio")));
        Assert.False(s.TweakBackup.ContainsKey("mouse.MouseSpeed"));
        Assert.Equal("2", mouseIo.Fields["MouseSpeed"]);
    }

    [Fact]
    public void L010_roundtrip_and_process_died_mid_write_restores_power_and_mouse_after_reload()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thg-l010-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var vault = Infrastructure.CryptoVault.ForDirectory(dir, "S-1-5-21-l010");
            var powerIo = new FakePowerIo();
            powerIo.AcValues[(BalancedGuid, "sub", "usb")] = 1;
            powerIo.AcValues[(UltimateGuid, "sub", "usb")] = 1;
            var mouseIo = new FakeMouseIo { FailMidWrite = true };

            var s = new AppSettings();
            Action save = () => s.SaveTo(dir, vault);

            // Aplica power e usbsuspend, depois falha no meio dos campos do mouse (simulando queda no meio).
            WindowsTweaks.WritePowerWithIo(true, s, powerIo, save);
            WindowsTweaks.WritePowerSettingWithIo("usbsuspend", "sub", "usb", on: 0, enable: true, s, powerIo, save);
            Assert.Throws<IOException>(() => WindowsTweaks.WriteMouseWithIo(true, s, mouseIo, save));

            Assert.Equal("0", mouseIo.Fields["MouseSpeed"]);
            Assert.Equal("8", mouseIo.Fields["MouseThreshold1"]); // ficou no meio!

            // Processo reabre do cofre temporário: todos os originais já estavam no disco.
            var reloaded = AppSettings.LoadFrom(dir, vault);
            Assert.Equal(BalancedGuid, reloaded.TweakBackup["power"]);
            Assert.Equal("1", reloaded.TweakBackup[$"usbsuspend.{UltimateGuid}"]);
            Assert.Equal("2", reloaded.TweakBackup["mouse.MouseSpeed"]);
            Assert.Equal("8", reloaded.TweakBackup["mouse.MouseThreshold1"]);
            Assert.Equal("12", reloaded.TweakBackup["mouse.MouseThreshold2"]);

            // Restaura com o provedor limpo e confere ida e volta completa.
            mouseIo.FailMidWrite = false;
            WindowsTweaks.RestoreMouseWithIo(reloaded, mouseIo);
            WindowsTweaks.RestorePowerSettingWithIo("usbsuspend", "sub", "usb", reloaded, powerIo);
            WindowsTweaks.RestorePowerWithIo(reloaded, powerIo);

            Assert.Equal("2", mouseIo.Fields["MouseSpeed"]);
            Assert.Equal("8", mouseIo.Fields["MouseThreshold1"]);
            Assert.Equal("12", mouseIo.Fields["MouseThreshold2"]);
            Assert.Equal(3, WindowsTweaks.VerifyMouseRestoredWithIo(reloaded, mouseIo).Count);
            Assert.Equal(1, powerIo.AcValues[(UltimateGuid, "sub", "usb")]);
            Assert.Single(WindowsTweaks.VerifyPowerSettingRestoredWithIo("usbsuspend", "sub", "usb", reloaded, powerIo));
            Assert.Equal(BalancedGuid, powerIo.Scheme);
            Assert.Single(WindowsTweaks.VerifyPowerRestoredWithIo(reloaded, powerIo));
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}
