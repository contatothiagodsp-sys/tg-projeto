using System.Globalization;
using System.Text.Json;

namespace ThgOptimization.Infrastructure;

/// <summary>
/// Armazenamento isolado usado pelo leitor e pelo escritor de gerações (L-060a/b). Ainda não está ligado ao formato
/// vigente de settings.json, backups.json e sessions.json: os testes usam uma implementação em memória.
/// </summary>
internal interface ISettingsGenerationStorage
{
    bool Exists(string path);
    string? ReadText(string path);
    void WriteText(string path, string content);
    IReadOnlyList<string> EnumeratePaths();
}

/// <summary>Conteúdo dos três documentos de uma geração, ainda no formato v3 (sem envelope).</summary>
internal sealed record SettingsGenerationDocuments(string SettingsJson, string BackupsJson, string SessionsJson);

/// <summary>Geração confirmada e os três documentos que a compõem.</summary>
internal sealed record SettingsGeneration(long Generation, SettingsGenerationDocuments Documents);

internal static class SettingsGenerationFormat
{
    internal const int Version = 3;
    internal const string IndexPath = "index.json";
    internal const string SettingsDocument = "settings.json";
    internal const string BackupsDocument = "backups.json";
    internal const string SessionsDocument = "sessions.json";
    private const string GenerationsPrefix = "generations/";

    internal static string GenerationFolder(long generation) =>
        GenerationsPrefix + generation.ToString("D20", CultureInfo.InvariantCulture);

    internal static string DocumentPath(long generation, string document) =>
        GenerationFolder(generation) + "/" + document;

    internal static IEnumerable<long> EnumerateGenerations(ISettingsGenerationStorage storage)
    {
        var seen = new HashSet<long>();
        foreach (string path in storage.EnumeratePaths())
        {
            if (!path.StartsWith(GenerationsPrefix, StringComparison.Ordinal)) continue;
            string rest = path[GenerationsPrefix.Length..];
            int slash = rest.IndexOf('/');
            string folder = slash < 0 ? rest : rest[..slash];
            if (long.TryParse(folder, NumberStyles.None, CultureInfo.InvariantCulture, out long generation)
                && generation > 0 && seen.Add(generation))
                yield return generation;
        }
    }
}

/// <summary>Leitor em memória das gerações confirmadas pelo índice.</summary>
internal sealed class SettingsGenerationReader(ISettingsGenerationStorage storage)
{
    public SettingsGeneration? Read()
    {
        long? confirmed = ReadConfirmedGeneration(storage);
        if (confirmed is null) return null;

        if (TryReadGeneration(confirmed.Value) is { } exact) return exact;

        // A geração confirmada veio incompleta: devolve a última completa anterior, sem confiar em sobras sem índice.
        foreach (long candidate in SettingsGenerationFormat.EnumerateGenerations(storage)
                     .Where(generation => generation < confirmed.Value)
                     .OrderByDescending(generation => generation))
        {
            if (TryReadGeneration(candidate) is { } previous) return previous;
        }
        return null;
    }

    internal static long? ReadConfirmedGeneration(ISettingsGenerationStorage storage)
    {
        string? raw = storage.ReadText(SettingsGenerationFormat.IndexPath);
        if (raw is null) return null;
        try
        {
            using var index = JsonDocument.Parse(raw);
            JsonElement root = index.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("FormatVersion", out JsonElement versionElement)
                || !versionElement.TryGetInt32(out int version)
                || version != SettingsGenerationFormat.Version) return null;
            if (!root.TryGetProperty("Generation", out JsonElement generationElement)
                || !generationElement.TryGetInt64(out long generation)
                || generation <= 0) return null;
            return generation;
        }
        catch (JsonException) { return null; }
    }

    private SettingsGeneration? TryReadGeneration(long generation)
    {
        string? settings = ReadDocument(generation, SettingsGenerationFormat.SettingsDocument);
        if (settings is null) return null;
        string? backups = ReadDocument(generation, SettingsGenerationFormat.BackupsDocument);
        if (backups is null) return null;
        string? sessions = ReadDocument(generation, SettingsGenerationFormat.SessionsDocument);
        if (sessions is null) return null;
        return new SettingsGeneration(generation, new SettingsGenerationDocuments(settings, backups, sessions));
    }

    private string? ReadDocument(long generation, string document)
    {
        string? raw = storage.ReadText(SettingsGenerationFormat.DocumentPath(generation, document));
        if (raw is null) return null;
        try
        {
            using var envelope = JsonDocument.Parse(raw);
            JsonElement root = envelope.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("FormatVersion", out JsonElement versionElement)
                || !versionElement.TryGetInt32(out int version)
                || version != SettingsGenerationFormat.Version) return null;
            if (!root.TryGetProperty("Generation", out JsonElement generationElement)
                || !generationElement.TryGetInt64(out long documentGeneration)
                || documentGeneration != generation) return null;
            if (!root.TryGetProperty("Document", out JsonElement documentElement)
                || documentElement.ValueKind != JsonValueKind.String
                || !string.Equals(documentElement.GetString(), document, StringComparison.Ordinal)) return null;
            if (!root.TryGetProperty("Payload", out JsonElement payload)
                || payload.ValueKind != JsonValueKind.Object) return null;
            return payload.GetRawText();
        }
        catch (JsonException) { return null; }
    }
}

/// <summary>Escritor isolado: grava os três documentos e só depois publica o índice de confirmação.</summary>
internal sealed class SettingsGenerationWriter(ISettingsGenerationStorage storage)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public long Write(SettingsGenerationDocuments documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ValidatePayload(documents.BackupsJson, nameof(documents.BackupsJson));
        ValidatePayload(documents.SessionsJson, nameof(documents.SessionsJson));
        ValidatePayload(documents.SettingsJson, nameof(documents.SettingsJson));

        long confirmed = SettingsGenerationReader.ReadConfirmedGeneration(storage) ?? 0;
        long highest = SettingsGenerationFormat.EnumerateGenerations(storage).DefaultIfEmpty(0).Max();
        long generation = Math.Max(confirmed, highest) + 1;

        // O diário de originais vai primeiro; o índice de confirmação sempre por último.
        WriteDocument(generation, SettingsGenerationFormat.BackupsDocument, documents.BackupsJson);
        WriteDocument(generation, SettingsGenerationFormat.SessionsDocument, documents.SessionsJson);
        WriteDocument(generation, SettingsGenerationFormat.SettingsDocument, documents.SettingsJson);
        storage.WriteText(SettingsGenerationFormat.IndexPath, JsonSerializer.Serialize(new ConfirmationIndex
        {
            FormatVersion = SettingsGenerationFormat.Version,
            Generation = generation,
        }, JsonOptions));
        return generation;
    }

    private void WriteDocument(long generation, string document, string payloadJson)
    {
        using var payload = JsonDocument.Parse(payloadJson);
        string envelope = JsonSerializer.Serialize(new DocumentEnvelope
        {
            FormatVersion = SettingsGenerationFormat.Version,
            Generation = generation,
            Document = document,
            Payload = payload.RootElement.Clone(),
        }, JsonOptions);
        storage.WriteText(SettingsGenerationFormat.DocumentPath(generation, document), envelope);
    }

    private static void ValidatePayload(string payloadJson, string parameterName)
    {
        try
        {
            using var payload = JsonDocument.Parse(payloadJson);
            if (payload.RootElement.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Cada documento precisa ser um objeto JSON.", parameterName);
        }
        catch (JsonException ex)
        {
            throw new ArgumentException("Documento não é um JSON válido.", parameterName, ex);
        }
    }

    private sealed class DocumentEnvelope
    {
        public int FormatVersion { get; set; }
        public long Generation { get; set; }
        public string Document { get; set; } = "";
        public JsonElement Payload { get; set; }
    }

    private sealed class ConfirmationIndex
    {
        public int FormatVersion { get; set; }
        public long Generation { get; set; }
    }
}
