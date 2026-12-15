using ThgOptimization;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Falso de "Iniciar com o Windows": nenhum teste toca o registro real nem cria/altera tarefa agendada.</summary>
internal sealed class FakeStartWithWindowsBackend : IStartWithWindowsBackend
{
    public string? Value;
    public string? WrittenName;
    public readonly List<string> Written = new();
    public int DeletedRun;
    public bool TaskExists;
    public bool DeleteTaskResult = true;
    public int DeleteTaskCalls;
    public bool ThrowOnWrite;

    public string? ReadRunValue(string name) => Value;

    public void WriteRunValue(string name, string command)
    {
        if (ThrowOnWrite) throw new UnauthorizedAccessException("Acesso negado ao registro.");
        WrittenName = name;
        Written.Add(command);
        Value = command;
    }

    public void DeleteRunValue(string name)
    {
        DeletedRun++;
        Value = null;
    }

    public bool LegacyTaskExists() => TaskExists;

    public bool DeleteLegacyTask()
    {
        DeleteTaskCalls++;
        if (!DeleteTaskResult) return false;
        TaskExists = false;
        return true;
    }
}

public class StartWithWindowsTests
{
    private const string Exe = @"C:\Program Files\tHg Optimization\tHgOptimization.exe";

    [Fact]
    public void Desligado_por_padrao_e_ligar_grava_o_valor_run_com_aspas_e_tray()
    {
        var b = new FakeStartWithWindowsBackend();
        Assert.False(StartWithWindows.IsEnabled(b));

        var r = StartWithWindows.SetEnabled(b, true, Exe);

        Assert.True(r.Ok);
        Assert.True(r.Enabled);
        Assert.Equal("tHg Optimization", b.WrittenName);
        Assert.Equal($"\"{Exe}\" --tray", b.Value);
        Assert.True(StartWithWindows.IsEnabled(b));
    }

    [Fact]
    public void Desligar_apaga_o_valor_run()
    {
        var b = new FakeStartWithWindowsBackend { Value = $"\"{Exe}\" --tray" };

        var r = StartWithWindows.SetEnabled(b, false, Exe);

        Assert.True(r.Ok);
        Assert.False(r.Enabled);
        Assert.Null(b.Value);
        Assert.Equal(1, b.DeletedRun);
        Assert.Equal(0, b.DeleteTaskCalls);
    }

    [Fact]
    public void Tarefa_antiga_existente_e_lida_como_ligada_e_apagada_ao_desligar()
    {
        var b = new FakeStartWithWindowsBackend { TaskExists = true };
        Assert.True(StartWithWindows.IsEnabled(b));

        var r = StartWithWindows.SetEnabled(b, false, Exe);

        Assert.True(r.Ok);
        Assert.Equal(1, b.DeleteTaskCalls);
        Assert.False(StartWithWindows.IsEnabled(b));
    }

    [Fact]
    public void Falha_de_permissao_ao_apagar_tarefa_antiga_mostra_o_comando()
    {
        var b = new FakeStartWithWindowsBackend { TaskExists = true, DeleteTaskResult = false };

        var r = StartWithWindows.SetEnabled(b, false, Exe);

        Assert.False(r.Ok);
        Assert.True(r.Enabled);
        Assert.Equal(1, b.DeleteTaskCalls);
        Assert.True(StartWithWindows.IsEnabled(b));
        Assert.Contains("permissão", r.Message);
        Assert.Contains("schtasks /Delete /TN \"tHg Optimization\" /F", r.Message);
        Assert.Contains("administrador", r.Message);
    }

    [Fact]
    public void Falha_de_permissao_ao_gravar_o_valor_run_devolve_mensagem()
    {
        var b = new FakeStartWithWindowsBackend { ThrowOnWrite = true };

        var r = StartWithWindows.SetEnabled(b, true, Exe);

        Assert.False(r.Ok);
        Assert.False(r.Enabled);
        Assert.Contains("Não foi possível alterar", r.Message);
        Assert.Contains("Acesso negado", r.Message);
    }

    [Fact]
    public void Leitura_rapida_do_run_nao_consulta_a_tarefa_antiga()
    {
        var b = new FakeStartWithWindowsBackend { TaskExists = true };
        Assert.False(StartWithWindows.IsEnabledFromRun(b));
        Assert.True(StartWithWindows.IsEnabled(b));

        b.Value = $"\"{Exe}\" --tray";
        Assert.True(StartWithWindows.IsEnabledFromRun(b));
    }

    [Fact]
    public void Consulta_da_tarefa_antiga_fica_em_cache_ate_o_app_apagar()
    {
        int queries = 0;
        var cache = new LegacyTaskCache(() => { queries++; return true; });

        Assert.True(cache.Exists());
        Assert.True(cache.Exists());
        Assert.Equal(1, queries);

        cache.MarkDeleted();
        Assert.False(cache.Exists());
        Assert.Equal(1, queries);
    }
}
