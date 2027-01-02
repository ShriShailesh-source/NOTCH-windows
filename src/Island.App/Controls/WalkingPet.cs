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

/// <summary>A half-size pet swinging hand over hand along the top edge of the screen, in a thin window of its own.
/// Clicks go through it and it never takes focus.</summary>
public sealed class WalkingPet : Window
{
    private readonly Canvas _strip = new();
    private readonly SolidColorBrush _skin = new(Color.FromRgb(0xF5, 0xF7, 0xFA));
    public Color Skin { set => _skin.Color = value; }
    private static readonly Brush Dark = new SolidColorBrush(Color.FromRgb(0x0A, 0x0B, 0x0F));

    private readonly TranslateTransform _head = new();
    private readonly RotateTransform _lean = new();
    private readonly TranslateTransform _left = new();
    private readonly TranslateTransform _right = new();
    private readonly ScaleTransform _size = new(1, 1);
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(40) };
    private double _walkWidth;

    public WalkingPet()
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
        Title = "ISLAND walking pet";

        _strip.LayoutTransform = _size;
        _strip.ClipToBounds = true;
        _strip.Children.Add(Head());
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
        // A see-through window drawn by the graphics card is copied back for every frame, which costs more than this small drawing
        HwndSource.FromHwnd(hwnd)!.CompositionTarget!.RenderMode = RenderMode.SoftwareOnly;
    }

    /// <summary>Starts walking along the top of a screen given in real pixels, or moves there if already walking.</summary>
    public void Walk(PixelRect screen, double scale)
    {
        // Whole steps only, so on most screens the strip is exactly 18 pixels high
        int factor = Math.Max(1, (int)scale);
        if (!IsVisible)
            Show();
        NativeMethods.SetWindowPos(new WindowInteropHelper(this).Handle, NativeMethods.HWND_TOPMOST,
            screen.Left, screen.Top, screen.Width, (int)PetSwing.StripHeight * factor, NativeMethods.SWP_NOACTIVATE);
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
        var at = PetSwing.At(_clock.Elapsed.TotalSeconds, _walkWidth);
        _head.X = at.HeadX;
        _lean.Angle = at.Lean;
        _left.X = at.LeftX;
        _left.Y = at.LeftY;
        _right.X = at.RightX;
        _right.Y = at.RightY;
    }

    private Rectangle Paw(TranslateTransform place) => new()
    {
        Width = PetSwing.PawSize, Height = PetSwing.PawSize, RadiusX = 3, RadiusY = 3,
        Fill = _skin, Stroke = Dark, StrokeThickness = 1, RenderTransform = place
    };

    // Drawn around the point it hangs from. The top goes on past the edge, so no gap opens as it leans
    private Canvas Head()
    {
        var head = new Canvas { RenderTransform = new TransformGroup { Children = { _lean, _head } } };
        head.Children.Add(new Path
        {
            Data = Geometry.Parse("M-12.5,-4 L12.5,-4 L12.5,5 A12.5,10.5 0 0 1 -12.5,5 Z"),
            Fill = _skin, Stroke = Dark, StrokeThickness = 1
        });
        foreach (double x in new[] { -5.2, 2.8 })
        {
            var eye = new Rectangle { Width = 2.4, Height = 3.6, RadiusX = 1.2, RadiusY = 1.2, Fill = Dark };
            Canvas.SetLeft(eye, x);
            Canvas.SetTop(eye, 5);
            head.Children.Add(eye);
        }
        return head;
    }
}
