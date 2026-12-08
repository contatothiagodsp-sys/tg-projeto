using System.Windows;

namespace ThgOptimization;

/// <summary>
/// GAME BOOST 2.4: modo leve enquanto o jogo roda e devolução do Windows ao fechar o app.
///
/// O modo leve complementa o que o tique principal já faz em jogo (sensores só de CPU/GPU/memória, painel sem desenhar,
/// governador de consumo do Intelligence): quando o jogo abre com o Boost ligado, a janela vai para a bandeja (janela
/// escondida não compõe nem desenha), as amostras do painel e a vigia de drivers param e a memória do próprio tHg é
/// compactada uma vez. Ao fechar o jogo tudo volta. Overlay, telas LCD, curvas de fan e RGB continuam: são o que o
/// usuário quer ver durante a partida.
/// </summary>
public partial class MainWindow
{
    private bool _lightAgentOn, _lightAgentStoppedDrv, _lightAgentPausedDash;

    /// <summary>Uma vez por segundo, no tique principal: entra e sai do modo leve conforme o jogo abre e fecha.</summary>
    private void LightAgentTick()
    {
        bool want = _settings.BoostLightAgent && _settings.AutoGameMode && _gm?.Active == true;
        if (want && !_lightAgentOn) EnterLightAgent();
        else if (!want && _lightAgentOn) ExitLightAgent();
    }

    private void EnterLightAgent()
    {
        _lightAgentOn = true;
        // Vai para a bandeja se não estiver em foco (quem está mexendo no tHg naquele instante não perde a janela). Volta pelo ícone.
        if (IsVisible && !IsActive && _tray != null) Hide();
        if (!_dashSamplingPaused) { _dashSamplingPaused = true; _lightAgentPausedDash = true; }
        if (_drvWatch?.IsEnabled == true) { _drvWatch.Stop(); _lightAgentStoppedDrv = true; }
        _ = Task.Run(MemoryRelease.Trim);
        Infrastructure.AppLog.Info("boost", "modo leve: ligado durante o jogo");
    }

    private void ExitLightAgent()
    {
        if (!_lightAgentOn) return;
        _lightAgentOn = false;
        if (_lightAgentPausedDash) { _dashSamplingPaused = false; _lightAgentPausedDash = false; }
        if (_lightAgentStoppedDrv) { _drvWatch?.Start(); _lightAgentStoppedDrv = false; }
        // A janela não volta sozinha para a frente do usuário: fica na bandeja, como ele deixou o jogo.
        Infrastructure.AppLog.Info("boost", "modo leve: desligado (jogo fechado)");
    }

    /// <summary>
    /// Fechamento do app (menu da bandeja, X sem bandeja ou desligamento do Windows). Sem "manter ligado", o Boost acaba aqui:
    /// os ajustes de sessão voltam ao que eram e o Modo Jogo automático desliga até o próximo clique.
    /// </summary>
    private void EndBoostOnExit()
    {
        if (_settings.BoostKeepAfterExit) return;
        try
        {
            if (Core.Performance.GameBoostSession.HasPendingSession(_settings))
            {
                var (n, notes) = Core.Performance.GameBoostSession.Revert(_settings, _tweaks);
                Infrastructure.AppLog.Info("boost", $"fechamento: {n} ajuste(s) devolvido(s)" + (notes.Count > 0 ? " · " + string.Join("; ", notes) : ""));
            }
            if (_settings.AutoGameMode) { _settings.AutoGameMode = false; _settings.Save(); }
        }
        catch (Exception ex) { Infrastructure.AppLog.Error("boost", ex); }
    }

    private void BoostKeep_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.CheckBox cb)
        {
            _settings.BoostKeepAfterExit = cb.IsChecked == true;
            _settings.Save();
        }
    }

    private void BoostLight_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.CheckBox cb)
        {
            _settings.BoostLightAgent = cb.IsChecked == true;
            _settings.Save();
            if (!_settings.BoostLightAgent) ExitLightAgent();
        }
    }
}
