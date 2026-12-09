using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;

namespace ThgOptimization.Views;

public partial class ToastWindow : Window
{
    private readonly DispatcherTimer _closeTimer;

    public ToastWindow()
    {
        InitializeComponent();
        _closeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4.5) };
        _closeTimer.Tick += (_, _) => { _closeTimer.Stop(); Hide(); };
    }

    public void Notify(string title, string message)
    {
        TxtTitle.Text = title;
        TxtBody.Text = message;
        if (!IsVisible) Show();
        if (Screens.Primary is { } scr)
        {
            var wa = scr.WorkingArea;
            double scale = scr.Scaling > 0 ? scr.Scaling : 1.0;
            Position = new PixelPoint(
                wa.Right - (int)((Width + 18) * scale),
                wa.Bottom - (int)(120 * scale));
        }
        _closeTimer.Stop();
        _closeTimer.Start();
    }

    private void OnToastClicked(object? sender, PointerPressedEventArgs e)
    {
        _closeTimer.Stop();
        Hide();
    }
}
