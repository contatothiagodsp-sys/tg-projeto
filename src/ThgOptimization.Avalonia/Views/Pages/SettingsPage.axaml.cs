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
        ChkBetaUpdates.IsChecked = _ctx.Settings.BetaUpdates;
        _loading = false;

        TxtVersion.Text = $"Versão instalada: {AppUpdater.Current}";
        BuildHotkeyRows();
        HighlightThemeButton(ThemeManager.Mode);
        RefreshDiagnostics();
        RefreshAgentStatus();
        RefreshLog();
    }

    // O cofre é lido do disco: a cada 10 s basta (antes era a cada segundo, na thread da janela).
    private DateTime _lastDiagnostics;
    private bool _diagnosticsRunning;

    public void OnTick()
    {
        if (DateTime.UtcNow - _lastDiagnostics >= TimeSpan.FromSeconds(10))
        {
            RefreshDiagnostics();
            RefreshAgentStatus();
        }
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
        _ctx.Settings.BetaUpdates = ChkBetaUpdates.IsChecked == true;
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

    private void BtnPingAgent_Click(object? sender, RoutedEventArgs e) => RefreshAgentStatus();

    private bool _agentRefreshRunning;

    /// <summary>Mostra o estado do agente sem precisar de clique. "Iniciar" só aparece quando ele não responde.</summary>
    private async void RefreshAgentStatus()
    {
        if (_agentRefreshRunning) return;
        _agentRefreshRunning = true;
        try
        {
            var st = await AgentClient.GetStatusAsync();
            TxtAgent.Text = AgentStatusText(st?.Ok == true ? st.Status : null);
            BtnStartAgent.IsVisible = st is not { Ok: true };
        }
        catch (Exception ex) { AppLog.Warn("agente", ex); }
        finally { _agentRefreshRunning = false; }
    }

    internal static string AgentStatusText(AgentStatusPayload? p) => p == null
        ? "ThgAgent parado. O app funciona sem ele, mas sem overlay do agente, leitura de NVMe e limpeza de RAM pelo agente."
        : $"ThgAgent v{p.Version} ativo · {(p.Elevated ? "como administrador" : "sem administrador (NVMe e limpeza de RAM indisponíveis)")} · PID {p.Pid} · {p.PrivateMb} MB · ligado há {FormatUptime(p.UptimeSeconds)}";

    private static string FormatUptime(long s) => s < 60 ? $"{s} s" : s < 3600 ? $"{s / 60} min" : $"{s / 3600} h {s % 3600 / 60} min";

    private async void BtnStartAgent_Click(object? sender, RoutedEventArgs e)
    {
        BtnStartAgent.IsEnabled = false;
        TxtAgent.Text = "Iniciando o ThgAgent…";
        try
        {
            bool ok = await AgentIpc.EnsureAgentRunningAsync();
            if (!ok) TxtAgent.Text = "Não foi possível iniciar o ThgAgent (arquivo ausente ou elevação recusada).";
            else RefreshAgentStatus();
        }
        finally { BtnStartAgent.IsEnabled = true; }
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
