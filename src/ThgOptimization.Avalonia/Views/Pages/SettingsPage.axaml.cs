using System.IO;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using ThgOptimization.Core.Diagnostics;
using ThgOptimization.Infrastructure;
using ThgOptimization.Services;
using ThgOptimization.ViewModels;

namespace ThgOptimization.Views.Pages;

/// <summary>Página Configurações: seletor de arquivos e captura de atalho ficam aqui; o restante mora no ViewModel.</summary>
public partial class SettingsPage : UserControl, ILazyPage
{
    private readonly AppSessionContext? _ctx;
    internal SettingsViewModel? Settings { get; }

    public SettingsPage() => InitializeComponent();

    public SettingsPage(AppSessionContext ctx)
    {
        _ctx = ctx;
        InitializeComponent();
        Settings = new SettingsViewModel(SettingsFor(ctx, SaveBackupFileAsync, OpenBackupFileAsync), null,
            new SelfTestViewModel(SelfTestFor(ctx)));
        Settings.CaptureRequested += BeginCapture;
        PanelSelfTest.DataContext = Settings.SelfTest;
        DataContext = Settings;
        OnActivated();
    }

    internal static SelfTestUiServices SelfTestFor(AppSessionContext ctx) => new(
        RunRead: () => SelfTest.RunRead(new WindowsSelfTestProvider(ctx.Settings)),
        RunRoundTrip: () => SelfTest.RunRoundTrip(new WindowsSelfTestProvider(ctx.Settings), confirmed: true),
        ReportFolder: () => AppSettings.Folder,
        OpenFolder: folder =>
        {
            try
            {
                Directory.CreateDirectory(folder);
                UnelevatedResult result = Unelevated.OpenInShell(folder);
                try { result.Process?.Dispose(); } catch (Exception ex) { AppLog.Debug("autoteste", ex); }
                return result.Started ? null : result.Error ?? "Não foi possível abrir a pasta do app.";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return "Não foi possível abrir a pasta do app.";
            }
        },
        Confirm: ctx.ConfirmAsync);

    internal static SettingsServices SettingsFor(
        AppSessionContext ctx,
        Func<string, Task<string?>> saveBackup,
        Func<Task<string?>> openBackup) => new(
        ReadOptions: () => ctx.Settings.Read(x => new SettingsOptions(x.CloseToTray, x.AutoCheckUpdates, x.BetaUpdates, x.AlertsEnabled)),
        SaveOptions: o =>
        {
            bool betaChanged = ctx.Settings.Read(x => x.BetaUpdates) != o.BetaUpdates;
            ctx.Settings.Mutate(() =>
            {
                ctx.Settings.CloseToTray = o.CloseToTray;
                ctx.Settings.AutoCheckUpdates = o.AutoCheckUpdates;
                ctx.Settings.BetaUpdates = o.BetaUpdates;
                ctx.Settings.AlertsEnabled = o.AlertsEnabled;
            });
            ctx.Settings.Save();
            if (betaChanged) ctx.UpdateChannelChanged();
        },
        ReadThemeMode: () => ThemeManager.Mode,
        ApplyAndSaveTheme: mode =>
        {
            ThemeManager.SetMode(mode);
            ctx.Settings.Mutate(() => ctx.Settings.ThemeMode = mode);
            ctx.Settings.Save();
        },
        CheckUpdate: ctx.CheckUpdateManualAsync,
        ExportJson: () => SettingsBackup.Export(ctx.Settings),
        SaveBackupFile: saveBackup,
        OpenBackupFile: openBackup,
        Confirm: ctx.ConfirmAsync,
        ImportJson: json =>
        {
            var result = SettingsBackup.Import(ctx.Settings, json);
            if (result.Error == null)
            {
                ctx.Settings.Save();
                ThemeManager.SetMode(ctx.Settings.ThemeMode);
            }
            return result;
        },
        InspectVault: () => CryptoVault.InspectHealth(AppSettings.Folder),
        ReadMemory: MemorySnapshot.Read,
        TrimMemory: MemoryRelease.Trim,
        Toast: ctx.Toast,
        GetAgentStatus: () => AgentClient.GetStatusAsync(),
        StartAgent: () => AgentIpc.EnsureAgentRunningAsync(),
        ReadLog: () => File.Exists(AppLog.PathOnDisk)
            ? string.Join(Environment.NewLine, File.ReadLines(AppLog.PathOnDisk).TakeLast(20))
            : "Sem registro gravado ainda.",
        GetHotkey: a => GlobalHotkeys.Get(ctx.Settings, a),
        HotkeyActive: ctx.HotkeyActive,
        ResetHotkey: ctx.ResetHotkey,
        DisableHotkey: ctx.DisableHotkey,
        TryRebindHotkey: ctx.TryRebindHotkey,
        ReadStartWithWindows: () => StartWithWindows.IsEnabled(ctx.StartWithWindowsBackend),
        SetStartWithWindows: enabled =>
        {
            var result = StartWithWindows.SetEnabled(ctx.StartWithWindowsBackend, enabled, ctx.AppExePath);
            ctx.StartWithWindowsChanged?.Invoke(result.Enabled);
            return result;
        },
        ReadAgentWithWindows: () => AgentWithWindows.IsEnabled(ctx.AgentWithWindowsBackend),
        SetAgentWithWindows: enabled => AgentWithWindows.SetEnabled(ctx.AgentWithWindowsBackend, enabled));

    public void OnActivated() => Settings?.LoadAll(includeHotkeys: _capturing == null);

    public void OnTick() => Settings?.Tick(DateTime.UtcNow);

    internal static string AgentStatusText(AgentStatusPayload? p) => SettingsViewModel.AgentStatusText(p);

    private static readonly FilePickerFileType BackupType = new("Backup do tHg") { Patterns = new[] { "*.json" } };

    private async Task<string?> SaveBackupFileAsync(string json)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp) return null;
        var file = await sp.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Exportar configurações do tHg",
            SuggestedFileName = $"thg-configuracoes-{DateTime.Now:yyyy-MM-dd}.json",
            DefaultExtension = "json",
            FileTypeChoices = new[] { BackupType },
        });
        if (file == null) return null;
        await using var stream = await file.OpenWriteAsync();
        await using var w = new StreamWriter(stream);
        await w.WriteAsync(json);
        return file.Name;
    }

    private async Task<string?> OpenBackupFileAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } sp) return null;
        var files = await sp.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Importar configurações do tHg",
            AllowMultiple = false,
            FileTypeFilter = new[] { BackupType },
        });
        if (files.Count == 0) return null;
        await using var stream = await files[0].OpenReadAsync();
        using var r = new StreamReader(stream);
        return await r.ReadToEndAsync();
    }
}
