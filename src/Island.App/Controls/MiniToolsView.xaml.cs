using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Island.Core.Intelligence;
using Island.Core.Utilities;

namespace Island.App.Controls;

public partial class MiniToolsView : UserControl
{
    private UnifiedIntelligenceEngine? _engine;
    private string _currentHex = "#1C1E26";
    private bool[,]? _currentQrMatrix;
    private bool _suppressPersist;
    private DispatcherTimer? _colorPreviewTimer;
    private DateTimeOffset _colorPreviewEndsUtc;

    public event EventHandler? BackRequested;
    public event EventHandler? CollapseRequested;

    public MiniToolsView()
    {
        InitializeComponent();
        PopulateUnitCombos();
        IsVisibleChanged += (_, _) =>
        {
            if (!IsVisible) StopColorCapture();
        };
    }

    public void Initialize(UnifiedIntelligenceEngine engine)
    {
        _engine = engine;
        RestorePersistedState();
    }

    private void PopulateUnitCombos()
    {
        _suppressPersist = true;
        try
        {
            UnitFromCombo.Items.Clear();
            UnitToCombo.Items.Clear();
            foreach (var u in MiniToolsEngine.SupportedUnits)
            {
                UnitFromCombo.Items.Add(new ComboBoxItem { Content = u });
                UnitToCombo.Items.Add(new ComboBoxItem { Content = u });
            }
            UnitFromCombo.SelectedIndex = 0; // c
            UnitToCombo.SelectedIndex = 1;   // f
        }
        finally
        {
            _suppressPersist = false;
        }
    }

    private void RestorePersistedState()
    {
        if (_engine is null) return;
        var st = _engine.MiniToolsState.GetSnapshot();
        _suppressPersist = true;
        try
        {
            if (!string.IsNullOrEmpty(st.LastCalcExpression))
                CalcInputBox.Text = st.LastCalcExpression;
            if (!string.IsNullOrEmpty(st.LastUnitValue))
                UnitValueBox.Text = st.LastUnitValue;
            SelectUnitCombo(UnitFromCombo, st.LastUnitFrom);
            SelectUnitCombo(UnitToCombo, st.LastUnitTo);
            if (!string.IsNullOrEmpty(st.LastQrPayload))
                QrInputBox.Text = st.LastQrPayload;
            if (!string.IsNullOrEmpty(st.LastColorHex))
                ApplyColorHex(st.LastColorHex);
            RenderRecentColors(st.RecentColors);
        }
        finally
        {
            _suppressPersist = false;
        }
    }

    private static void SelectUnitCombo(ComboBox box, string unit)
    {
        foreach (ComboBoxItem item in box.Items)
        {
            if (string.Equals(item.Content?.ToString(), unit, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedItem = item;
                return;
            }
        }
    }

    public void SelectTab(string tab)
    {
        CalcTab.Visibility = tab == "calc" ? Visibility.Visible : Visibility.Collapsed;
        UnitsTab.Visibility = tab == "units" ? Visibility.Visible : Visibility.Collapsed;
        QrTab.Visibility = tab == "qr" ? Visibility.Visible : Visibility.Collapsed;
        ColorTab.Visibility = tab == "color" ? Visibility.Visible : Visibility.Collapsed;
        if (tab != "color") StopColorCapture();

        if (_engine is not null && !_suppressPersist)
            _engine.MiniToolsState.Update(s => s.ActiveTab = tab);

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
        if (ok)
        {
            CalcResultText.Text = display;
            CalcStatusText.Visibility = Visibility.Collapsed;
            CalcCopyBtn.IsEnabled = true;
            CalcCopyBtn.Content = "Copy";
        }
        else
        {
            CalcResultText.Text = "—";
            CalcStatusText.Text = display;
            CalcStatusText.Visibility = Visibility.Visible;
            CalcCopyBtn.IsEnabled = false;
        }

        if (_engine is not null && !_suppressPersist)
            _engine.MiniToolsState.Update(s => s.LastCalcExpression = CalcInputBox.Text);
    }

    private void UpdateUnits()
    {
        if (UnitResultText is null || UnitValueBox is null || UnitFromCombo is null || UnitToCombo is null) return;
        string from = (UnitFromCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "c";
        string to = (UnitToCombo.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "f";

        if (!MiniToolsEngine.TryParseFlexibleDouble(UnitValueBox.Text, out double v))
        {
            UnitResultText.Text = string.IsNullOrWhiteSpace(UnitValueBox.Text) ? "Enter value" : "Invalid number";
            return;
        }

        var (ok, _, text) = MiniToolsEngine.ConvertUnit(v, from, to);
        UnitResultText.Text = ok ? text : text;

        if (_engine is not null && !_suppressPersist)
        {
            _engine.MiniToolsState.Update(s =>
            {
                s.LastUnitValue = UnitValueBox.Text;
                s.LastUnitFrom = from;
                s.LastUnitTo = to;
            });
        }
    }

    private void RenderQr()
    {
        if (QrCanvas is null || QrInputBox is null) return;
        QrCanvas.Children.Clear();

        var (ok, matrix, _, _, statusText) = MiniToolsEngine.TryGenerateQrMatrix(QrInputBox.Text);
        QrStatusText.Text = statusText;
        QrStatusText.Foreground = ok
            ? (Brush)Application.Current.Resources["Brush.TextSecondary"]
            : new SolidColorBrush(Color.FromRgb(248, 113, 113));
        QrCopySvgBtn.IsEnabled = ok;
        _currentQrMatrix = ok ? matrix : null;
        QrFrameBorder.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;

        if (!ok)
        {
            if (_engine is not null && !_suppressPersist)
                _engine.MiniToolsState.Update(s => s.LastQrPayload = QrInputBox.Text);
            return;
        }

        int n = matrix.GetLength(0);
        double cell = Math.Floor((QrCanvas.Width / n) * 100.0) / 100.0;
        for (int r = 0; r < n; r++)
        {
            for (int c = 0; c < n; c++)
            {
                if (!matrix[r, c]) continue;
                var rect = new Rectangle { Width = cell + 0.25, Height = cell + 0.25, Fill = Brushes.Black };
                Canvas.SetLeft(rect, c * cell);
                Canvas.SetTop(rect, r * cell);
                QrCanvas.Children.Add(rect);
            }
        }

        if (_engine is not null && !_suppressPersist)
            _engine.MiniToolsState.Update(s => s.LastQrPayload = QrInputBox.Text);
    }

    private void ApplyColorHex(string hex)
    {
        try
        {
            if (ColorConverter.ConvertFromString(hex) is Color c)
            {
                _currentHex = $"#{c.R:X2}{c.G:X2}{c.B:X2}";
                ColorHexText.Text = _currentHex;
                ColorRgbText.Text = $"RGB({c.R}, {c.G}, {c.B})";
                ColorSwatchBorder.Background = new SolidColorBrush(c);
            }
        }
        catch { }
    }

    private void RenderRecentColors(IReadOnlyList<string> recent)
    {
        if (RecentColorsPanel is null) return;
        RecentColorsPanel.Children.Clear();
        foreach (var hex in recent.Take(8))
        {
            try
            {
                if (ColorConverter.ConvertFromString(hex) is not Color c) continue;
                var sw = new Button
                {
                    Width = 22,
                    Height = 22,
                    Margin = new Thickness(0, 0, 5, 0),
                    Background = new SolidColorBrush(c),
                    BorderBrush = (Brush)Application.Current.Resources["Brush.GlassBorder"],
                    BorderThickness = new Thickness(1),
                    ToolTip = hex
                };
                string hCopy = hex;
                sw.Click += (_, _) => ApplyColorHex(hCopy);
                RecentColorsPanel.Children.Add(sw);
            }
            catch { }
        }
    }

    private void StopColorCapture()
    {
        _colorPreviewTimer?.Stop();
        _colorPreviewTimer = null;
        if (PickColorBtn is not null)
            PickColorBtn.Content = "Pick Screen Color";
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

    private void OnSwapUnitsClicked(object sender, RoutedEventArgs e)
    {
        int fromIdx = UnitFromCombo.SelectedIndex;
        int toIdx = UnitToCombo.SelectedIndex;
        _suppressPersist = true;
        UnitFromCombo.SelectedIndex = toIdx;
        UnitToCombo.SelectedIndex = fromIdx;
        _suppressPersist = false;
        UpdateUnits();
    }

    private void OnCopyCalcClicked(object sender, RoutedEventArgs e)
    {
        if (!CalcCopyBtn.IsEnabled || CalcResultText.Text == "—") return;
        try
        {
            Clipboard.SetText(CalcResultText.Text);
            CalcCopyBtn.Content = "Copied";
        }
        catch (Exception ex)
        {
            CalcStatusText.Text = $"Clipboard busy: {ex.Message}";
            CalcStatusText.Visibility = Visibility.Visible;
        }
    }

    private void OnCopyQrSvgClicked(object sender, RoutedEventArgs e)
    {
        if (_currentQrMatrix is null) return;
        try
        {
            Clipboard.SetText(MiniToolsEngine.QrMatrixToSvg(_currentQrMatrix));
            QrStatusText.Text = "Copied SVG QR to clipboard";
        }
        catch (Exception ex)
        {
            QrStatusText.Text = $"Clipboard unavailable: {ex.Message}";
        }
    }

    private void OnCopyColorHexClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_currentHex);
            ColorRgbText.Text = $"Copied {_currentHex} to clipboard";
        }
        catch (Exception ex)
        {
            ColorRgbText.Text = $"Clipboard unavailable: {ex.Message}";
        }
    }

    private void OnLaunchSnipClicked(object sender, RoutedEventArgs e)
        => _engine?.QuickControls.OpenSystemShortcut("screenshot");

    private void OnPickScreenColorClicked(object sender, RoutedEventArgs e)
    {
        if (_colorPreviewTimer is not null)
        {
            FinalizePickedColor();
            return;
        }

        _colorPreviewEndsUtc = DateTimeOffset.UtcNow.AddMilliseconds(2200);
        PickColorBtn.Content = "Lock Color";
        _colorPreviewTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(55) };
        _colorPreviewTimer.Tick += (_, _) =>
        {
            if (TrySampleCursorColor(out byte r, out byte g, out byte b))
            {
                _currentHex = $"#{r:X2}{g:X2}{b:X2}";
                ColorHexText.Text = _currentHex;
                var remMs = Math.Max(0, (_colorPreviewEndsUtc - DateTimeOffset.UtcNow).TotalSeconds);
                ColorRgbText.Text = $"RGB({r}, {g}, {b}) · Locking in {remMs:0.0}s (click button to lock now)";
                ColorSwatchBorder.Background = new SolidColorBrush(Color.FromRgb(r, g, b));
            }
            else
            {
                ColorRgbText.Text = "Protected surface or cursor outside active screen";
            }

            if (DateTimeOffset.UtcNow >= _colorPreviewEndsUtc)
                FinalizePickedColor();
        };
        _colorPreviewTimer.Start();
    }

    private void FinalizePickedColor()
    {
        StopColorCapture();
        if (TrySampleCursorColor(out byte r, out byte g, out byte b))
        {
            _currentHex = $"#{r:X2}{g:X2}{b:X2}";
            ApplyColorHex(_currentHex);
        }

        if (_engine is not null)
        {
            _engine.MiniToolsState.Update(s =>
            {
                s.LastColorHex = _currentHex;
                s.RecentColors.RemoveAll(x => string.Equals(x, _currentHex, StringComparison.OrdinalIgnoreCase));
                s.RecentColors.Insert(0, _currentHex);
                if (s.RecentColors.Count > 8)
                    s.RecentColors.RemoveRange(8, s.RecentColors.Count - 8);
            });
            RenderRecentColors(_engine.MiniToolsState.GetSnapshot().RecentColors);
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
