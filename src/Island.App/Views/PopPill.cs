using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Island.App.Views;

/// <summary>
/// A short-lived island that drops in over the pill: charging, headphones, volume, screenshots, meetings.
/// It is its own small window, so none of this disturbs what the island is doing.
/// </summary>
public sealed class PopPill : Window
{
    private const double ShadowRoom = 24;

    private readonly Border _shell;
    private readonly ScaleTransform _scale = new(1, 1);
    private readonly DispatcherTimer _timer = new();
    private int _closeVersion;
    private bool _closing;

    /// <summary>What is on screen now ("volume", "screenshot", ...), or null.</summary>
    public string? CurrentKey { get; private set; }

    public PopPill()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Title = "ISLAND pop-up";

        _shell = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0B, 0x0F)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(26),
            Padding = new Thickness(16, 10, 16, 10),
            Margin = new Thickness(ShadowRoom),
            MinWidth = 240,
            RenderTransformOrigin = new Point(0.5, 0),
            RenderTransform = _scale,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 22, ShadowDepth = 5, Direction = 270, Opacity = 0.46, Color = Colors.Black
            }
        };
        Content = _shell;

        _timer.Tick += (_, _) => Dismiss();

        // Stay up while the pointer is on it
        _shell.MouseEnter += (_, _) => _timer.Stop();
        _shell.MouseLeave += (_, _) =>
        {
            if (CurrentKey is not null) _timer.Start();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var hwnd = new WindowInteropHelper(this).Handle;
        // Never takes focus from what the user is typing in, and stays out of Alt+Tab
        long style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64() | WsExNoActivate | WsExToolWindow;
        SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(style));
    }

    /// <param name="anchor">Centre of the pill and its top, in screen units.</param>
    public void Pop(string key, UIElement content, TimeSpan duration, Point anchor, bool animate)
    {
        bool replacing = IsVisible && CurrentKey == key && !_closing;
        _closeVersion++;
        _closing = false;
        CurrentKey = key;
        _shell.Child = content;

        _shell.BeginAnimation(OpacityProperty, null);
        _shell.Opacity = 1;
        if (!IsVisible)
            Show();
        UpdateLayout();
        Place(anchor);

        if (!replacing && animate)
        {
            // Grows out of the pill
            var time = TimeSpan.FromMilliseconds(320);
            var spring = new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut };
            _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.7, 1, time) { EasingFunction = spring });
            _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.55, 1, time) { EasingFunction = spring });
            _shell.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(140)));
        }

        _timer.Stop();
        _timer.Interval = duration;
        if (!_shell.IsMouseOver)
            _timer.Start();
    }

    public void Dismiss()
    {
        _timer.Stop();
        if (!IsVisible || _closing)
            return;
        _closing = true;
        int version = ++_closeVersion;

        var time = TimeSpan.FromMilliseconds(160);
        var fade = new DoubleAnimation(0, time);
        fade.Completed += (_, _) =>
        {
            if (version != _closeVersion)
                return;
            _closing = false;
            CurrentKey = null;
            _shell.Child = null;
            Hide();
        };
        _scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.7, time));
        _scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0.85, time));
        _shell.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>Gone at once, without the fade.</summary>
    public void HideNow()
    {
        _timer.Stop();
        _closeVersion++;
        _closing = false;
        CurrentKey = null;
        _shell.Child = null;
        if (IsVisible)
            Hide();
    }

    private void Place(Point anchor)
    {
        double left = anchor.X - ActualWidth / 2;
        double min = SystemParameters.VirtualScreenLeft;
        double max = min + SystemParameters.VirtualScreenWidth - ActualWidth;
        Left = Math.Max(min, Math.Min(max, left));
        Top = anchor.Y - ShadowRoom;
    }

    private const int GwlExStyle = -20;
    private const long WsExNoActivate = 0x08000000L;
    private const long WsExToolWindow = 0x00000080L;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
}
