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
        UpdateLayout();
        if (Screens.Primary is { } scr)
        {
            var wa = scr.WorkingArea;
            double scale = scr.Scaling > 0 ? scr.Scaling : 1.0;
            double h = Bounds.Height > 1 ? Bounds.Height : DesiredSize.Height > 1 ? DesiredSize.Height : 96;
            int y = Math.Clamp(wa.Bottom - (int)((h + 18) * scale), wa.Y + 16, wa.Bottom - 16);
            Position = new PixelPoint(
                wa.Right - (int)((Width + 18) * scale),
                y);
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
