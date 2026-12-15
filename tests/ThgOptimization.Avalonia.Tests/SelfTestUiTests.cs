using System.IO;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using ThgOptimization.Core.Diagnostics;
using ThgOptimization.Infrastructure;
using ThgOptimization.Services;
using ThgOptimization.ViewModels;
using ThgOptimization.Views.Pages;
using Xunit;

namespace ThgOptimization.Avalonia.Tests;

public sealed class SelfTestUiTests
{
    private static AppSessionContext Context(AppSettings settings, SensorMonitor monitor, FrameMonitor frames) => new()
    {
        Settings = settings,
        Monitor = monitor,
        Frames = frames,
        StartWithWindowsBackend = new FakeStartWithWindowsBackend(),
        AppExePath = @"C:\Program Files\tHg Optimization\tHgOptimization.exe",
        ConfirmAsync = (_, _, _, _) => Task.FromResult(true),
        InfoAsync = (_, _) => Task.CompletedTask,
        Toast = (_, _) => { },
        NavigateTo = _ => { },
        RefreshDashboard = () => { },
        CheckUpdateManualAsync = () => Task.CompletedTask,
        ToggleOverlay = () => { },
        ToggleBoostAsync = () => Task.CompletedTask,
    };

    private static SelfTestReport Report(string mode, params SelfTestCheck[] checks) => new(
        mode,
        "3.2.1",
        new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero),
        1800,
        checks);

    [AvaloniaFact]
    public async Task Settings_self_test_card_binds_progress_summary_rows_and_open_folder()
    {
        using var monitor = new SensorMonitor();
        using var frames = new FrameMonitor();
        var ctx = Context(new AppSettings(), monitor, frames);
        string folder = Path.Combine(Path.GetTempPath(), "thg-autoteste-ui-" + Guid.NewGuid().ToString("N"));
        var readReport = Report(SelfTest.ReadMode,
            new SelfTestCheck("sensores.cpu", "Sensores", "Sensores da CPU", SelfTestStatus.Ok, 20, "CPU: 1 sensor respondeu."),
            new SelfTestCheck("sensores.gpu", "Sensores", "Sensores da GPU", SelfTestStatus.Unavailable, 5, "GPU ausente."));
        var roundTripReport = Report(SelfTest.RoundTripMode,
            new SelfTestCheck("ida_volta.power", "Ida e volta", "Plano de energia", SelfTestStatus.Ok, 30, "Igual ao original."));
        var opened = new List<string>();
        var confirms = new List<string>();
        var selfTest = new SelfTestViewModel(new SelfTestUiServices(
            RunRead: () => readReport,
            RunRoundTrip: () => roundTripReport,
            ReportFolder: () => folder,
            OpenFolder: path => { opened.Add(path); return null; },
            Confirm: (title, _, _, _) => { confirms.Add(title); return Task.FromResult(true); }));

        var page = new SettingsPage(ctx);
        Assert.NotNull(page.Settings?.SelfTest);
        var panel = page.FindControl<StackPanel>("PanelSelfTest")!;
        panel.DataContext = selfTest;

        var win = new Window { Width = 1280, Height = 820, Content = page };
        win.Show();
        try
        {
            win.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var btnRead = page.FindControl<Button>("BtnSelfTestRead")!;
            Assert.Equal("Rodar autoteste (leitura)", btnRead.Content);
            Assert.Same(selfTest.RunReadCommand, btnRead.Command);
            Assert.True(btnRead.IsEnabled);
            Assert.Equal("Nenhum autoteste executado ainda.", page.FindControl<TextBlock>("TxtSelfTestSummary")!.Text);
            Assert.Equal("O modo leitura não altera nada no PC. Escolha uma opção para começar.",
                page.FindControl<TextBlock>("TxtSelfTestProgress")!.Text);
            Assert.False(page.FindControl<ProgressBar>("SelfTestProgress")!.IsVisible);

            await selfTest.RunReadCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            win.UpdateLayout();

            Assert.Equal("Autoteste concluído.", page.FindControl<TextBlock>("TxtSelfTestProgress")!.Text);
            Assert.Equal("Resultado: sem falhas.", page.FindControl<TextBlock>("TxtSelfTestResult")!.Text);
            Assert.Contains("modo leitura: 2 verificações", page.FindControl<TextBlock>("TxtSelfTestSummary")!.Text);
            Assert.Contains("1 indisponível", page.FindControl<TextBlock>("TxtSelfTestSummary")!.Text);
            Assert.Contains("autoteste.json", page.FindControl<TextBlock>("TxtSelfTestSaved")!.Text);
            Assert.Equal(2, page.FindControl<ItemsControl>("SelfTestRows")!.ItemsSource!.Cast<object>().Count());
            Assert.True(File.Exists(Path.Combine(folder, SelfTestReport.FileName)));
            Assert.True(File.Exists(Path.Combine(folder, SelfTestReport.TextFileName)));

            var btnOpen = page.FindControl<Button>("BtnSelfTestOpenFolder")!;
            Assert.Equal("Abrir pasta", btnOpen.Content);
            Assert.Same(selfTest.OpenFolderCommand, btnOpen.Command);
            btnOpen.Command!.Execute(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(new[] { folder }, opened);

            var btnRound = page.FindControl<Button>("BtnSelfTestRoundTrip")!;
            Assert.Equal("Ida e volta…", btnRound.Content);
            Assert.Same(selfTest.RunRoundTripCommand, btnRound.Command);
            await selfTest.RunRoundTripCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Single(confirms);
            Assert.Contains("ida e volta", confirms[0], StringComparison.OrdinalIgnoreCase);
            Assert.Contains("modo ida e volta: 1 verificações", page.FindControl<TextBlock>("TxtSelfTestSummary")!.Text);
            Assert.Single(page.FindControl<ItemsControl>("SelfTestRows")!.ItemsSource!.Cast<object>());
        }
        finally
        {
            win.Close();
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (Exception ex) { AppLog.Debug("autoteste-ui-teste", ex); }
        }
    }
}
