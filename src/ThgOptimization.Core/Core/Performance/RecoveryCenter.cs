namespace ThgOptimization.Core.Performance;

/// <summary>Um grupo de mudanças que o tHg fez e sabe desfazer.</summary>
/// <param name="Count">Quantos valores originais estão guardados (0 = nada a desfazer).</param>
public sealed record RecoveryItem(string Id, string Title, string Detail, int Count, IReadOnlyList<string>? Affected = null);

/// <summary>Resultado detalhado da restauração de um grupo: o que foi confirmado por releitura, pendências e desconhecidas.</summary>
public sealed record RecoveryResult(
    IReadOnlyList<string> RestoredKeys,
    IReadOnlyList<string> PendingKeys,
    IReadOnlyList<string> UnknownKeys,
    IReadOnlyList<string> Failures)
{
    public int RestoredCount => RestoredKeys.Count;
    public int PendingCount => PendingKeys.Count + UnknownKeys.Count;
    public bool AllRestored => PendingCount == 0 && Failures.Count == 0;
}

/// <summary>
/// Central de Restauração (3.1.3): um lugar só para ver e desfazer o que o tHg mudou. Cada página guarda o valor de antes em
/// AppSettings.TweakBackup com um prefixo próprio; aqui eles são agrupados e cada grupo usa o desfazer que a própria página já
/// usa. Fans e GAME BOOST vivem na interface (motor de fans e sessão do Boost) e entram pela janela, não por aqui.
/// DDU ("ddu.") fica de fora: o desfazer dele é reinstalar o driver pelo backup, na própria tela do DDU.
/// </summary>
public static class RecoveryCenter
{
    public const string Windows = "windows", Displays = "display", Shield = "shield", Nvidia = "nvidia", Dns = "dns",
                        Qos = "qos", Competitive = "competitive", Cleanup = "cleanup", Oled = "oled", Startup = "startup";

    /// <summary>Grupo de uma chave de TweakBackup, ou null para as que não se desfazem por aqui.</summary>
    public static string? GroupOf(string key)
    {
        if (key.StartsWith("ddu.")) return null;
        if (key.StartsWith("display.")) return Displays;
        if (key.StartsWith("sec.sched.")) return null; // medição do agendador (TURBO): tem desfazer próprio na medição
        if (key.StartsWith("sec.") || key.StartsWith("guardian.")) return Shield;
        if (key.StartsWith("nv.")) return Nvidia;
        if (key == NetExtra.LegacyDnsBackupKey || key.StartsWith("net.dns.", StringComparison.Ordinal)) return Dns;
        if (key.StartsWith("net.qos.", StringComparison.Ordinal)) return Qos;
        if (key.StartsWith("comp.")) return Competitive;
        if (key.StartsWith("clean.")) return Cleanup;
        if (key.StartsWith("oled.")) return Oled;
        return Windows;
    }

    private static readonly (string Id, string Title, string Detail)[] Groups =
    {
        (Windows, "Ajustes do Windows", "TURBO e Otimizar › Ajustes do Windows: energia, latência, rede, mouse e afins."),
        (Competitive, "Ajustes competitivos", "Timer, afinidade de interrupções e prioridade por jogo."),
        (Displays, "Taxa de atualização dos monitores", "Hz escolhidos pelo tHg em cada monitor."),
        (Shield, "SHIELD (segurança)", "Proteções do Windows que o SHIELD ligou ou ajustou."),
        (Nvidia, "Perfis do driver NVIDIA", "Configurações globais e por jogo gravadas no driver."),
        (Dns, "DNS", "Servidor DNS trocado na página Rede."),
        (Qos, "Prioridade de rede (QoS)", "Políticas DSCP 46 e configuração NLA criadas na página Rede."),
        (Cleanup, "Limpeza do Windows", "Serviços e recursos desligados pela Limpeza."),
        (Oled, "Proteção de tela OLED", "Barra de tarefas escondida e desligamento da tela."),
        (Startup, "Itens de inicialização", "Programas de inicialização que o tHg desativou ou religou."),
    };

    /// <summary>Os grupos com o que há para desfazer em cada um (inclui os vazios, para a tela mostrar "nada alterado").</summary>
    public static List<RecoveryItem> Items(IEnumerable<string> backupKeys, int startupCount = 0, IReadOnlyList<string>? startupNames = null)
    {
        var counts = backupKeys.Select(GroupOf).Where(g => g != null).GroupBy(g => g!).ToDictionary(g => g.Key, g => g.Count());
        counts[Startup] = startupCount;
        return Groups.Select(g =>
        {
            IReadOnlyList<string>? affected = null;
            string detail = g.Detail;
            if (g.Id == Startup && startupNames is { Count: > 0 })
            {
                affected = startupNames;
                detail = $"Programas de inicialização alterados pelo tHg: {string.Join(", ", startupNames)}. O desfazer devolve o estado anterior de cada um.";
            }
            return new RecoveryItem(g.Id, g.Title, detail, counts.GetValueOrDefault(g.Id), affected);
        }).ToList();
    }

    public static List<RecoveryItem> Items(AppSettings s) => s.Read(x => Items(
        x.TweakBackup.Keys.ToList(),
        x.StartupApproved.Count(b => b != null),
        x.StartupApproved.Where(b => b != null).Select(StartupManager.ApprovedLabel).ToList()));

    /// <summary>Resumo da cópia em quarentena (.nao-confiavel-*) e do que foi descartado na importação; null se não houver.</summary>
    public static string? DescribeQuarantine(AppSettings s)
    {
        var notice = s.Read(x => x.QuarantineNotice);
        if (notice == null || string.IsNullOrWhiteSpace(notice.QuarantineFolder) || !System.IO.Directory.Exists(notice.QuarantineFolder))
            return null;
        string folderName = System.IO.Path.GetFileName(notice.QuarantineFolder.TrimEnd(System.IO.Path.DirectorySeparatorChar));
        if (notice.Discarded is { Count: > 0 })
            return $"Cópia anterior movida para quarentena ({folderName}) e preservada no disco. Descartado na importação por segurança: {string.Join("; ", notice.Discarded)}.";
        return $"Cópia anterior movida para quarentena ({folderName}) e preservada no disco. Nenhum item sensível precisou ser descartado.";
    }

    /// <summary>Desfaz um grupo usando o catálogo somente de leitura (independe de Available e inclui Limpeza e Competitivo).</summary>
    public static IReadOnlyList<string> Restore(string id, AppSettings s) =>
        RestoreGroup(id, s, WindowsTweaks.RestoreCatalog(s)).Failures;

    /// <summary>Desfaz um grupo. Devolve o que não voltou (vazio = tudo voltou). Roda fora da thread da janela.</summary>
    public static IReadOnlyList<string> Restore(string id, AppSettings s, IReadOnlyList<Tweak> tweaks) =>
        RestoreGroup(id, s, tweaks).Failures;

    /// <summary>Desfaz um grupo com resultado parcial e contagem de pendências; só remove chaves relidas com sucesso.</summary>
    public static RecoveryResult RestoreGroup(string id, AppSettings s) =>
        RestoreGroup(id, s, WindowsTweaks.RestoreCatalog(s));

    internal static RecoveryResult RestoreGroup(string id, AppSettings s, IStartupApprovedStore store, Action? save = null) =>
        id == Startup ? RestoreStartupGroup(s, store, save) : RestoreGroup(id, s, WindowsTweaks.RestoreCatalog(s));

    private static RecoveryResult RestoreStartupGroup(AppSettings s, IStartupApprovedStore? store, Action? save)
    {
        var before = s.Read(x => x.StartupApproved.Where(b => b != null).Select(StartupManager.ApprovedLabel).ToList());
        var failed = StartupManager.RestoreApprovedCore(s, store, save);
        var after = s.Read(x => x.StartupApproved.Where(b => b != null).Select(StartupManager.ApprovedLabel).ToList());
        var afterSet = after.ToHashSet(StringComparer.Ordinal);
        var restored = before.Where(label => !afterSet.Contains(label)).ToList();
        return new RecoveryResult(restored, after, Array.Empty<string>(), failed.ToList());
    }

    /// <summary>Desfaz um grupo com catálogo explícito e devolve resultado parcial, pendências e chaves desconhecidas.</summary>
    public static RecoveryResult RestoreGroup(string id, AppSettings s, IReadOnlyList<Tweak> tweaks)
    {
        if (id == Startup) return RestoreStartupGroup(s, null, null);
        var beforeKeys = s.Read(x => x.TweakBackup.Keys.Where(k => GroupOf(k) == id).ToList());
        var failed = new List<string>();
        var groupTweaks = Array.Empty<Tweak>() as IReadOnlyList<Tweak>;
        try
        {
            switch (id)
            {
                case Windows:
                {
                    var winTweaks = tweaks.Where(t => !t.Id.StartsWith("comp.") && !t.Id.StartsWith("clean.")).ToList();
                    groupTweaks = winTweaks;
                    failed.AddRange(WindowsTweaks.RestoreWindowsOnlyConfirmed(winTweaks, s, out _));
                    break;
                }
                case Competitive:
                {
                    var compTweaks = tweaks.Where(t => t.Id.StartsWith("comp.")).ToList();
                    groupTweaks = compTweaks;
                    failed.AddRange(WindowsTweaks.RestoreCompetitiveConfirmed(compTweaks, s, out _));
                    break;
                }
                case Cleanup:
                {
                    var cleanTweaks = tweaks.Where(t => t.Id.StartsWith("clean.")).ToList();
                    groupTweaks = cleanTweaks;
                    failed.AddRange(WindowsTweaks.RestoreCleanupConfirmed(cleanTweaks, s, out _));
                    break;
                }
                case Displays:
                    DisplayTuner.RestoreAll(s);
                    if (s.Read(x => x.TweakBackup.Keys.Any(k => k.StartsWith("display.", StringComparison.Ordinal))))
                        failed.Add("Um monitor recusou a taxa anterior (desligado?)");
                    break;
                case Shield:
                    failed.AddRange(SecurityAudit.RestoreAll(s));
                    break;
                case Nvidia:
                    if (NvDriverProfiles.RestoreAll(s) is { Length: > 0 } nvErr) failed.Add(nvErr);
                    break;
                case Dns:
                {
                    string r = NetExtra.RestoreDns(s);
                    if (r.Length > 0 && !r.StartsWith("O DNS não foi alterado")) failed.Add(r);
                    break;
                }
                case Qos:
                    failed.AddRange(NetExtra.RestoreQos(s));
                    break;
                case Oled:
                    failed.AddRange(DisplayExtras.RestoreOledConfirmed(s));
                    break;
                default:
                    failed.Add($"Grupo desconhecido: {id}");
                    return new RecoveryResult(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(), failed);
            }
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Error("restaurar", $"{id}: {ex.GetType().Name}: {ex.Message}");
            failed.Add(Infrastructure.FriendlyError.Of(ex));
        }

        var afterKeys = s.Read(x => x.TweakBackup.Keys.Where(k => GroupOf(k) == id).ToHashSet(StringComparer.Ordinal));
        var restoredKeys = beforeKeys.Where(k => !afterKeys.Contains(k)).ToList();
        var pendingKeys = new List<string>();
        var unknownKeys = new List<string>();
        foreach (string k in afterKeys.OrderBy(k => k, StringComparer.Ordinal))
        {
            bool known = id switch
            {
                Windows => groupTweaks.Any(t => WindowsTweaks.BackupMatchesTweak(k, t.Id)),
                Competitive => k.StartsWith("comp.irq@", StringComparison.Ordinal)
                               || k.StartsWith("comp.prof.", StringComparison.Ordinal)
                               || groupTweaks.Any(t => WindowsTweaks.BackupMatchesTweak(k, t.Id)),
                Cleanup => groupTweaks.Any(t => WindowsTweaks.BackupMatchesTweak(k, t.Id)),
                Displays => k.StartsWith("display.", StringComparison.Ordinal),
                Shield => SecurityAudit.IsKnownBackupKey(k),
                Nvidia => k.StartsWith("nv.", StringComparison.Ordinal),
                Dns => k == NetExtra.LegacyDnsBackupKey || NetExtra.IsKnownDnsBackupKey(k),
                Qos => NetExtra.IsKnownQosBackupKey(k),
                Oled => k is "oled.autohide" or "oled.screenoff",
                _ => false,
            };
            if (known) pendingKeys.Add(k);
            else unknownKeys.Add(k);
        }

        int pendingCount = pendingKeys.Count + unknownKeys.Count;
        if (failed.Count == 0 && pendingCount > 0)
            failed.Add($"{pendingCount} pendência(s) restante(s) sem confirmação de releitura.");

        return new RecoveryResult(restoredKeys, pendingKeys, unknownKeys, failed);
    }
}
