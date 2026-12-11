using System.Text.Json;
using ThgOptimization.Infrastructure;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Os metadados gerados na compilação gravam exatamente o mesmo JSON que a reflexão gravava.</summary>
public class ThgJsonTests
{
    private static readonly JsonSerializerOptions Reflection = new() { WriteIndented = true };

    [Fact]
    public void Configuracoes_saem_iguais_as_da_reflexao()
    {
        var s = new AppSettings();
        s.TweakBackup["hags"] = "1|2";
        s.PinnedSensors.Add("cpu-temp");
        s.AlertHealthStates.Add("disco=Bom");
        string antes = JsonSerializer.Serialize(s, Reflection);
        string agora = JsonSerializer.Serialize(s, ThgJson.Options(indented: true));
        var diff = antes.Split('\n').Except(agora.Split('\n')).Concat(agora.Split('\n').Except(antes.Split('\n'))).ToList();
        Assert.True(diff.Count == 0, string.Join(" | ", diff));
        Assert.Equal(antes, agora);

        var volta = JsonSerializer.Deserialize<AppSettings>(agora, ThgJson.Options())!;
        Assert.Equal(antes, JsonSerializer.Serialize(volta, Reflection));
    }

    [Fact]
    public void ComDb_sem_backup_continua_nulo_e_com_backup_volta_igual()
    {
        var s = new AppSettings();
        var lido = JsonSerializer.Deserialize<AppSettings>(JsonSerializer.Serialize(s, ThgJson.Options()), ThgJson.Options())!;
        Assert.Null(lido.ComDbBackup);
        s.ComDbBackup = [1, 2, 255];
        string json = JsonSerializer.Serialize(s, ThgJson.Options());
        Assert.Equal(JsonSerializer.Serialize(s), json);
        Assert.Equal(new byte[] { 1, 2, 255 }, JsonSerializer.Deserialize<AppSettings>(json, ThgJson.Options())!.ComDbBackup);
        // Um arquivo gravado com "" (antes desta correção, nunca publicado) não pode virar "não há backup" sem aviso: vira vetor vazio, como a reflexão leria.
        Assert.Empty(JsonSerializer.Deserialize<AppSettings>(json.Replace("\"AQL/\"", "\"\""), ThgJson.Options())!.ComDbBackup!);
    }

    [Fact]
    public void Arquivo_antigo_gravado_pela_reflexao_continua_legivel()
    {
        var s = new AppSettings();
        s.PinnedSensors.Add("gpu-hot");
        string antigo = JsonSerializer.Serialize(s, Reflection);
        var lido = JsonSerializer.Deserialize<AppSettings>(antigo, ThgJson.Options())!;
        Assert.Contains("gpu-hot", lido.PinnedSensors);
    }

    [Fact]
    public void Tipos_gravados_em_disco_tem_metadados_gerados()
    {
        foreach (var t in new[] { typeof(AppSettings), typeof(AppSettings.AppBackupsDoc), typeof(AppSettings.AppSessionsDoc),
                     typeof(Core.Intelligence.IntelligenceData), typeof(DduJob), typeof(Core.Benchmark.SessionHeader) })
            Assert.NotNull(ThgJsonContext.Default.GetTypeInfo(t));
    }

    [Fact]
    public void Intelligence_e_ddu_saem_iguais()
    {
        var data = new Core.Intelligence.IntelligenceData();
        Assert.Equal(JsonSerializer.Serialize(data), JsonSerializer.Serialize(data, ThgJson.Options()));
        var job = new DduJob(VideoVendor.Amd, new DduOptions(true, true, false, true, InstallerPath: "C:\\x.exe"));
        Assert.Equal(JsonSerializer.Serialize(job), JsonSerializer.Serialize(job, ThgJson.Options()));
    }
}
