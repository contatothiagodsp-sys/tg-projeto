using ThgOptimization.Core.Performance;
using ThgOptimization.Services;
using ThgOptimization.ViewModels;

namespace ThgOptimization.Tests;

public sealed class HotplugPciCacheTests
{
    private const string GpuA = @"PCI\VEN_10DE&DEV_2684\0000";
    private const string NicB = @"PCI\VEN_8086&DEV_15F3\0000";
    private const string GpuBackupKey = @"gpumsi.SYSTEM\CurrentControlSet\Enum\PCI\VEN_10DE&DEV_2684\0000\Device Parameters\Interrupt Management\MessageSignaledInterruptProperties";

    private static AppSessionContext CreateContext(
        AppSettings settings,
        SensorMonitor monitor,
        FrameMonitor frames,
        Func<IReadOnlyList<Tweak>, Task<List<Tweak>>>? resolver = null) => new()
    {
        Settings = settings,
        Monitor = monitor,
        Frames = frames,
        TweakAvailabilityResolver = resolver,
        ConfirmAsync = (_, _, _, _) => Task.FromResult(true),
        InfoAsync = (_, _) => Task.CompletedTask,
        Toast = (_, _) => { },
        NavigateTo = _ => { },
        RefreshDashboard = () => { },
        CheckUpdateManualAsync = () => Task.CompletedTask,
        ToggleOverlay = () => { },
        ToggleBoostAsync = () => Task.CompletedTask,
    };

    private static async Task CompleteWithinAsync(Task task, string message)
    {
        var finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.True(finished == task, message);
        await task;
    }

    private static List<Tweak> WithDeferred(IReadOnlyList<Tweak> descriptors, params string[] deferredIds) =>
        descriptors.Where(t => !t.DeferredAvailability || deferredIds.Contains(t.Id, StringComparer.Ordinal)).ToList();

    [Fact]
    public async Task L024_consulta_antiga_terminando_por_ultimo_nao_sobrescreve_geracao_nova()
    {
        using var monitor = new SensorMonitor(enableStorage: false, enableMotherboard: false);
        using var frames = new FrameMonitor();
        var settings = new AppSettings();
        settings.TweakBackup[GpuBackupKey] = "0";

        var slowA = new TaskCompletionSource<List<Tweak>>(TaskCreationOptions.RunContinuationsAsynchronously);
        IReadOnlyList<Tweak>? captured = null;
        int calls = 0, changes = 0;
        var resolver = (Func<IReadOnlyList<Tweak>, Task<List<Tweak>>>)(descriptors =>
        {
            int n = Interlocked.Increment(ref calls);
            if (n == 1) return Task.FromResult(WithDeferred(descriptors, "gpumsi"));
            if (n == 2)
            {
                captured = descriptors;
                return slowA.Task;
            }
            return Task.FromResult(WithDeferred(descriptors, "iomsi"));
        });

        var ctx = CreateContext(settings, monitor, frames, resolver);
        await CompleteWithinAsync(ctx.EnsureTweaksReadyAsync(), "O catálogo inicial deveria ficar pronto.");
        Assert.Contains(ctx.Tweaks, t => t.Id == "gpumsi");
        Assert.DoesNotContain(ctx.Tweaks, t => t.Id == "iomsi");

        ctx.TweaksChanged += () => Interlocked.Increment(ref changes);

        // Remove A: consulta antiga fica pendente.
        var removeTask = ctx.RefreshTweaksOnDevicesChangedAsync();
        Assert.NotNull(captured);

        // Adiciona B em seguida: a geração mais nova publica B.
        await CompleteWithinAsync(ctx.RefreshTweaksOnDevicesChangedAsync(), "A segunda consulta deveria publicar B.");
        Assert.DoesNotContain(ctx.Tweaks, t => t.Id == "gpumsi");
        Assert.Contains(ctx.Tweaks, t => t.Id == "iomsi");
        Assert.Equal(1, changes);

        // A consulta antiga de A termina por último e não pode sobrescrever B.
        slowA.SetResult(WithDeferred(captured!, "gpumsi"));
        await CompleteWithinAsync(removeTask, "A consulta antiga deveria terminar sendo descartada.");

        Assert.DoesNotContain(ctx.Tweaks, t => t.Id == "gpumsi");
        Assert.Contains(ctx.Tweaks, t => t.Id == "iomsi");
        Assert.Equal(1, changes);
        Assert.Equal("0", settings.TweakBackup[GpuBackupKey]);
    }

    [Fact]
    public async Task A023_republicacao_troca_referencia_e_lista_capturada_nao_muda()
    {
        using var monitor = new SensorMonitor(enableStorage: false, enableMotherboard: false);
        using var frames = new FrameMonitor();
        var settings = new AppSettings();
        int calls = 0;
        var resolver = (Func<IReadOnlyList<Tweak>, Task<List<Tweak>>>)(descriptors =>
            Task.FromResult(WithDeferred(descriptors, Interlocked.Increment(ref calls) == 1 ? "gpumsi" : "iomsi")));

        var ctx = CreateContext(settings, monitor, frames, resolver);
        await CompleteWithinAsync(ctx.EnsureTweaksReadyAsync(), "O catálogo inicial deveria ficar pronto.");

        var captured = ctx.Tweaks;
        var capturedIds = captured.Select(t => t.Id).ToArray();
        Assert.Contains("gpumsi", capturedIds);

        await CompleteWithinAsync(ctx.RefreshTweaksOnDevicesChangedAsync(), "A republicação deveria publicar a lista nova.");

        Assert.NotSame(captured, ctx.Tweaks);
        Assert.Equal(capturedIds, captured.Select(t => t.Id).ToArray());
        Assert.DoesNotContain("iomsi", captured.Select(t => t.Id));
        Assert.Contains("iomsi", ctx.Tweaks.Select(t => t.Id));
    }

    [Fact]
    public async Task A023_enumera_lista_capturada_durante_republicacoes_sem_excecao()
    {
        using var monitor = new SensorMonitor(enableStorage: false, enableMotherboard: false);
        using var frames = new FrameMonitor();
        var settings = new AppSettings();
        int calls = 0;
        var resolver = (Func<IReadOnlyList<Tweak>, Task<List<Tweak>>>)(descriptors =>
            Task.FromResult(WithDeferred(descriptors, Interlocked.Increment(ref calls) % 2 == 0 ? "gpumsi" : "iomsi")));

        var ctx = CreateContext(settings, monitor, frames, resolver);
        await CompleteWithinAsync(ctx.EnsureTweaksReadyAsync(), "O catálogo inicial deveria ficar pronto.");

        var captured = ctx.Tweaks;
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var enumerating = Task.Run(() =>
        {
            start.Task.GetAwaiter().GetResult();
            for (int i = 0; i < 1000; i++)
            {
                int count = 0;
                foreach (var tweak in captured)
                {
                    _ = tweak.Id;
                    count++;
                }
                Assert.True(count > 0);
            }
        });

        start.SetResult();
        for (int i = 0; i < 50; i++)
            await CompleteWithinAsync(ctx.RefreshTweaksOnDevicesChangedAsync(), "Cada republicação deveria terminar.");
        await enumerating;
    }

    [Fact]
    public async Task L024_ui_reconstroi_linhas_quando_catalogo_muda()
    {
        Tweak Make(string id) => new()
        {
            Id = id, Title = "T " + id, Description = "desc " + id,
            Read = () => false,
        };

        var current = new List<Tweak> { Make("gpumsi") };
        var vm = new TweaksViewModel(new TweaksServices(
            () => current,
            new AppSettings(),
            () => { },
            (_, _, _, _) => Task.FromResult(true),
            (_, _) => { },
            () => TweakEligibilityContext.Create("AMD Ryzen 5 5600", isLaptop: false, isHybridCpu: false, isDualCcdX3d: false),
            null,
            () => true))
        {
            Filter = "all"
        };
        await vm.RefreshAsync();
        Assert.Contains(vm.Visible, r => r.Tweak.Id == "gpumsi");

        current.Clear();
        current.Add(Make("iomsi"));
        vm.ReloadCatalog();
        await vm.RefreshAsync();

        Assert.DoesNotContain(vm.Visible, r => r.Tweak.Id == "gpumsi");
        Assert.Contains(vm.Visible, r => r.Tweak.Id == "iomsi");
    }

    [Fact]
    public async Task L024_hotplug_invalida_cache_pci_e_lista_so_dispositivo_novo_conservando_backup()
    {
        var previous = WindowsTweaks.PciWmiQuery;
        var aPresent = true;
        var bPresent = false;
        int videoCalls = 0, netCalls = 0;
        WindowsTweaks.PciWmiQuery = (_, wql, _) =>
        {
            if (wql.Contains("Win32_VideoController", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref videoCalls);
                return aPresent ? new List<string> { GpuA } : new List<string>();
            }
            if (wql.Contains("Win32_NetworkAdapter", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref netCalls);
                return bPresent ? new List<string> { NicB } : new List<string>();
            }
            return new List<string>();
        };

        using var monitor = new SensorMonitor(enableStorage: false, enableMotherboard: false);
        using var frames = new FrameMonitor();
        var settings = new AppSettings();
        try
        {
            WindowsTweaks.InvalidateDeviceCache();

            // Inventário inicial: placa A presente. O cache PCI fica preenchido com A.
            Assert.Contains(WindowsTweaks.All(), t => t.Id == "gpumsi");
            Assert.DoesNotContain(WindowsTweaks.All(), t => t.Id == "iomsi");
            int videoBefore = videoCalls;
            int netBefore = netCalls;

            var ctx = CreateContext(settings, monitor, frames);
            await CompleteWithinAsync(ctx.EnsureTweaksReadyAsync(), "O catálogo inicial deveria ficar pronto.");
            Assert.Contains(ctx.Tweaks, t => t.Id == "gpumsi");
            Assert.DoesNotContain(ctx.Tweaks, t => t.Id == "iomsi");

            settings.TweakBackup[GpuBackupKey] = "0";

            // Remove A e adiciona B; o evento de hotplug deve invalidar o cache e reconsultar em segundo plano.
            aPresent = false;
            bPresent = true;
            var changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ctx.TweaksChanged += () => changed.TrySetResult();
            ctx.NotifyDevicesChanged();

            await CompleteWithinAsync(changed.Task, "O hotplug deveria publicar o catálogo reconsultado.");

            Assert.DoesNotContain(ctx.Tweaks, t => t.Id == "gpumsi");
            Assert.Contains(ctx.Tweaks, t => t.Id == "iomsi");
            Assert.Equal("0", settings.TweakBackup[GpuBackupKey]);
            Assert.True(videoCalls > videoBefore, "O hotplug deveria descartar o cache PCI da consulta de vídeo.");
            Assert.True(netCalls > netBefore, "O hotplug deveria reconsultar o WMI de rede.");
        }
        finally
        {
            WindowsTweaks.PciWmiQuery = previous;
            WindowsTweaks.InvalidateDeviceCache();
        }
    }
}
