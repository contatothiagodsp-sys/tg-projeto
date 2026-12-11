using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace ThgOptimization.Infrastructure;

/// <summary>
/// Metadados de JSON gerados na compilação para o que o app lê e grava em disco (configurações, Intelligence, DDU, sessões).
/// Sem eles, a primeira leitura das configurações monta tudo por reflexão na abertura. O formato dos arquivos não muda:
/// valem as mesmas regras do serializador padrão (nomes como estão, sem política de nomes).
/// </summary>
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(AppSettings.AppBackupsDoc))]
[JsonSerializable(typeof(AppSettings.AppSessionsDoc))]
[JsonSerializable(typeof(Core.Intelligence.IntelligenceData))]
[JsonSerializable(typeof(DduJob))]
[JsonSerializable(typeof(Core.Benchmark.SessionHeader))]
[JsonSerializable(typeof(Core.Benchmark.SessionSample))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(string[]))]
internal sealed partial class ThgJsonContext : JsonSerializerContext { }

internal static class ThgJson
{
    /// <summary>
    /// Opções que usam os metadados gerados e, para um tipo que não esteja na lista, caem na reflexão de antes.
    /// Assim nenhum caminho quebra se alguém gravar um tipo novo e esquecer de registrá-lo.
    /// </summary>
    internal static JsonSerializerOptions Options(bool indented = false) => new()
    {
        WriteIndented = indented,
        TypeInfoResolver = JsonTypeInfoResolver.Combine(ThgJsonContext.Default, new DefaultJsonTypeInfoResolver()),
        Converters = { new NullableBytesConverter() },
    };

    /// <summary>
    /// Os metadados gerados gravavam um <c>byte[]</c> nulo como <c>""</c>, e na volta isso vira um vetor vazio: o "não há
    /// backup do ComDB" viraria "backup vazio", e restaurar gravaria um ComDB vazio. Aqui nulo sai como null, igual à reflexão.
    /// </summary>
    private sealed class NullableBytesConverter : JsonConverter<byte[]?>
    {
        public override bool HandleNull => true;

        public override byte[]? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType == JsonTokenType.Null ? null : reader.GetBytesFromBase64();

        public override void Write(Utf8JsonWriter writer, byte[]? value, JsonSerializerOptions options)
        {
            if (value == null) writer.WriteNullValue();
            else writer.WriteBase64StringValue(value);
        }
    }
}
