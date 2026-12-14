using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ThgOptimization.Tests;

/// <summary>
/// Contrato estrutural dos ajustes (item 56 do plano) e regras de arquitetura entre Core e Avalonia.
/// Qualquer exceção conhecida só pode diminuir: o teste falha se um item listado passar a cumprir a regra.
/// </summary>
public sealed class TweakContractAndArchitectureTests
{
    private static readonly MethodInfo DefaultWriteMethod = new Tweak().Write.Method;
    private static readonly MethodInfo DefaultRestoreMethod = new Tweak().Restore.Method;

    /// <summary>IDs com exceção conhecida no contrato dos ajustes (ID -> achado correspondente). Lista só pode diminuir.</summary>
    private static readonly IReadOnlyDictionary<string, string> KnownContractExceptions =
        new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Arquivos em src/ThgOptimization.Avalonia/Views com chamada direta a Microsoft.Win32.Registry. Lista só pode diminuir.</summary>
    private static readonly IReadOnlyDictionary<string, string> KnownViewRegistryExceptions =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    internal static List<string> EvaluateContract(
        IReadOnlyList<Tweak> main,
        IReadOnlyList<Tweak> competitive,
        IReadOnlyDictionary<string, string> knownExceptions)
    {
        var errors = new List<string>();
        var mainSet = new HashSet<Tweak>(main, ReferenceEqualityComparer.Instance);
        var seenIds = new Dictionary<string, Tweak>(StringComparer.Ordinal);
        var violationsById = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        void RecordViolation(string id, string reason)
        {
            if (!violationsById.TryGetValue(id, out var list))
            {
                list = new List<string>();
                violationsById[id] = list;
            }
            list.Add(reason);
        }

        void Inspect(Tweak t, string origin, bool allowSharedMainRef)
        {
            if (allowSharedMainRef && mainSet.Contains(t))
                return; // mesmo objeto de WindowsTweaks.Definitions() exibido também em Competitivo

            string id = t.Id;
            if (string.IsNullOrWhiteSpace(id))
            {
                errors.Add($"{origin} ({t.Title}): ID vazio.");
                return;
            }

            if (seenIds.TryGetValue(id, out _))
                RecordViolation(id, $"ID duplicado em {origin}");
            else
                seenIds[id] = t;

            if (t.Write is null || t.Write.Method == DefaultWriteMethod)
                RecordViolation(id, $"Write ausente ou padrão em {origin}");

            if (t.Restore is null || t.Restore.Method == DefaultRestoreMethod)
                RecordViolation(id, $"Restore ausente ou padrão em {origin}");
        }

        foreach (Tweak t in main)
            Inspect(t, "WindowsTweaks.Definitions()", allowSharedMainRef: false);

        foreach (Tweak t in competitive)
            Inspect(t, "WindowsTweaks.CompetitiveDefinitions()", allowSharedMainRef: true);

        foreach (var (id, reasons) in violationsById.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!knownExceptions.ContainsKey(id))
                errors.Add($"Ajuste '{id}' viola o contrato: {string.Join("; ", reasons)}.");
        }

        foreach (var (id, finding) in knownExceptions.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!seenIds.ContainsKey(id))
                errors.Add($"Exceção conhecida '{id}' ({finding}) não foi encontrada nos ajustes.");
            else if (!violationsById.ContainsKey(id))
                errors.Add($"Exceção conhecida '{id}' ({finding}) passou a cumprir o contrato e deve ser removida da lista.");
        }

        return errors;
    }

    [Fact]
    public void Todos_os_ajustes_e_competitivos_cumprem_o_contrato_de_Write_Restore_e_Id_unico()
    {
        var main = WindowsTweaks.Definitions();
        var competitive = WindowsTweaks.CompetitiveDefinitions(main, new AppSettings());

        Assert.NotEmpty(main);
        Assert.NotEmpty(competitive);

        var errors = EvaluateContract(main, competitive, KnownContractExceptions);
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [Fact]
    public void Contrato_reprova_ajuste_sem_Write_Restore_duplicado_ou_excecao_obsoleta()
    {
        var valid = new Tweak
        {
            Id = "ok",
            Write = (_, _) => { },
            Restore = _ => { },
        };
        var missingRestore = new Tweak { Id = "sem-restore", Write = (_, _) => { } };
        var missingWrite = new Tweak { Id = "sem-write", Restore = _ => { } };
        var dup = new Tweak { Id = "ok", Write = (_, _) => { }, Restore = _ => { } };

        var errors = EvaluateContract(
            new[] { valid, missingRestore, missingWrite },
            new[] { valid, dup },
            new Dictionary<string, string>(StringComparer.Ordinal));

        Assert.Contains(errors, e => e.Contains("'sem-restore'") && e.Contains("Restore"));
        Assert.Contains(errors, e => e.Contains("'sem-write'") && e.Contains("Write"));
        Assert.Contains(errors, e => e.Contains("'ok'") && e.Contains("ID duplicado"));

        // Quando um ajuste sem duplicação passa a cumprir, a exceção obsoleta também deve falhar.
        var staleErrors = EvaluateContract(
            new[] { valid },
            Array.Empty<Tweak>(),
            new Dictionary<string, string>(StringComparer.Ordinal) { ["ok"] = "A-999" });
        Assert.Contains(staleErrors, e => e.Contains("passou a cumprir o contrato"));
    }

    [Fact]
    public void Core_nao_referencia_Avalonia()
    {
        var coreRefs = typeof(AppSettings).Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? "")
            .Where(n => n.Contains("Avalonia", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Empty(coreRefs);

        string csprojPath = Path.Combine(RepoText.CoreRoot, "ThgOptimization.Core.csproj");
        var doc = XDocument.Load(csprojPath);
        var avaloniaProjectRefs = doc.Descendants()
            .Where(e => e.Name.LocalName is "PackageReference" or "ProjectReference")
            .Select(e => (string?)e.Attribute("Include") ?? "")
            .Where(v => v.Contains("Avalonia", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Empty(avaloniaProjectRefs);

        foreach (string cs in Directory.EnumerateFiles(RepoText.CoreRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (cs.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                || cs.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
                continue;
            string text = File.ReadAllText(cs);
            Assert.DoesNotMatch(@"(?m)^\s*using\s+Avalonia\b", text);
        }
    }

    [Fact]
    public void Views_da_interface_nao_chamam_Microsoft_Win32_Registry_direto()
    {
        string viewsRoot = Path.Combine(RepoText.AvaloniaRoot, "Views");
        Assert.True(Directory.Exists(viewsRoot), $"Pasta não encontrada: {viewsRoot}");

        var directRegistryPattern = new Regex(
            @"(?m)(?:^\s*using\s+Microsoft\.Win32\s*;|\bMicrosoft\.Win32\.Registry\b|\bRegistry\s*\.\s*(?:CurrentUser|LocalMachine|ClassesRoot|Users|CurrentConfig|GetValue|SetValue)\b|\bRegistryKey\b|\bRegistryHive\b)",
            RegexOptions.Compiled);

        var violations = new List<string>();
        var allRelative = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string cs in Directory.EnumerateFiles(viewsRoot, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(RepoText.Root, cs).Replace('\\', '/');
            allRelative.Add(rel);
            if (directRegistryPattern.IsMatch(File.ReadAllText(cs)))
                violations.Add(rel);
        }

        var unexpected = violations.Where(v => !KnownViewRegistryExceptions.ContainsKey(v)).ToList();
        Assert.True(unexpected.Count == 0,
            "Views chamando Registry diretamente: " + string.Join(", ", unexpected));

        var resolved = KnownViewRegistryExceptions.Keys
            .Where(k => !allRelative.Contains(k) || !violations.Contains(k, StringComparer.OrdinalIgnoreCase))
            .ToList();
        Assert.True(resolved.Count == 0,
            "Exceções de Views com Registry que já foram resolvidas e devem sair da lista: " + string.Join(", ", resolved));
    }
}
