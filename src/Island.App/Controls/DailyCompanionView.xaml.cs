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
        LocalClockText.Text = DateTime.Now.ToString("HH:mm:ss");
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
        if (wx.TemperatureC.HasValue)
        {
            WeatherPrimaryText.Text = $"{WeatherSnapshot.FormatTemp(wx.TemperatureC, s.WeatherTemperatureUnit)} · {wx.ConditionLabel}";
            WeatherDetailText.Text = $"{wx.LocationDisplayName} · Feels like {WeatherSnapshot.FormatTemp(wx.FeelsLikeC, s.WeatherTemperatureUnit)} · Wind {wx.WindSpeedKmh:0} km/h · Humidity {wx.HumidityPercent}%";
            WeatherMetaRightText.Text = wx.Status == WeatherStatus.Live ? $"Live · {wx.LastUpdatedUtc?.LocalDateTime:HH:mm}" : wx.Status.ToString();
        }
        else
        {
            bool noCity = wx.Status == WeatherStatus.Unconfigured;
            WeatherPrimaryText.Text = wx.Status == WeatherStatus.Disabled ? "Weather is off" : noCity ? "No city set" : "--";
            WeatherDetailText.Text = noCity ? "Type a city above and press Update to see the weather." : wx.StatusDetail;
            WeatherMetaRightText.Text = noCity || wx.Status == WeatherStatus.Disabled ? string.Empty : wx.Status.ToString();
        }

        WeatherForecastStrip.Children.Clear();
        foreach (var day in wx.Daily.Take(4))
        {
            var chip = new Border
            {
                Background = (Brush)Application.Current.Resources["Brush.ControlFill"],
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(9, 5, 9, 5),
                Margin = new Thickness(0, 0, 6, 0)
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = day.Date.ToString("ddd"), Style = (Style)Application.Current.Resources["Type.MicroSection"], FontSize = 10 });
            sp.Children.Add(new TextBlock
            {
                Text = $"{WeatherSnapshot.FormatTemp(day.TempMaxC, s.WeatherTemperatureUnit)} / {WeatherSnapshot.FormatTemp(day.TempMinC, s.WeatherTemperatureUnit)}",
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 10.8
            });
            chip.Child = sp;
            WeatherForecastStrip.Children.Add(chip);
        }

        // Render Briefing Summary List
        BriefingOverviewList.Children.Clear();
        if (briefing.IsDismissedToday)
        {
            BriefingOverviewList.Children.Add(MakeInfoCard("Briefing dismissed for today", "Tasks, Notes & Calendar remain accessible via tabs."));
            return;
        }

        foreach (var ev in briefing.TodayEvents)
            BriefingOverviewList.Children.Add(MakeInfoCard($"Calendar · {ev.Subject}", ev.TimeSummary));
        foreach (var tk in briefing.TodayTasks)
            BriefingOverviewList.Children.Add(MakeInfoCard($"Task · {tk.Title}", $"{tk.Priority} · {tk.Category}"));
        foreach (var rem in briefing.UpcomingReminders)
            BriefingOverviewList.Children.Add(MakeInfoCard($"Reminder · {rem.Title}", rem.EffectiveDueUtc.LocalDateTime.ToString("MMM d · HH:mm")));

        if (BriefingOverviewList.Children.Count == 0)
            BriefingOverviewList.Children.Add(MakeInfoCard("Clear schedule today", "Add tasks, notes, or reminders using the tabs above."));
    }

    private void RenderTasks()
    {
        TasksListPanel.Children.Clear();
        var tasks = _engine!.Companion.QueryTasks(includeCompleted: true);
        if (tasks.Count == 0)
        {
            TasksListPanel.Children.Add(MakeInfoCard("No tasks yet", "Type a task above and press Enter or + Add."));
            return;
        }

        foreach (var t in tasks)
        {
            var row = new Border
            {
                Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
                Padding = new Thickness(11, 7, 11, 7),
                Margin = new Thickness(0, 0, 0, 5)
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var toggleBtn = new Button
            {
                Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                Content = t.IsCompleted ? "✓" : "○",
                Padding = new Thickness(7, 2, 7, 2),
                Margin = new Thickness(0, 0, 8, 0)
            };
            string taskId = t.TaskId;
            toggleBtn.Click += (_, _) => { _engine.Companion.ToggleTaskCompleted(taskId); RenderTasks(); };
            Grid.SetColumn(toggleBtn, 0);
            grid.Children.Add(toggleBtn);

            var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            textStack.Children.Add(new TextBlock
            {
                Text = t.Title,
                Style = (Style)Application.Current.Resources["Type.Body"],
                FontSize = 12.5,
                TextDecorations = t.IsCompleted ? TextDecorations.Strikethrough : null,
                Foreground = t.IsCompleted
                    ? (Brush)Application.Current.Resources["Brush.TextMuted"]
                    : (Brush)Application.Current.Resources["Brush.TextPrimary"],
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            string meta = $"{t.Priority} · {t.Category}" + (t.DueDate.HasValue ? $" · Due {t.DueDate.Value:MMM d}" : "");
            textStack.Children.Add(new TextBlock { Text = meta, Style = (Style)Application.Current.Resources["Type.Caption"], FontSize = 10.8 });
            Grid.SetColumn(textStack, 1);
            grid.Children.Add(textStack);

            var task = t;
            var editTaskBtn = new Button
            {
                Style = (Style)Application.Current.Resources["PillTabButtonStyle"],
                Padding = new Thickness(8, 2, 8, 2),
                Margin = new Thickness(4, 0, 4, 0),
                Content = "Edit"
            };
            editTaskBtn.Click += (_, _) => BeginTaskEdit(task);
            var delBtn = new Button
            {
                Style = (Style)Application.Current.Resources["GhostIconButtonStyle"],
                Width = 24,
                Height = 24,
                Content = "×"
            };
            delBtn.Click += (_, _) =>
            {
                if (!ConfirmDelete("task")) return;
                _engine.Companion.DeleteTask(taskId);
                if (_editingTask?.TaskId == taskId) EndTaskEdit();
                RenderTasks();
            };
            var taskBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            taskBtns.Children.Add(editTaskBtn);
            taskBtns.Children.Add(delBtn);
            Grid.SetColumn(taskBtns, 2);
            grid.Children.Add(taskBtns);

            row.Child = grid;
            TasksListPanel.Children.Add(row);
        }
    }

    private void RenderNotes()
    {
        NotesListPanel.Children.Clear();
        var notes = _engine!.Companion.QueryNotes(NoteSearchBox.Text);
        if (notes.Count == 0)
        {
            NotesListPanel.Children.Add(MakeInfoCard("No notes saved", "Write anything above to save it locally."));
            return;
        }

        foreach (var n in notes)
        {
            var card = new Border
            {
                Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
                Padding = new Thickness(11, 8, 11, 8),
                Margin = new Thickness(0, 0, 0, 5),
                Cursor = Cursors.Hand
            };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = (n.IsPinned ? "📌 " : "") + n.Title,
                Style = (Style)Application.Current.Resources["Type.Headline"],
                FontSize = 12.5,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            sp.Children.Add(new TextBlock
            {
                Text = n.Body.Replace('\r', ' ').Replace('\n', ' '),
                Style = (Style)Application.Current.Resources["Type.Caption"],
                FontSize = 11,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            Grid.SetColumn(sp, 0);
            grid.Children.Add(sp);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            string noteId = n.NoteId;
            var pinBtn = new Button { Style = (Style)Application.Current.Resources["PillTabButtonStyle"], Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(4, 0, 3, 0), Content = n.IsPinned ? "Unpin" : "Pin" };
            pinBtn.Click += (_, _) => { _engine.Companion.ToggleNotePin(noteId); RenderNotes(); };
            var editBtn = new Button { Style = (Style)Application.Current.Resources["PillTabButtonStyle"], Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 4, 0), Content = "Edit" };
            var note = n;
            editBtn.Click += (_, _) => OpenNote(note);
            card.MouseLeftButtonUp += (_, _) => OpenNote(note);
            var delBtn = new Button { Style = (Style)Application.Current.Resources["GhostIconButtonStyle"], Width = 24, Height = 24, Content = "×" };
            delBtn.Click += (_, _) => { if (ConfirmDelete("note")) { _engine.Companion.DeleteNote(noteId); RenderNotes(); } };
            btns.Children.Add(pinBtn);
            btns.Children.Add(editBtn);
            btns.Children.Add(delBtn);
            Grid.SetColumn(btns, 1);
            grid.Children.Add(btns);

            card.Child = grid;
            NotesListPanel.Children.Add(card);
        }
    }

    private void RenderClocks(AppSettings s)
    {
        TickClocks();
        WorldClocksPanel.Children.Clear();
        foreach (var wc in DailyCompanionService.ResolveWorldClocks(s.WorldTimeZones))
        {
            WorldClocksPanel.Children.Add(MakeInfoCard(
                $"{wc.DisplayName}  ({wc.OffsetLabel})",
                wc.LocalTime.ToString("HH:mm · ddd MMM d")));
        }

        RemindersListPanel.Children.Clear();
        foreach (var rem in _engine!.Companion.GetReminders(includeCompleted: false))
        {
            var card = new Border
            {
                Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
                Padding = new Thickness(11, 7, 11, 7),
                Margin = new Thickness(0, 0, 0, 5)
            };
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = rem.Title, Style = (Style)Application.Current.Resources["Type.Body"], FontSize = 12.2, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(new TextBlock { Text = rem.EffectiveDueUtc.LocalDateTime.ToString("MMM d · HH:mm"), Style = (Style)Application.Current.Resources["Type.Caption"], FontSize = 10.8 });
            Grid.SetColumn(sp, 0);
            g.Children.Add(sp);

            var remBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            string rid = rem.ReminderId;
            var snoozeBtn = new Button { Style = (Style)Application.Current.Resources["PillTabButtonStyle"], Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 0, 4, 0), Content = "+10m" };
            snoozeBtn.Click += (_, _) => { _engine.Companion.SnoozeReminder(rid, TimeSpan.FromMinutes(10)); RenderClocks(_settingsService!.Current); };
            var doneBtn = new Button { Style = (Style)Application.Current.Resources["PillTabButtonStyle"], Padding = new Thickness(8, 2, 8, 2), Content = "Done" };
            doneBtn.Click += (_, _) => { _engine.Companion.CompleteOrDismissReminder(rid, true); RenderClocks(_settingsService!.Current); };
            remBtns.Children.Add(snoozeBtn);
            remBtns.Children.Add(doneBtn);
            Grid.SetColumn(remBtns, 1);
            g.Children.Add(remBtns);

            card.Child = g;
            RemindersListPanel.Children.Add(card);
        }
    }

    private Border MakeInfoCard(string title, string sub)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["Type.Body"], FontSize = 12.2, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
        if (!string.IsNullOrWhiteSpace(sub))
            sp.Children.Add(new TextBlock { Text = sub, Style = (Style)Application.Current.Resources["Type.Caption"], FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
        return new Border
        {
            Style = (Style)Application.Current.Resources["AuroraSurfaceCardStyle"],
            Padding = new Thickness(11, 7, 11, 7),
            Margin = new Thickness(0, 0, 0, 5),
            Child = sp
        };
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
            b.Background = (Brush)Application.Current.Resources[active ? "Brush.ElevatedCard" : "Brush.ControlFill"];
            b.Foreground = (Brush)Application.Current.Resources[active ? "Brush.TextPrimary" : "Brush.TextSecondary"];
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
        _ = RefreshWeatherAsync(force: true);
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
        AddTaskBtn.Content = "+ Add";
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
