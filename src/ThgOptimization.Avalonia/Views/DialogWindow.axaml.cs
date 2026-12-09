using Avalonia.Controls;
using Avalonia.Interactivity;

namespace ThgOptimization.Views;

public partial class DialogWindow : Window
{
    private bool _accepted;

    public DialogWindow()
    {
        InitializeComponent();
    }

    public static async Task<bool> ConfirmAsync(Window? owner, string title, string message, string yesLabel = "Confirmar", string? noLabel = "Cancelar")
    {
        var dlg = new DialogWindow();
        dlg.TxtTitle.Text = title;
        dlg.TxtBody.Text = message;
        dlg.BtnYes.Content = yesLabel;
        if (!string.IsNullOrEmpty(noLabel))
        {
            dlg.BtnNo.Content = noLabel;
            dlg.BtnNo.IsVisible = true;
        }
        if (owner is { IsVisible: true })
            await dlg.ShowDialog(owner);
        else
        {
            var tcs = new TaskCompletionSource();
            dlg.Closed += (_, _) => tcs.TrySetResult();
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dlg.Show();
            await tcs.Task;
        }
        return dlg._accepted;
    }

    public static Task InfoAsync(Window? owner, string title, string message, string okLabel = "Entendi") =>
        ConfirmAsync(owner, title, message, okLabel, null);

    private void BtnYes_Click(object? sender, RoutedEventArgs e)
    {
        _accepted = true;
        Close();
    }

    private void BtnNo_Click(object? sender, RoutedEventArgs e)
    {
        _accepted = false;
        Close();
    }
}
