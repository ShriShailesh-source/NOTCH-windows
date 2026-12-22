using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Island.Core.Intelligence;
using Island.Core.Utilities;

namespace Island.App.Controls;

public partial class MiniToolsView : UserControl
{
    private UnifiedIntelligenceEngine? _engine;
    private string _currentHex = "#1C1E26";

    public event EventHandler? BackRequested;
    public event EventHandler? CollapseRequested;

    public MiniToolsView()
    {
        InitializeComponent();
    }

    public void Initialize(UnifiedIntelligenceEngine engine)
    {
        _engine = engine;
    }

    public void SelectTab(string tab)
    {
        CalcTab.Visibility = tab == "calc" ? Visibility.Visible : Visibility.Collapsed;
        UnitsTab.Visibility = tab == "units" ? Visibility.Visible : Visibility.Collapsed;
        QrTab.Visibility = tab == "qr" ? Visibility.Visible : Visibility.Collapsed;
        ColorTab.Visibility = tab == "color" ? Visibility.Visible : Visibility.Collapsed;
        HighlightTabs();
        Render();
    }

    public void Render()
    {
        HighlightTabs();
        UpdateCalc();
        UpdateUnits();
        RenderQr();
    }

    private void HighlightTabs()
    {
        (Button Btn, FrameworkElement Content)[] map =
        {
            (TabCalcBtn, CalcTab),
            (TabUnitsBtn, UnitsTab),
            (TabQrBtn, QrTab),
            (TabColorBtn, ColorTab)
        };
        foreach (var (b, c) in map)
        {
            bool active = c.Visibility == Visibility.Visible;
            b.Background = (Brush)Application.Current.Resources[active ? "Brush.ElevatedCard" : "Brush.ControlFill"];
            b.Foreground = (Brush)Application.Current.Resources[active ? "Brush.TextPrimary" : "Brush.TextSecondary"];
        }
    }

    private void UpdateCalc()
    {
        if (CalcResultText is null || CalcInputBox is null) return;
        var (ok, _, display) = MiniToolsEngine.EvaluateMath(CalcInputBox.Text);
        CalcResultText.Text = ok ? display : "—";
    }

    private void UpdateUnits()
    {
        if (UnitResultText is null || UnitValueBox is null || UnitFromCombo is null || UnitToCombo is null) return;
        if (!double.TryParse(UnitValueBox.Text, out double v))
        {
            UnitResultText.Text = "Enter number";
            return;
        }
        string from = (UnitFromCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "c";
        string to = (UnitToCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "f";
        var (_, _, text) = MiniToolsEngine.ConvertUnit(v, from, to);
        UnitResultText.Text = text;
    }

    private void RenderQr()
    {
        if (QrCanvas is null || QrInputBox is null) return;
        QrCanvas.Children.Clear();
        var matrix = MiniToolsEngine.BuildOfflineCodeMatrix(QrInputBox.Text);
        int n = matrix.GetLength(0);
        double cell = QrCanvas.Width / n;
        for (int r = 0; r < n; r++)
        {
            for (int c = 0; c < n; c++)
            {
                if (!matrix[r, c]) continue;
                var rect = new Rectangle { Width = cell + 0.3, Height = cell + 0.3, Fill = Brushes.Black };
                Canvas.SetLeft(rect, c * cell);
                Canvas.SetTop(rect, r * cell);
                QrCanvas.Children.Add(rect);
            }
        }
    }

    private void OnBackClicked(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void OnCollapseClicked(object sender, RoutedEventArgs e) => CollapseRequested?.Invoke(this, EventArgs.Empty);
    private void OnTabCalcClicked(object sender, RoutedEventArgs e) => SelectTab("calc");
    private void OnTabUnitsClicked(object sender, RoutedEventArgs e) => SelectTab("units");
    private void OnTabQrClicked(object sender, RoutedEventArgs e) => SelectTab("qr");
    private void OnTabColorClicked(object sender, RoutedEventArgs e) => SelectTab("color");

    private void OnCalcChanged(object sender, TextChangedEventArgs e) => UpdateCalc();
    private void OnUnitInputChanged(object sender, TextChangedEventArgs e) => UpdateUnits();
    private void OnUnitComboChanged(object sender, SelectionChangedEventArgs e) => UpdateUnits();
    private void OnQrChanged(object sender, TextChangedEventArgs e) => RenderQr();

    private void OnCopyCalcClicked(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(CalcResultText.Text); } catch { }
    }

    private void OnCopyColorHexClicked(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(_currentHex); } catch { }
    }

    private void OnLaunchSnipClicked(object sender, RoutedEventArgs e)
        => _engine?.QuickControls.OpenSystemShortcut("screenshot");

    private async void OnPickScreenColorClicked(object sender, RoutedEventArgs e)
    {
        ColorRgbText.Text = "Hover target color — sampling in 1.5s…";
        await Task.Delay(1500);
        if (TrySampleCursorColor(out byte r, out byte g, out byte b))
        {
            _currentHex = $"#{r:X2}{g:X2}{b:X2}";
            ColorHexText.Text = _currentHex;
            ColorRgbText.Text = $"RGB({r}, {g}, {b})";
            ColorSwatchBorder.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
        }
        else
        {
            ColorRgbText.Text = "Color sample unavailable on this surface.";
        }
    }

    private static bool TrySampleCursorColor(out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (!GetCursorPos(out var pt)) return false;
        IntPtr hdc = GetDC(IntPtr.Zero);
        if (hdc == IntPtr.Zero) return false;
        try
        {
            uint pixel = GetPixel(hdc, pt.X, pt.Y);
            if (pixel == 0xFFFFFFFF) return false;
            r = (byte)(pixel & 0xFF);
            g = (byte)((pixel >> 8) & 0xFF);
            b = (byte)((pixel >> 16) & 0xFF);
            return true;
        }
        finally
        {
            ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr hdc, int nXPos, int nYPos);
}
