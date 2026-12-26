using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Island.Core.Intelligence;
using Island.Core.Utilities;

namespace Island.App.Controls;

public partial class MiniToolsView : UserControl
{
    private UnifiedIntelligenceEngine? _engine;
    private string _activeTab = "Calc";
    private string _lastHex = "#007AFF";
    private string _lastQrSvg = string.Empty;
    private bool _isUpdatingUi;
    private bool _hasHydratedState;
    private DateTime _currencyRefreshedUtc = DateTime.MinValue;
    private bool[,]? _lastQrMatrix;

    public event EventHandler? BackRequested;
    public event EventHandler? CollapseRequested;
    public event EventHandler? ColorPickFinished;

    public bool IsPickingColor { get; private set; }

    private System.Windows.Threading.DispatcherTimer? _toastTimer;

    private void Toast(string message)
    {
        ToastText.Text = message;
        if (_toastTimer is null)
        {
            _toastTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
            _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastText.Text = string.Empty; };
        }
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    public bool HasOpenDropdownPopup =>
        (UnitCategoryCombo?.IsDropDownOpen == true) ||
        (UnitFromCombo?.IsDropDownOpen == true) ||
        (UnitToCombo?.IsDropDownOpen == true) ||
        (CurrFromCombo?.IsDropDownOpen == true) ||
        (CurrToCombo?.IsDropDownOpen == true);

    public MiniToolsView()
    {
        InitializeComponent();
        PopulateCategoryAndUnitCombos("Length", "cm", "m");
        PopulateCurrencyCombos("INR", "USD");
        UpdateManualRateUiState();
        SelectTab("Calc", persist: false);
    }

    public void Initialize(UnifiedIntelligenceEngine engine)
    {
        _engine = engine;
        _hasHydratedState = false;
        RestorePersistedState();
    }

    private void PopulateCategoryAndUnitCombos(string category, string? preferredFrom, string? preferredTo)
    {
        _isUpdatingUi = true;
        try
        {
            if (UnitCategoryCombo.ItemsSource is null)
                UnitCategoryCombo.ItemsSource = MiniToolsEngine.UnitCategories;

            string resolvedCategory = MiniToolsEngine.UnitCategories
                .FirstOrDefault(c => string.Equals(c, category, StringComparison.OrdinalIgnoreCase))
                ?? "Length";
            UnitCategoryCombo.SelectedItem = resolvedCategory;

            var units = MiniToolsEngine.GetUnitsForCategory(resolvedCategory);
            UnitFromCombo.ItemsSource = units;
            UnitToCombo.ItemsSource = units;

            var fromCode = units.FirstOrDefault(u => string.Equals(u.Code, preferredFrom, StringComparison.OrdinalIgnoreCase))?.Code
                ?? units[0].Code;
            var toCode = units.FirstOrDefault(u => string.Equals(u.Code, preferredTo, StringComparison.OrdinalIgnoreCase))?.Code
                ?? (units.Count > 1 ? units[1].Code : units[0].Code);

            UnitFromCombo.SelectedValue = fromCode;
            UnitToCombo.SelectedValue = toCode;
            UpdateUnitCategoryHint(resolvedCategory);
        }
        finally
        {
            _isUpdatingUi = false;
        }
    }

    private void PopulateCurrencyCombos(string? preferredFrom, string? preferredTo)
    {
        _isUpdatingUi = true;
        try
        {
            if (CurrFromCombo.ItemsSource is null)
            {
                CurrFromCombo.ItemsSource = CurrencyExchangeService.SupportedCurrencies;
                CurrToCombo.ItemsSource = CurrencyExchangeService.SupportedCurrencies;
            }

            string fromCode = CurrencyExchangeService.SupportedCurrencies
                .FirstOrDefault(c => string.Equals(c.Code, preferredFrom, StringComparison.OrdinalIgnoreCase))?.Code ?? "INR";
            string toCode = CurrencyExchangeService.SupportedCurrencies
                .FirstOrDefault(c => string.Equals(c.Code, preferredTo, StringComparison.OrdinalIgnoreCase))?.Code ?? "USD";

            CurrFromCombo.SelectedValue = fromCode;
            CurrToCombo.SelectedValue = toCode;
        }
        finally
        {
            _isUpdatingUi = false;
        }
    }

    private void RestorePersistedState()
    {
        if (_engine is null)
            return;

        var snap = _engine.MiniToolsState.GetSnapshot();
        _isUpdatingUi = true;
        try
        {
            CalcInputBox.Text = string.IsNullOrEmpty(snap.LastCalcExpression) ? "(128 * 4) + 32" : snap.LastCalcExpression;
            UnitValueBox.Text = string.IsNullOrEmpty(snap.LastUnitValue) ? "100" : snap.LastUnitValue;

            string inferredCat = MiniToolsEngine.GetUnitCategory(snap.LastUnitFrom)
                ?? (string.IsNullOrWhiteSpace(snap.LastUnitCategory) ? "Length" : snap.LastUnitCategory);
            PopulateCategoryAndUnitCombos(inferredCat, snap.LastUnitFrom, snap.LastUnitTo);

            CurrAmountBox.Text = string.IsNullOrEmpty(snap.LastCurrencyAmount) ? "1000" : snap.LastCurrencyAmount;
            PopulateCurrencyCombos(snap.LastCurrencyFrom, snap.LastCurrencyTo);
            CurrManualCheck.IsChecked = snap.UseManualCurrencyRate;
            CurrManualRateBox.Text = snap.LastManualCurrencyRate;
            UpdateManualRateUiState();

            QrInputBox.Text = string.IsNullOrEmpty(snap.LastQrPayload) ? "https://github.com/ShriShailesh-source/NOTCH-windows" : snap.LastQrPayload;
            _lastHex = string.IsNullOrWhiteSpace(snap.LastColorHex) ? "#007AFF" : snap.LastColorHex;
            ApplyHexDisplay(_lastHex);

            var tab = NormalizeTabKey(snap.ActiveTab);
            SelectTab(tab, persist: false);
            _hasHydratedState = true;
        }
        finally
        {
            _isUpdatingUi = false;
        }

        UpdateCalc(persist: false);
        UpdateUnits(persist: false);
        UpdateCurrency(persist: false);
        RenderQr(persist: false);
    }

    private static string NormalizeTabKey(string? raw)
    {
        return (raw ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "units" => "Units",
            "currency" or "fx" => "Currency",
            "qr" => "Qr",
            "color" => "Color",
            _ => "Calc"
        };
    }

    private const double FullHeight = 436;
    private const double ShortestHeight = 300;

    /// <summary>How tall the current tab needs the island to be.</summary>
    public double PreferredHeight { get; private set; } = FullHeight;

    public event EventHandler? PreferredHeightChanged;

    // Measured after layout, so short tabs such as the unit converter don't leave a blank half
    private void QueueHeightFit() => Dispatcher.BeginInvoke(new Action(FitHeight), System.Windows.Threading.DispatcherPriority.Loaded);

    private void FitHeight()
    {
        if (!IsVisible) return;
        RootGrid.Measure(new Size(472, double.PositiveInfinity));
        double needed = RootGrid.DesiredSize.Height;
        RootGrid.InvalidateMeasure();
        if (needed < 100) return;

        double height = _activeTab == "Calc" ? FullHeight : Math.Clamp(Math.Ceiling(needed + 10), ShortestHeight, FullHeight);
        if (Math.Abs(height - PreferredHeight) < 1.0) return;
        PreferredHeight = height;
        Height = height;
        PreferredHeightChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SelectTab(string tab) => SelectTab(NormalizeTabKey(tab), persist: true);

    private void SelectTab(string tab, bool persist)
    {
        _activeTab = NormalizeTabKey(tab);
        CalcTab.Visibility = _activeTab == "Calc" ? Visibility.Visible : Visibility.Collapsed;
        UnitsTab.Visibility = _activeTab == "Units" ? Visibility.Visible : Visibility.Collapsed;
        CurrencyTab.Visibility = _activeTab == "Currency" ? Visibility.Visible : Visibility.Collapsed;
        QrTab.Visibility = _activeTab == "Qr" ? Visibility.Visible : Visibility.Collapsed;
        ColorTab.Visibility = _activeTab == "Color" ? Visibility.Visible : Visibility.Collapsed;

        HighlightTab(TabCalcBtn, _activeTab == "Calc");
        HighlightTab(TabUnitsBtn, _activeTab == "Units");
        HighlightTab(TabCurrencyBtn, _activeTab == "Currency");
        HighlightTab(TabQrBtn, _activeTab == "Qr");
        HighlightTab(TabColorBtn, _activeTab == "Color");
        QueueHeightFit();

        if (_activeTab == "Currency" && DateTime.UtcNow - _currencyRefreshedUtc > TimeSpan.FromHours(1) && _engine is not null)
        {
            _currencyRefreshedUtc = DateTime.UtcNow;
            _ = RefreshCurrencyRatesAsync();
        }

        if (persist && !_isUpdatingUi)
            _engine?.MiniToolsState.Update(s => s.ActiveTab = _activeTab);
    }

    private static void HighlightTab(Button btn, bool active)
    {
        // Resource references follow the theme even when it is applied after this runs.
        if (active) btn.SetResourceReference(Control.BackgroundProperty, "Brush.ControlHover");
        else btn.Background = Brushes.Transparent;
        btn.SetResourceReference(Control.ForegroundProperty, active ? "Brush.TextPrimary" : "Brush.TextSecondary");
    }

    public void Render()
    {
        if (!_hasHydratedState && _engine is not null)
            RestorePersistedState();

        UpdateCalc(persist: false);
        UpdateUnits(persist: false);
        UpdateCurrency(persist: false);
        RenderQr(persist: false);
        ApplyHexDisplay(_lastHex);
        QueueHeightFit();

        if (_activeTab == "Currency" && DateTime.UtcNow - _currencyRefreshedUtc > TimeSpan.FromHours(1) && _engine is not null)
        {
            _currencyRefreshedUtc = DateTime.UtcNow;
            _ = RefreshCurrencyRatesAsync();
        }
    }

    #region Calculator

    private void UpdateCalc(bool persist = true)
    {
        var expr = CalcInputBox.Text ?? string.Empty;
        var res = MiniToolsEngine.EvaluateMath(expr);
        CalcResultText.Text = res.Success ? res.Display : res.Display;
        CalcResultText.Foreground = res.Success || string.IsNullOrWhiteSpace(expr)
            ? (Brush)Application.Current.Resources["Brush.TextPrimary"]
            : (Brush)Application.Current.Resources["Brush.StatusWarning"];

        if (persist && !_isUpdatingUi)
            _engine?.MiniToolsState.Update(s => s.LastCalcExpression = expr);
    }

    private void InsertCalcToken(string token)
    {
        var current = CalcInputBox.Text ?? string.Empty;
        int selStart = Math.Clamp(CalcInputBox.SelectionStart, 0, current.Length);
        int selLen = Math.Clamp(CalcInputBox.SelectionLength, 0, current.Length - selStart);

        var updated = string.Concat(current.AsSpan(0, selStart), token, current.AsSpan(selStart + selLen));
        CalcInputBox.Text = updated;
        CalcInputBox.Focus();
        CalcInputBox.CaretIndex = selStart + token.Length;
    }

    private void OnCalcKeyClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string token })
            InsertCalcToken(token);
    }

    private void OnCalcBackspaceClicked(object sender, RoutedEventArgs e)
    {
        var current = CalcInputBox.Text ?? string.Empty;
        if (current.Length == 0)
        {
            CalcInputBox.Focus();
            return;
        }

        int selStart = Math.Clamp(CalcInputBox.SelectionStart, 0, current.Length);
        int selLen = Math.Clamp(CalcInputBox.SelectionLength, 0, current.Length - selStart);
        if (selLen > 0)
        {
            CalcInputBox.Text = current.Remove(selStart, selLen);
            CalcInputBox.CaretIndex = selStart;
        }
        else if (selStart > 0)
        {
            CalcInputBox.Text = current.Remove(selStart - 1, 1);
            CalcInputBox.CaretIndex = selStart - 1;
        }
        else if (CalcInputBox.CaretIndex == 0 && !CalcInputBox.IsKeyboardFocused)
        {
            CalcInputBox.Text = current[..^1];
            CalcInputBox.CaretIndex = CalcInputBox.Text.Length;
        }

        CalcInputBox.Focus();
    }

    private void OnCalcClearClicked(object sender, RoutedEventArgs e)
    {
        CalcInputBox.Text = string.Empty;
        CalcInputBox.Focus();
    }

    private void OnCalcEqualsClicked(object sender, RoutedEventArgs e)
    {
        var res = MiniToolsEngine.EvaluateMath(CalcInputBox.Text ?? string.Empty);
        if (res.Success)
            CalcInputBox.Text = res.Value.ToString("R", CultureInfo.InvariantCulture);
        UpdateCalc(persist: true);
        CalcInputBox.Focus();
        CalcInputBox.CaretIndex = CalcInputBox.Text.Length;
    }

    private void OnCalcInputPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            UpdateCalc(persist: true);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            CalcInputBox.Text = string.Empty;
            e.Handled = true;
        }
    }

    private void OnCalcChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingUi) return;
        UpdateCalc(persist: true);
    }

    private void OnCopyCalcClicked(object sender, RoutedEventArgs e)
    {
        var text = CalcResultText.Text;
        if (!string.IsNullOrWhiteSpace(text) && !text.Contains("syntax", StringComparison.OrdinalIgnoreCase))
        {
            Clipboard.SetText(text);
            Toast($"Copied: {text}");
        }
    }

    #endregion

    #region Unit Converter

    private void OnUnitCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingUi) return;
        var cat = UnitCategoryCombo.SelectedItem as string ?? "Length";
        PopulateCategoryAndUnitCombos(cat, null, null);
        UpdateUnits(persist: true);
    }

    private void UpdateUnitCategoryHint(string category)
    {
        UnitHintText.Text = category switch
        {
            "Digital Storage" => "Decimal SI: KB = 1,000 B, MB = 10⁶ B, GB = 10⁹ B · Binary IEC: KiB = 1,024 B, MiB = 1,024² B, GiB = 1,024³ B.",
            "Temperature" => "Exact affine conversion between Celsius (°C), Fahrenheit (°F) and Kelvin (K).",
            "Volume" => "Volume conversions use US customary gallons (3.7854 L) and cups (236.59 mL).",
            _ => $"Converting within {category}. Change input or switch units anytime."
        };
    }

    private void UpdateUnits(bool persist = true)
    {
        if (_isUpdatingUi) return;
        string category = UnitCategoryCombo.SelectedItem as string ?? "Length";
        string from = UnitFromCombo.SelectedValue as string ?? "cm";
        string to = UnitToCombo.SelectedValue as string ?? "m";

        if (!MiniToolsEngine.TryParseFlexibleDouble(UnitValueBox.Text, out double val))
        {
            UnitResultText.Text = string.IsNullOrWhiteSpace(UnitValueBox.Text) ? "Enter a number" : "Enter a valid number";
            return;
        }

        var conv = MiniToolsEngine.ConvertUnit(val, from, to);
        UnitResultText.Text = conv.Formatted;

        if (persist)
        {
            _engine?.MiniToolsState.Update(s =>
            {
                s.LastUnitCategory = category;
                s.LastUnitValue = UnitValueBox.Text ?? "";
                s.LastUnitFrom = from;
                s.LastUnitTo = to;
            });
        }
    }

    private void OnUnitChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        UpdateUnits(persist: true);
    }

    private void OnClearUnitValueClicked(object sender, RoutedEventArgs e)
    {
        UnitValueBox.Text = string.Empty;
        UnitValueBox.Focus();
    }

    private void OnSwapUnitsClicked(object sender, RoutedEventArgs e)
    {
        _isUpdatingUi = true;
        try
        {
            var a = UnitFromCombo.SelectedValue;
            var b = UnitToCombo.SelectedValue;
            UnitFromCombo.SelectedValue = b;
            UnitToCombo.SelectedValue = a;
        }
        finally
        {
            _isUpdatingUi = false;
        }
        UpdateUnits(persist: true);
    }

    private void OnCopyUnitResultClicked(object sender, RoutedEventArgs e)
    {
        var text = UnitResultText.Text;
        if (!string.IsNullOrWhiteSpace(text) && !text.Contains("Enter ", StringComparison.OrdinalIgnoreCase))
        {
            Clipboard.SetText(text);
            Toast($"Copied: {text}");
        }
    }

    #endregion

    #region Currency Converter (FX)

    public async Task RefreshCurrencyRatesAsync()
    {
        if (_engine is null)
            return;

        CurrRefreshBtn.IsEnabled = false;
        CurrStatusText.Text = "Fetching live FX rates from open.er-api.com...";
        try
        {
            var (_, msg) = await _engine.Currency.RefreshRatesAsync();
            if (Dispatcher.CheckAccess())
            {
                UpdateCurrency(persist: false);
                if (CurrManualCheck.IsChecked != true && msg.Contains("unavailable", StringComparison.OrdinalIgnoreCase))
                    CurrStatusText.Text = msg;
            }
            else
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    UpdateCurrency(persist: false);
                    if (CurrManualCheck.IsChecked != true && msg.Contains("unavailable", StringComparison.OrdinalIgnoreCase))
                        CurrStatusText.Text = msg;
                });
            }
        }
        finally
        {
            if (Dispatcher.CheckAccess())
                CurrRefreshBtn.IsEnabled = true;
            else
                await Dispatcher.InvokeAsync(() => CurrRefreshBtn.IsEnabled = true);
        }
    }

    private void UpdateManualRateUiState()
    {
        bool manual = CurrManualCheck.IsChecked == true;
        CurrManualRateBox.IsEnabled = manual;
        CurrManualRateBox.Opacity = manual ? 1.0 : 0.55;
    }

    private void UpdateCurrency(bool persist = true)
    {
        if (_isUpdatingUi) return;

        string from = CurrFromCombo.SelectedValue as string ?? "INR";
        string to = CurrToCombo.SelectedValue as string ?? "USD";
        bool useManual = CurrManualCheck.IsChecked == true;

        if (!MiniToolsEngine.TryParseFlexibleDouble(CurrAmountBox.Text, out double amount))
        {
            CurrResultText.Text = string.IsNullOrWhiteSpace(CurrAmountBox.Text) ? "Enter amount" : "Enter a valid number";
            CurrRateLineText.Text = "Waiting for valid amount";
            return;
        }

        double? manualRate = null;
        if (useManual)
        {
            if (!MiniToolsEngine.TryParseFlexibleDouble(CurrManualRateBox.Text, out double parsedRate) || parsedRate <= 0)
            {
                CurrResultText.Text = "Enter manual rate";
                CurrRateLineText.Text = $"Enter positive rate for 1 {from} = ? {to}";
                CurrStatusText.Text = "Manual mode active — enter rate above.";
                if (persist) PersistCurrencyState(from, to, useManual);
                return;
            }
            manualRate = parsedRate;
        }

        var svc = _engine?.Currency ?? new CurrencyExchangeService();
        var conv = svc.Convert(amount, from, to, manualRate);

        if (!conv.Success)
        {
            CurrResultText.Text = "Rate unavailable";
            CurrRateLineText.Text = $"No live or cached rate for {from} → {to}";
            CurrStatusText.Text = conv.StatusBanner;
            CurrResultText.Foreground = (Brush)Application.Current.Resources["Brush.StatusWarning"];
        }
        else
        {
            CurrResultText.Text = conv.FormattedResult;
            CurrResultText.Foreground = (Brush)Application.Current.Resources["Brush.TextPrimary"];
            CurrRateLineText.Text = conv.EffectiveRate.HasValue
                ? $"1 {from} = {conv.EffectiveRate.Value.ToString("0.######", CultureInfo.InvariantCulture)} {to}"
                : $"1 {from} → {to}";
            CurrStatusText.Text = conv.IsManualRate
                ? "Using your own rate. Untick Manual rate to go back to live rates."
                : conv.StatusBanner;
            CurrStatusText.Foreground = conv.IsManualRate
                ? (Brush)Application.Current.Resources["Brush.StatusWarning"]
                : (Brush)Application.Current.Resources["Brush.TextMuted"];
        }

        if (persist)
            PersistCurrencyState(from, to, useManual);
    }

    private void PersistCurrencyState(string from, string to, bool useManual)
    {
        _engine?.MiniToolsState.Update(s =>
        {
            s.LastCurrencyAmount = CurrAmountBox.Text ?? "";
            s.LastCurrencyFrom = from;
            s.LastCurrencyTo = to;
            s.UseManualCurrencyRate = useManual;
            s.LastManualCurrencyRate = CurrManualRateBox.Text ?? "";
        });
    }

    private void OnCurrencyChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingUi) return;
        UpdateCurrency(persist: true);
    }

    private void OnClearCurrencyAmountClicked(object sender, RoutedEventArgs e)
    {
        CurrAmountBox.Text = string.Empty;
        CurrAmountBox.Focus();
    }

    private void OnSwapCurrencyClicked(object sender, RoutedEventArgs e)
    {
        _isUpdatingUi = true;
        try
        {
            var a = CurrFromCombo.SelectedValue;
            var b = CurrToCombo.SelectedValue;
            CurrFromCombo.SelectedValue = b;
            CurrToCombo.SelectedValue = a;
        }
        finally
        {
            _isUpdatingUi = false;
        }
        UpdateCurrency(persist: true);
    }

    private void OnManualRateToggled(object sender, RoutedEventArgs e)
    {
        UpdateManualRateUiState();
        if (_isUpdatingUi) return;
        UpdateCurrency(persist: true);
        if (CurrManualCheck.IsChecked == true)
            CurrManualRateBox.Focus();
    }

    private void OnRefreshCurrencyClicked(object sender, RoutedEventArgs e)
    {
        if (CurrManualCheck.IsChecked == true)
        {
            _isUpdatingUi = true;
            CurrManualCheck.IsChecked = false;
            UpdateManualRateUiState();
            _isUpdatingUi = false;
            _engine?.MiniToolsState.Update(s => s.UseManualCurrencyRate = false);
            UpdateCurrency(persist: true);
        }
        _ = RefreshCurrencyRatesAsync();
    }

    private void OnCopyCurrencyResultClicked(object sender, RoutedEventArgs e)
    {
        var text = CurrResultText.Text;
        if (!string.IsNullOrWhiteSpace(text) &&
            !text.Contains("Enter ", StringComparison.OrdinalIgnoreCase) &&
            !text.Contains("unavailable", StringComparison.OrdinalIgnoreCase))
        {
            Clipboard.SetText(text);
            Toast($"Copied: {text}");
        }
    }

    #endregion

    #region QR & Color

    private void RenderQr(bool persist = true)
    {
        if (_isUpdatingUi) return;
        var text = QrInputBox.Text ?? string.Empty;
        QrPreviewHost.Children.Clear();

        var qr = MiniToolsEngine.TryGenerateQrMatrix(text);
        if (!qr.Success)
        {
            _lastQrSvg = string.Empty;
            _lastQrMatrix = null;
            QrStatusText.Text = qr.StatusText;
            CopyQrSvgBtn.IsEnabled = CopyQrImageBtn.IsEnabled = false;
            QrPreviewHost.Children.Add(new TextBlock
            {
                Text = "Enter valid\ntext/URL",
                FontSize = 10,
                TextAlignment = TextAlignment.Center,
                Foreground = Brushes.Gray,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            return;
        }

        _lastQrSvg = MiniToolsEngine.QrMatrixToSvg(qr.Matrix);
        _lastQrMatrix = qr.Matrix;
        QrStatusText.Text = qr.StatusText;
        CopyQrSvgBtn.IsEnabled = CopyQrImageBtn.IsEnabled = true;

        int n = qr.Matrix.GetLength(0);
        double cell = 118.0 / (n + 8);
        var canvas = new Canvas { Width = 118, Height = 118, Background = Brushes.White };
        for (int r = 0; r < n; r++)
        {
            for (int c = 0; c < n; c++)
            {
                if (!qr.Matrix[r, c]) continue;
                var rect = new Rectangle { Width = Math.Ceiling(cell), Height = Math.Ceiling(cell), Fill = Brushes.Black };
                Canvas.SetLeft(rect, (c + 4) * cell);
                Canvas.SetTop(rect, (r + 4) * cell);
                canvas.Children.Add(rect);
            }
        }
        QrPreviewHost.Children.Add(canvas);

        if (persist)
            _engine?.MiniToolsState.Update(s => s.LastQrPayload = text);
    }

    private void OnQrChanged(object sender, TextChangedEventArgs e)
    {
        if (_isUpdatingUi) return;
        RenderQr(persist: true);
    }

    private void OnClearQrClicked(object sender, RoutedEventArgs e)
    {
        QrInputBox.Text = string.Empty;
        QrInputBox.Focus();
    }

    private void OnCopyQrSvgClicked(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_lastQrSvg))
        {
            Clipboard.SetText(_lastQrSvg);
            Toast("Copied as SVG");
        }
    }

    private void OnCopyQrImageClicked(object sender, RoutedEventArgs e)
    {
        if (_lastQrMatrix is null) return;
        const int scale = 8, quiet = 4;
        int n = _lastQrMatrix.GetLength(0);
        int size = (n + quiet * 2) * scale;
        var pixels = new byte[size * size * 4];
        Array.Fill(pixels, (byte)255);
        for (int y = 0; y < n * scale; y++)
        for (int x = 0; x < n * scale; x++)
        {
            if (!_lastQrMatrix[y / scale, x / scale]) continue;
            int i = ((y + quiet * scale) * size + x + quiet * scale) * 4;
            pixels[i] = pixels[i + 1] = pixels[i + 2] = 0;
        }
        Clipboard.SetImage(System.Windows.Media.Imaging.BitmapSource.Create(
            size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4));
        Toast("Copied QR image");
    }

    private async void OnPickScreenColorClicked(object sender, RoutedEventArgs e)
    {
        if (IsPickingColor) return;
        IsPickingColor = true;
        try
        {
            Toast("Point at any colour, picking in 2s");
            await Task.Delay(2000);
            PickColorUnderCursor();
        }
        finally
        {
            IsPickingColor = false;
            ColorPickFinished?.Invoke(this, EventArgs.Empty);
        }
    }

    private void PickColorUnderCursor()
    {
        if (GetCursorPos(out var pt))
        {
            IntPtr hdc = GetDC(IntPtr.Zero);
            if (hdc == IntPtr.Zero) return;
            try
            {
                uint pixel = GetPixel(hdc, pt.X, pt.Y);
                if (pixel == 0xFFFFFFFF) return;
                byte r = (byte)(pixel & 0xFF);
                byte g = (byte)((pixel >> 8) & 0xFF);
                byte b = (byte)((pixel >> 16) & 0xFF);
                ApplyHexDisplay($"#{r:X2}{g:X2}{b:X2}");
                _engine?.MiniToolsState.Update(s => s.LastColorHex = _lastHex);
                Toast($"Picked {_lastHex}");
            }
            finally
            {
                _ = ReleaseDC(IntPtr.Zero, hdc);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct { public int X; public int Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out PointStruct lpPoint);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int nXPos, int nYPos);

    private void ApplyHexDisplay(string hex)
    {
        _lastHex = hex;
        ColorHexText.Text = hex;
        try
        {
            var col = (Color)ColorConverter.ConvertFromString(hex);
            ColorSwatch.Background = new SolidColorBrush(col);
            ColorRgbText.Text = $"RGB({col.R}, {col.G}, {col.B})";
            ColorHslText.Text = ToHsl(col.R, col.G, col.B);
        }
        catch { }
    }

    private static string ToHsl(byte rByte, byte gByte, byte bByte)
    {
        double r = rByte / 255.0, g = gByte / 255.0, b = bByte / 255.0;
        double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b));
        double h = 0, s, l = (max + min) / 2.0;
        if (Math.Abs(max - min) > 1e-6)
        {
            double d = max - min;
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
            h = max == r ? (g - b) / d + (g < b ? 6 : 0) : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h /= 6.0;
        }
        else s = 0;

        return $"HSL({Math.Round(h * 360)}°, {Math.Round(s * 100)}%, {Math.Round(l * 100)}%)";
    }

    private void OnCopyHexClicked(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_lastHex);
        Toast($"Copied {_lastHex}");
    }

    #endregion

    private void OnTabClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string t }) SelectTab(t, persist: true);
    }

    private void OnBackClicked(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void OnCollapseClicked(object sender, RoutedEventArgs e) => CollapseRequested?.Invoke(this, EventArgs.Empty);
}
