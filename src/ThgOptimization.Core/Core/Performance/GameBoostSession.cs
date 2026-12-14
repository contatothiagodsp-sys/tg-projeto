namespace ThgOptimization.Core.Performance;

/// <summary>Resultado de ligar a camada do Windows do GAME BOOST.</summary>
public sealed record BoostLayerResult(int Applied, int AlreadyOn, int Failed, int RestartPending, List<string> Notes);

/// <summary>Resultado detalhado de desligar/restaurar a sessão do GAME BOOST.</summary>
public sealed record BoostRevertResult(int Reverted, int PendingCount, List<string> Notes);

/// <summary>
/// Camada do Windows do GAME BOOST (2.4): liga, num clique, todos os ajustes do Windows que valem sem reiniciar e
/// devolve cada um ao valor de antes quando o Boost desliga ou o app fecha.
///
/// Regras:
/// - Só entra o que tem efeito sem reiniciar. Ajuste que exige reiniciar ligado e desligado a cada sessão nunca chegaria a
///   valer; esses continuam no TURBO, como preparação única (o Boost só conta quantos faltam).
/// - Peso 0 (efeito não medido) e segurança "Avançado" ficam de fora. Notebook não recebe os que gastam bateria.
/// - Só é desfeito o que o Boost ligou: o que já estava ligado antes (pelo TURBO ou à mão) fica como está.
/// - O id entra em <see cref="AppSettings.BoostSessionTweaks"/> e vai para o disco ANTES de o registro mudar, para um crash no
///   meio ainda ser desfeito na próxima abertura.
/// </summary>
public static class GameBoostSession
{
    /// <summary>Ajuste que o Boost liga e desliga por sessão.</summary>
    public static bool IsSessionTweak(Tweak t, TweakEligibilityContext ctx) =>
        TweakEligibility.Evaluate(t, ctx, TweakEligibilityMode.GameBoostSession).Eligible;

    /// <summary>Ajuste que o Boost liga e desliga por sessão.</summary>
    public static bool IsSessionTweak(Tweak t, string cpuName, bool isLaptop) =>
        IsSessionTweak(t, TweakEligibilityContext.Create(cpuName, isLaptop));

    /// <summary>Ajuste recomendado que exige reiniciar: fica para o TURBO.</summary>
    public static bool IsRestartTweak(Tweak t, TweakEligibilityContext ctx) =>
        TweakEligibility.Evaluate(t, ctx, TweakEligibilityMode.GameBoostRestart).Eligible;

    /// <summary>Ajuste recomendado que exige reiniciar: fica para o TURBO.</summary>
    public static bool IsRestartTweak(Tweak t, string cpuName, bool isLaptop) =>
        IsRestartTweak(t, TweakEligibilityContext.Create(cpuName, isLaptop));

    public static List<Tweak> SelectSessionTweaks(IEnumerable<Tweak> all, TweakEligibilityContext ctx) =>
        all.Where(t => IsSessionTweak(t, ctx)).ToList();

    public static List<Tweak> SelectSessionTweaks(IEnumerable<Tweak> all, string cpuName, bool isLaptop) =>
        SelectSessionTweaks(all, TweakEligibilityContext.Create(cpuName, isLaptop));

    public static BoostLayerResult Apply(AppSettings s, IReadOnlyList<Tweak> all, string cpuName, bool isLaptop, Action<string>? progress = null) =>
        Apply(s, all, TweakEligibilityContext.Create(cpuName, isLaptop), progress);

    public static BoostLayerResult Apply(AppSettings s, IReadOnlyList<Tweak> all, TweakEligibilityContext ctx, Action<string>? progress = null)
    {
        int applied = 0, already = 0, failed = 0;
        var notes = new List<string>();
        foreach (var t in SelectSessionTweaks(all, ctx))
        {
            try
            {
                bool? before = SafeRead(t);
                if (before == true) { already++; continue; }
                if (before == null)
                {
                    notes.Add($"{t.Title}: estado indisponível (não aplicado)");
                    continue;
                }
                progress?.Invoke($"Ligando: {t.Title}…");
                t.PrepareBackup?.Invoke(s);
                Remember(s, t.Id);
                t.Write(true, s);
                bool? after = SafeRead(t);
                if (after == true) applied++;
                else if (after == null)
                {
                    failed++;
                    notes.Add($"{t.Title}: confirmação após aplicar ficou indisponível (cópia mantida)");
                }
                else
                {
                    failed++;
                    Forget(s, t.Id);
                    notes.Add($"{t.Title}: o Windows manteve o valor anterior");
                }
            }
            catch (Exception ex)
            {
                if (!s.Read(x => x.TweakBackup.Keys.Any(k => WindowsTweaks.BackupMatchesTweak(k, t.Id))))
                    Forget(s, t.Id);
                failed++;
                notes.Add($"{t.Title}: {ex.Message}");
            }
        }
        int pending = all.Count(t => IsRestartTweak(t, ctx) && SafeRead(t) == false);
        return new BoostLayerResult(applied, already, failed, pending, notes);
    }

    /// <summary>Devolve ao valor de antes tudo o que o Boost ligou. Retorna quantos voltaram e o que não voltou.</summary>
    public static (int Reverted, List<string> Notes) Revert(AppSettings s, IReadOnlyList<Tweak> all)
    {
        var res = RevertDetailed(s, all);
        return (res.Reverted, res.Notes);
    }

    public static BoostRevertResult RevertDetailed(AppSettings s, IReadOnlyList<Tweak> all) =>
        RevertDetailed(s, all, readGpuPref: null, deleteGpuPref: null);

    internal static BoostRevertResult RevertDetailed(
        AppSettings s,
        IReadOnlyList<Tweak> all,
        Func<string, string?>? readGpuPref,
        Action<string>? deleteGpuPref)
    {
        var ids = s.CopyList(x => x.BoostSessionTweaks);
        var notes = new List<string>();
        int reverted = 0;
        // Ordem inversa: o plano de energia (primeiro a ligar) é o último a voltar, depois das opções que dependem dele.
        for (int i = ids.Count - 1; i >= 0; i--)
        {
            string id = ids[i];
            var t = all.FirstOrDefault(x => x.Id == id);
            if (t == null)
            {
                notes.Add($"Ajuste '{id}': definição indisponível para restaurar (mantido pendente).");
                continue;
            }
            try
            {
                t.Restore(s);
                bool? after = SafeRead(t);
                if (after == true)
                {
                    t.Write(false, s); // sem cópia do valor de antes: volta ao padrão do Windows
                    after = SafeRead(t);
                }

                var matchingBackups = s.Read(x => x.TweakBackup.Keys
                    .Where(k => WindowsTweaks.BackupMatchesTweak(k, t.Id))
                    .ToList());
                bool backupConfirmed = matchingBackups.Count == 0
                    || t.VerifyRestoredKeys == null
                    || matchingBackups.All(k => t.VerifyRestoredKeys(s).Contains(k, StringComparer.Ordinal));

                if (after == false && backupConfirmed)
                {
                    reverted++;
                    Forget(s, id);
                }
                else
                {
                    notes.Add($"{t.Title}: não foi possível confirmar a volta ao valor original (mantido pendente).");
                }
            }
            catch (Exception ex)
            {
                notes.Add($"{t.Title}: {ex.Message}");
                Infrastructure.AppLog.Warn("boost", ex);
            }
        }
        try
        {
            var (gpuRev, gpuNotes) = RevertGpuPreferenceDetailed(s, readGpuPref, deleteGpuPref);
            reverted += gpuRev;
            notes.AddRange(gpuNotes);
        }
        catch (Exception ex) { notes.Add("Preferência de GPU dos jogos: " + ex.Message); }
        s.Save();
        return new BoostRevertResult(reverted, PendingCount(s), notes);
    }

    public static int PendingCount(AppSettings s) =>
        s.Read(x => x.BoostSessionTweaks.Count + x.BoostGpuPrefExes.Count);

    public static bool HasPendingSession(AppSettings s) => PendingCount(s) > 0;

    /// <summary>Retoma a restauração na inicialização quando o Boost está desligado mas há itens pendentes de sessão anterior.</summary>
    public static BoostRevertResult? ResumePendingOnStartup(AppSettings s, IReadOnlyList<Tweak> all)
    {
        if (s.AutoGameMode || !HasPendingSession(s)) return null;
        return RevertDetailed(s, all);
    }

    public static string FormatRevertSummary(BoostRevertResult res)
    {
        if (res.Notes.Count == 0 && res.PendingCount == 0)
            return $"{res.Reverted} ajuste(s) devolvido(s) ao estado original.";
        string detail = res.Notes.Count > 0 ? " " + string.Join("; ", res.Notes.Take(3)) : "";
        return $"{res.Reverted} ajuste(s) devolvido(s); {res.PendingCount} pendência(s) na Central de Restauração.{detail}";
    }

    private const string GpuPrefPath = @"Software\Microsoft\DirectX\UserGpuPreferences";
    internal const string HighPerformanceGpu = "GpuPreference=2;";

    /// <summary>
    /// PC com duas GPUs (notebook com integrada + dedicada): marca cada jogo da biblioteca para a GPU de alto desempenho,
    /// como em Configurações › Sistema › Tela › Elementos gráficos. Vale na próxima vez que o jogo abrir, por isso entra ao
    /// ligar o Boost (antes de jogar). Jogo com preferência já escolhida pelo usuário não é tocado.
    /// </summary>
    public static int ApplyGpuPreference(AppSettings s, IEnumerable<string> exes)
    {
        int n = 0;
        using var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(GpuPrefPath);
        foreach (string exe in exes.Where(System.IO.File.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (k.GetValue(exe) != null) continue;
            lock (AppSettings.SaveLock) { if (!s.BoostGpuPrefExes.Contains(exe)) s.BoostGpuPrefExes.Add(exe); }
            s.Save(); // anotado antes de gravar: um crash no meio ainda é desfeito
            k.SetValue(exe, HighPerformanceGpu, Microsoft.Win32.RegistryValueKind.String);
            n++;
        }
        return n;
    }

    /// <summary>Tira só as marcações que o Boost fez e que ninguém mudou depois.</summary>
    public static int RevertGpuPreference(AppSettings s) => RevertGpuPreferenceDetailed(s, null, null).Reverted;

    internal static (int Reverted, List<string> Notes) RevertGpuPreferenceDetailed(
        AppSettings s,
        Func<string, string?>? readPref,
        Action<string>? deletePref)
    {
        var exes = s.CopyList(x => x.BoostGpuPrefExes);
        var notes = new List<string>();
        if (exes.Count == 0) return (0, notes);
        int n = 0;
        Microsoft.Win32.RegistryKey? reg = null;
        try
        {
            if (readPref == null || deletePref == null)
                reg = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(GpuPrefPath);
            Func<string, string?> read = readPref ?? (exe => reg!.GetValue(exe) as string);
            Action<string> del = deletePref ?? (exe => reg!.DeleteValue(exe, false));

            foreach (string exe in exes)
            {
                try
                {
                    if (read(exe) == HighPerformanceGpu)
                    {
                        del(exe);
                        n++;
                    }
                    lock (AppSettings.SaveLock) s.BoostGpuPrefExes.Remove(exe);
                }
                catch (Exception ex)
                {
                    notes.Add($"Preferência de GPU ({System.IO.Path.GetFileName(exe)}): {ex.Message}");
                }
            }
        }
        finally
        {
            reg?.Dispose();
        }
        s.Save();
        return (n, notes);
    }

    private static bool? SafeRead(Tweak t)
    {
        try { return t.Read(); } catch { return null; }
    }

    private static void Remember(AppSettings s, string id)
    {
        lock (AppSettings.SaveLock) { if (!s.BoostSessionTweaks.Contains(id)) s.BoostSessionTweaks.Add(id); }
        s.Save();
    }

    private static void Forget(AppSettings s, string id)
    {
        lock (AppSettings.SaveLock) s.BoostSessionTweaks.Remove(id);
        s.Save();
    }
}
