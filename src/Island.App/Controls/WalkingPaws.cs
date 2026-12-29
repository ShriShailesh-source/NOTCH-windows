using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Island.Core.Interop;
using Island.Core.Models;

namespace Island.App.Controls;

/// <summary>The pet's two paws, walking along the top edge of the screen in a thin window of their own.
/// Clicks go through it and it never takes focus.</summary>
public sealed class WalkingPaws : Window
{
    private readonly Canvas _strip = new();
    private readonly TranslateTransform _left = new();
    private readonly TranslateTransform _right = new();
    private readonly ScaleTransform _size = new(1, 1);
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
    private double _walkWidth;

    public WalkingPaws()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Focusable = false;
        IsHitTestVisible = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Top = -5000;
        Width = Height = 1;
        Title = "ISLAND paws";

        _strip.LayoutTransform = _size;
        _strip.Children.Add(Paw(_left));
        _strip.Children.Add(Paw(_right));
        Content = _strip;
        _timer.Tick += (_, _) => Step();
    }

    public bool IsWalking => _timer.IsEnabled;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        long style = NativeMethods.GetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64()
            | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW;
        NativeMethods.SetWindowLongPtr(hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
    }

    /// <summary>Starts walking along the top of a screen given in real pixels, or moves there if already walking.</summary>
    public void Walk(PixelRect screen, double scale)
    {
        // Whole steps only, so on most screens the strip is exactly 14 pixels high
        int factor = Math.Max(1, (int)scale);
        if (!IsVisible)
            Show();
        NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, NativeMethods.HWND_TOPMOST,
            screen.Left, screen.Top, screen.Width, (int)PawWalk.StripHeight * factor, NativeMethods.SWP_NOACTIVATE);
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _size.ScaleX = _size.ScaleY = factor / dpi;
        _walkWidth = (double)screen.Width / factor;

        if (_timer.IsEnabled)
            return;
        _clock.Restart();
        Step();
        _timer.Start();
    }

    public void Rest()
    {
        _timer.Stop();
        _clock.Reset();
        if (IsVisible)
            Hide();
    }

    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        base.OnClosed(e);
    }

    private void Step()
    {
        var at = PawWalk.At(_clock.Elapsed.TotalSeconds, _walkWidth);
        _left.X = at.LeftX;
        _left.Y = at.LeftY;
        _right.X = at.RightX;
        _right.Y = at.RightY;
    }

    private static Rectangle Paw(TranslateTransform place) => new()
    {
        Width = PawWalk.PawSize, Height = PawWalk.PawSize - 1, RadiusX = 4.5, RadiusY = 4.5,
        Fill = new SolidColorBrush(Color.FromRgb(0xF5, 0xF7, 0xFA)),
        Stroke = new SolidColorBrush(Color.FromRgb(0x0A, 0x0B, 0x0F)), StrokeThickness = 1,
        RenderTransform = place
    };
}
