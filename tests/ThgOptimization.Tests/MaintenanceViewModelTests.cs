using ThgOptimization.ViewModels;
using Xunit;

namespace ThgOptimization.Tests;

/// <summary>Limpeza, Inicialização e Apps do Otimizar sem tocar no Windows.</summary>
public class MaintenanceViewModelTests
{
    private sealed class Fake
    {
        public readonly List<string> Toasts = new();
        public readonly List<string> Cleaned = new();
        public readonly Dictionary<string, bool> Startup = new() { ["Discord"] = true, ["Steam"] = false };
        public bool InstallOk = true;
        public Exception? InstallThrows;
        public Exception? StartupThrows;

        public MaintenanceViewModel Vm() => new(new MaintenanceServices(
            () => [new CleanTarget { Id = "tmp", Title = "Temporários", Detail = "pasta temp" }],
            _ => 3L << 20,
            t => { Cleaned.Add(t.Id); return 2L << 20; },
            () => StartupThrows is { } e ? throw e : Startup.Select(kv => new StartupEntry { Name = kv.Key, Command = kv.Key + ".exe", Source = "Registro", Enabled = kv.Value }).ToList(),
            (e, on) => Startup[e.Name] = on,
            () => [new InstallableApp { Name = "7-Zip", Description = "zip", Installed = true }, new InstallableApp { Name = "VLC", Description = "vídeo" }],
            (_, _) => InstallThrows is { } e ? throw e : Task.FromResult((InstallOk, InstallOk ? "ok" : "erro do winget")),
            () => [new DriverRow { Device = "GPU", Vendor = "AMD", Class = "Display", Version = "1.0", Date = "2026", Signed = true }],
            (t, m) => Toasts.Add(t + ": " + m)));
    }

    [Fact]
    public async Task Limpeza_mede_e_limpa_cada_alvo()
    {
        var f = new Fake();
        var vm = f.Vm();
        await vm.MeasureCleanCommand.ExecuteAsync(null);
        var card = Assert.Single(vm.Clean);
        Assert.Equal("3 MB", card.Badge);
        Assert.True(card.HasButton);
        await card.ActCommand.ExecuteAsync(null);
        Assert.Equal(new[] { "tmp" }, f.Cleaned);
        Assert.Equal("Limpo", card.ActionText);
        Assert.False(card.Enabled);
        Assert.Contains("Limpeza: Temporários: 2 MB liberados.", f.Toasts);
    }

    [Fact]
    public async Task Inicializacao_liga_desliga_e_rele()
    {
        var f = new Fake();
        var vm = f.Vm();
        await vm.LoadStartup();
        Assert.Equal(2, vm.Startup.Count);
        var steam = vm.Startup.Single(c => c.Title == "Steam");
        Assert.True(steam.IsToggle);
        Assert.False(steam.HasButton);
        Assert.False(steam.On);
        steam.On = true;
        await Task.Delay(50); // a troca roda em segundo plano e relê a lista
        for (int i = 0; i < 50 && !vm.Startup.Single(c => c.Title == "Steam").On; i++) await Task.Delay(20);
        Assert.True(f.Startup["Steam"]);
        Assert.True(vm.Startup.Single(c => c.Title == "Steam").On);
    }

    [Fact]
    public async Task Falha_ao_listar_aparece_em_vez_de_derrubar_o_app()
    {
        var f = new Fake { StartupThrows = new UnauthorizedAccessException("negado") };
        var vm = f.Vm();
        await vm.LoadStartup();
        Assert.Empty(vm.Startup);
        Assert.Contains(f.Toasts, t => t.StartsWith("Inicialização: "));
    }

    [Fact]
    public async Task Apps_instalados_tem_etiqueta_e_os_outros_instalam()
    {
        var f = new Fake { InstallOk = false };
        var vm = f.Vm();
        await vm.LoadAppsCommand.ExecuteAsync(null);
        var zip = vm.Apps.Single(c => c.Title == "7-Zip");
        Assert.Equal("Instalado", zip.Badge);
        Assert.False(zip.HasButton);
        var vlc = vm.Apps.Single(c => c.Title == "VLC");
        await vlc.ActCommand.ExecuteAsync(null);
        Assert.Equal("Falhou", vlc.ActionText);
        Assert.True(vlc.Enabled);
        Assert.Contains("Instalar App: erro do winget", f.Toasts);

        f.InstallThrows = new InvalidOperationException("winget ausente");
        await vlc.ActCommand.ExecuteAsync(null);
        Assert.Equal("Falhou", vlc.ActionText);
        Assert.True(vlc.Enabled);
    }

    [Fact]
    public async Task Drivers_substituem_a_lista_de_apps()
    {
        var f = new Fake();
        var vm = f.Vm();
        await vm.LoadAppsCommand.ExecuteAsync(null);
        await vm.LoadDriversCommand.ExecuteAsync(null);
        var d = Assert.Single(vm.Apps);
        Assert.Equal("GPU (AMD)", d.Title);
        Assert.Equal("assinado", d.Badge);
        Assert.False(d.HasButton);
    }
}
