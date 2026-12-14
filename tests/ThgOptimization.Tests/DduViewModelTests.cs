using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Aba DDU com tudo falso: nenhum teste pode remover driver, agendar Modo de Segurança ou mexer no BitLocker de verdade.</summary>
public class DduViewModelTests
{
    private sealed class Fake
    {
        public List<GpuInfo> Gpus = new();
        public DduCleaner.SafeModeReadiness Ready = new(false, null, null);
        public readonly Queue<bool> Answers = new();
        public readonly List<string> Asked = new();
        public readonly List<string> Toasts = new();
        public bool SuspendOk = true;
        public int SuspendCalls;
        public int ResumeCalls;
        public bool ResumeOk = true;
        public string ScheduleError = "";
        public (VideoVendor V, DduOptions O)? Scheduled, Ran;
        public int? ExitCode = 12;
        public bool Blocked = true, Unblocked;

        public DduViewModel Vm() => new(new DduServices(
            () => Gpus,
            v => [new DriverPackage("oem12.inf", "nv_disp.inf", "NVIDIA", "Display", "32.0"), new DriverPackage("oem3.inf", "x.inf", DduCleaner.Name(v), "Display", "1")],
            () => Ready,
            _ => { SuspendCalls++; return SuspendOk; },
            (v, o) => { if (ScheduleError.Length > 0) return ScheduleError; Scheduled = (v, o); return ""; },
            (v, o) => { Ran = (v, o); return ExitCode; },
            () => false,
            () => Blocked,
            () => { Unblocked = true; Blocked = false; },
            (title, _, _, _) => { Asked.Add(title); return Task.FromResult(Answers.Count == 0 || Answers.Dequeue()); },
            (t, m) => Toasts.Add(t + ": " + m),
            _ => { ResumeCalls++; return ResumeOk; }));
    }

    [Fact]
    public void Alvo_inicial_vem_da_placa_e_so_uma_vez()
    {
        var f = new Fake { Gpus = [new GpuInfo { Vendor = "AMD", Name = "RX 9070 XT" }] };
        var vm = f.Vm();
        vm.DetectVendor();
        Assert.True(vm.IsAmd);
        vm.SelectVendorCommand.Execute(VideoVendor.Realtek);
        vm.DetectVendor();
        Assert.True(vm.IsRealtek);
        Assert.False(vm.IsAmd);
    }

    [Fact]
    public async Task Lista_pacotes_do_alvo()
    {
        var f = new Fake();
        var vm = f.Vm();
        await vm.ScanCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.Packages.Count);
        Assert.Equal("2 pacote(s) encontrado(s) para NVIDIA.", vm.Status);
        Assert.False(vm.Scanning);
    }

    [Fact]
    public async Task Opcoes_da_tela_vao_para_a_limpeza()
    {
        var f = new Fake();
        var vm = f.Vm();
        vm.Backup = true;
        vm.ShaderCache = false;
        vm.RestorePoint = false;
        vm.SelectVendorCommand.Execute(VideoVendor.Intel);
        await vm.CleanNowCommand.ExecuteAsync(null);
        var (v, o) = f.Ran!.Value;
        Assert.Equal(VideoVendor.Intel, v);
        Assert.True(o.Backup);
        Assert.False(o.ShaderCache);
        Assert.False(o.RestorePoint);
        Assert.True(o.Leftovers);
        Assert.Equal(DduFinish.None, o.Finish);
        Assert.StartsWith("Limpeza concluída para Intel", vm.Status);
    }

    [Fact]
    public async Task Cancelar_nao_limpa()
    {
        var f = new Fake();
        f.Answers.Enqueue(false);
        var vm = f.Vm();
        await vm.CleanNowCommand.ExecuteAsync(null);
        Assert.Null(f.Ran);
        f.Answers.Enqueue(false);
        await vm.CleanInSafeModeCommand.ExecuteAsync(null);
        Assert.Null(f.Scheduled);
    }

    [Fact]
    public async Task BitLocker_recusado_ou_que_falha_nao_agenda_o_modo_de_seguranca()
    {
        var f = new Fake { Ready = new(true, "C:", null) };
        var vm = f.Vm();
        f.Answers.Enqueue(false);
        await vm.CleanInSafeModeCommand.ExecuteAsync(null);
        Assert.Null(f.Scheduled);

        f.SuspendOk = false;
        await vm.CleanInSafeModeCommand.ExecuteAsync(null);
        Assert.Null(f.Scheduled);
        Assert.Contains("DDU: Não foi possível suspender o BitLocker automaticamente.", f.Toasts);

        f.SuspendOk = true;
        await vm.CleanInSafeModeCommand.ExecuteAsync(null);
        Assert.Equal(DduFinish.Restart, f.Scheduled!.Value.O.Finish);
        Assert.Equal(new[]
        {
            "BitLocker detectado",
            "BitLocker detectado",
            "Limpar o driver NVIDIA no Modo de Segurança?",
            "BitLocker detectado",
            "Limpar o driver NVIDIA no Modo de Segurança?",
        }, f.Asked);
        Assert.Contains("agendada para o Modo de Segurança", vm.Status);
    }

    [Fact]
    public async Task Aviso_antes_do_modo_de_seguranca_pode_cancelar()
    {
        var f = new Fake { Ready = new(false, null, "Sem senha local") };
        f.Answers.Enqueue(false);
        var vm = f.Vm();
        await vm.CleanInSafeModeCommand.ExecuteAsync(null);
        Assert.Null(f.Scheduled);
        Assert.Equal(new[] { "Aviso antes do Modo de Segurança" }, f.Asked);
    }

    [Fact]
    public void Desbloquear_windows_update_some_com_o_botao()
    {
        var f = new Fake();
        var vm = f.Vm();
        Assert.True(vm.WuBlocked);
        vm.UnblockWindowsUpdateCommand.Execute(null);
        Assert.True(f.Unblocked);
        Assert.False(vm.WuBlocked);
    }

    [Fact]
    public async Task L061_accept_bitlocker_then_cancel_final_confirm_never_suspends_bitlocker()
    {
        var f = new Fake { Ready = new(true, "C:", null) };
        f.Answers.Enqueue(true);  // aceita BitLocker
        f.Answers.Enqueue(false); // cancela na última confirmação
        var vm = f.Vm();

        await vm.CleanInSafeModeCommand.ExecuteAsync(null);

        Assert.Equal(0, f.SuspendCalls);
        Assert.Null(f.Scheduled);
        Assert.Equal(new[] { "BitLocker detectado", "Limpar o driver NVIDIA no Modo de Segurança?" }, f.Asked);
    }

    [Fact]
    public async Task L061_schedule_failure_after_bitlocker_suspend_triggers_compensation_or_pending_notice()
    {
        // Caso 1: falha no agendamento após suspender BitLocker -> compensação confirmada.
        var f1 = new Fake { Ready = new(true, "C:", null), ScheduleError = "bcdedit recusou", ResumeOk = true };
        var vm1 = f1.Vm();
        await vm1.CleanInSafeModeCommand.ExecuteAsync(null);
        Assert.Equal(1, f1.SuspendCalls);
        Assert.Equal(1, f1.ResumeCalls);
        Assert.Null(f1.Scheduled);
        Assert.Contains("bcdedit recusou", vm1.Status);
        Assert.Contains("BitLocker foi reativada", vm1.Status);
        Assert.Contains(f1.Toasts, t => t.Contains("BitLocker foi reativada"));

        // Caso 2: compensação falha -> pendência explícita informada.
        var f2 = new Fake { Ready = new(true, "C:", null), ScheduleError = "bcdedit recusou", ResumeOk = false };
        var vm2 = f2.Vm();
        await vm2.CleanInSafeModeCommand.ExecuteAsync(null);
        Assert.Equal(1, f2.SuspendCalls);
        Assert.Equal(1, f2.ResumeCalls);
        Assert.Contains("ficou suspenso e precisa ser reativado", vm2.Status);
        Assert.Contains(f2.Toasts, t => t.Contains("ficou suspenso e precisa ser reativado"));
    }

    [Fact]
    public async Task L061_warning_accept_then_final_cancel_causes_zero_changes()
    {
        var f = new Fake { Ready = new(false, null, "Sem senha local") };
        f.Answers.Enqueue(true);  // aceita aviso
        f.Answers.Enqueue(false); // cancela na última confirmação
        var vm = f.Vm();
        await vm.CleanInSafeModeCommand.ExecuteAsync(null);
        Assert.Equal(0, f.SuspendCalls);
        Assert.Null(f.Scheduled);
        Assert.Equal(new[] { "Aviso antes do Modo de Segurança", "Limpar o driver NVIDIA no Modo de Segurança?" }, f.Asked);
    }

    [Theory]
    [InlineData(null, "ainda está rodando")]
    [InlineData(0, "Nada de")]
    [InlineData(250, "250+ item")]
    [InlineData(999, "código 999")]
    public void Texto_do_resultado(int? code, string expected)
    {
        Assert.Contains(expected, DduViewModel.ResultText(VideoVendor.Amd, code));
    }
}
