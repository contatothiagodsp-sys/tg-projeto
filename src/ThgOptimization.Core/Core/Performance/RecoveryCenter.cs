namespace ThgOptimization.Core.Performance;

/// <summary>Um grupo de mudanças que o tHg fez e sabe desfazer.</summary>
/// <param name="Count">Quantos valores originais estão guardados (0 = nada a desfazer).</param>
public sealed record RecoveryItem(string Id, string Title, string Detail, int Count);

/// <summary>
/// Central de Restauração (3.1.3): um lugar só para ver e desfazer o que o tHg mudou. Cada página guarda o valor de antes em
/// AppSettings.TweakBackup com um prefixo próprio; aqui eles são agrupados e cada grupo usa o desfazer que a própria página já
/// usa. Fans e GAME BOOST vivem na interface (motor de fans e sessão do Boost) e entram pela janela, não por aqui.
/// DDU ("ddu.") fica de fora: o desfazer dele é reinstalar o driver pelo backup, na própria tela do DDU.
/// </summary>
public static class RecoveryCenter
{
    public const string Windows = "windows", Displays = "display", Shield = "shield", Nvidia = "nvidia", Dns = "dns",
                        Competitive = "competitive", Cleanup = "cleanup", Oled = "oled";

    /// <summary>Grupo de uma chave de TweakBackup, ou null para as que não se desfazem por aqui.</summary>
    public static string? GroupOf(string key)
    {
        if (key.StartsWith("ddu.")) return null;
        if (key.StartsWith("display.")) return Displays;
        if (key.StartsWith("sec.sched.")) return null; // medição do agendador (TURBO): tem desfazer próprio na medição
        if (key.StartsWith("sec.") || key.StartsWith("guardian.")) return Shield;
        if (key.StartsWith("nv.")) return Nvidia;
        if (key == "net.dns") return Dns;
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
        (Cleanup, "Limpeza do Windows", "Serviços e recursos desligados pela Limpeza."),
        (Oled, "Proteção de tela OLED", "Barra de tarefas escondida e desligamento da tela."),
    };

    /// <summary>Os grupos com o que há para desfazer em cada um (inclui os vazios, para a tela mostrar "nada alterado").</summary>
    public static List<RecoveryItem> Items(IEnumerable<string> backupKeys)
    {
        var counts = backupKeys.Select(GroupOf).Where(g => g != null).GroupBy(g => g!).ToDictionary(g => g.Key, g => g.Count());
        return Groups.Select(g => new RecoveryItem(g.Id, g.Title, g.Detail, counts.GetValueOrDefault(g.Id))).ToList();
    }

    public static List<RecoveryItem> Items(AppSettings s) => Items(s.Read(x => x.TweakBackup.Keys.ToList()));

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
        Restore(id, s, WindowsTweaks.RestoreCatalog(s));

    /// <summary>Desfaz um grupo. Devolve o que não voltou (vazio = tudo voltou). Roda fora da thread da janela.</summary>
    public static IReadOnlyList<string> Restore(string id, AppSettings s, IReadOnlyList<Tweak> tweaks)
    {
        try
        {
            IReadOnlyList<string> failed;
            switch (id)
            {
                case Windows:
                    failed = WindowsTweaks.RestoreAll(tweaks.Where(t => !t.Id.StartsWith("comp.") && !t.Id.StartsWith("clean.")), s);
                    break;
                case Competitive:
                    failed = WindowsTweaks.RestoreCompetitive(tweaks.Where(t => t.Id.StartsWith("comp.")), s);
                    break;
                case Cleanup:
                    failed = WindowsTweaks.RestoreCleanup(tweaks.Where(t => t.Id.StartsWith("clean.")), s);
                    break;
                case Displays:
                    DisplayTuner.RestoreAll(s);
                    failed = s.Read(x => x.TweakBackup.Keys.Any(k => k.StartsWith("display."))) ? new[] { "Um monitor recusou a taxa anterior (desligado?)" } : Array.Empty<string>();
                    break;
                case Shield:
                    failed = SecurityAudit.RestoreAll(s);
                    break;
                case Nvidia:
                    failed = NvDriverProfiles.RestoreAll(s) is { Length: > 0 } nvErr ? new[] { nvErr } : Array.Empty<string>();
                    break;
                case Dns:
                {
                    string r = NetExtra.RestoreDns(s);
                    failed = r.Length > 0 && !r.StartsWith("O DNS não foi alterado") ? new[] { r } : Array.Empty<string>();
                    break;
                }
                case Oled:
                    DisplayExtras.RestoreOled(s);
                    failed = Array.Empty<string>();
                    break;
                default:
                    return new[] { $"Grupo desconhecido: {id}" };
            }
            if (failed.Count == 0)
            {
                var remaining = s.Read(x => x.TweakBackup.Keys.Where(k => GroupOf(k) == id).ToList());
                if (remaining.Count > 0)
                    return new[] { $"Pendência(s) restante(s) sem confirmação: {string.Join(", ", remaining.Take(4))}" };
            }
            return failed;
        }
        catch (Exception ex)
        {
            Infrastructure.AppLog.Error("restaurar", $"{id}: {ex.GetType().Name}: {ex.Message}");
            return new[] { Infrastructure.FriendlyError.Of(ex) };
        }
    }
}
