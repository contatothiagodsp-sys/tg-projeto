namespace ThgOptimization.Services;

/// <summary>
/// Assistente da primeira abertura (só em instalação nova): explica o caminho seguro, pergunta o nível de detalhe,
/// alertas e bandeja, e leva para o primeiro passo. Nada é aplicado no sistema aqui. Pular encerra e não pergunta de novo.
/// </summary>
internal sealed class FirstRunAssistant
{
    /// <summary>(título, texto, sim, não) → resposta. Sem resposta conta como "não".</summary>
    private readonly Func<string, string, string, string, Task<bool>> _ask;
    private readonly Action<string> _navigate;
    private readonly Action _save;
    private readonly Func<bool, StartWithWindowsResult>? _setStartWithWindows;

    public FirstRunAssistant(Func<string, string, string, string, Task<bool>> ask, Action<string> navigate, Action save,
        Func<bool, StartWithWindowsResult>? setStartWithWindows = null)
    {
        _ask = ask;
        _navigate = navigate;
        _save = save;
        _setStartWithWindows = setStartWithWindows;
    }

    public static bool ShouldRun(AppSettings s) => s.FirstRunPending && !s.AppOnboardingDone;

    public async Task RunAsync(AppSettings s)
    {
        // Marca antes de perguntar: se o app fechar no meio, não volta a aparecer em toda abertura.
        s.FirstRunPending = false;
        s.AppOnboardingDone = true;
        _save();

        if (!await _ask("Bem-vindo ao tHg Optimization",
                "Em poucas perguntas o app fica do seu jeito. O caminho seguro é: medir o PC, aplicar o que a auditoria TURBO sugere e medir de novo. Tudo o que o tHg muda pode ser desfeito na Central de Restauração.",
                "Começar", "Pular"))
            return;

        bool alerts = await _ask("Avisar quando algo estiver errado?",
            "Com o app na bandeja, o tHg avisa se a CPU ou a GPU ficarem muito quentes por mais de um minuto, ou se a saúde de um disco ou da bateria piorar.",
            "Avisar", "Não avisar");
        bool tray = await _ask("Fechar no X deixa o tHg na bandeja?",
            "Na bandeja, os atalhos, o GAME BOOST automático e os alertas continuam funcionando. Para sair de vez, use \"Sair do tHg\" no menu do ícone.",
            "Sim, na bandeja", "Não, fechar");
        s.Mutate(() =>
        {
            s.AlertsEnabled = alerts;
            s.CloseToTray = tray;
        });
        _save();

        bool startWithWindows = await _ask("Iniciar com o Windows?",
            "Se escolher sim, o tHg abre junto com o Windows, direto na bandeja. Você pode mudar isso depois em Configurações › Geral.",
            "Sim, iniciar com o Windows", "Não, abrir só quando eu quiser");
        if (startWithWindows && _setStartWithWindows is { } setStart)
        {
            try
            {
                var result = await Task.Run(() => setStart(true));
                if (!result.Ok && !string.IsNullOrEmpty(result.Message))
                    Infrastructure.AppLog.Warn("inicializacao", result.Message);
            }
            catch (Exception ex) { Infrastructure.AppLog.Warn("inicializacao", ex); }
        }

        bool measure = await _ask("Medir antes de mudar?",
            "Uma medição de cerca de um minuto agora mostra depois quanto cada ajuste ajudou. Se preferir, vá direto para a auditoria TURBO.",
            "Medir agora", "Ir para a auditoria");
        _navigate(measure ? "Bench" : "Optimize:Turbo");
    }
}
