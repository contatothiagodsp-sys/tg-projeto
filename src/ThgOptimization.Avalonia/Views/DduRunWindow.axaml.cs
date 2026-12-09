using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace ThgOptimization.Views;

/// <summary>
/// Janela dedicada do modo <c>--ddu</c> (inclusive em Modo de Segurança com renderização por software).
/// Executa a limpeza pendente com log ao vivo e garante <see cref="DduCleaner.Finish"/> ao concluir.
/// </summary>
public partial class DduRunWindow : Window
{
    private readonly AppSettings _settings;
    private readonly StringBuilder _sb = new();
    private bool _started;

    public DduRunWindow() : this(new AppSettings()) { }

    public DduRunWindow(AppSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        Opened += async (_, _) => await RunPendingAsync();
    }

    private bool _renderQueued;

    /// <summary>
    /// Acrescenta uma linha. A tela é redesenhada uma vez por rajada (a limpeza manda centenas de linhas seguidas):
    /// antes, cada linha remontava o texto inteiro, e a janela travava no fim de uma limpeza grande.
    /// </summary>
    internal void AppendLine(string line)
    {
        _sb.AppendLine(line);
        if (_renderQueued) return;
        _renderQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _renderQueued = false;
            TxtLog.Text = _sb.ToString();
            LogScroll.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    private async Task RunPendingAsync()
    {
        if (_started) return;
        _started = true;

        var job = DduCleaner.Pending(_settings);
        if (job == null)
        {
            TxtSub.Text = "Nenhuma tarefa DDU pendente encontrada.";
            AppendLine("Nenhum trabalho pendente. Se o Modo de Segurança estava ativo, será limpo normalmente.");
            BtnClose.IsEnabled = true;
            return;
        }

        TxtSub.Text = $"Alvo: {DduCleaner.Name(job.Vendor)} · {(DduCleaner.InSafeMode ? "Modo de Segurança (Software Rendering)" : "Windows normal")}";
        int removed = 0;
        bool failed = false;
        try
        {
            removed = await Task.Run(() => DduCleaner.Run(job.Vendor, job.Options, _settings,
                msg => Dispatcher.UIThread.Post(() => AppendLine(msg))));
        }
        catch (Exception ex)
        {
            failed = true;
            AppendLine($"Erro na limpeza: {ex.Message}");
        }
        finally
        {
            await Task.Run(() => DduCleaner.Finish(job.Options, _settings,
                msg => Dispatcher.UIThread.Post(() => AppendLine(msg))));
            AppendLine(failed ? "A limpeza parou com erro. Veja as linhas acima."
                : removed == DduCleaner.Aborted ? "Nada foi removido: a proteção pedida (backup ou ponto de restauração) falhou."
                : $"Limpeza finalizada ({removed} item(ns) removido(s)).");
            BtnClose.IsEnabled = true;
        }
    }

    private void BtnClose_Click(object? sender, RoutedEventArgs e) => Close();
}
