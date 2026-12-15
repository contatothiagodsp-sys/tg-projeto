using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ThgOptimization.Infrastructure;

namespace ThgOptimization;

/// <summary>
/// Aplica o perfil de um jogo e o inicia. Tudo é reversível: o plano de energia volta ao anterior, os programas auxiliares fecham e
/// as preferências por jogo (GPU, tela cheia) ficam no registro do usuário só para aquele .exe.
/// </summary>
public static class GameLauncher
{

    // ---------------- Argumentos de gráficos ----------------

    /// <summary>Monta a linha de argumentos do perfil (modo de janela, resolução, taxa e extras) no estilo da engine escolhida.</summary>
    public static string BuildArgs(GameProfile p)
    {
        var a = new List<string>();
        int w = 0, h = 0;
        var m = Regex.Match(p.Res ?? "", @"^(\d+)x(\d+)$");
        if (m.Success) { w = int.Parse(m.Groups[1].Value); h = int.Parse(m.Groups[2].Value); }

        switch (p.Style)
        {
            case "unity":
                if (p.WinMode == "full") a.Add("-screen-fullscreen 1");
                else if (p.WinMode == "window") a.Add("-screen-fullscreen 0");
                else if (p.WinMode == "borderless") a.Add("-popupwindow");
                if (w > 0) a.Add($"-screen-width {w} -screen-height {h}");
                break;
            case "unreal":
                if (p.WinMode == "full") a.Add("-fullscreen");
                else if (p.WinMode == "window") a.Add("-windowed");
                else if (p.WinMode == "borderless") a.Add("-windowed -noborder"); // só -windowed deixa a borda da janela
                if (w > 0) a.Add($"-ResX={w} -ResY={h}");
                break;
            default: // source / CS2
                if (p.WinMode == "full") a.Add("-fullscreen");
                else if (p.WinMode == "window") a.Add("-windowed");
                else if (p.WinMode == "borderless") a.Add("-windowed -noborder");
                if (w > 0) a.Add($"-w {w} -h {h}");
                if (p.Hz > 0) a.Add($"-refresh {p.Hz} -freq {p.Hz}"); // Source 2 (CS2) usa -refresh; Source 1, -freq
                break;
        }
        if (!string.IsNullOrWhiteSpace(p.Extra))
        {
            string extra = p.Extra.Trim();
            if (extra.IndexOfAny(['\0', '\r', '\n']) < 0) a.Add(extra);
        }
        return string.Join(" ", a);
    }

    // ---------------- Executável do jogo ----------------

    private static readonly string[] IgnoredExe =
        { "unins", "crash", "redist", "vc_", "vcredist", "dxsetup", "dotnet", "easyanticheat", "beservice", "cef", "setup", "uninstall", "launcher_helper", "notification" };

    /// <summary>Procura o .exe principal na pasta do jogo (nome parecido com o do jogo; senão, o maior arquivo). Pode errar: o usuário pode escolher outro.</summary>
    public static string? FindMainExe(string dir, string gameName)
    {
        try
        {
            if (!Directory.Exists(dir)) return null;
            var exes = new DirectoryInfo(dir).EnumerateFiles("*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true })
                .Where(f => !IgnoredExe.Any(i => f.Name.Contains(i, StringComparison.OrdinalIgnoreCase))).ToList();
            if (exes.Count == 0) return null;
            string norm = Regex.Replace(gameName.ToLowerInvariant(), "[^a-z0-9]", "");
            var match = exes.Where(f => { string n = Regex.Replace(Path.GetFileNameWithoutExtension(f.Name).ToLowerInvariant(), "[^a-z0-9]", ""); return n.Length >= 3 && (norm.Contains(n) || n.Contains(norm)); })
                            .OrderByDescending(f => f.Length).FirstOrDefault();
            return (match ?? exes.OrderByDescending(f => f.Length).First()).FullName;
        }
        catch { return null; }
    }

    // ---------------- Preferências por jogo no Windows ----------------

    /// <summary>"Configurações gráficas" do Windows: alto desempenho (GPU dedicada) para este .exe preservando outras flags (AutoHDR/VRR).</summary>
    public static void SetGpuPreference(string exe, bool high)
    {
        using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
        string cur = k.GetValue(exe) as string ?? "";
        var parts = cur.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                       .Where(p => !p.StartsWith("GpuPreference=", StringComparison.OrdinalIgnoreCase)).ToList();
        if (high) parts.Insert(0, "GpuPreference=2");
        if (parts.Count == 0) k.DeleteValue(exe, false);
        else k.SetValue(exe, string.Join(";", parts) + ";", RegistryValueKind.String);
    }

    /// <summary>Desativa as "otimizações de tela cheia" do Windows para este .exe (aba Compatibilidade).</summary>
    public static void SetDisableFso(string exe, bool disable)
    {
        const string flag = "DISABLEDXMAXIMIZEDWINDOWEDMODE";
        using var k = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers");
        var tokens = ((k.GetValue(exe) as string) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(t => t != "~").ToList();
        if (disable && !tokens.Contains(flag)) tokens.Add(flag);
        if (!disable) tokens.Remove(flag);
        if (tokens.Count == 0) k.DeleteValue(exe, false);
        else k.SetValue(exe, "~ " + string.Join(" ", tokens), RegistryValueKind.String);
    }

    // ---------------- Plano de energia ----------------

    private static string PowerCfg(string args) => Infrastructure.ProcessRunner.Run("powercfg.exe", args);

    private static string? ActiveScheme() => PowerPlan.Active();

    // ---------------- Iniciar ----------------

    private static Process? FindGameProcess(string dir, string? exe)
    {
        foreach (var snap in Infrastructure.ProcessUtil.Snapshot())
        {
            if (CompetitiveProfiles.IsVanguardProtected(snap.Name) || GameModeEngine.IsIgnoredLauncherProcess(snap.Name)) continue;
            string? path = Infrastructure.ProcessUtil.ImagePath(snap.Pid);
            if (path == null) continue;
            if ((exe != null && path.Equals(exe, StringComparison.OrdinalIgnoreCase)) || GameModeEngine.IsPathUnderDir(path, dir))
            {
                try { return Process.GetProcessById(snap.Pid); } catch { /* o processo do jogo pode já ter saído */ }
            }
        }
        return null;
    }

    /// <summary>
    /// Aplica o perfil, inicia o jogo e acompanha o processo até ele fechar. Ao terminar (ou cancelar) desfaz o que for temporário.
    /// <paramref name="learnedExe"/> é chamado quando o .exe real do jogo é descoberto.
    /// </summary>
    public static async Task RunAsync(LibGame g, GameProfile p, Action<string> status, Action<string> learnedExe, CancellationToken ct)
    {
        string? oldPlan = null;
        string? oldOverlay = null;
        bool keepApplied = false;
        var helpers = new List<(Process Proc, bool Close)>();
        Process? game = null;
        try
        {
            status("Aplicando o perfil…");
            if (p.HighPerfPlan && !Infrastructure.CpuTopologySnapshot.Current.HasAsymmetricCache && !WindowsTweaks.IsDualCcdX3D(Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? ""))
            {
                if (PowerPlan.IsModernStandby)
                {
                    oldOverlay = PowerPlan.ActiveOverlay();
                    PowerPlan.SetBestPerformanceOverlay();
                }
                else
                {
                    oldPlan = ActiveScheme();
                    if (!PowerPlan.IsGamingPlan(oldPlan))
                    {
                        if (PowerPlan.ActivateBest() is { Length: > 0 } err) { status(err); oldPlan = null; }
                    }
                    else oldPlan = null; // já estava num plano de desempenho: nada a restaurar
                }
            }

            string? exe = p.ExePath ?? g.ExePath ?? FindMainExe(g.InstallDir, g.Name);
            if (exe != null && File.Exists(exe))
            {
                try { SetGpuPreference(exe, p.GpuHigh); } catch (Exception ex) { AppLog.Warn("modo jogo", ex); }
                try { SetDisableFso(exe, p.DisableFso); } catch (Exception ex) { AppLog.Warn("modo jogo", ex); }
            }

            foreach (var h in p.Helpers.Where(h => File.Exists(h.Path) && !DduCleaner.PassesThroughReparse(h.Path)))
            {
                if (h.Args.IndexOfAny(['\0', '\r', '\n']) >= 0) continue;
                status($"Abrindo {Path.GetFileName(h.Path)}…");
                var started = Unelevated.TryStart(h.Path, h.Args, Path.GetDirectoryName(h.Path));
                if (started.Process != null) helpers.Add((started.Process, h.CloseWithGame));
                else if (!started.Started) status($"{Path.GetFileName(h.Path)} não abriu: {started.Error}");
            }
            if (helpers.Count > 0) await Task.Delay(1500, ct);

            status($"Iniciando {g.Name}…");
            string safeGameArgs = (g.Args ?? "").IndexOfAny(['\0', '\r', '\n']) < 0 ? (g.Args ?? "") : "";
            string args = (safeGameArgs + " " + BuildArgs(p)).Trim();
            // Pelo Explorer do usuário: se o launcher (Steam, Epic, Ubisoft) ainda não estiver aberto, ele e o jogo nascem sem administrador.
            if (g.IsSteam || g.LaunchUri != null)
            {
                var opened = Unelevated.OpenLauncherUri(g.IsSteam ? $"steam://rungameid/{g.Id}" : g.LaunchUri!);
                opened.Process?.Dispose();
                if (!opened.Started) throw new InvalidOperationException(opened.Error);
            }
            else if (exe != null)
            {
                // Sem privilégio de administrador, também com argumentos. Se não der, o jogo não abre elevado: a falha aparece.
                var started = Unelevated.TryStart(exe, args, Path.GetDirectoryName(exe));
                started.Process?.Dispose();
                if (!started.Started) throw new InvalidOperationException(started.Error);
            }
            else throw new InvalidOperationException("Não achei o executável deste jogo. Escolha o .exe na seção Desempenho.");

            // Espera o processo do jogo aparecer (até 3 min) e acompanha até fechar
            for (int i = 0; i < 120 && game == null; i++)
            {
                await Task.Delay(1500, ct);
                game = FindGameProcess(g.InstallDir, p.ExePath ?? g.ExePath);
            }
            if (game == null)
            {
                keepApplied = true;
                status("Não detectei o processo do jogo (ele pode ter demorado a abrir). Os ajustes continuam aplicados.");
                return;
            }

            while (game != null)
            {
                try
                {
                    string? real = Infrastructure.ProcessUtil.ImagePath(game);
                    if (real != null) { learnedExe(real); }
                    game.PriorityClass = p.Priority switch { "high" => ProcessPriorityClass.High, "above" => ProcessPriorityClass.AboveNormal, _ => ProcessPriorityClass.Normal };
                    // Vale já na primeira abertura, com handle mínimo e sem depender do Modo Jogo.
                    if (p.Priority is "high" or "above" && !CompetitiveProfiles.IsVanguardProtected(game.ProcessName))
                    {
                        ProcessIo.SetIoPriority(game.Id, CompetitiveProfiles.IoHigh);
                        PowerThrottling.SetEco(game.Id, false);
                    }
                }
                catch (Exception swallowed) { Infrastructure.AppLog.Debug("gamelauncher", swallowed); }
                status($"{g.Name} em execução" + (p.Priority != "normal" ? $" · prioridade {(p.Priority == "high" ? "alta" : "acima do normal")}" : "") + ".");
                try { await game.WaitForExitAsync(ct); } catch (OperationCanceledException) { throw; } catch { /* espera do jogo de melhor esforço; o cancelamento já é repassado acima */ }
                game.Dispose();
                game = null;
                // alguns jogos fecham um launcher e abrem o jogo de verdade: espera mais um pouco
                for (int i = 0; i < 6 && game == null; i++)
                {
                    await Task.Delay(1000, ct);
                    game = FindGameProcess(g.InstallDir, p.ExePath ?? g.ExePath);
                }
            }
            status($"{g.Name} encerrado. Ajustes temporários desfeitos.");
        }
        catch (OperationCanceledException) { status("Acompanhamento cancelado."); }
        catch (Exception ex) { status("Falhou: " + ex.Message); }
        finally
        {
            try { game?.Dispose(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
            if (!keepApplied)
            {
                if (oldPlan != null) { try { PowerPlan.Activate(oldPlan); } catch (Exception ex) { AppLog.Warn("modo jogo", ex); } }
                if (oldOverlay != null) { try { PowerPlan.SetOverlay(oldOverlay); } catch (Exception ex) { AppLog.Warn("modo jogo", ex); } }
                foreach (var (proc, close) in helpers)
                {
                    if (!close) continue;
                    try { if (!proc.HasExited) { proc.CloseMainWindow(); if (!proc.WaitForExit(1500)) proc.Kill(); } } catch { /* o processo pode já ter saído */ }
                }
            }
            foreach (var (proc, _) in helpers)
            {
                try { proc.Dispose(); } catch { /* liberação de melhor esforço: o objeto pode já ter sido liberado */ }
            }
        }
    }
}
