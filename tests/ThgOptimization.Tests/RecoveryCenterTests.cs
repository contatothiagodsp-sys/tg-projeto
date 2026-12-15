using ThgOptimization.Core.Performance;
using Xunit;

namespace ThgOptimization.Tests;

public class RecoveryCenterTests
{
    [Theory]
    [InlineData("power.plan", RecoveryCenter.Windows)]
    [InlineData("display.\\\\.\\DISPLAY1", RecoveryCenter.Displays)]
    [InlineData("sec.smartscreen", RecoveryCenter.Shield)]
    [InlineData("guardian.pua", RecoveryCenter.Shield)]
    [InlineData("nv.profile.cs2", RecoveryCenter.Nvidia)]
    [InlineData("net.dns", RecoveryCenter.Dns)]
    [InlineData("comp.irq@SYSTEM\\x", RecoveryCenter.Competitive)]
    [InlineData("comp.prof.ifeo.CpuPriorityClass@game.exe", RecoveryCenter.Competitive)]
    [InlineData("clean.xbox", RecoveryCenter.Cleanup)]
    [InlineData("oled.autohide", RecoveryCenter.Oled)]
    public void Keys_fall_in_the_page_that_owns_them(string key, string group) =>
        Assert.Equal(group, RecoveryCenter.GroupOf(key));

    [Theory]
    [InlineData("ddu.backup")]
    [InlineData("sec.sched.w32")]
    public void Keys_with_their_own_undo_are_left_out(string key) => Assert.Null(RecoveryCenter.GroupOf(key));

    [Fact]
    public void Items_count_per_group_and_keep_empty_groups()
    {
        var items = RecoveryCenter.Items(new[] { "power.plan", "mouse.accel", "sec.smartscreen", "ddu.backup", "net.dns" });
        Assert.Equal(2, items.Single(i => i.Id == RecoveryCenter.Windows).Count);
        Assert.Equal(1, items.Single(i => i.Id == RecoveryCenter.Shield).Count);
        Assert.Equal(1, items.Single(i => i.Id == RecoveryCenter.Dns).Count);
        Assert.Equal(0, items.Single(i => i.Id == RecoveryCenter.Nvidia).Count);
        Assert.Equal(0, items.Single(i => i.Id == RecoveryCenter.Qos).Count);
        Assert.Equal(0, items.Single(i => i.Id == RecoveryCenter.Startup).Count);
        Assert.Equal(10, items.Count);
    }

    [Fact]
    public void Unknown_group_is_reported_not_thrown()
    {
        var failed = RecoveryCenter.Restore("nada", new AppSettings(), Array.Empty<Tweak>());
        Assert.Single(failed);
    }

    [Fact]
    public void L005a_empty_restorer_list_conserves_backups_and_reports_failure_across_retries()
    {
        var s = new AppSettings();
        s.TweakBackup["clean.diagtrack"] = "2";
        s.TweakBackup["comp.timer"] = "True|True";
        s.TweakBackup["power"] = "381b4222-f694-41f0-9685-ff5bb260df2e";
        s.TweakBackup["chave.desconhecida"] = "v1";

        // Simula o que a tela fazia antes: ctx.Tweaks = WindowsTweaks.All() (sem clean.* nem comp.*),
        // e lista vazia para Windows.
        var emptyTweaks = Array.Empty<Tweak>();

        var cleanFailed1 = RecoveryCenter.Restore(RecoveryCenter.Cleanup, s, emptyTweaks);
        var cleanFailed2 = RecoveryCenter.Restore(RecoveryCenter.Cleanup, s, emptyTweaks);
        Assert.NotEmpty(cleanFailed1);
        Assert.NotEmpty(cleanFailed2);
        Assert.Equal("2", s.TweakBackup["clean.diagtrack"]);

        var compFailed1 = RecoveryCenter.Restore(RecoveryCenter.Competitive, s, emptyTweaks);
        var compFailed2 = RecoveryCenter.Restore(RecoveryCenter.Competitive, s, emptyTweaks);
        Assert.NotEmpty(compFailed1);
        Assert.NotEmpty(compFailed2);
        Assert.Equal("True|True", s.TweakBackup["comp.timer"]);

        var winFailed1 = RecoveryCenter.Restore(RecoveryCenter.Windows, s, emptyTweaks);
        var winFailed2 = RecoveryCenter.Restore(RecoveryCenter.Windows, s, emptyTweaks);
        Assert.NotEmpty(winFailed1);
        Assert.NotEmpty(winFailed2);
        Assert.Equal("381b4222-f694-41f0-9685-ff5bb260df2e", s.TweakBackup["power"]);
        Assert.Equal("v1", s.TweakBackup["chave.desconhecida"]);
    }

    [Fact]
    public void L005b_restore_catalog_covers_legacy_and_cleanup_without_exposing_them_in_All()
    {
        var s = new AppSettings { AutoGameMode = true, GameModeTimer = true };
        var shownIds = WindowsTweaks.All().Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("clean.diagtrack", shownIds);
        Assert.DoesNotContain("comp.hpet", shownIds);
        Assert.DoesNotContain("comp.timer", shownIds);

        var catalogIds = WindowsTweaks.RestoreCatalog(s).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("clean.diagtrack", catalogIds);
        Assert.Contains("inputqueues", catalogIds);
        Assert.Contains("thread.director", catalogIds);
        Assert.Contains("comp.hpet", catalogIds);
        Assert.Contains("comp.timer", catalogIds);
        Assert.Contains("comp.ulps", catalogIds);
        Assert.Contains("gpumsi", catalogIds);

        // Chave conhecida (comp.timer) + chave desconhecida no catálogo:
        // a conhecida é restaurada e a desconhecida é conservada com pendência reportada.
        s.TweakBackup["comp.timer"] = "False|False";
        s.TweakBackup["comp.legado.desconhecido"] = "valor-antigo";
        var failed = RecoveryCenter.Restore(RecoveryCenter.Competitive, s);
        Assert.False(s.AutoGameMode);
        Assert.False(s.GameModeTimer);
        Assert.NotEmpty(failed);
        Assert.Equal("valor-antigo", s.TweakBackup["comp.legado.desconhecido"]);
    }

    [Fact]
    public void L005c_partial_restore_removes_only_confirmed_reread_keys_and_second_call_is_idempotent()
    {
        // Estado simulado em memória (nunca toca o registro nem serviços reais)
        var simulatedSystem = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["clean.diagtrack"] = "4",
            ["comp.timer"] = "True|True",
            ["comp.hpet.useplatformclock"] = "yes",
        };
        var s = new AppSettings { AutoGameMode = true, GameModeTimer = true };
        s.TweakBackup["clean.diagtrack"] = "2";
        s.TweakBackup["comp.timer"] = "False|False";
        s.TweakBackup["comp.hpet.useplatformclock"] = "<ausente>";
        s.TweakBackup["comp.legado.desconhecido"] = "antigo";
        s.TweakBackup[@"comp.irq@SYSTEM\CurrentControlSet\Enum\PCI\VEN_DEAD&DEV_BEEF\0\Device Parameters\Interrupt Management\Affinity Policy"] = "-|-";

        var fakeTweaks = new List<Tweak>
        {
            new()
            {
                Id = "clean.diagtrack",
                Title = "DiagTrack",
                Restore = _ => simulatedSystem["clean.diagtrack"] = "2",
                VerifyRestoredKeys = st => simulatedSystem.GetValueOrDefault("clean.diagtrack") == st.TweakBackup.GetValueOrDefault("clean.diagtrack")
                    ? new[] { "clean.diagtrack" } : Array.Empty<string>(),
            },
            new()
            {
                Id = "comp.timer",
                Title = "Timer",
                Restore = st => { st.AutoGameMode = false; st.GameModeTimer = false; },
                VerifyRestoredKeys = st => !st.AutoGameMode && !st.GameModeTimer
                    ? new[] { "comp.timer" } : Array.Empty<string>(),
            },
            new()
            {
                // Restore não lança exceção, mas a releitura NÃO confirma (simula escrita que não fixou ou processo interrompido).
                Id = "comp.hpet",
                Title = "HPET",
                Restore = _ => { /* não altera simulatedSystem["comp.hpet.useplatformclock"] */ },
                VerifyRestoredKeys = _ => Array.Empty<string>(),
            },
        };

        // Limpeza: clean.diagtrack é confirmado por releitura e removido.
        RecoveryResult cleanRes = RecoveryCenter.RestoreGroup(RecoveryCenter.Cleanup, s, fakeTweaks);
        Assert.True(cleanRes.AllRestored);
        Assert.Equal(1, cleanRes.RestoredCount);
        Assert.Equal(0, cleanRes.PendingCount);
        Assert.False(s.TweakBackup.ContainsKey("clean.diagtrack"));

        // Competitivo: comp.timer volta e sai; comp.hpet (sem confirmação), chave desconhecida e dispositivo ausente ficam.
        RecoveryResult compRes1 = RecoveryCenter.RestoreGroup(RecoveryCenter.Competitive, s, fakeTweaks);
        Assert.False(compRes1.AllRestored);
        Assert.Equal(new[] { "comp.timer" }, compRes1.RestoredKeys);
        Assert.Equal(3, compRes1.PendingCount);
        Assert.Contains("comp.hpet.useplatformclock", compRes1.PendingKeys);
        Assert.Contains("comp.legado.desconhecido", compRes1.UnknownKeys);
        Assert.False(s.TweakBackup.ContainsKey("comp.timer"));
        Assert.True(s.TweakBackup.ContainsKey("comp.hpet.useplatformclock"));
        Assert.True(s.TweakBackup.ContainsKey("comp.legado.desconhecido"));
        Assert.True(s.TweakBackup.ContainsKey(@"comp.irq@SYSTEM\CurrentControlSet\Enum\PCI\VEN_DEAD&DEV_BEEF\0\Device Parameters\Interrupt Management\Affinity Policy"));

        // Segunda chamada: idempotente — não remove nenhuma das restantes e mantém a mesma contagem.
        var snapshotKeysBeforeSecond = s.TweakBackup.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
        RecoveryResult compRes2 = RecoveryCenter.RestoreGroup(RecoveryCenter.Competitive, s, fakeTweaks);
        Assert.Equal(0, compRes2.RestoredCount);
        Assert.Equal(3, compRes2.PendingCount);
        Assert.Equal(snapshotKeysBeforeSecond, s.TweakBackup.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList());
    }

    [Fact]
    public void L005c_missing_device_and_unconfirmed_tweak_are_never_removed_by_real_catalog()
    {
        var s = new AppSettings();
        const string missingPciMsi = @"gpumsi.SYSTEM\CurrentControlSet\Enum\PCI\VEN_DEAD&DEV_BEEF\0\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";
        const string missingPciIrq = @"comp.irq@SYSTEM\CurrentControlSet\Enum\PCI\VEN_DEAD&DEV_BEEF\0\Device Parameters\Interrupt Management\Affinity Policy";
        s.TweakBackup[missingPciMsi] = "1";
        s.TweakBackup[missingPciIrq] = "4|01";
        s.TweakBackup["chave.desconhecida"] = "x";

        var winRes = RecoveryCenter.RestoreGroup(RecoveryCenter.Windows, s);
        Assert.False(winRes.AllRestored);
        Assert.Equal(2, winRes.PendingCount);
        Assert.True(s.TweakBackup.ContainsKey(missingPciMsi));
        Assert.True(s.TweakBackup.ContainsKey("chave.desconhecida"));

        var compRes = RecoveryCenter.RestoreGroup(RecoveryCenter.Competitive, s);
        Assert.False(compRes.AllRestored);
        Assert.Equal(1, compRes.PendingCount);
        Assert.True(s.TweakBackup.ContainsKey(missingPciIrq));

        // Chaves desconhecidas em OLED e SHIELD também não são apagadas.
        s.TweakBackup["oled.desconhecido"] = "1";
        var oledRes = RecoveryCenter.RestoreGroup(RecoveryCenter.Oled, s);
        Assert.False(oledRes.AllRestored);
        Assert.Equal(1, oledRes.PendingCount);
        Assert.Equal("1", s.TweakBackup["oled.desconhecido"]);
    }

    [Fact]
    public void L005c_roundtrip_and_process_died_mid_restore_preserves_pending_after_reload()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thg-l005c-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var vault = Infrastructure.CryptoVault.ForDirectory(dir, "S-1-5-21-l005c");
            var sim = new Dictionary<string, string>(StringComparer.Ordinal) { ["clean.diagtrack"] = "4" };

            var s = new AppSettings { AutoGameMode = true, GameModeTimer = true };
            s.TweakBackup["comp.timer"] = "False|False";
            s.TweakBackup["clean.diagtrack"] = "2";
            s.TweakBackup["comp.desconhecido"] = "orig";
            s.SaveTo(dir, vault);

            // Simula morte do processo após restaurar apenas comp.timer (sem gravar o fim de clean.diagtrack ainda):
            var fakeTweaks = new List<Tweak>
            {
                new()
                {
                    Id = "comp.timer", Title = "Timer",
                    Restore = st => { st.AutoGameMode = false; st.GameModeTimer = false; },
                    VerifyRestoredKeys = st => !st.AutoGameMode && !st.GameModeTimer ? new[] { "comp.timer" } : Array.Empty<string>(),
                },
                new()
                {
                    Id = "clean.diagtrack", Title = "DiagTrack",
                    Restore = _ => sim["clean.diagtrack"] = "2",
                    VerifyRestoredKeys = st => sim.GetValueOrDefault("clean.diagtrack") == st.TweakBackup.GetValueOrDefault("clean.diagtrack")
                        ? new[] { "clean.diagtrack" } : Array.Empty<string>(),
                },
            };

            var r1 = RecoveryCenter.RestoreGroup(RecoveryCenter.Competitive, s, fakeTweaks);
            s.SaveTo(dir, vault);
            Assert.Equal(new[] { "comp.timer" }, r1.RestoredKeys);
            Assert.Equal(1, r1.PendingCount);

            // Reabre após crash no meio: clean.diagtrack e comp.desconhecido sobreviveram; comp.timer já saiu.
            var reloaded = AppSettings.LoadFrom(dir, vault);
            Assert.False(reloaded.TweakBackup.ContainsKey("comp.timer"));
            Assert.Equal("2", reloaded.TweakBackup["clean.diagtrack"]);
            Assert.Equal("orig", reloaded.TweakBackup["comp.desconhecido"]);

            // Retomada após reabertura: restaura clean.diagtrack e mantém comp.desconhecido.
            var r2 = RecoveryCenter.RestoreGroup(RecoveryCenter.Cleanup, reloaded, fakeTweaks);
            reloaded.SaveTo(dir, vault);
            Assert.True(r2.AllRestored);
            Assert.Equal("2", sim["clean.diagtrack"]);

            var finalReload = AppSettings.LoadFrom(dir, vault);
            Assert.False(finalReload.TweakBackup.ContainsKey("clean.diagtrack"));
            Assert.Equal("orig", finalReload.TweakBackup["comp.desconhecido"]);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void L006_windows_does_not_touch_display_or_guardian_and_order_is_independent()
    {
        var calls = new List<string>();
        var sim = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["power"] = "gaming",
            ["display.X"] = "144",
            ["guardian.proxy"] = "1",
        };
        var fakeWin = new[]
        {
            new Tweak
            {
                Id = "power",
                Title = "Energia",
                Restore = _ => { calls.Add("windows"); sim["power"] = "balanced"; },
                VerifyRestoredKeys = st => sim["power"] == st.TweakBackup.GetValueOrDefault("power")
                    ? new[] { "power" } : Array.Empty<string>(),
            },
        };

        var s1 = new AppSettings();
        s1.TweakBackup["power"] = "balanced";
        s1.TweakBackup["display.X"] = "60";
        s1.TweakBackup["guardian.proxy"] = "0";

        // Windows na Central: não chama monitor, não consome guardian.proxy e nem falha por causa deles.
        var winRes = RecoveryCenter.RestoreGroup(RecoveryCenter.Windows, s1, fakeWin);
        Assert.True(winRes.AllRestored);
        Assert.Equal(new[] { "power" }, winRes.RestoredKeys);
        Assert.Equal(new[] { "windows" }, calls);
        Assert.Equal("60", s1.TweakBackup["display.X"]);
        Assert.Equal("0", s1.TweakBackup["guardian.proxy"]);
        Assert.False(WindowsTweaks.IsOtherPageKey("power"));
        Assert.True(WindowsTweaks.IsOtherPageKey("guardian.proxy"));
        Assert.True(WindowsTweaks.IsOtherPageKey("display.X"));

        // Ordem (Windows -> Shield -> Display) vs (Display -> Shield -> Windows) dá o mesmo resultado final.
        static void RunGroup(string group, AppSettings st, IReadOnlyList<Tweak> win, Dictionary<string, string> state)
        {
            if (group == RecoveryCenter.Windows)
            {
                var r = RecoveryCenter.RestoreGroup(RecoveryCenter.Windows, st, win);
                Assert.True(r.AllRestored);
            }
            else if (group == RecoveryCenter.Shield)
            {
                var failed = SecurityAudit.RestoreAllCore(st, (k, prev) =>
                {
                    state[k] = prev ?? "";
                    return null;
                });
                Assert.Empty(failed);
            }
            else if (group == RecoveryCenter.Displays)
            {
                if (st.TweakBackup.TryGetValue("display.X", out var prev))
                {
                    state["display.X"] = prev!;
                    if (state["display.X"] == prev) st.TweakBackup.Remove("display.X");
                }
            }
        }

        var stateA = new Dictionary<string, string> { ["power"] = "g", ["display.X"] = "144", ["guardian.proxy"] = "1" };
        var sA = new AppSettings();
        sA.TweakBackup["power"] = "balanced"; sA.TweakBackup["display.X"] = "60"; sA.TweakBackup["guardian.proxy"] = "0";
        var winA = new[] { new Tweak { Id = "power", Title = "Energia", Restore = _ => stateA["power"] = "balanced", VerifyRestoredKeys = st => stateA["power"] == st.TweakBackup["power"] ? new[] { "power" } : Array.Empty<string>() } };
        foreach (var g in new[] { RecoveryCenter.Windows, RecoveryCenter.Shield, RecoveryCenter.Displays })
            RunGroup(g, sA, winA, stateA);

        var stateB = new Dictionary<string, string> { ["power"] = "g", ["display.X"] = "144", ["guardian.proxy"] = "1" };
        var sB = new AppSettings();
        sB.TweakBackup["power"] = "balanced"; sB.TweakBackup["display.X"] = "60"; sB.TweakBackup["guardian.proxy"] = "0";
        var winB = new[] { new Tweak { Id = "power", Title = "Energia", Restore = _ => stateB["power"] = "balanced", VerifyRestoredKeys = st => stateB["power"] == st.TweakBackup["power"] ? new[] { "power" } : Array.Empty<string>() } };
        foreach (var g in new[] { RecoveryCenter.Displays, RecoveryCenter.Shield, RecoveryCenter.Windows })
            RunGroup(g, sB, winB, stateB);

        Assert.Empty(sA.TweakBackup);
        Assert.Empty(sB.TweakBackup);
        Assert.Equal(stateA.OrderBy(kv => kv.Key), stateB.OrderBy(kv => kv.Key));
    }

    [Fact]
    public void L008_qos_has_own_group_saves_policy_origin_requires_reread_and_does_not_touch_dns()
    {
        // Grupo próprio na Central (fora do grupo Windows)
        Assert.Equal(RecoveryCenter.Qos, RecoveryCenter.GroupOf("net.qos.nla"));
        Assert.Equal(RecoveryCenter.Qos, RecoveryCenter.GroupOf("net.qos.pol.tHg DSCP46 cs2.exe"));
        Assert.True(WindowsTweaks.IsOtherPageKey("net.qos.nla"));

        var items = RecoveryCenter.Items(new[] { "net.dns", "net.qos.nla", "net.qos.pol.tHg DSCP46 cs2.exe" });
        Assert.Equal(2, items.Single(i => i.Id == RecoveryCenter.Qos).Count);
        Assert.Equal(1, items.Single(i => i.Id == RecoveryCenter.Dns).Count);
        Assert.Equal(0, items.Single(i => i.Id == RecoveryCenter.Windows).Count);
    }

    private sealed class FakeQosStore : NetExtra.IQosStore
    {
        public string? Nla;
        public readonly Dictionary<string, Dictionary<string, string>> Policies = new(StringComparer.Ordinal);
        public string? FailDeleteOn;
        public bool FailNlaWrite;
        public int GpUpdateCalls;

        public string? ReadNla() => Nla;
        public void WriteNla(string? value)
        {
            if (FailNlaWrite) throw new UnauthorizedAccessException("negado");
            Nla = value;
        }
        public IReadOnlyList<string> ListPolicyNames() => Policies.Keys.ToList();
        public Dictionary<string, string>? ReadPolicy(string policyName) =>
            Policies.TryGetValue(policyName, out var d) ? new Dictionary<string, string>(d, StringComparer.Ordinal) : null;
        public void WritePolicy(string policyName, IReadOnlyDictionary<string, string> values) =>
            Policies[policyName] = new Dictionary<string, string>(values, StringComparer.Ordinal);
        public void DeletePolicy(string policyName)
        {
            if (policyName == FailDeleteOn) return; // simula remoção não confirmada na releitura
            Policies.Remove(policyName);
        }
        public void RefreshGroupPolicy() => GpUpdateCalls++;
    }

    [Fact]
    public void L008_qos_roundtrip_preserves_preexisting_policies_keeps_pending_on_failure_and_never_touches_dns()
    {
        var store = new FakeQosStore { Nla = null };
        store.Policies["OutraPolitica"] = new() { ["Application Name"] = "discord.exe", ["DSCP Value"] = "18" };
        store.Policies["tHg DSCP46 cs2.exe"] = new() { ["Application Name"] = "cs2.exe", ["DSCP Value"] = "32" };

        var s = new AppSettings();
        s.TweakBackup["net.dns"] = "Ethernet|1.1.1.1";

        Assert.Equal("", NetExtra.SetQosCore(true, s, store));
        Assert.Equal("1", store.Nla);
        Assert.Equal("46", store.Policies["tHg DSCP46 cs2.exe"]["DSCP Value"]);
        Assert.StartsWith("pre:", s.TweakBackup["net.qos.pol.tHg DSCP46 cs2.exe"]);
        Assert.Equal("<ausente>", s.TweakBackup["net.qos.pol.tHg DSCP46 cod.exe"]);
        Assert.Equal("<ausente>", s.TweakBackup["net.qos.nla"]);

        // Simula falha parcial na remoção de cod.exe e na escrita de NLA.
        store.FailDeleteOn = "tHg DSCP46 cod.exe";
        store.FailNlaWrite = true;
        var failed1 = NetExtra.RestoreQosCore(s, store);
        Assert.NotEmpty(failed1);
        Assert.True(s.TweakBackup.ContainsKey("net.qos.pol.tHg DSCP46 cod.exe"));
        Assert.True(s.TweakBackup.ContainsKey("net.qos.nla"));
        Assert.False(s.TweakBackup.ContainsKey("net.qos.pol.tHg DSCP46 cs2.exe")); // cs2 voltou para DSCP 32 e foi confirmado!
        Assert.Equal("32", store.Policies["tHg DSCP46 cs2.exe"]["DSCP Value"]);
        Assert.Equal("18", store.Policies["OutraPolitica"]["DSCP Value"]);
        Assert.Equal("Ethernet|1.1.1.1", s.TweakBackup["net.dns"]); // DNS intacto!

        // Segunda tentativa sem falha conclui as pendências e continua sem mexer no DNS.
        store.FailDeleteOn = null;
        store.FailNlaWrite = false;
        var failed2 = NetExtra.RestoreQosCore(s, store);
        Assert.Empty(failed2);
        Assert.DoesNotContain(s.TweakBackup.Keys, k => k.StartsWith("net.qos.", StringComparison.Ordinal));
        Assert.Null(store.Nla);
        Assert.False(store.Policies.ContainsKey("tHg DSCP46 cod.exe"));
        Assert.Equal("32", store.Policies["tHg DSCP46 cs2.exe"]["DSCP Value"]);
        Assert.Equal("18", store.Policies["OutraPolitica"]["DSCP Value"]);
        Assert.Equal("Ethernet|1.1.1.1", s.TweakBackup["net.dns"]);

        // Chave QoS desconhecida na Central: mantém pendência e não mexe no DNS.
        s.TweakBackup["net.qos.desconhecido"] = "x";
        var qRes = RecoveryCenter.RestoreGroup(RecoveryCenter.Qos, s);
        Assert.False(qRes.AllRestored);
        Assert.Equal(1, qRes.PendingCount);
        Assert.Equal("x", s.TweakBackup["net.qos.desconhecido"]);
        Assert.Equal("Ethernet|1.1.1.1", s.TweakBackup["net.dns"]);
    }

    [Fact]
    public void Shield_invalid_format_and_unconfirmed_reread_conserve_keys()
    {
        // Formato inválido nunca pode retornar null nem apagar a chave.
        var bad = new AppSettings();
        bad.TweakBackup["sec.firewall.invalido"] = "off";
        bad.TweakBackup["sec.pua"] = "nao-numero";
        bad.TweakBackup["sec.guest"] = "bad;name";
        bad.TweakBackup["guardian.fw.r1"] = "regra invalida!";

        var badRes = RecoveryCenter.RestoreGroup(RecoveryCenter.Shield, bad);
        Assert.False(badRes.AllRestored);
        Assert.Equal(4, badRes.PendingCount);
        Assert.Equal(4, bad.TweakBackup.Count);

        // Quando a escrita retorna sucesso (null), mas a releitura diverge, todas as chaves ficam preservadas.
        var ops = new FakeShieldOps();
        var s = new AppSettings();
        s.TweakBackup["sec.firewall.publicprofile"] = "off";
        s.TweakBackup["sec.pua"] = "0";
        s.TweakBackup["sec.smb1"] = "on";
        s.TweakBackup["sec.restore"] = "off";
        s.TweakBackup["sec.guest"] = "Guest";
        s.TweakBackup["guardian.fw.r1"] = "tHg_Block_App";

        var failedUnconfirmed = SecurityAudit.RestoreAll(s, ops);
        Assert.Equal(6, failedUnconfirmed.Count);
        Assert.Equal(6, s.TweakBackup.Count);

        // Quando a releitura passa a confirmar, todas as chaves saem.
        ops.ConfirmReread = true;
        var failedConfirmed = SecurityAudit.RestoreAll(s, ops);
        Assert.Empty(failedConfirmed);
        Assert.Empty(s.TweakBackup);
    }

    private sealed class FakeShieldOps : SecurityAudit.IShieldRestoreOps
    {
        public bool ConfirmReread;
        public string? SetFirewallOff(string netshProfile) => null;
        public bool IsFirewallOff(string netshProfile) => ConfirmReread;
        public string? SetPua(int pua) => null;
        public int ReadPua() => ConfirmReread ? 0 : 1;
        public string? EnableSmb1() => null;
        public bool IsSmb1EnabledOrPending() => ConfirmReread;
        public string? DisableSystemRestore(string sysDrive) => null;
        public bool IsSystemRestoreDisabled() => ConfirmReread;
        public string? EnableGuest(string accountName) => null;
        public bool IsGuestActive(string accountName) => ConfirmReread;
        public string? DeleteFirewallRule(string ruleName) => null;
        public bool FirewallRuleExists(string ruleName) => !ConfirmReread;
    }

    [Fact]
    public void Nvidia_restore_requires_reread_confirmation_and_conserves_unconfirmed_keys()
    {
        var fake = new FakeNvSession();
        var s = new AppSettings();
        s.TweakBackup["nv.base.00000001"] = "u:7";
        s.TweakBackup["nv.cs2.exe.00000002"] = "pre";
        s.TweakBackup["nv.lost.exe.00000003"] = "u:5"; // profile ausente não deve apagar valor do usuário
        s.TweakBackup["nv.profile.tHg · CS2"] = "created";

        // Caso 1: escrita retorna 0, mas releitura diverge (valor errado, perfil ainda encontrado).
        fake.ConfirmReread = false;
        string err1 = NvDriverProfiles.RestoreAllCore(s, () => fake);
        Assert.NotEmpty(err1);
        Assert.True(s.TweakBackup.ContainsKey("nv.base.00000001"));
        Assert.True(s.TweakBackup.ContainsKey("nv.cs2.exe.00000002"));
        Assert.True(s.TweakBackup.ContainsKey("nv.lost.exe.00000003"));
        Assert.True(s.TweakBackup.ContainsKey("nv.profile.tHg · CS2"));

        // Caso 2: falha no SaveSettings -> nenhuma chave é removida.
        fake.FailSave = true;
        fake.ConfirmReread = true;
        string errSave = NvDriverProfiles.RestoreAllCore(s, () => fake);
        Assert.NotEmpty(errSave);
        Assert.Equal(4, s.TweakBackup.Count);

        // Caso 3: SaveSettings ok e releitura confirma base, cs2 e profile; lost.exe (u:5 com perfil ausente) permanece pendente.
        fake.FailSave = false;
        fake.ConfirmReread = true;
        string err2 = NvDriverProfiles.RestoreAllCore(s, () => fake);
        Assert.NotEmpty(err2);
        Assert.False(s.TweakBackup.ContainsKey("nv.base.00000001"));
        Assert.False(s.TweakBackup.ContainsKey("nv.cs2.exe.00000002"));
        Assert.False(s.TweakBackup.ContainsKey("nv.profile.tHg · CS2"));
        Assert.True(s.TweakBackup.ContainsKey("nv.lost.exe.00000003"));
    }

    private sealed class FakeNvSession : NvDriverProfiles.INvRestoreSession
    {
        public bool ConfirmReread;
        public bool FailSave;
        private static readonly IntPtr BaseProf = new(1);
        private static readonly IntPtr Cs2Prof = new(2);
        private static readonly IntPtr CustomProf = new(3);

        public (IntPtr Profile, int Status) GetBaseProfile() => (BaseProf, 0);
        public (IntPtr Profile, int Status) FindApplicationProfile(string exe) =>
            exe.Equals("cs2.exe", StringComparison.OrdinalIgnoreCase) ? (Cs2Prof, 0) : (IntPtr.Zero, -163);
        public (IntPtr Profile, int Status) FindProfileByName(string profileName) =>
            ConfirmReread ? (IntPtr.Zero, -163) : (CustomProf, 0);
        public int RestoreSetting(IntPtr profile, uint settingId, string? prev) => 0;
        public (uint Value, bool Predefined)? GetSetting(IntPtr profile, uint settingId, out int status)
        {
            status = 0;
            if (profile == BaseProf && settingId == 1)
                return ConfirmReread ? (7u, false) : (99u, false);
            if (profile == Cs2Prof && settingId == 2)
                return ConfirmReread ? (0u, true) : (42u, false);
            return null;
        }
        public int DeleteProfile(IntPtr profile) => 0;
        public void Save() { if (FailSave) throw new InvalidOperationException("SaveSettings falhou"); }
        public void Dispose() { }
    }

    [Fact]
    public void Dns_restore_requires_reread_confirmation_and_conserves_key_on_mismatch()
    {
        var store = new FakeDnsStore();
        var s = new AppSettings();
        s.TweakBackup["net.dns"] = "Ethernet|1.1.1.1,1.0.0.1";

        // Caso 1: netsh retorna sucesso, mas releitura só mostra o primário (secundário não aplicou).
        // A cópia legada inequívoca é migrada para a chave por ID/família e preservada enquanto a releitura falhar.
        store.ReadResult = (true, false, new[] { "1.1.1.1" });
        string err1 = NetExtra.RestoreDnsCore(s, store);
        Assert.NotEmpty(err1);
        Assert.False(s.TweakBackup.ContainsKey("net.dns"));
        Assert.Equal("1.1.1.1,1.0.0.1", s.TweakBackup["net.dns.eth0.ipv4"]);

        // Caso 2: releitura confirma lista completa -> remove a chave.
        store.ReadResult = (true, false, new[] { "1.1.1.1", "1.0.0.1" });
        string err2 = NetExtra.RestoreDnsCore(s, store);
        Assert.Equal("", err2);
        Assert.False(s.TweakBackup.ContainsKey("net.dns.eth0.ipv4"));

        // Caso 3: DHCP não confirmado (ainda estático ou adaptador ausente) -> conserva a chave.
        s.TweakBackup["net.dns"] = "Ethernet|dhcp";
        store.ReadResult = (true, false, new[] { "8.8.8.8" });
        string err3 = NetExtra.RestoreDnsCore(s, store);
        Assert.NotEmpty(err3);
        Assert.Equal("dhcp", s.TweakBackup["net.dns.eth0.ipv4"]);

        store.ReadResult = (true, true, Array.Empty<string>());
        string err4 = NetExtra.RestoreDnsCore(s, store);
        Assert.Equal("", err4);
        Assert.False(s.TweakBackup.ContainsKey("net.dns.eth0.ipv4"));
    }

    private sealed class FakeDnsStore : NetExtra.IDnsStore
    {
        public (bool Found, bool Automatic, IReadOnlyList<string> Addresses) ReadResult;
        public NetExtra.DnsAdapter? GetActiveAdapter() => new("eth0", "Ethernet");
        public IReadOnlyList<NetExtra.DnsAdapter> ListAdapters() => new[] { new NetExtra.DnsAdapter("eth0", "Ethernet") };
        public bool SupportsFamily(string nicId, NetExtra.DnsFamily family) => family == NetExtra.DnsFamily.Ipv4;
        public string? SetDhcp(string nicName, NetExtra.DnsFamily family) => null;
        public string? SetStatic(string nicName, NetExtra.DnsFamily family, IReadOnlyList<string> addresses) => null;
        public void Flush() { }
        public (bool Found, bool Automatic, IReadOnlyList<string> Addresses) ReadDns(string nicId, NetExtra.DnsFamily family) => ReadResult;
    }

    [Fact]
    public void L008_qos_process_died_mid_restore_persists_pending_across_reload_and_retry_is_idempotent()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thg-l008-crash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var vault = Infrastructure.CryptoVault.ForDirectory(dir, "S-1-5-21-l008-crash");
            var store = new FakeQosStore { Nla = null };
            store.Policies["OutraPolitica"] = new() { ["Application Name"] = "discord.exe", ["DSCP Value"] = "18" };
            store.Policies["tHg DSCP46 cs2.exe"] = new() { ["Application Name"] = "cs2.exe", ["DSCP Value"] = "32" };

            var s = new AppSettings();
            s.TweakBackup["net.dns"] = "Ethernet|1.1.1.1";
            Assert.Equal("", NetExtra.SetQosCore(true, s, store));
            s.SaveTo(dir, vault);

            // Falha no meio da restauração: cs2.exe volta, mas cod.exe e NLA falham e o processo encerra.
            store.FailDeleteOn = "tHg DSCP46 cod.exe";
            store.FailNlaWrite = true;
            var failed1 = NetExtra.RestoreQosCore(s, store);
            s.SaveTo(dir, vault);
            Assert.NotEmpty(failed1);

            // Recarrega do cofre temporário após queda do processo: pendências sobrevivem e cs2.exe já saiu.
            var reloaded = AppSettings.LoadFrom(dir, vault);
            Assert.False(reloaded.TweakBackup.ContainsKey("net.qos.pol.tHg DSCP46 cs2.exe"));
            Assert.True(reloaded.TweakBackup.ContainsKey("net.qos.pol.tHg DSCP46 cod.exe"));
            Assert.True(reloaded.TweakBackup.ContainsKey("net.qos.nla"));
            Assert.Equal("Ethernet|1.1.1.1", reloaded.TweakBackup["net.dns"]);

            // Segunda chamada com a mesma falha é idempotente: preserva pendências e não toca no DNS.
            var keysBeforeRetry = reloaded.TweakBackup.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList();
            var failed2 = NetExtra.RestoreQosCore(reloaded, store);
            Assert.NotEmpty(failed2);
            Assert.Equal(keysBeforeRetry, reloaded.TweakBackup.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList());

            // Falha sanada: retomada conclui a limpeza e persiste no disco.
            store.FailDeleteOn = null;
            store.FailNlaWrite = false;
            var failed3 = NetExtra.RestoreQosCore(reloaded, store);
            reloaded.SaveTo(dir, vault);
            Assert.Empty(failed3);

            var finalReload = AppSettings.LoadFrom(dir, vault);
            Assert.DoesNotContain(finalReload.TweakBackup.Keys, k => k.StartsWith("net.qos.", StringComparison.Ordinal));
            Assert.Equal("Ethernet|1.1.1.1", finalReload.TweakBackup["net.dns"]);
            Assert.Equal("32", store.Policies["tHg DSCP46 cs2.exe"]["DSCP Value"]);
            Assert.Equal("18", store.Policies["OutraPolitica"]["DSCP Value"]);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task L043_ajustes_and_central_share_pending_criterion_order_and_partial_restore()
    {
        static List<Tweak> MakeTweaks(Dictionary<string, int> reg, Dictionary<string, string> scheme, List<string> order, Func<bool> failPowerVerify) =>
            new()
            {
                new Tweak
                {
                    Id = "power",
                    Title = "Plano de energia",
                    Read = () => scheme["active"] == "gaming",
                    Restore = _ => { order.Add("power"); if (!failPowerVerify()) scheme["active"] = "balanced"; },
                    VerifyRestoredKeys = s => scheme["active"] == s.TweakBackup.GetValueOrDefault("power")
                        ? new[] { "power" } : Array.Empty<string>(),
                },
                new Tweak
                {
                    Id = "gamedvr",
                    Title = "Game DVR",
                    // Parcial: só um dos dois campos alterado -> Read() é false!
                    Read = () => reg["gamedvr.a"] == 0 && reg["gamedvr.b"] == 0,
                    Restore = s =>
                    {
                        order.Add("gamedvr");
                        if (s.TweakBackup.ContainsKey("gamedvr.a")) reg["gamedvr.a"] = 1;
                        if (s.TweakBackup.ContainsKey("gamedvr.b")) reg["gamedvr.b"] = 1;
                    },
                    VerifyRestoredKeys = s =>
                    {
                        var ok = new List<string>();
                        if (s.TweakBackup.ContainsKey("gamedvr.a") && reg["gamedvr.a"] == 1) ok.Add("gamedvr.a");
                        if (s.TweakBackup.ContainsKey("gamedvr.b") && reg["gamedvr.b"] == 1) ok.Add("gamedvr.b");
                        return ok;
                    },
                },
            };

        static AppSettings SeedSettings()
        {
            var s = new AppSettings();
            s.TweakBackup["power"] = "balanced";
            s.TweakBackup["gamedvr.a"] = "1";
            return s;
        }

        // Caso 1: gamedvr parcial + plano trocado externamente ("other"), ambos voltam na mesma ordem inversa.
        var orderCentral = new List<string>();
        var regCentral = new Dictionary<string, int> { ["gamedvr.a"] = 0, ["gamedvr.b"] = 1 };
        var schemeCentral = new Dictionary<string, string> { ["active"] = "other" };
        var sCentral = SeedSettings();
        var resCentral = RecoveryCenter.RestoreGroup(RecoveryCenter.Windows, sCentral, MakeTweaks(regCentral, schemeCentral, orderCentral, () => false));

        var orderAjustes = new List<string>();
        var regAjustes = new Dictionary<string, int> { ["gamedvr.a"] = 0, ["gamedvr.b"] = 1 };
        var schemeAjustes = new Dictionary<string, string> { ["active"] = "other" };
        var sAjustes = SeedSettings();
        var toastsAjustes = new List<string>();
        var vm = new ThgOptimization.ViewModels.TweaksViewModel(new ThgOptimization.ViewModels.TweaksServices(
            () => MakeTweaks(regAjustes, schemeAjustes, orderAjustes, () => false),
            sAjustes,
            () => { },
            (_, _, _, _) => Task.FromResult(true),
            (t, m) => toastsAjustes.Add(t + ": " + m),
            () => TweakEligibilityContext.Create("AMD Ryzen 5 5600", isLaptop: false, isHybridCpu: false, isDualCcdX3d: false)));

        await vm.RefreshAsync();
        vm.Filter = "on";
        Assert.Equal(new[] { "power", "gamedvr" }, vm.Visible.Select(r => r.Tweak.Id));

        await vm.RestoreAllCommand.ExecuteAsync(null);

        Assert.Equal(new[] { "gamedvr", "power" }, orderCentral);
        Assert.Equal(orderCentral, orderAjustes);
        Assert.True(resCentral.AllRestored);
        Assert.Equal(1, regAjustes["gamedvr.a"]);
        Assert.Equal("balanced", schemeAjustes["active"]);
        Assert.Empty(sAjustes.TweakBackup);

        // Caso 2: plano falha na releitura -> Central e Ajustes mantêm exatamente a mesma pendência e não afirmam sucesso.
        var sCentralFail = SeedSettings();
        var resCentralFail = RecoveryCenter.RestoreGroup(
            RecoveryCenter.Windows,
            sCentralFail,
            MakeTweaks(new() { ["gamedvr.a"] = 0, ["gamedvr.b"] = 1 }, new() { ["active"] = "other" }, new(), () => true));

        var sAjustesFail = SeedSettings();
        var toastsFail = new List<string>();
        var vmFail = new ThgOptimization.ViewModels.TweaksViewModel(new ThgOptimization.ViewModels.TweaksServices(
            () => MakeTweaks(new() { ["gamedvr.a"] = 0, ["gamedvr.b"] = 1 }, new() { ["active"] = "other" }, new(), () => true),
            sAjustesFail,
            () => { },
            (_, _, _, _) => Task.FromResult(true),
            (t, m) => toastsFail.Add(t + ": " + m),
            () => TweakEligibilityContext.Create("AMD Ryzen 5 5600", isLaptop: false, isHybridCpu: false, isDualCcdX3d: false)));
        await vmFail.RestoreAllCommand.ExecuteAsync(null);

        Assert.Equal(resCentralFail.PendingKeys, sAjustesFail.TweakBackup.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList());
        Assert.Single(sAjustesFail.TweakBackup, kv => kv.Key == "power");
        Assert.DoesNotContain(toastsFail, t => t.Contains("voltaram ao padrão"));
    }

    [Fact]
    public async Task L011_boost_revert_failure_retains_pending_unknown_ids_and_surfaces_in_recovery_center()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thg-l011-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var vault = Infrastructure.CryptoVault.ForDirectory(dir, "S-1-5-21-l011");
            bool failTweak2 = true;
            var state = new Dictionary<string, bool> { ["t1"] = true, ["t2"] = true };
            var tweaks = new List<Tweak>
            {
                new()
                {
                    Id = "t1", Title = "Ajuste 1",
                    Read = () => state["t1"],
                    Restore = _ => state["t1"] = false,
                },
                new()
                {
                    Id = "t2", Title = "Ajuste 2",
                    Read = () => state["t2"],
                    Restore = _ => { if (failTweak2) throw new InvalidOperationException("acesso negado"); state["t2"] = false; },
                },
            };

            var s = new AppSettings { AutoGameMode = true };
            s.BoostSessionTweaks.AddRange(new[] { "t1", "t2", "legado.desconhecido" });

            // 1. Falha ao desligar um entre os ajustes: t1 volta, t2 e legado.desconhecido ficam pendentes.
            var res1 = GameBoostSession.RevertDetailed(s, tweaks);
            s.AutoGameMode = false;
            s.SaveTo(dir, vault);

            Assert.Equal(1, res1.Reverted);
            Assert.Equal(2, res1.PendingCount);
            Assert.NotEmpty(res1.Notes);
            Assert.False(state["t1"]);
            Assert.DoesNotContain("t1", s.BoostSessionTweaks);
            Assert.Contains("t2", s.BoostSessionTweaks);
            Assert.Contains("legado.desconhecido", s.BoostSessionTweaks);
            Assert.True(GameBoostSession.HasPendingSession(s));
            Assert.Contains("pendência", GameBoostSession.FormatRevertSummary(res1));

            // 2. Reinicia em memória com AutoGameMode = false: Central mostra a pendência mesmo com Boost desligado.
            var reloaded = AppSettings.LoadFrom(dir, vault);
            Assert.False(reloaded.AutoGameMode);
            Assert.True(GameBoostSession.HasPendingSession(reloaded));

            // Retomada na inicialização (ainda com falha em t2) mantém pendência e produz resumo parcial.
            var startupRes = GameBoostSession.ResumePendingOnStartup(reloaded, tweaks);
            Assert.NotNull(startupRes);
            Assert.Equal(2, startupRes!.PendingCount);
            Assert.Contains("Ajuste 2", string.Join(" ", startupRes.Notes));

            using var monitor = new SensorMonitor();
            using var frames = new FrameMonitor();
            var toasts = new List<string>();
            var ctx = new ThgOptimization.Services.AppSessionContext
            {
                Settings = reloaded,
                Monitor = monitor,
                Frames = frames,
                ConfirmAsync = (_, _, _, _) => Task.FromResult(true),
                InfoAsync = (_, _) => Task.CompletedTask,
                Toast = (t, m) => toasts.Add(t + ": " + m),
                NavigateTo = _ => { },
                RefreshDashboard = () => { },
                CheckUpdateManualAsync = () => Task.CompletedTask,
                ToggleOverlay = () => { },
                ToggleBoostAsync = () => Task.CompletedTask,
                TweakAvailabilityResolver = _ => Task.FromResult(tweaks),
            };
            await ctx.EnsureTweaksReadyAsync();

            // BoostGpuPrefExes também entra na contagem da Central e retém item que falha na reversão (provedor falso).
            reloaded.BoostGpuPrefExes.Add(@"C:\Jogos\jogo-l011.exe");
            Assert.Equal(3, ThgOptimization.Views.Pages.OptimizePage.BuildBoostRecoveryGroup(ctx).Count);
            var gpuFailRes = GameBoostSession.RevertDetailed(
                reloaded,
                tweaks,
                _ => GameBoostSession.HighPerformanceGpu,
                _ => throw new UnauthorizedAccessException("registro negado"));
            Assert.Contains(@"C:\Jogos\jogo-l011.exe", reloaded.BoostGpuPrefExes);
            Assert.Contains(gpuFailRes.Notes, n => n.Contains("Preferência de GPU"));
            var gpuOkRes = GameBoostSession.RevertDetailed(
                reloaded,
                tweaks,
                _ => GameBoostSession.HighPerformanceGpu,
                _ => { });
            Assert.DoesNotContain(@"C:\Jogos\jogo-l011.exe", reloaded.BoostGpuPrefExes);
            Assert.Equal(1, gpuOkRes.Reverted);

            var recoveryVm = new ThgOptimization.ViewModels.RecoveryViewModel(
                ThgOptimization.Views.Pages.OptimizePage.RecoveryFor(ctx, () => { }));
            recoveryVm.Refresh();

            var boostRow = Assert.Single(recoveryVm.Rows, r => r.Title == "GAME BOOST");
            Assert.True(boostRow.Changed, "Central deve mostrar pendência de GAME BOOST mesmo com AutoGameMode = false.");

            // Nova tentativa ainda com falha em t2: propaga falha no resumo/status e não apaga t2 nem legado.desconhecido.
            await boostRow.UndoCommand.ExecuteAsync(null);
            Assert.Contains("Ajuste 2", recoveryVm.Status);
            Assert.Contains(toasts, t => t.Contains("Parte não voltou"));
            Assert.Contains("t2", reloaded.BoostSessionTweaks);
            Assert.Contains("legado.desconhecido", reloaded.BoostSessionTweaks);

            // Falha sanada: nova tentativa devolve t2 e mantém apenas legado.desconhecido com pendência explícita.
            failTweak2 = false;
            await recoveryVm.Rows.Single(r => r.Title == "GAME BOOST").UndoCommand.ExecuteAsync(null);
            Assert.False(state["t2"]);
            Assert.DoesNotContain("t2", reloaded.BoostSessionTweaks);
            Assert.Contains("legado.desconhecido", reloaded.BoostSessionTweaks);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void L021_empty_inventory_keeps_saved_fan_pending_visible_in_central()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var settings = new AppSettings();
        settings.Fans.Channels.Add(new FanChannelSettings { Id = "fan-1", Preset = "balanced" });
        settings.Fans.Channels.Add(new FanChannelSettings { Id = "fan-2", Preset = "custom" });
        using var fans = new ThgOptimization.Services.FanService(settings, monitor, (_, _) => { });
        var ctx = new ThgOptimization.Services.AppSessionContext
        {
            Settings = settings,
            Monitor = monitor,
            Frames = frames,
            Fans = fans,
            ConfirmAsync = (_, _, _, _) => Task.FromResult(true),
            InfoAsync = (_, _) => Task.CompletedTask,
            Toast = (_, _) => { },
            NavigateTo = _ => { },
            RefreshDashboard = () => { },
            CheckUpdateManualAsync = () => Task.CompletedTask,
            ToggleOverlay = () => { },
            ToggleBoostAsync = () => Task.CompletedTask,
        };
        var vm = new ThgOptimization.ViewModels.RecoveryViewModel(
            ThgOptimization.Views.Pages.OptimizePage.RecoveryFor(ctx, () => { }));
        vm.Refresh();
        var row = Assert.Single(vm.Rows, r => r.Title == "Curvas de fan");
        Assert.Equal(2, row.Group.Count);
        Assert.True(row.Changed);
        Assert.Contains("desconectad", row.Detail, StringComparison.OrdinalIgnoreCase);
    }

    private static FanChannelView FakeFanView(FanChannelSettings cfg) =>
        new(new FanOutput(cfg.Id, "placa-falsa", "Fan " + cfg.Id, _ => { }, () => { }, () => "1000 RPM"), cfg);

    private static ThgOptimization.ViewModels.RecoveryViewModel FanRecoveryVm(
        Func<ThgOptimization.ViewModels.RecoveryGroup> build,
        List<string>? toasts = null,
        Func<bool>? confirm = null)
    {
        toasts ??= new List<string>();
        return new ThgOptimization.ViewModels.RecoveryViewModel(new ThgOptimization.ViewModels.RecoveryServices(
            () => new List<ThgOptimization.ViewModels.RecoveryGroup> { build() },
            (_, _, _, _) => Task.FromResult(confirm?.Invoke() ?? true),
            (t, m) => toasts.Add(t + ": " + m),
            () => { }));
    }

    [Fact]
    public async Task L021_partial_inventory_undo_restores_connected_and_keeps_missing_pending_until_archive()
    {
        var settings = new AppSettings();
        var cfg1 = new FanChannelSettings { Id = "fan-1", Preset = "balanced" };
        var cfg2 = new FanChannelSettings { Id = "fan-2", Preset = "custom" };
        settings.Fans.Channels.Add(cfg1);
        settings.Fans.Channels.Add(cfg2);
        var detected = new List<FanChannelView> { FakeFanView(cfg1) };
        int saves = 0;
        ThgOptimization.ViewModels.RecoveryGroup Build() =>
            ThgOptimization.Views.Pages.OptimizePage.CreateFanRecoveryGroup(settings, () => detected, () => { saves++; return true; });

        var toasts = new List<string>();
        var vm = FanRecoveryVm(Build, toasts);
        vm.Refresh();
        var row = Assert.Single(vm.Rows, r => r.Title == "Curvas de fan");
        Assert.Equal(2, row.Group.Count);
        Assert.Contains("desconectad", row.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.True(row.HasArchive);

        // Desfazer restaura só o canal conectado; o ausente continua pendente e não vira "Original".
        await row.UndoCommand.ExecuteAsync(null);
        Assert.Equal("bios", cfg1.Preset);
        Assert.Equal("custom", cfg2.Preset);
        Assert.Equal(1, saves);
        row = Assert.Single(vm.Rows, r => r.Title == "Curvas de fan");
        Assert.Equal(1, row.Group.Count);
        Assert.True(row.Changed);
        Assert.True(row.HasArchive);
        Assert.Contains("desconectad", vm.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(toasts, t => t.Contains("Parte não voltou"));

        // Arquivar limpa explicitamente a preferência do canal desconectado.
        await row.ArchiveCommand.ExecuteAsync(null);
        Assert.Equal("bios", cfg1.Preset);
        Assert.Equal("bios", cfg2.Preset);
        Assert.Equal(2, saves);
        row = Assert.Single(vm.Rows, r => r.Title == "Curvas de fan");
        Assert.Equal(0, row.Group.Count);
        Assert.False(row.Changed);
        Assert.False(row.HasArchive);
        Assert.StartsWith("Pronto:", vm.Status);
    }

    [Fact]
    public async Task L021_archive_missing_does_not_touch_connected_pending()
    {
        var settings = new AppSettings();
        var cfg1 = new FanChannelSettings { Id = "fan-1", Preset = "balanced" };
        var cfg2 = new FanChannelSettings { Id = "fan-2", Preset = "custom" };
        settings.Fans.Channels.Add(cfg1);
        settings.Fans.Channels.Add(cfg2);
        var detected = new List<FanChannelView> { FakeFanView(cfg1) };
        ThgOptimization.ViewModels.RecoveryGroup Build() =>
            ThgOptimization.Views.Pages.OptimizePage.CreateFanRecoveryGroup(settings, () => detected, () => true);

        var vm = FanRecoveryVm(Build);
        vm.Refresh();
        var row = Assert.Single(vm.Rows, r => r.Title == "Curvas de fan");
        await row.ArchiveCommand.ExecuteAsync(null);
        Assert.Equal("balanced", cfg1.Preset);
        Assert.Equal("bios", cfg2.Preset);
        row = Assert.Single(vm.Rows, r => r.Title == "Curvas de fan");
        Assert.Equal(1, row.Group.Count);
        Assert.True(row.Changed);
        Assert.False(row.HasArchive);

        await row.UndoCommand.ExecuteAsync(null);
        Assert.Equal("bios", cfg1.Preset);
        Assert.Equal(0, Assert.Single(vm.Rows, r => r.Title == "Curvas de fan").Group.Count);
        Assert.StartsWith("Pronto:", vm.Status);
    }

    [Fact]
    public async Task L021_complete_inventory_restores_both_channels_without_archive()
    {
        var settings = new AppSettings();
        var cfg1 = new FanChannelSettings { Id = "fan-1", Preset = "silent" };
        var cfg2 = new FanChannelSettings { Id = "fan-2", Preset = "turbo" };
        settings.Fans.Channels.Add(cfg1);
        settings.Fans.Channels.Add(cfg2);
        var detected = new List<FanChannelView> { FakeFanView(cfg1), FakeFanView(cfg2) };
        int saves = 0;
        ThgOptimization.ViewModels.RecoveryGroup Build() =>
            ThgOptimization.Views.Pages.OptimizePage.CreateFanRecoveryGroup(settings, () => detected, () => { saves++; return true; });

        var vm = FanRecoveryVm(Build);
        vm.Refresh();
        var row = Assert.Single(vm.Rows, r => r.Title == "Curvas de fan");
        Assert.Equal(2, row.Group.Count);
        Assert.False(row.HasArchive);
        Assert.DoesNotContain("desconectad", row.Detail, StringComparison.OrdinalIgnoreCase);

        await row.UndoCommand.ExecuteAsync(null);
        Assert.Equal("bios", cfg1.Preset);
        Assert.Equal("bios", cfg2.Preset);
        Assert.Equal(1, saves);
        row = Assert.Single(vm.Rows, r => r.Title == "Curvas de fan");
        Assert.Equal(0, row.Group.Count);
        Assert.StartsWith("Pronto:", vm.Status);
    }

    [Fact]
    public async Task L021_simulated_save_failure_never_reports_total_success()
    {
        var settings = new AppSettings();
        var cfg1 = new FanChannelSettings { Id = "fan-1", Preset = "balanced" };
        var cfg2 = new FanChannelSettings { Id = "fan-2", Preset = "custom" };
        settings.Fans.Channels.Add(cfg1);
        settings.Fans.Channels.Add(cfg2);
        var detected = new List<FanChannelView> { FakeFanView(cfg1) };
        bool saveOk = false;
        ThgOptimization.ViewModels.RecoveryGroup Build() =>
            ThgOptimization.Views.Pages.OptimizePage.CreateFanRecoveryGroup(settings, () => detected, () => saveOk);

        var toasts = new List<string>();
        var vm = FanRecoveryVm(Build, toasts);
        vm.Refresh();

        // Falha ao salvar durante Desfazer: volta o estado em memória e mantém pendência.
        await Assert.Single(vm.Rows, r => r.Title == "Curvas de fan").UndoCommand.ExecuteAsync(null);
        Assert.Equal("balanced", cfg1.Preset);
        Assert.Equal("custom", cfg2.Preset);
        Assert.DoesNotContain("Pronto:", vm.Status);
        Assert.True(Assert.Single(vm.Rows, r => r.Title == "Curvas de fan").Changed);
        Assert.Contains(toasts, t => t.Contains("Parte não voltou"));

        // Falha ao salvar durante Arquivar: também não vira sucesso nem limpa a preferência.
        await Assert.Single(vm.Rows, r => r.Title == "Curvas de fan").ArchiveCommand.ExecuteAsync(null);
        Assert.Equal("balanced", cfg1.Preset);
        Assert.Equal("custom", cfg2.Preset);
        Assert.DoesNotContain("Pronto:", vm.Status);
        var row = Assert.Single(vm.Rows, r => r.Title == "Curvas de fan");
        Assert.Equal(2, row.Group.Count);
        Assert.True(row.HasArchive);
        Assert.Contains(toasts, t => t.Contains("Não foi possível arquivar"));

        // Com a gravação funcionando, o mesmo fluxo conclui e informa sucesso.
        saveOk = true;
        await row.ArchiveCommand.ExecuteAsync(null);
        Assert.Equal("bios", cfg2.Preset);
        Assert.Equal("balanced", cfg1.Preset);
        await Assert.Single(vm.Rows, r => r.Title == "Curvas de fan").UndoCommand.ExecuteAsync(null);
        Assert.Equal("bios", cfg1.Preset);
        Assert.StartsWith("Pronto:", vm.Status);
    }

    [Fact]
    public void L021_fan_group_has_archive_action_only_when_a_saved_device_is_missing()
    {
        var settings = new AppSettings();
        var cfg1 = new FanChannelSettings { Id = "fan-1", Preset = "balanced" };
        var cfg2 = new FanChannelSettings { Id = "fan-2", Preset = "bios" };
        settings.Fans.Channels.Add(cfg1);
        settings.Fans.Channels.Add(cfg2);
        var empty = ThgOptimization.Views.Pages.OptimizePage.CreateFanRecoveryGroup(settings, () => Array.Empty<FanChannelView>(), () => true);
        Assert.Equal(1, empty.Count);
        Assert.NotNull(empty.Archive);

        var complete = ThgOptimization.Views.Pages.OptimizePage.CreateFanRecoveryGroup(settings, () => new[] { FakeFanView(cfg1), FakeFanView(cfg2) }, () => true);
        Assert.Equal(1, complete.Count);
        Assert.Null(complete.Archive);
    }

    [Fact]
    public async Task L021_archive_cancel_keeps_pending()
    {
        var settings = new AppSettings();
        var cfg = new FanChannelSettings { Id = "fan-1", Preset = "balanced" };
        settings.Fans.Channels.Add(cfg);
        var vm = FanRecoveryVm(
            () => ThgOptimization.Views.Pages.OptimizePage.CreateFanRecoveryGroup(settings, () => Array.Empty<FanChannelView>(), () => true),
            confirm: () => false);
        vm.Refresh();
        await vm.Rows.Single().ArchiveCommand.ExecuteAsync(null);
        Assert.Equal("balanced", cfg.Preset);
        Assert.Equal(1, Assert.Single(vm.Rows).Group.Count);
    }

    private sealed class FakeOledPowerStore : DisplayExtras.IOledPowerStore
    {
        public string? Active = PowerPlan.Balanced;
        public readonly Dictionary<string, int?> SecondsByScheme = new(StringComparer.OrdinalIgnoreCase);
        public bool AutoHide;
        public bool FailWrite;
        public bool SkipActualWriteOnRestore;
        public Action? BeforeWrite;

        public string? ActiveScheme() => Active;

        public int? ReadScreenOffSeconds(string schemeGuid) =>
            SecondsByScheme.TryGetValue(schemeGuid, out var v) ? v : null;

        public bool WriteScreenOffSeconds(string schemeGuid, uint seconds)
        {
            BeforeWrite?.Invoke();
            if (FailWrite) return false;
            if (!SkipActualWriteOnRestore)
                SecondsByScheme[schemeGuid] = checked((int)seconds);
            return true;
        }

        public bool ReadTaskbarAutoHide() => AutoHide;
        public void WriteTaskbarAutoHide(bool on) => AutoHide = on;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(40000)]
    public void L022_oled_guarda_segundos_exatos_e_guid_do_plano_e_restaura_mesmo_com_plano_trocado(int originalSeconds)
    {
        var store = new FakeOledPowerStore();
        store.Active = PowerPlan.Balanced;
        store.SecondsByScheme[PowerPlan.Balanced] = originalSeconds;
        store.SecondsByScheme[PowerPlan.HighPerformance] = 600;
        var s = new AppSettings();

        string err = DisplayExtras.SetScreenOffCore(3, s, store);
        Assert.Equal("", err);
        Assert.Equal(180, store.SecondsByScheme[PowerPlan.Balanced]);
        Assert.Equal($"v2|{PowerPlan.Balanced}|{originalSeconds}", s.TweakBackup["oled.screenoff"]);

        // Usuário troca de plano antes de restaurar na Central.
        store.Active = PowerPlan.HighPerformance;
        var failed = DisplayExtras.RestoreOledCore(s, store);
        Assert.Empty(failed);
        Assert.Equal(originalSeconds, store.SecondsByScheme[PowerPlan.Balanced]);
        Assert.Equal(600, store.SecondsByScheme[PowerPlan.HighPerformance]); // outro plano intacto!
        Assert.False(s.TweakBackup.ContainsKey("oled.screenoff"));
    }

    [Fact]
    public void L022_oled_falha_sem_original_identifica_legado_e_recupera_apos_morte_no_meio()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thg-l022-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var vault = Infrastructure.CryptoVault.ForDirectory(dir, "S-1-5-21-l022");
            var store = new FakeOledPowerStore();
            store.Active = PowerPlan.Balanced;
            store.SecondsByScheme[PowerPlan.Balanced] = null; // leitura ausente!

            var s = new AppSettings();
            string errMissing = DisplayExtras.SetScreenOffCore(3, s, store);
            Assert.NotEmpty(errMissing);
            Assert.Null(store.SecondsByScheme[PowerPlan.Balanced]); // NÃO alterou o plano!
            Assert.False(s.TweakBackup.ContainsKey("oled.screenoff"));

            // Cópia legada ("2" minutos): restaura para 120 s no plano ativo e identifica precisão limitada.
            store.SecondsByScheme[PowerPlan.Balanced] = 180;
            s.TweakBackup["oled.screenoff"] = "2";
            Assert.True(DisplayExtras.IsLegacyScreenOffBackup(s.TweakBackup["oled.screenoff"]));
            Assert.Contains("limitada", DisplayExtras.DescribeOledScreenOffBackup(s.TweakBackup["oled.screenoff"]) ?? "");
            var legacyFailed = DisplayExtras.RestoreOledCore(s, store);
            Assert.Empty(legacyFailed);
            Assert.Equal(120, store.SecondsByScheme[PowerPlan.Balanced]);
            Assert.False(s.TweakBackup.ContainsKey("oled.screenoff"));

            // Processo morre no meio: salva original 90 s antes de mudar, cai no meio da restauração e retoma após recarga.
            store.SecondsByScheme[PowerPlan.Balanced] = 90;
            bool savedBeforeWrite = false;
            store.BeforeWrite = () => savedBeforeWrite = s.TweakBackup.GetValueOrDefault("oled.screenoff") == $"v2|{PowerPlan.Balanced}|90";
            Assert.Equal("", DisplayExtras.SetScreenOffCore(5, s, store, () => s.SaveTo(dir, vault)));
            store.BeforeWrite = null;
            Assert.True(savedBeforeWrite);
            Assert.Equal(300, store.SecondsByScheme[PowerPlan.Balanced]);

            // Falha de escrita e falha na releitura durante restauração mantêm a chave no disco.
            store.FailWrite = true;
            Assert.NotEmpty(DisplayExtras.RestoreOledCore(s, store, () => s.SaveTo(dir, vault)));
            store.FailWrite = false;

            store.SkipActualWriteOnRestore = true;
            var failRev = DisplayExtras.RestoreOledCore(s, store, () => s.SaveTo(dir, vault));
            Assert.NotEmpty(failRev);
            s.SaveTo(dir, vault);

            var reloaded = AppSettings.LoadFrom(dir, vault);
            Assert.Equal($"v2|{PowerPlan.Balanced}|90", reloaded.TweakBackup["oled.screenoff"]);

            store.SkipActualWriteOnRestore = false;
            store.Active = PowerPlan.HighPerformance;
            var okRev = DisplayExtras.RestoreOledCore(reloaded, store, () => reloaded.SaveTo(dir, vault));
            Assert.Empty(okRev);

            var finalReload = AppSettings.LoadFrom(dir, vault);
            Assert.False(finalReload.TweakBackup.ContainsKey("oled.screenoff"));
            Assert.Equal(90, store.SecondsByScheme[PowerPlan.Balanced]);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    private sealed class FakeStartupApprovedStore : IStartupApprovedStore
    {
        public readonly Dictionary<(StartupApprovedHive Hive, string Kind, string Name), byte[]> Values = new();
        public Action? BeforeWrite;

        public byte[]? Read(StartupApprovedHive hive, string kind, string name) =>
            Values.TryGetValue((hive, kind, name), out var value) ? (byte[])value.Clone() : null;

        public void Write(StartupApprovedHive hive, string kind, string name, byte[]? data)
        {
            BeforeWrite?.Invoke();
            if (data == null) Values.Remove((hive, kind, name));
            else Values[(hive, kind, name)] = (byte[])data.Clone();
        }

        public void SetExternal(StartupApprovedHive hive, string kind, string name, byte[]? data)
        {
            if (data == null) Values.Remove((hive, kind, name));
            else Values[(hive, kind, name)] = (byte[])data.Clone();
        }
    }

    private static StartupEntry UserStartup(string name, bool enabled = true) => new()
    {
        Name = name, Command = $@"C:\Apps\{name}.exe", Source = "Registro · usuário", Machine = false, Kind = "Run", Enabled = enabled,
    };

    private static StartupEntry MachineStartup(string name, bool enabled = true) => new()
    {
        Name = name, Command = $@"C:\Apps\{name}.exe", Source = "Registro · todos os usuários", Machine = true, Kind = "Run", Enabled = enabled,
    };

    [Fact]
    public async Task L052_startup_disabled_item_enters_undo_all_with_exact_previous_state_and_absence()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thg-l052-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var vault = Infrastructure.CryptoVault.ForDirectory(dir, "S-1-5-21-l052");
            var store = new FakeStartupApprovedStore();
            var s = new AppSettings();
            var discord = UserStartup("Discord");
            bool persistedBeforeWrite = false;
            store.BeforeWrite = () =>
            {
                persistedBeforeWrite = s.StartupApproved.Count == 1 && s.StartupApproved[0].Name == "Discord";
            };

            // Persistir antes de escrever no registro e gravar no disco com pasta injetada.
            StartupManager.SetEnabledCore(discord, false, s, store, () => s.SaveTo(dir, vault));
            Assert.True(persistedBeforeWrite);
            Assert.False(discord.Enabled);
            Assert.Equal(3, store.Read(StartupApprovedHive.User, "Run", "Discord")![0]);
            Assert.Single(s.StartupApproved);
            Assert.Null(s.StartupApproved[0].Target!.Before);
            Assert.Equal(3, s.StartupApproved[0].Target!.After![0]);

            // Falha ao persistir não pode escrever no registro.
            var steam = UserStartup("Steam");
            Assert.Throws<IOException>(() => StartupManager.SetEnabledCore(steam, false, s, store, () => throw new IOException("disco cheio")));
            Assert.Null(store.Read(StartupApprovedHive.User, "Run", "Steam"));
            Assert.Single(s.StartupApproved);
            Assert.True(steam.Enabled);

            // Reabre do disco: o grupo aparece listado antes da confirmação e o desfazer devolve o estado ausente exato.
            var reloaded = AppSettings.LoadFrom(dir, vault);
            var startupItem = RecoveryCenter.Items(reloaded).Single(i => i.Id == RecoveryCenter.Startup);
            Assert.Equal(1, startupItem.Count);
            Assert.Contains("Discord", startupItem.Detail);
            Assert.Equal(new[] { "Discord" }, startupItem.Affected);

            var result = RecoveryCenter.RestoreGroup(RecoveryCenter.Startup, reloaded, store, () => reloaded.SaveTo(dir, vault));
            Assert.True(result.AllRestored, string.Join("; ", result.Failures));
            Assert.Null(store.Read(StartupApprovedHive.User, "Run", "Discord"));
            Assert.Empty(reloaded.StartupApproved);
            Assert.Equal(0, RecoveryCenter.Items(reloaded).Single(i => i.Id == RecoveryCenter.Startup).Count);

            var finalReload = AppSettings.LoadFrom(dir, vault);
            Assert.Empty(finalReload.StartupApproved);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void L052_machine_override_and_external_change_report_conflict_and_preserve_other_items()
    {
        var store = new FakeStartupApprovedStore();
        var s = new AppSettings();
        var enabled = new byte[] { 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
        var disabled = new byte[] { 3, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };
        store.SetExternal(StartupApprovedHive.Machine, "Run", "MachineApp", enabled);
        store.SetExternal(StartupApprovedHive.User, "Run", "MachineApp", disabled);

        // Religar item de máquina retira a preferência por usuário (override do HKCU); a cópia guarda as duas origens.
        var machineApp = MachineStartup("MachineApp", enabled: false);
        StartupManager.SetEnabledCore(machineApp, true, s, store, () => { });
        Assert.Null(store.Read(StartupApprovedHive.User, "Run", "MachineApp"));
        Assert.Equal(2, store.Read(StartupApprovedHive.Machine, "Run", "MachineApp")![0]);
        var machineBackup = Assert.Single(s.StartupApproved, b => b.Name == "MachineApp");
        Assert.Equal(disabled, machineBackup.Override!.Before);
        Assert.Null(machineBackup.Override.After);
        Assert.Equal(enabled, machineBackup.Target!.Before);

        // Item de máquina desativado com estado ausente anterior: o desfazer apaga a chave criada.
        var absentMachine = MachineStartup("AbsentMachine");
        StartupManager.SetEnabledCore(absentMachine, false, s, store, () => { });
        Assert.Null(Assert.Single(s.StartupApproved, b => b.Name == "AbsentMachine").Target!.Before);

        // Item de usuário desativado e depois alterado fora do tHg.
        var external = UserStartup("External");
        StartupManager.SetEnabledCore(external, false, s, store, () => { });
        var externalChanged = new byte[] { 2, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9 };
        store.SetExternal(StartupApprovedHive.User, "Run", "External", externalChanged);

        var item = RecoveryCenter.Items(s).Single(i => i.Id == RecoveryCenter.Startup);
        Assert.Equal(3, item.Count);
        Assert.Contains("MachineApp", item.Detail);
        Assert.Contains("AbsentMachine", item.Detail);
        Assert.Contains("External", item.Detail);

        var result = RecoveryCenter.RestoreGroup(RecoveryCenter.Startup, s, store, () => { });
        Assert.False(result.AllRestored);
        Assert.Contains(result.Failures, f => f.Contains("External") && f.Contains("fora do tHg"));
        Assert.Equal(externalChanged, store.Read(StartupApprovedHive.User, "Run", "External"));

        // Os outros itens voltam exatamente, inclusive o override do HKCU e a ausência.
        Assert.Equal(enabled, store.Read(StartupApprovedHive.Machine, "Run", "MachineApp"));
        Assert.Equal(disabled, store.Read(StartupApprovedHive.User, "Run", "MachineApp"));
        Assert.Null(store.Read(StartupApprovedHive.Machine, "Run", "AbsentMachine"));
        var pending = Assert.Single(s.StartupApproved);
        Assert.Equal("External", pending.Name);
        Assert.Contains("External", result.PendingKeys);
        Assert.Contains("MachineApp", result.RestoredKeys);
    }

    [Fact]
    public void L052_restore_survives_process_death_between_registry_write_and_save()
    {
        string dir = Path.Combine(Path.GetTempPath(), "thg-l052-crash-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            using var vault = Infrastructure.CryptoVault.ForDirectory(dir, "S-1-5-21-l052c");
            var store = new FakeStartupApprovedStore();
            var s = new AppSettings();
            var discord = UserStartup("Discord");
            StartupManager.SetEnabledCore(discord, false, s, store, () => s.SaveTo(dir, vault));
            Assert.Single(AppSettings.LoadFrom(dir, vault).StartupApproved);

            // Restaura o registro numa carga em memória, mas "morre" antes de gravar o disco.
            var crashed = AppSettings.LoadFrom(dir, vault);
            Assert.Empty(StartupManager.RestoreApprovedCore(crashed, store, () => { }));
            Assert.Null(store.Read(StartupApprovedHive.User, "Run", "Discord"));

            // O disco ainda tem a cópia; na próxima carga a restauração é idempotente, confirma pelo estado atual e limpa.
            var reloaded = AppSettings.LoadFrom(dir, vault);
            Assert.Single(reloaded.StartupApproved);
            Assert.Empty(StartupManager.RestoreApprovedCore(reloaded, store, () => reloaded.SaveTo(dir, vault)));
            Assert.Null(store.Read(StartupApprovedHive.User, "Run", "Discord"));
            Assert.Empty(AppSettings.LoadFrom(dir, vault).StartupApproved);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}
