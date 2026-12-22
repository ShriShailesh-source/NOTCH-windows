using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Island.App.Controls;
using Island.App.Themes;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.Utilities;
using Xunit;

namespace Island.Tests;

public sealed class MiniToolsInteractionTests
{
    private static void RunOnStaWithAppResources(Action action)
    {
        Exception? captured = null;
        using var done = new ManualResetEventSlim(false);
        var thread = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.Resources.MergedDictionaries.Add(new ResourceDictionary
                    {
                        Source = new Uri("pack://application:,,,/ISLAND;component/Themes/SharedStyles.xaml", UriKind.Absolute)
                    });
                    var def = new AppSettings();
                    ThemePalette.ForTheme(def.Theme, def.Accent, def.Opacity)
                        .ApplyToResourceDictionary(app.Resources);
                }

                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
            finally
            {
                Dispatcher.CurrentDispatcher.InvokeShutdown();
                done.Set();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(done.Wait(TimeSpan.FromSeconds(20)), "STA UI test timed out");
        if (captured is not null)
            throw new InvalidOperationException("STA UI test failed", captured);
    }

    private static void ClickButton(Button btn)
        => btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static IEnumerable<Button> FindButtons(DependencyObject root)
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is Button b)
                yield return b;
            foreach (var nested in FindButtons(child))
                yield return nested;
        }
    }

    [Fact]
    public void CalculatorEngine_EvaluatesStandardScientificPercentAndErrors()
    {
        Assert.Equal(1050.0, MiniToolsEngine.EvaluateMath("125 * 8 + 50").Value);
        Assert.Equal("1050", MiniToolsEngine.EvaluateMath("125 * 8 + 50").Display);
        Assert.Equal(50.0, MiniToolsEngine.EvaluateMath("250 / 5").Value);
        Assert.Equal(20.0, MiniToolsEngine.EvaluateMath("sqrt(144) + 2 ^ 3").Value);
        Assert.Equal(30.0, MiniToolsEngine.EvaluateMath("200 * 15%").Value);
        Assert.Equal(1.0, MiniToolsEngine.EvaluateMath("10 % 3").Value);
        Assert.Equal(14.0, MiniToolsEngine.EvaluateMath("2(3 + 4)").Value);
        Assert.Equal(9.0, MiniToolsEngine.EvaluateMath("√81").Value);
        Assert.Equal(1.0, MiniToolsEngine.EvaluateMath("sind(90)").Value, precision: 6);
        Assert.Equal(4.0, MiniToolsEngine.EvaluateMath("min(12, 4, 9)").Value);
        Assert.Equal(12.0, MiniToolsEngine.EvaluateMath("max(12, 4, 9)").Value);
        Assert.Equal(2.0, MiniToolsEngine.EvaluateMath("sin(0) + cos(0) + ln(e)").Value, precision: 6);

        var divZero = MiniToolsEngine.EvaluateMath("10 / 0");
        Assert.False(divZero.Success);
        Assert.Contains("zero", divZero.Display, StringComparison.OrdinalIgnoreCase);

        var negSqrt = MiniToolsEngine.EvaluateMath("sqrt(-4)");
        Assert.False(negSqrt.Success);
        Assert.Contains("negative", negSqrt.Display, StringComparison.OrdinalIgnoreCase);

        var unclosed = MiniToolsEngine.EvaluateMath("(2 + 3");
        Assert.False(unclosed.Success);
        Assert.Contains("parenthesis", unclosed.Display, StringComparison.OrdinalIgnoreCase);

        var unknown = MiniToolsEngine.EvaluateMath("unknownfn(5)");
        Assert.False(unknown.Success);
    }

    [Fact]
    public void UnitConverter_AllEightCategoriesAndDecimalVsBinaryStorageAreAccurate()
    {
        Assert.Equal(8, MiniToolsEngine.UnitCategories.Count);

        // 1. Length
        Assert.Equal(1.0, MiniToolsEngine.ConvertUnit(100, "cm", "m").Result, precision: 6);
        Assert.Equal(0.25, MiniToolsEngine.ConvertUnit(250, "m", "km").Result, precision: 6);
        Assert.Equal(3.0, MiniToolsEngine.ConvertUnit(1, "yd", "ft").Result, precision: 6);

        // 2. Weight
        Assert.Equal(2500.0, MiniToolsEngine.ConvertUnit(2.5, "t", "kg").Result, precision: 4);
        Assert.Equal(1.0, MiniToolsEngine.ConvertUnit(16, "oz", "lb").Result, precision: 4);

        // 3. Temperature
        Assert.Equal(212.0, MiniToolsEngine.ConvertUnit(100, "C", "F").Result, precision: 4);
        Assert.Equal(0.0, MiniToolsEngine.ConvertUnit(32, "F", "C").Result, precision: 4);
        Assert.Equal(273.15, MiniToolsEngine.ConvertUnit(0, "C", "K").Result, precision: 4);

        // 4. Speed
        Assert.Equal(10.0, MiniToolsEngine.ConvertUnit(36, "km/h", "m/s").Result, precision: 6);
        Assert.Equal(36.0, MiniToolsEngine.ConvertUnit(10, "m/s", "km/h").Result, precision: 6);
        Assert.Equal(96.56064, MiniToolsEngine.ConvertUnit(60, "mph", "km/h").Result, precision: 4);

        // 5. Volume
        Assert.Equal(1000.0, MiniToolsEngine.ConvertUnit(1, "L", "mL").Result, precision: 4);
        Assert.Equal(3.785412, MiniToolsEngine.ConvertUnit(1, "gal", "L").Result, precision: 5);

        // 6. Area
        Assert.Equal(1_000_000.0, MiniToolsEngine.ConvertUnit(1, "km²", "m²").Result, precision: 2);
        Assert.Equal(43560.0, MiniToolsEngine.ConvertUnit(1, "acre", "ft²").Result, precision: 1);

        // 7. Time
        Assert.Equal(86400.0, MiniToolsEngine.ConvertUnit(1, "day", "sec").Result, precision: 2);

        // 8. Digital Storage: distinct Decimal SI vs Binary IEC
        Assert.Equal(1000.0, MiniToolsEngine.ConvertUnit(1, "KB", "B").Result, precision: 6);
        Assert.Equal(1024.0, MiniToolsEngine.ConvertUnit(1, "KiB", "B").Result, precision: 6);
        Assert.Equal(1000.0, MiniToolsEngine.ConvertUnit(1, "GB", "MB").Result, precision: 6);
        Assert.Equal(1024.0, MiniToolsEngine.ConvertUnit(1, "GiB", "MiB").Result, precision: 6);

        // Cross-category rejection
        Assert.False(MiniToolsEngine.ConvertUnit(10, "m", "kg").Success);
    }

    [Fact]
    public async Task CurrencyService_LiveStaleOfflineAndManualRateFallbackWorkHonestly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"island_fx_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string cacheFile = Path.Combine(tempDir, "fx.json");
        var fakeNow = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

        try
        {
            // 1. Offline uncached never invents rates
            using var offlineSvc = new CurrencyExchangeService(
                cacheFile,
                _ => throw new HttpRequestException("No network"),
                () => fakeNow);

            var uncached = offlineSvc.Convert(1000, "INR", "USD");
            Assert.False(uncached.Success);
            Assert.Equal(CurrencyRateStatus.Unavailable, uncached.Status);

            // 2. Manual fallback works cleanly when offline
            var manualRes = offlineSvc.Convert(1000, "INR", "USD", manualRate: 0.012);
            Assert.True(manualRes.Success);
            Assert.True(manualRes.IsManualRate);
            Assert.Equal(12.0, manualRes.ConvertedAmount, precision: 4);

            // 3. Live FX JSON payload parsing + conversion across all supported currencies
            string payload = JsonSerializer.Serialize(new
            {
                result = "success",
                time_last_update_unix = fakeNow.ToUnixTimeSeconds(),
                rates = new Dictionary<string, double>
                {
                    ["USD"] = 1.0,
                    ["INR"] = 85.0,
                    ["EUR"] = 0.92,
                    ["GBP"] = 0.78,
                    ["JPY"] = 155.0,
                    ["SGD"] = 1.34,
                    ["AED"] = 3.6725
                }
            });

            using var liveSvc = new CurrencyExchangeService(
                cacheFile,
                _ => Task.FromResult(payload),
                () => fakeNow);

            var (ok, _) = await liveSvc.RefreshRatesAsync();
            Assert.True(ok);
            Assert.Equal(CurrencyRateStatus.Live, liveSvc.CurrentStatus);

            var inrToUsd = liveSvc.Convert(850, "INR", "USD");
            Assert.True(inrToUsd.Success);
            Assert.Equal(10.0, inrToUsd.ConvertedAmount, precision: 4);
            Assert.Equal(CurrencyRateStatus.Live, inrToUsd.Status);

            var eurToAed = liveSvc.Convert(100, "EUR", "AED");
            Assert.True(eurToAed.Success);
            Assert.Equal(100.0 * (3.6725 / 0.92), eurToAed.ConvertedAmount, precision: 4);

            // 4. Reload cache offline > 24h later marks CachedStale explicitly
            using var staleSvc = new CurrencyExchangeService(
                cacheFile,
                _ => throw new HttpRequestException("Offline"),
                () => fakeNow.AddHours(30));
            var staleRes = staleSvc.Convert(850, "INR", "USD");
            Assert.True(staleRes.Success);
            Assert.Equal(CurrencyRateStatus.CachedStale, staleRes.Status);
            Assert.Contains("stale", staleRes.StatusBanner, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void MiniToolsView_RealControlsAreEditableAndPersistAcrossReopen()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"island_mt_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            RunOnStaWithAppResources(() =>
            {
                var router = new AgentEventRouter(new AgentHistoryService(Path.Combine(tempDir, "hist.json")));
                using var engine = new UnifiedIntelligenceEngine(router, new AppSettings(), Path.Combine(tempDir, "memory.json"));

                var view = new MiniToolsView();
                view.Initialize(engine);
                view.Measure(new Size(472, 428));
                view.Arrange(new Rect(0, 0, 472, 428));
                view.ApplyTemplate();
                view.UpdateLayout();

                // 1. All input controls must be genuinely editable & focusable
                Assert.False(view.CalcInputBox.IsReadOnly);
                Assert.True(view.CalcInputBox.Focusable);
                Assert.False(view.UnitValueBox.IsReadOnly);
                Assert.True(view.UnitValueBox.Focusable);
                Assert.False(view.CurrAmountBox.IsReadOnly);
                Assert.False(view.CurrManualRateBox.IsReadOnly);
                Assert.False(view.QrInputBox.IsReadOnly);

                // 2. Calculator typing + replacement + Clear + Keypad buttons
                view.CalcInputBox.Text = "125 * 8 + 50";
                Assert.Equal("1050", view.CalcResultText.Text);

                view.CalcInputBox.Text = "250 / 5";
                Assert.Equal("50", view.CalcResultText.Text);

                var allButtons = FindButtons(view).ToList();
                var clearBtn = allButtons.First(b => Equals(b.Content, "C"));
                ClickButton(clearBtn);
                Assert.Equal(string.Empty, view.CalcInputBox.Text);

                ClickButton(allButtons.First(b => Equals(b.Content, "9")));
                ClickButton(allButtons.First(b => Equals(b.Content, "×")));
                ClickButton(allButtons.First(b => Equals(b.Content, "6")));
                ClickButton(allButtons.First(b => Equals(b.Content, "=")));
                Assert.Equal("9*6", view.CalcInputBox.Text);
                Assert.Equal("54", view.CalcResultText.Text);

                var backspaceBtn = allButtons.First(b => Equals(b.Content, "⌫"));
                ClickButton(backspaceBtn);
                Assert.Equal("9*", view.CalcInputBox.Text);
                ClickButton(allButtons.First(b => Equals(b.Content, "7")));
                Assert.Equal("63", view.CalcResultText.Text);

                // 3. Unit Converter: switch category & units, edit numbers repeatedly, swap
                view.SelectTab("Units");
                view.UnitCategoryCombo.SelectedItem = "Length";
                view.UnitFromCombo.SelectedValue = "cm";
                view.UnitToCombo.SelectedValue = "m";
                view.UnitValueBox.Text = "100";
                Assert.Equal("1 m", view.UnitResultText.Text);

                view.UnitFromCombo.SelectedValue = "m";
                view.UnitToCombo.SelectedValue = "km";
                view.UnitValueBox.Text = "250";
                Assert.Equal("0.25 km", view.UnitResultText.Text);

                var swapBtn = FindButtons(view.UnitsTab).First(b => Equals(b.Content, "⇄"));
                ClickButton(swapBtn);
                Assert.Equal("km", view.UnitFromCombo.SelectedValue);
                Assert.Equal("m", view.UnitToCombo.SelectedValue);
                Assert.Equal("250000 m", view.UnitResultText.Text);

                // Verify Temperature & Digital Storage
                view.UnitCategoryCombo.SelectedItem = "Temperature";
                view.UnitFromCombo.SelectedValue = "C";
                view.UnitToCombo.SelectedValue = "F";
                view.UnitValueBox.Text = "100";
                Assert.Equal("212 °F", view.UnitResultText.Text);

                view.UnitCategoryCombo.SelectedItem = "Digital Storage";
                view.UnitFromCombo.SelectedValue = "KiB";
                view.UnitToCombo.SelectedValue = "B";
                view.UnitValueBox.Text = "1";
                Assert.Equal("1024 B", view.UnitResultText.Text);

                view.UnitFromCombo.SelectedValue = "KB";
                Assert.Equal("1000 B", view.UnitResultText.Text);

                // Clear input via Clear button & type new number
                ClickButton(view.UnitClearBtn);
                Assert.Equal(string.Empty, view.UnitValueBox.Text);
                view.UnitValueBox.Text = "42";
                Assert.Equal("42000 B", view.UnitResultText.Text);

                // 4. Currency tab: manual rate fallback + Refresh Live exits manual override cleanly
                view.SelectTab("Currency");
                view.CurrFromCombo.SelectedValue = "INR";
                view.CurrToCombo.SelectedValue = "USD";
                view.CurrAmountBox.Text = "1000";
                view.CurrManualCheck.IsChecked = true;
                view.CurrManualRateBox.Text = "0.012";
                Assert.Contains("12.00 USD", view.CurrResultText.Text, StringComparison.Ordinal);

                // Clicking Refresh Live exits manual override automatically
                ClickButton(view.CurrRefreshBtn);
                Assert.False(view.CurrManualCheck.IsChecked == true);
                Assert.False(engine.MiniToolsState.GetSnapshot().UseManualCurrencyRate);

                // 5. Reopen persistence preserves user state & keeps controls editable
                var reopened = new MiniToolsView();
                reopened.Initialize(engine);
                Assert.Equal("9*7", reopened.CalcInputBox.Text);
                Assert.Equal("63", reopened.CalcResultText.Text);
                Assert.Equal("42", reopened.UnitValueBox.Text);
                Assert.Equal("1000", reopened.CurrAmountBox.Text);
                Assert.False(reopened.CalcInputBox.IsReadOnly);
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
