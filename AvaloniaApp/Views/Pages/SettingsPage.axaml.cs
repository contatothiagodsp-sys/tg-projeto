using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ThgOptimization.Infrastructure;
using ThgOptimization.Services;

namespace ThgOptimization.Views.Pages;

public partial class SettingsPage : UserControl, ILazyPage
{
    private readonly AppSessionContext? _ctx;
    private bool _loading;

    public SettingsPage() => InitializeComponent();

    public SettingsPage(AppSessionContext ctx)
    {
        _ctx = ctx;
        InitializeComponent();
        OnActivated();
    }

    public void OnActivated()
    {
        if (_ctx == null) return;
        _loading = true;
        ChkCloseToTray.IsChecked = _ctx.Settings.CloseToTray;
        ChkAutoUpdate.IsChecked = _ctx.Settings.AutoCheckUpdates;
        _loading = false;

        TxtVersion.Text = $"Versão instalada: {AppUpdater.Current} (Avalonia 11 + Skia)";
        RefreshDiagnostics();
        RefreshLog();
    }

    public void OnTick() => RefreshDiagnostics();

    private void Theme_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        string mode = sender == BtnThemeDark ? ThemeManager.Dark
                    : sender == BtnThemeObsidian ? ThemeManager.Obsidian
                    : sender == BtnThemeLight ? ThemeManager.Light
                    : ThemeManager.System;
        ThemeManager.SetMode(mode);
        _ctx.Settings.ThemeMode = mode;
        _ctx.Settings.Save();
    }

    private void Behavior_Changed(object? sender, RoutedEventArgs e)
    {
        if (_loading || _ctx == null) return;
        _ctx.Settings.CloseToTray = ChkCloseToTray.IsChecked == true;
        _ctx.Settings.AutoCheckUpdates = ChkAutoUpdate.IsChecked == true;
        _ctx.Settings.Save();
    }

    private async void BtnCheckUpdate_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx != null) await _ctx.CheckUpdateManualAsync();
    }

    private void RefreshDiagnostics()
    {
        try
        {
            var vh = CryptoVault.InspectHealth(AppSettings.Folder);
            TxtVault.Text = $"Cofre: {vh.CipherSuite} · Chave mestra: {(vh.MasterKeyPresent ? "ativa" : "pendente")} · Cifrados: {vh.EncryptedFiles} · Texto claro: {vh.PlaintextFiles}";
        }
        catch (UnauthorizedAccessException)
        {
            TxtVault.Text = "Cofre: AES-256-GCM + HKDF-SHA256 + DPAPI · Pasta protegida requer elevação";
        }
        TxtMem.Text = "Memória UI: " + MemorySnapshot.Read().Summary;
    }

    private void BtnTrimHeap_Click(object? sender, RoutedEventArgs e)
    {
        long before = MemorySnapshot.Read().GcHeapMb;
        MemoryRelease.Trim();
        long after = MemorySnapshot.Read().GcHeapMb;
        RefreshDiagnostics();
        _ctx?.Toast("Memória", $"Heap compactado: {before} MB → {after} MB.");
    }

    private async void BtnPingAgent_Click(object? sender, RoutedEventArgs e)
    {
        var st = await AgentClient.GetStatusAsync();
        TxtAgent.Text = st is { Ok: true, Status: { } p }
            ? $"ThgAgent PID {p.Pid} · v{p.Version} · {p.PrivateMb} MB privados · Uptime {p.UptimeSeconds} s"
            : "Agente offline ou em modo portátil sem ThgAgent.exe.";
    }

    private void BtnRefreshLog_Click(object? sender, RoutedEventArgs e) => RefreshLog();

    private void RefreshLog()
    {
        try
        {
            if (File.Exists(AppLog.PathOnDisk))
                TxtLog.Text = string.Join(Environment.NewLine, File.ReadLines(AppLog.PathOnDisk).TakeLast(20));
            else
                TxtLog.Text = "Sem registro gravado ainda.";
        }
        catch { TxtLog.Text = "Não foi possível ler o registro."; }
    }
}
