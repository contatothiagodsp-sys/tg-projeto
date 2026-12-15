using System.IO;
using System.Text.RegularExpressions;

namespace ThgOptimization.Tests;

public class SensorRoadmapDocumentTests
{
    private const string DocPath = "docs/auditoria-sensores.md";

    [Fact]
    public void Documented_filters_select_at_least_one_test_in_the_stated_project()
    {
        string active = ActiveDocument(RepoText.File(DocPath));
        var catalog = SensorTestCatalog.Build(RepoText.Root);
        var commands = active.Split('\n')
            .SelectMany(line => Regex.Matches(line, @"dotnet test\s+(?<project>tests/[A-Za-z0-9_.\-]+)[^\r\n]*?--filter\s+(?<filter>[^\s`]+)"))
            .ToList();

        Assert.NotEmpty(commands);
        foreach (Match command in commands)
        {
            string project = command.Groups["project"].Value.Replace('\\', '/');
            string filter = command.Groups["filter"].Value.Trim('"', '\'');
            Assert.True(catalog.Matches(project, filter).Count > 0,
                $"Filtro vazio: --filter {filter} em {project} não seleciona nenhum teste. O documento está desatualizado.");
        }
    }

    [Fact]
    public void Tables_list_existing_tests_with_project_prerequisite_scope_and_evidence()
    {
        string active = ActiveDocument(RepoText.File(DocPath));
        var catalog = SensorTestCatalog.Build(RepoText.Root);

        Assert.Contains("## Testes atuais", active, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("## Validação física", active, StringComparison.OrdinalIgnoreCase);

        string[] lines = active.Split('\n');
        int tables = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            if (!HasRequiredColumns(lines[i])) continue;
            tables++;
            for (int j = i + 2; j < lines.Length && lines[j].StartsWith("|", StringComparison.Ordinal); j++)
            {
                string[] cells = lines[j].Split('|').Select(c => c.Trim()).ToArray();
                if (cells.Length < 7) Assert.Fail($"Linha de tabela incompleta: {lines[j]}");
                string name = cells[1].Trim('`');
                string project = cells[2].Trim('`');
                Assert.False(string.IsNullOrWhiteSpace(name), $"Teste sem nome: {lines[j]}");
                Assert.False(string.IsNullOrWhiteSpace(cells[3]), $"Sem pré-requisito: {lines[j]}");
                Assert.False(string.IsNullOrWhiteSpace(cells[4]), $"Sem alcance: {lines[j]}");
                Assert.False(string.IsNullOrWhiteSpace(cells[5]), $"Sem evidência esperada: {lines[j]}");
                Assert.True(catalog.Contains(project, name),
                    $"O documento cita o teste '{name}' em {project}, mas ele não existe nos projetos de teste atuais.");
            }
        }
        Assert.True(tables >= 2, "As tabelas de testes atuais e de validação física devem existir e ficar separadas.");
    }

    [Fact]
    public void Historical_section_marks_the_removed_window_route_as_not_executable()
    {
        string doc = RepoText.File(DocPath).Replace("\r\n", "\n");
        string[] lines = doc.Split('\n');
        int start = Array.FindIndex(lines, l => l.TrimStart().StartsWith("## Histórico", StringComparison.OrdinalIgnoreCase));
        Assert.True(start >= 0, "O trecho antigo precisa ficar marcado como histórico.");
        int end = Array.FindIndex(lines, start + 1, l => l.StartsWith("## ", StringComparison.Ordinal));
        if (end < 0) end = lines.Length;
        string historical = string.Join('\n', lines[start..end]);
        Assert.Contains("MainWindowLiveTests", historical);
        Assert.Contains("não executar", historical, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasRequiredColumns(string line)
    {
        string[] cells = line.Split('|').Select(c => c.Trim()).ToArray();
        return cells.Length >= 7
            && cells[1].Equals("Nome", StringComparison.OrdinalIgnoreCase)
            && cells[2].Equals("Projeto", StringComparison.OrdinalIgnoreCase)
            && cells[3].Equals("Pré-requisito", StringComparison.OrdinalIgnoreCase)
            && cells[4].Equals("Alcance", StringComparison.OrdinalIgnoreCase)
            && cells[5].Equals("Evidência esperada", StringComparison.OrdinalIgnoreCase);
    }

    private static string ActiveDocument(string doc)
    {
        var lines = doc.Replace("\r\n", "\n").Split('\n').ToList();
        int start = lines.FindIndex(l => l.TrimStart().StartsWith("## Histórico", StringComparison.OrdinalIgnoreCase));
        if (start >= 0)
        {
            int end = lines.FindIndex(start + 1, l => l.StartsWith("## ", StringComparison.Ordinal));
            if (end < 0) end = lines.Count;
            lines.RemoveRange(start, end - start);
        }
        return string.Join('\n', lines);
    }
}

internal sealed class SensorTestCatalog
{
    private const string CoreProject = "tests/ThgOptimization.Tests";
    private const string UiProject = "tests/ThgOptimization.Avalonia.Tests";
    private readonly Dictionary<string, List<string>> _tests = new(StringComparer.OrdinalIgnoreCase);

    public static SensorTestCatalog Build(string repoRoot)
    {
        var catalog = new SensorTestCatalog();
        AddProject(catalog, CoreProject, Path.Combine(repoRoot, "tests", "ThgOptimization.Tests"));
        AddProject(catalog, UiProject, Path.Combine(repoRoot, "tests", "ThgOptimization.Avalonia.Tests"));
        return catalog;
    }

    public IReadOnlyList<string> Matches(string project, string filter)
    {
        if (!_tests.TryGetValue(project, out var tests)) return Array.Empty<string>();
        string token = filter;
        if (token.StartsWith("FullyQualifiedName~", StringComparison.OrdinalIgnoreCase))
            token = token["FullyQualifiedName~".Length..];
        else if (token.Contains('=') || token.Contains('!'))
            return Array.Empty<string>();
        return tests.Where(t => t.Contains(token, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public bool Contains(string project, string name)
    {
        if (!_tests.TryGetValue(project, out var tests)) return false;
        return tests.Any(t => t.Equals(name, StringComparison.OrdinalIgnoreCase)
            || t.EndsWith("." + name, StringComparison.OrdinalIgnoreCase)
            || t.Contains("." + name + ".", StringComparison.OrdinalIgnoreCase));
    }

    private static void AddProject(SensorTestCatalog catalog, string project, string root)
    {
        var tests = new List<string>();
        foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            string normalized = file.Replace('\\', '/');
            if (normalized.Contains("/bin/") || normalized.Contains("/obj/")) continue;
            string ns = "";
            string cls = "";
            bool pendingTest = false;
            foreach (string raw in File.ReadAllLines(file))
            {
                string line = raw.Trim();
                var nsMatch = Regex.Match(line, @"^namespace\s+([A-Za-z_][\w.]*)");
                if (nsMatch.Success) ns = nsMatch.Groups[1].Value;
                var classMatch = Regex.Match(line, @"\bclass\s+([A-Za-z_]\w*)");
                if (classMatch.Success) cls = classMatch.Groups[1].Value;
                if (line.StartsWith("[", StringComparison.Ordinal))
                {
                    if (line.Contains("Fact", StringComparison.Ordinal) || line.Contains("Theory", StringComparison.Ordinal))
                        pendingTest = true;
                    continue;
                }
                var method = Regex.Match(line, @"^public\s+(?:async\s+)?(?:Task(?:<[^>]+>)?|void)\s+([A-Za-z_]\w*)\s*\(");
                if (pendingTest && method.Success && cls.Length > 0)
                {
                    tests.Add($"{ns}.{cls}.{method.Groups[1].Value}");
                    pendingTest = false;
                }
            }
        }
        catalog._tests[project] = tests;
    }
}
