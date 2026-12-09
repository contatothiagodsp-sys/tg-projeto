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

        TxtVersion.Text = $"Versão instalada: {AppUpdater.Current}";
        HighlightThemeButton(ThemeManager.Mode);
        RefreshDiagnostics();
        RefreshLog();
    }

    // O cofre é lido do disco: a cada 10 s basta (antes era a cada segundo, na thread da janela).
    private DateTime _lastDiagnostics;
    private bool _diagnosticsRunning;

    public void OnTick()
    {
        if (DateTime.UtcNow - _lastDiagnostics >= TimeSpan.FromSeconds(10)) RefreshDiagnostics();
    }

    private void HighlightThemeButton(string mode)
    {
        foreach (var (btn, key) in new[]
        {
            (BtnThemeSys, ThemeManager.System),
            (BtnThemeDark, ThemeManager.Dark),
            (BtnThemeObsidian, ThemeManager.Obsidian),
            (BtnThemeLight, ThemeManager.Light),
        })
        {
            btn.Classes.Remove("Active");
            if (string.Equals(mode, key, StringComparison.OrdinalIgnoreCase))
                btn.Classes.Add("Active");
        }
    }

    private void Theme_Click(object? sender, RoutedEventArgs e)
    {
        if (_ctx == null) return;
        string mode = sender == BtnThemeDark ? ThemeManager.Dark
                    : sender == BtnThemeObsidian ? ThemeManager.Obsidian
                    : sender == BtnThemeLight ? ThemeManager.Light
                    : ThemeManager.System;
        ThemeManager.SetMode(mode);
        HighlightThemeButton(mode);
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

    private async void RefreshDiagnostics()
    {
        if (_diagnosticsRunning) return;
        _diagnosticsRunning = true;
        _lastDiagnostics = DateTime.UtcNow;
        try
        {
            var (vault, mem) = await Task.Run(() =>
            {
                string v;
                try
                {
                    var vh = CryptoVault.InspectHealth(AppSettings.Folder);
                    v = $"Cofre: {vh.CipherSuite} · Chave mestra: {(vh.MasterKeyPresent ? "ativa" : "pendente")} · Cifrados: {vh.EncryptedFiles} · Texto claro: {vh.PlaintextFiles} (settings.json / backups.json / sessions.json)";
                }
                catch (UnauthorizedAccessException)
                {
                    v = "Cofre: AES-256-GCM + HKDF-SHA256 + DPAPI · Pasta protegida requer elevação";
                }
                return (v, "Memória UI: " + MemorySnapshot.Read().Summary);
            });
            TxtVault.Text = vault;
            TxtMem.Text = mem;
        }
        catch (Exception ex) { AppLog.Warn("diagnostico", ex); }
        finally { _diagnosticsRunning = false; }
    }

    private void BtnTrimHeap_Click(object? sender, RoutedEventArgs e)
    {
        long before = MemorySnapshot.Read().GcHeapMb;
        MemoryRelease.Trim();
        long after = MemorySnapshot.Read().GcHeapMb;
        RefreshDiagnostics();
        _ctx?.Toast("Memória", $"Memória compactada: {before} MB → {after} MB.");
    }

    private async void BtnPingAgent_Click(object? sender, RoutedEventArgs e)
    {
        var st = await AgentClient.GetStatusAsync();
        TxtAgent.Text = st is { Ok: true, Status: { } p }
            ? $"ThgAgent Rust v{p.Version} ativo · PID {p.Pid} · {p.PrivateMb} MB privados · Uptime {p.UptimeSeconds} s"
            : "ThgAgent não conectado no momento (modo integrado ativo).";
    }

    private async void BtnStartAgent_Click(object? sender, RoutedEventArgs e)
    {
        TxtAgent.Text = "Iniciando ThgAgent (Rust)…";
        bool ok = await AgentIpc.EnsureAgentRunningAsync();
        if (ok) BtnPingAgent_Click(null, new RoutedEventArgs());
        else TxtAgent.Text = "ThgAgent.exe não encontrado ao lado do app ou elevação recusada.";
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
