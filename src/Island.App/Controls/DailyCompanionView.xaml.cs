using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Island.Core.Companion;
using Island.Core.Intelligence;
using Island.Core.Models;
using Island.Core.Services;

namespace Island.App.Controls;

public partial class DailyCompanionView : UserControl
{
    private UnifiedIntelligenceEngine? _engine;
    private CalendarService? _calendar;
    private SettingsService? _settingsService;
    private LiveActivityService? _liveActivity;

    private string? _editingNoteId;
    private bool _editingNotePinned = true;
    private TaskPriorityLevel _newTaskPriority = TaskPriorityLevel.Normal;
    private readonly Stopwatch _stopwatch = new();
    private CancellationTokenSource? _weatherCts;

    public event EventHandler? BackRequested;
    public event EventHandler? CollapseRequested;

    public DailyCompanionView()
    {
        InitializeComponent();
    }

    public void Initialize(
        UnifiedIntelligenceEngine engine,
        CalendarService calendar,
        SettingsService settingsService,
        LiveActivityService liveActivity)
    {
        _engine = engine;
        _calendar = calendar;
        _settingsService = settingsService;
        _liveActivity = liveActivity;
        SyncWeatherCity();
    }

    private string? _shownCity;

    // Picks up a city changed in Settings without overwriting one being typed here
    private void SyncWeatherCity()
    {
        var city = _settingsService!.Current.WeatherLocationQuery;
        if (city == _shownCity) return;
        _shownCity = city;
        WeatherCityBox.Text = city;
    }

    private const double FullHeight = 428;
    private const double ShortestHeight = 220;

    public double PreferredHeight { get; private set; } = FullHeight;

    public event EventHandler? PreferredHeightChanged;

    private void QueueHeightFit() => Dispatcher.BeginInvoke(new Action(FitHeight), System.Windows.Threading.DispatcherPriority.Loaded);

    private void FitHeight()
    {
        if (!IsVisible) return;
        double height = FullHeight;
        if (BriefingTab.Visibility != Visibility.Visible)
        {
            RootGrid.Measure(new Size(492, double.PositiveInfinity));
            height = Math.Clamp(Math.Ceiling(RootGrid.DesiredSize.Height + 8), ShortestHeight, FullHeight);
            RootGrid.InvalidateMeasure();
        }
        if (Math.Abs(height - PreferredHeight) < 1.0) return;
        PreferredHeight = height;
        Height = height;
        PreferredHeightChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SelectTab(string tab)
    {
        BriefingTab.Visibility = tab == "briefing" ? Visibility.Visible : Visibility.Collapsed;
        TasksTab.Visibility = tab == "tasks" ? Visibility.Visible : Visibility.Collapsed;
        NotesTab.Visibility = tab == "notes" ? Visibility.Visible : Visibility.Collapsed;
        ClocksTab.Visibility = tab == "clocks" ? Visibility.Visible : Visibility.Collapsed;
        HighlightTabs();
        Render();
    }

    public void Render()
    {
        if (_engine is null || _calendar is null || _settingsService is null || _liveActivity is null)
            return;

        QueueHeightFit(); // runs once the lists below have been filled
        HighlightTabs();
        SyncWeatherCity();
        var s = _settingsService.Current;
        WeatherUnitBtn.Content = $"°{s.WeatherTemperatureUnit}";

        if (BriefingTab.Visibility == Visibility.Visible)
        {
            RenderBriefing(s);
        }
        else if (TasksTab.Visibility == Visibility.Visible)
        {
            RenderTasks();
        }
        else if (NotesTab.Visibility == Visibility.Visible)
        {
            RenderNotes();
        }
        else
        {
            RenderClocks(s);
        }
    }

    public void TickClocks()
    {
        if (Visibility != Visibility.Visible || ClocksTab.Visibility != Visibility.Visible)
            return;
        LocalClockText.Text = ClockFormat.Long(DateTime.Now);
        if (_stopwatch.IsRunning || _stopwatch.Elapsed > TimeSpan.Zero)
        {
            var e = _stopwatch.Elapsed;
            StopwatchText.Text = $"Stopwatch: {(int)e.TotalMinutes:D2}:{e.Seconds:D2}.{e.Milliseconds / 100}";
        }
    }

    private void RenderBriefing(AppSettings s)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        var todayEvents = _calendar!.GetUpcomingEvents()
            .Where(e => DateOnly.FromDateTime(e.StartTime.LocalDateTime) == today)
            .ToList();

        var wx = _engine!.Weather.Current;
        // The request time is remembered because a finished refresh renders this tab again.
        if (!string.IsNullOrWhiteSpace(s.WeatherLocationQuery) && s.WeatherEnabled &&
            (s.WeatherLocationQuery != _lastWeatherQuery || DateTime.UtcNow - _lastWeatherRequestUtc > TimeSpan.FromMinutes(25)))
        {
            _lastWeatherQuery = s.WeatherLocationQuery;
            _lastWeatherRequestUtc = DateTime.UtcNow;
            _ = RefreshWeatherAsync();
        }

        var briefing = _engine.Companion.BuildDailyBriefing(s, wx, todayEvents, _liveActivity!.GetSnapshot());
        BriefingGreetingText.Text = briefing.Greeting;
        BriefingDateText.Text = briefing.FormattedDate;

        // Render Weather Card
        var unit = s.WeatherTemperatureUnit;
        bool night = IsNight(wx);
        if (wx.TemperatureC.HasValue)
        {
            WeatherPrimaryText.Text = Degrees(wx.TemperatureC, unit);
            WeatherConditionText.Text = wx.ConditionLabel;
            WeatherCityButton.Content = wx.LocationDisplayName;
            WeatherDetailText.Text = $"Feels like {Degrees(wx.FeelsLikeC, unit)}  ·  Wind {wx.WindSpeedKmh:0} km/h  ·  Humidity {wx.HumidityPercent}%";
            WeatherMetaRightText.Text = wx.Status == WeatherStatus.Live ? $"Updated {ClockFormat.Short(wx.LastUpdatedUtc?.LocalDateTime)}" : wx.Status.ToString();
        }
        else
        {
            bool noCity = wx.Status == WeatherStatus.Unconfigured;
            WeatherPrimaryText.Text = string.Empty;
            WeatherConditionText.Text = wx.Status == WeatherStatus.Disabled ? "Weather is off" : noCity ? "Add your city to see the weather" : "No weather yet";
            WeatherCityButton.Content = s.WeatherLocationQuery;
            WeatherDetailText.Text = noCity ? string.Empty : wx.StatusDetail;
            WeatherMetaRightText.Text = string.Empty;
            if (noCity)
                CityEditor.Visibility = Visibility.Visible;
        }

        // Without a reading, drop the empty icon and number so the text starts at the card's edge
        bool hasReading = wx.TemperatureC.HasValue;
        WeatherIconHost.Visibility = WeatherPrimaryText.Visibility = hasReading ? Visibility.Visible : Visibility.Collapsed;
        WeatherTextStack.Margin = new Thickness(hasReading ? 14 : -6, 0, 0, 0);
        WeatherCityButton.Visibility = string.IsNullOrWhiteSpace(WeatherCityButton.Content as string) ? Visibility.Collapsed : Visibility.Visible;
        WeatherDetailText.Visibility = string.IsNullOrEmpty(WeatherDetailText.Text) ? Visibility.Collapsed : Visibility.Visible;

        int code = wx.Daily.Count > 0 ? wx.Daily[0].WeatherCode : 3;
        if (wx.Hourly.Count > 0)
            code = wx.Hourly.OrderBy(h => Math.Abs((h.TimeLocal - DateTimeOffset.Now).TotalMinutes)).First().WeatherCode;
        // The label is what the sentence above says, so the icon follows it when the two differ
        if (wx.ConditionLabel == "Partly cloudy") code = 2;
        else if (wx.ConditionLabel == "Clear sky") code = 0;
        else if (wx.ConditionLabel == "Overcast") code = 3;
        WeatherIconHost.Content = wx.TemperatureC.HasValue ? MakeWeatherIcon(code, night, 44) : null;
        if (_look is { HasOwnSky: true })
            WeatherCard.SetResourceReference(Border.BackgroundProperty, "Brush.Composer");
        else
            WeatherCard.Background = SkyTint(wx.TemperatureC.HasValue ? code : 3, night);

        WeatherForecastStrip.Children.Clear();
        foreach (var day in wx.Daily.Take(4))
        {
            var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
            sp.Children.Add(new TextBlock
            {
                Text = day.Date == today ? "Today" : day.Date.ToString("ddd"),
                Style = (Style)FindResource("Type.Caption"),
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            var icon = MakeWeatherIcon(day.WeatherCode, false, 22);
            icon.Margin = new Thickness(0, 3, 0, 3);
            sp.Children.Add(icon);
            var temps = new TextBlock { Style = (Style)FindResource("Type.Caption"), FontSize = 12 };
            temps.Inlines.Add(new System.Windows.Documents.Run(Degrees(day.TempMaxC, unit))
            {
                Foreground = (Brush)FindResource("Brush.TextPrimary")
            });
            temps.Inlines.Add(new System.Windows.Documents.Run("  " + Degrees(day.TempMinC, unit)));
            sp.Children.Add(temps);
            WeatherForecastStrip.Children.Add(sp);
        }
        ForecastDivider.Visibility = WeatherForecastStrip.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // Render today's list
        BriefingOverviewList.Children.Clear();
        DismissBriefingButton.Visibility = briefing.IsDismissedToday ? Visibility.Collapsed : Visibility.Visible;
        if (briefing.IsDismissedToday)
        {
            BriefingOverviewList.Children.Add(MakeQuietLine("Hidden for today. Your tasks and notes are in the tabs above."));
            return;
        }

        foreach (var ev in briefing.TodayEvents)
            BriefingOverviewList.Children.Add(MakeTodayRow(Color.FromRgb(0x7F, 0xB4, 0xFF), ev.Subject, ev.TimeSummary));
        foreach (var tk in briefing.TodayTasks)
            BriefingOverviewList.Children.Add(MakeTodayRow(Color.FromRgb(0xF2, 0xB8, 0x80), tk.Title, "Task"));
        foreach (var rem in briefing.UpcomingReminders)
            BriefingOverviewList.Children.Add(MakeTodayRow(Color.FromRgb(0xB9, 0x9C, 0xFF), rem.Title, $"{rem.EffectiveDueUtc.LocalDateTime:MMM d}, {ClockFormat.Short(rem.EffectiveDueUtc.LocalDateTime)}"));

        if (BriefingOverviewList.Children.Count == 0)
            BriefingOverviewList.Children.Add(MakeQuietLine("Nothing planned. Enjoy the quiet."));
    }

    private static string Degrees(double? celsius, string unit) =>
        WeatherSnapshot.FormatTemp(celsius, unit).TrimEnd('C', 'F');

    private static bool IsNight(WeatherSnapshot wx)
    {
        var now = DateTime.Now.TimeOfDay;
        var rise = wx.SunriseLocal?.TimeOfDay ?? TimeSpan.FromHours(6);
        var set = wx.SunsetLocal?.TimeOfDay ?? TimeSpan.FromHours(18.5);
        return now < rise || now > set;
    }

    private Themes.IslandStyle? _look;
    public Themes.IslandStyle Look { set => _look = value; }

    private static Brush SkyTint(int code, bool night)
    {
        var colour = code switch
        {
            >= 95 => Color.FromRgb(0x8E, 0x6C, 0xD8),
            >= 71 and <= 77 => Color.FromRgb(0xBF, 0xD8, 0xF0),
            >= 51 => Color.FromRgb(0x3F, 0x86, 0xD6),
            _ when night => Color.FromRgb(0x56, 0x5F, 0xC8),
            <= 2 => Color.FromRgb(0xF0, 0xA8, 0x50),
            _ => Color.FromRgb(0x7C, 0x8A, 0xA0)
        };
        var brush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(58, colour.R, colour.G, colour.B), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(16, colour.R, colour.G, colour.B), 0.6));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(8, 255, 255, 255), 1));
        brush.Freeze();
        return brush;
    }

    // Small flat weather pictures on a 24 x 24 grid, drawn here so no icon files are needed
    private FrameworkElement MakeWeatherIcon(int code, bool night, double size)
    {
        var canvas = new Canvas { Width = 24, Height = 24 };
        var sunny = Color.FromRgb(0xFF, 0xC4, 0x6B);
        var moon = Color.FromRgb(0xC9, 0xCF, 0xFF);
        var cloud = _look?.Id == Island.Core.Models.HomeScreenStyle.Studio ? Color.FromRgb(0x8E, 0x98, 0xA6) : Color.FromRgb(0xD5, 0xDB, 0xE6); // a pale cloud is lost on ivory
        var water = _look?.Id == Island.Core.Models.HomeScreenStyle.Studio ? Color.FromRgb(0x2F, 0x7D, 0xD1) : Color.FromRgb(0x78, 0xB8, 0xFF);

        void Fill(string data, Color colour) => canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(data),
            Fill = new SolidColorBrush(colour)
        });
        void Stroke(string data, Color colour) => canvas.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse(data),
            Stroke = new SolidColorBrush(colour),
            StrokeThickness = 1.7,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });

        const string cloudShape = "F1 M6.5,18 C4,18 2,16.2 2,14 C2,11.9 3.7,10.2 5.9,10 C6.5,7.1 9,5 12,5 C15.4,5 18.2,7.6 18.4,11 C20.4,11.1 22,12.6 22,14.5 C22,16.4 20.4,18 18.5,18 Z";

        if (code <= 2)
        {
            bool alone = code == 0;
            // Sun or moon, centred when the sky is clear and tucked behind a cloud otherwise
            var body = new Canvas();
            var target = canvas;
            canvas = body;
            if (night)
                Fill("F1 M14.5,3 C10,3.5 6.5,7.4 6.5,12 C6.5,17 10.5,21 15.5,21 C17.8,21 19.8,20.2 21.4,18.8 C15.8,19.2 11.5,15.2 11.5,10.2 C11.5,7.2 12.6,4.7 14.5,3 Z", moon);
            else
            {
                Fill("F1 M12,7 A5,5 0 1 1 11.99,7 Z", sunny);
                Stroke("M12,1.8 V3.8 M12,20.2 V22.2 M1.8,12 H3.8 M20.2,12 H22.2 M4.8,4.8 L6.2,6.2 M17.8,17.8 L19.2,19.2 M19.2,4.8 L17.8,6.2 M6.2,17.8 L4.8,19.2", sunny);
            }
            canvas = target;
            if (!alone)
                body.RenderTransform = new TransformGroup
                {
                    Children = { new ScaleTransform(0.68, 0.68), new TranslateTransform(8, -1) }
                };
            canvas.Children.Add(body);
            if (!alone)
                Fill(cloudShape, cloud);
        }
        else if (code is 45 or 48)
        {
            Stroke("M4,8 H18 M6,12 H21 M3,16 H17", cloud);
        }
        else
        {
            var lifted = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(cloudShape),
                Fill = new SolidColorBrush(cloud),
                RenderTransform = new TranslateTransform(0, code == 3 ? 0 : -3)
            };
            canvas.Children.Add(lifted);
            if (code >= 95)
                Fill("F1 M12.5,13 L8.5,18.5 H11.5 L10.5,23 L15.5,16.8 H12.5 L14,13 Z", sunny);
            else if (code is >= 71 and <= 77)
                Stroke("M8,18.5 V18.6 M12,21 V21.1 M16,18.5 V18.6", cloud);
            else if (code != 3)
                Stroke("M8.5,18 L7.3,21 M13,18 L11.8,21 M17.5,18 L16.3,21", water);
        }

        return new Viewbox { Width = size, Height = size, Child = canvas };
    }

    private FrameworkElement MakeQuietLine(string text) => new TextBlock
    {
        Text = text,
        Style = (Style)FindResource("Type.Caption"),
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(2, 4, 0, 4)
    };

    // A coloured dot says what kind of item it is, with the detail on the right
    private FrameworkElement MakeTodayRow(Color dot, string title, string detail)
    {
        var row = new DockPanel { Margin = new Thickness(2, 3, 2, 3) };
        var mark = new System.Windows.Shapes.Ellipse
        {
            Width = 6, Height = 6,
            Fill = new SolidColorBrush(dot),
            Margin = new Thickness(0, 0, 9, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(mark, Dock.Left);
        row.Children.Add(mark);
        var right = new TextBlock { Text = detail, Style = (Style)FindResource("Type.Caption"), FontSize = 11, Margin = new Thickness(8, 0, 0, 0) };
        DockPanel.SetDock(right, Dock.Right);
        row.Children.Add(right);
        row.Children.Add(new TextBlock
        {
            Text = title,
            Style = (Style)FindResource("Type.Body"),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        return row;
    }

    private void RenderTasks()
    {
        TasksListPanel.Children.Clear();
        var tasks = _engine!.Companion.QueryTasks(includeCompleted: true);
        if (tasks.Count == 0)
        {
            TasksListPanel.Children.Add(MakeEmptyState("✓", "All clear", "Type above and press Enter."));
            return;
        }

        foreach (var t in tasks)
        {
            string taskId = t.TaskId;
            var ring = t.Priority switch
            {
                TaskPriorityLevel.High => Color.FromRgb(0xFF, 0x8A, 0x7A),
                TaskPriorityLevel.Low => Color.FromRgb(0x8B, 0x93, 0xA5),
                _ => Color.FromRgb(0x9D, 0xB4, 0xFF)
            };

            // A round tick box whose ring colour shows the priority
            var circle = new Grid { Width = 18, Height = 18 };
            circle.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Stroke = new SolidColorBrush(ring),
                StrokeThickness = 1.6,
                Fill = new SolidColorBrush(t.IsCompleted ? ring : Colors.Transparent)
            });
            if (t.IsCompleted)
                circle.Children.Add(new System.Windows.Shapes.Path
                {
                    Data = Geometry.Parse("M5,9.5 L8,12 L13,6.5"),
                    Stroke = Brushes.Black,
                    StrokeThickness = 1.6
                });
            var toggleBtn = new Button
            {
                Style = (Style)FindResource("QuietButton"),
                Content = circle,
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 7, 0),
                ToolTip = t.IsCompleted ? "Mark as not done" : "Mark as done"
            };
            toggleBtn.Click += (_, _) => { _engine.Companion.ToggleTaskCompleted(taskId); RenderTasks(); };

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(new TextBlock
            {
                Text = t.Title,
                Style = (Style)FindResource("Type.Body"),
                FontSize = 13,
                TextDecorations = t.IsCompleted ? TextDecorations.Strikethrough : null,
                Foreground = (Brush)FindResource(t.IsCompleted ? "Brush.TextMuted" : "Brush.TextPrimary"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            string meta = $"{t.Priority} · {t.Category}" + (t.DueDate.HasValue ? $" · Due {t.DueDate.Value:MMM d}" : "");
            textStack.Children.Add(new TextBlock { Text = meta, Style = (Style)FindResource("Type.Caption"), FontSize = 11 });

            var task = t;
            var editTaskBtn = MakeRowButton("Edit", () => BeginTaskEdit(task));
            var delBtn = MakeRowButton("✕", () =>
            {
                if (!ConfirmDelete("task")) return;
                _engine.Companion.DeleteTask(taskId);
                if (_editingTask?.TaskId == taskId) EndTaskEdit();
                RenderTasks();
            });

            TasksListPanel.Children.Add(MakeRow(toggleBtn, textStack, editTaskBtn, delBtn));
        }
    }

    private void RenderNotes()
    {
        NotesListPanel.Children.Clear();
        var notes = _engine!.Companion.QueryNotes(NoteSearchBox.Text);
        if (notes.Count == 0)
        {
            NotesListPanel.Children.Add(MakeEmptyState("✎", "No notes yet", "Write above and press Save & Pin."));
            return;
        }

        foreach (var n in notes)
        {
            string noteId = n.NoteId;
            var note = n;

            // A thin bar down the side, warm when the note is pinned
            var bar = new Border
            {
                Width = 3,
                CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(2, 3, 11, 3),
                Background = new SolidColorBrush(n.IsPinned ? Color.FromRgb(0xF2, 0xB8, 0x80) : Color.FromRgb(0x4A, 0x50, 0x60))
            };
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock
            {
                Text = n.Title,
                Style = (Style)FindResource("Type.Headline"),
                FontSize = 13,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            sp.Children.Add(new TextBlock
            {
                Text = n.Body.Replace('\r', ' ').Replace('\n', ' '),
                Style = (Style)FindResource("Type.Caption"),
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var row = MakeRow(bar, sp,
                MakeRowButton(n.IsPinned ? "Unpin" : "Pin", () => { _engine.Companion.ToggleNotePin(noteId); RenderNotes(); }),
                MakeRowButton("Edit", () => OpenNote(note)),
                MakeRowButton("✕", () => { if (ConfirmDelete("note")) { _engine.Companion.DeleteNote(noteId); RenderNotes(); } }));
            row.Cursor = Cursors.Hand;
            row.MouseLeftButtonUp += (_, _) => OpenNote(note);
            NotesListPanel.Children.Add(row);
        }
    }

    private void RenderClocks(AppSettings s)
    {
        TickClocks();
        WorldClocksPanel.Children.Clear();
        foreach (var wc in DailyCompanionService.ResolveWorldClocks(s.WorldTimeZones))
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = wc.DisplayName == "Coordinated Universal Time" ? "UTC" : wc.DisplayName,
                Style = (Style)FindResource("Type.Caption"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            sp.Children.Add(new TextBlock
            {
                Text = ClockFormat.Short(wc.LocalTime),
                Style = (Style)FindResource("Type.DisplayTitle"),
                FontSize = 24,
                FontWeight = FontWeights.Light
            });
            sp.Children.Add(new TextBlock
            {
                Text = $"{wc.LocalTime:ddd} · {wc.OffsetLabel}",
                Style = (Style)FindResource("Type.Caption"),
                FontSize = 10,
                Opacity = 0.7
            });

            // Lighter in that city's daytime, deep blue at its night
            bool day = wc.LocalTime.Hour is >= 6 and < 18;
            var tint = day ? Color.FromArgb(34, 0xF0, 0xA8, 0x50) : Color.FromArgb(40, 0x56, 0x5F, 0xC8);
            WorldClocksPanel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(11, 7, 9, 8),
                Margin = new Thickness(0, 0, 6, 6),
                Background = _look is { IsDefault: false } ? (Brush)FindResource("Brush.Composer") : new LinearGradientBrush(tint, Color.FromArgb(8, 255, 255, 255), 90),
                Child = sp
            });
        }

        RemindersListPanel.Children.Clear();
        foreach (var rem in _engine!.Companion.GetReminders(includeCompleted: false))
        {
            var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(new TextBlock { Text = rem.Title, Style = (Style)FindResource("Type.Body"), FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = $"{rem.EffectiveDueUtc.LocalDateTime:MMM d} · {ClockFormat.Short(rem.EffectiveDueUtc.LocalDateTime)}", Style = (Style)FindResource("Type.Caption"), FontSize = 11 });
            var dot = new System.Windows.Shapes.Ellipse
            {
                Width = 7,
                Height = 7,
                Fill = new SolidColorBrush(Color.FromRgb(0xB9, 0x9C, 0xFF)),
                Margin = new Thickness(4, 0, 11, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            string rid = rem.ReminderId;
            RemindersListPanel.Children.Add(MakeRow(dot, sp,
                MakeRowButton("+10m", () => { _engine.Companion.SnoozeReminder(rid, TimeSpan.FromMinutes(10)); RenderClocks(_settingsService!.Current); }),
                MakeRowButton("Done", () => { _engine.Companion.CompleteOrDismissReminder(rid, true); RenderClocks(_settingsService!.Current); })));
        }
    }

    private FrameworkElement MakeEmptyState(string symbol, string title, string sub)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 34, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = symbol, FontSize = 30, Opacity = 0.35, HorizontalAlignment = HorizontalAlignment.Center, Foreground = (Brush)FindResource("Brush.TextPrimary") });
        sp.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("Type.Headline"), FontSize = 14, Margin = new Thickness(0, 6, 0, 2), HorizontalAlignment = HorizontalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = sub, Style = (Style)FindResource("Type.Caption"), HorizontalAlignment = HorizontalAlignment.Center });
        return sp;
    }

    private Button MakeRowButton(string label, Action click)
    {
        var button = new Button { Style = (Style)FindResource("QuietButton"), Content = label, Padding = new Thickness(7, 3, 7, 3) };
        button.Click += (_, e) => { e.Handled = true; click(); };
        return button;
    }

    // A flat row with a hairline under it; its buttons appear only while the pointer is on it
    private static Border MakeRow(FrameworkElement lead, FrameworkElement body, params Button[] actions)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Opacity = 0 };
        foreach (var action in actions)
            buttons.Children.Add(action);

        var dock = new DockPanel();
        DockPanel.SetDock(lead, Dock.Left);
        DockPanel.SetDock(buttons, Dock.Right);
        dock.Children.Add(lead);
        dock.Children.Add(buttons);
        dock.Children.Add(body);

        var row = new Border
        {
            Padding = new Thickness(4, 8, 2, 8),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(0, 0, 0, 1),
            BorderBrush = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255)),
            Background = Brushes.Transparent,
            Child = dock
        };
        row.MouseEnter += (_, _) => { buttons.Opacity = 1; row.Background = new SolidColorBrush(Color.FromArgb(14, 255, 255, 255)); };
        row.MouseLeave += (_, _) => { buttons.Opacity = 0; row.Background = Brushes.Transparent; };
        return row;
    }

    private void HighlightTabs()
    {
        (Button Btn, FrameworkElement Content)[] map =
        {
            (TabBriefingBtn, BriefingTab),
            (TabTasksBtn, TasksTab),
            (TabNotesBtn, NotesTab),
            (TabClocksBtn, ClocksTab)
        };
        foreach (var (b, c) in map)
        {
            bool active = c.Visibility == Visibility.Visible;
            b.Background = active ? (Brush)FindResource("Brush.ControlHover") : Brushes.Transparent;
            b.Foreground = (Brush)FindResource(active ? "Brush.TextPrimary" : "Brush.TextSecondary");
        }
    }

    private bool ConfirmDelete(string what)
        => Island.App.Services.Dialogs.Show(this, $"Delete this {what}? This can't be undone.", "ISLAND",
            MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private string? _lastWeatherQuery;
    private DateTime _lastWeatherRequestUtc;

    private async Task RefreshWeatherAsync(bool force = false)
    {
        if (_engine is null || _settingsService is null) return;
        _weatherCts?.Cancel();
        _weatherCts?.Dispose();
        var cts = new CancellationTokenSource();
        _weatherCts = cts;
        try
        {
            var s = _settingsService.Current;
            await _engine.Weather.RefreshAsync(s.WeatherLocationQuery, s.WeatherEnabled, force, cts.Token);
            if (!cts.IsCancellationRequested)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (BriefingTab.Visibility == Visibility.Visible)
                        RenderBriefing(_settingsService.Current);
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Companion weather refresh handled cleanly: {ex.Message}");
        }
    }

    private void OnBackClicked(object sender, RoutedEventArgs e) => BackRequested?.Invoke(this, EventArgs.Empty);
    private void OnCollapseClicked(object sender, RoutedEventArgs e) => CollapseRequested?.Invoke(this, EventArgs.Empty);
    private void OnTabBriefingClicked(object sender, RoutedEventArgs e) => SelectTab("briefing");
    private void OnTabTasksClicked(object sender, RoutedEventArgs e) => SelectTab("tasks");
    private void OnTabNotesClicked(object sender, RoutedEventArgs e) => SelectTab("notes");
    private void OnTabClocksClicked(object sender, RoutedEventArgs e) => SelectTab("clocks");

    private void OnUpdateWeatherClicked(object sender, RoutedEventArgs e)
    {
        if (_settingsService is null) return;
        var s = _settingsService.Current;
        s.WeatherLocationQuery = WeatherCityBox.Text.Trim();
        _shownCity = s.WeatherLocationQuery;
        _settingsService.Update(s);
        CityEditor.Visibility = Visibility.Collapsed;
        _ = RefreshWeatherAsync(force: true);
    }

    private void OnChangeCityClicked(object sender, RoutedEventArgs e)
    {
        bool show = CityEditor.Visibility != Visibility.Visible;
        CityEditor.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            WeatherCityBox.Focus();
            WeatherCityBox.SelectAll();
        }
    }

    private void OnQuickTaskKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || _engine is null || string.IsNullOrWhiteSpace(QuickTaskBox.Text)) return;
        _engine.Companion.AddTask(QuickTaskBox.Text, TaskPriorityLevel.Normal, DateOnly.FromDateTime(DateTime.Now));
        QuickTaskBox.Text = string.Empty;
        e.Handled = true;
        Render();
    }

    private void OnToggleWeatherUnitClicked(object sender, RoutedEventArgs e)
    {
        if (_settingsService is null) return;
        var s = _settingsService.Current;
        s.WeatherTemperatureUnit = string.Equals(s.WeatherTemperatureUnit, "C", StringComparison.OrdinalIgnoreCase) ? "F" : "C";
        _settingsService.Update(s);
        Render();
    }

    private void OnDismissBriefingClicked(object sender, RoutedEventArgs e)
    {
        _engine?.Companion.DismissBriefingForToday();
        Render();
    }

    private void OnCycleTaskPriorityClicked(object sender, RoutedEventArgs e)
    {
        _newTaskPriority = _newTaskPriority switch
        {
            TaskPriorityLevel.Normal => TaskPriorityLevel.High,
            TaskPriorityLevel.High => TaskPriorityLevel.Low,
            _ => TaskPriorityLevel.Normal
        };
        TaskPriorityBtn.Content = _newTaskPriority.ToString();
    }

    private void OnAddTaskClicked(object sender, RoutedEventArgs e) => AddTaskFromInput();
    private void OnTaskInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) AddTaskFromInput();
        else if (e.Key == Key.Escape && _editingTask is not null) { EndTaskEdit(); e.Handled = true; }
    }

    private void OnWeatherCityKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OnUpdateWeatherClicked(sender, new RoutedEventArgs());
        else if (e.Key == Key.Escape) { CityEditor.Visibility = Visibility.Collapsed; e.Handled = true; }
    }

    private void OnReminderInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(ReminderInputBox.Text)) AddQuickReminder(15);
    }

    private void AddTaskFromInput()
    {
        if (_engine is null || string.IsNullOrWhiteSpace(TaskInputBox.Text)) return;
        if (_editingTask is { } t)
        {
            _engine.Companion.UpdateTask(t.TaskId, TaskInputBox.Text, _newTaskPriority, _newTaskDue, t.Category, t.Recurrence, t.Notes);
            EndTaskEdit();
        }
        else
        {
            _engine.Companion.AddTask(TaskInputBox.Text, _newTaskPriority, _newTaskDue);
            EndTaskEdit();
        }
        RenderTasks();
    }

    private CompanionTaskItem? _editingTask;
    private DateOnly? _newTaskDue = DateOnly.FromDateTime(DateTime.Now);

    private void BeginTaskEdit(CompanionTaskItem task)
    {
        _editingTask = task;
        _newTaskPriority = task.Priority;
        TaskPriorityBtn.Content = task.Priority.ToString();
        SetTaskDue(task.DueDate);
        AddTaskBtn.Content = "Save";
        TaskInputBox.Text = task.Title;
        TaskInputBox.Focus();
        TaskInputBox.CaretIndex = TaskInputBox.Text.Length;
    }

    private void EndTaskEdit()
    {
        _editingTask = null;
        _newTaskPriority = TaskPriorityLevel.Normal;
        TaskPriorityBtn.Content = _newTaskPriority.ToString();
        SetTaskDue(DateOnly.FromDateTime(DateTime.Now));
        AddTaskBtn.Content = "Add";
        TaskInputBox.Text = string.Empty;
    }

    private void SetTaskDue(DateOnly? due)
    {
        _newTaskDue = due;
        var today = DateOnly.FromDateTime(DateTime.Now);
        TaskDueBtn.Content = due is not { } d ? "No date"
            : d == today ? "Today"
            : d == today.AddDays(1) ? "Tomorrow"
            : d.ToString("MMM d");
    }

    private void OnCycleTaskDueClicked(object sender, RoutedEventArgs e)
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        SetTaskDue(_newTaskDue is not { } d ? today
            : d < today.AddDays(1) ? today.AddDays(1)
            : d < today.AddDays(7) ? today.AddDays(7)
            : null);
    }

    private void OnSaveNoteClicked(object sender, RoutedEventArgs e)
    {
        if (_engine is null || string.IsNullOrWhiteSpace(NoteBodyBox.Text)) return;
        _engine.Companion.UpsertNote(_editingNoteId, "", NoteBodyBox.Text, pinned: _editingNoteId is null ? true : _editingNotePinned);
        ClearNoteEditor();
        RenderNotes();
    }

    private void OnNewNoteClicked(object sender, RoutedEventArgs e)
    {
        if (MayReplaceNote()) ClearNoteEditor();
    }

    private string _noteAsLoaded = string.Empty;

    private void ClearNoteEditor()
    {
        _editingNoteId = null;
        _editingNotePinned = true;
        _noteAsLoaded = string.Empty;
        NoteBodyBox.Text = string.Empty;
    }

    private bool MayReplaceNote()
        => string.IsNullOrWhiteSpace(NoteBodyBox.Text) || NoteBodyBox.Text == _noteAsLoaded ||
           Island.App.Services.Dialogs.Show(this, "You have unsaved text in the note box. Throw it away?", "ISLAND",
               MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private void OpenNote(CompanionNoteItem note)
    {
        if (_editingNoteId != note.NoteId)
        {
            if (!MayReplaceNote()) return;
            _editingNoteId = note.NoteId;
            _editingNotePinned = note.IsPinned;
            _noteAsLoaded = note.Body;
            NoteBodyBox.Text = note.Body;
            // A multi-line box can rewrite line endings, so compare against what it now holds
            _noteAsLoaded = NoteBodyBox.Text;
        }
        NoteBodyBox.Focus();
        NoteBodyBox.CaretIndex = NoteBodyBox.Text.Length;
    }

    private void OnNoteSearchChanged(object sender, TextChangedEventArgs e) => RenderNotes();

    private void OnStopwatchToggleClicked(object sender, RoutedEventArgs e)
    {
        if (_stopwatch.IsRunning)
        {
            _stopwatch.Stop();
            StopwatchToggleBtn.Content = "Resume";
        }
        else
        {
            _stopwatch.Start();
            StopwatchToggleBtn.Content = "Pause";
            WatchStopwatch();
        }
        TickClocks();
    }

    private System.Windows.Threading.DispatcherTimer? _stopwatchTimer;

    private void WatchStopwatch()
    {
        if (_stopwatchTimer is null)
        {
            _stopwatchTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _stopwatchTimer.Tick += (_, _) =>
            {
                if (!_stopwatch.IsRunning) _stopwatchTimer.Stop();
                else if (IsVisible) TickClocks();
            };
        }
        _stopwatchTimer.Start();
    }

    private void OnStopwatchResetClicked(object sender, RoutedEventArgs e)
    {
        _stopwatch.Reset();
        StopwatchToggleBtn.Content = "Start";
        StopwatchText.Text = "Stopwatch: 00:00.0";
    }

    private void OnAddReminder15Clicked(object sender, RoutedEventArgs e) => AddQuickReminder(15);
    private void OnAddReminder60Clicked(object sender, RoutedEventArgs e) => AddQuickReminder(60);

    private void AddQuickReminder(int minutes)
    {
        if (_engine is null || _settingsService is null) return;
        string title = string.IsNullOrWhiteSpace(ReminderInputBox.Text) ? $"{minutes}m Check-in" : ReminderInputBox.Text.Trim();
        _engine.Companion.AddReminder(title, DateTimeOffset.UtcNow.AddMinutes(minutes));
        ReminderInputBox.Text = string.Empty;
        RenderClocks(_settingsService.Current);
    }
}
