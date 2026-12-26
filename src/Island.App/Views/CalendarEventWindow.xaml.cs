using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Island.Core.Models;
using Island.Core.Services;

namespace Island.App.Views;

public partial class CalendarEventWindow : Window
{
    private readonly CalendarService _calendarService;
    private readonly string? _editingId;
    private bool _awaitingDeleteConfirm;

    private static readonly string[] TimeFormats = { "HH:mm", "H:mm", "h:mm tt", "h:mmtt" };

    public bool SavedOrDeleted { get; private set; }

    public CalendarEventWindow(CalendarService calendarService, DateOnly defaultDate, LocalCalendarEventRecord? existing = null)
    {
        InitializeComponent();
        _calendarService = calendarService;
        _editingId = existing?.Id;

        Loaded += (_, _) =>
        {
            if (ShowActivated)
            {
                Activate();
                TitleBox.Focus();
                TitleBox.CaretIndex = TitleBox.Text.Length;
            }
        };

        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
            else if (e.Key == Key.Enter && !ReferenceEquals(Keyboard.FocusedElement, DescriptionBox))
            {
                e.Handled = true;
                OnSaveClicked(this, new RoutedEventArgs());
            }
        };

        if (existing is not null)
        {
            DialogTitleText.Text = "Edit Calendar Event";
            SaveBtn.Content = "Update Event";
            DeleteBtn.Visibility = Visibility.Visible;

            TitleBox.Text = existing.Title;
            DateBox.Text = existing.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            AllDayCheck.IsChecked = existing.IsAllDay;
            StartTimeBox.Text = existing.StartTime.ToString("HH:mm", CultureInfo.InvariantCulture);
            EndTimeBox.Text = existing.EndTime.ToString("HH:mm", CultureInfo.InvariantCulture);
            LocationBox.Text = existing.Location;
            DescriptionBox.Text = existing.Description;
            SelectReminderTag(existing.ReminderMinutesBefore?.ToString() ?? string.Empty);
        }
        else
        {
            DateBox.Text = defaultDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var now = TimeOnly.FromDateTime(DateTime.Now);
            var nextHour = new TimeOnly((now.Hour + 1) % 24, 0);
            var endHour = new TimeOnly((now.Hour + 2) % 24, 0);
            if (endHour <= nextHour)
            {
                nextHour = new TimeOnly(9, 0);
                endHour = new TimeOnly(10, 0);
            }
            StartTimeBox.Text = nextHour.ToString("HH:mm", CultureInfo.InvariantCulture);
            EndTimeBox.Text = endHour.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        UpdateAllDayVisibility();
    }

    // The boxes still accept typing; these lists are the quicker way in
    private void OnPickDateClicked(object sender, RoutedEventArgs e)
    {
        var chosen = DateOnly.TryParseExact(DateBox.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : DateOnly.FromDateTime(DateTime.Now);
        ShowMonth(new DateOnly(chosen.Year, chosen.Month, 1), chosen);
        DatePopup.IsOpen = true;
    }

    private void ShowMonth(DateOnly month, DateOnly chosen)
    {
        var panel = new StackPanel();

        var header = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        header.Children.Add(new TextBlock
        {
            Text = month.ToString("MMMM yyyy", CultureInfo.CurrentCulture),
            Style = (Style)FindResource("Type.Headline"),
            FontSize = 12.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
        header.Children.Add(PickerButton("‹", HorizontalAlignment.Left, () => ShowMonth(month.AddMonths(-1), chosen)));
        header.Children.Add(PickerButton("›", HorizontalAlignment.Right, () => ShowMonth(month.AddMonths(1), chosen)));
        panel.Children.Add(header);

        var days = new System.Windows.Controls.Primitives.UniformGrid { Columns = 7 };
        foreach (var name in new[] { "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" })
            days.Children.Add(new TextBlock { Text = name, Style = (Style)FindResource("Type.MicroSection"), HorizontalAlignment = HorizontalAlignment.Center });

        int lead = ((int)month.DayOfWeek + 6) % 7;
        for (int i = 0; i < lead; i++)
            days.Children.Add(new Border());
        for (int day = 1; day <= DateTime.DaysInMonth(month.Year, month.Month); day++)
        {
            var date = new DateOnly(month.Year, month.Month, day);
            var cell = PickerButton(day.ToString(CultureInfo.InvariantCulture), HorizontalAlignment.Stretch, () =>
            {
                DateBox.Text = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                DatePopup.IsOpen = false;
            });
            if (date == chosen)
            {
                cell.SetResourceReference(BackgroundProperty, "Brush.ActivityDownload");
                cell.SetResourceReference(ForegroundProperty, "Brush.AccentForeground");
            }
            days.Children.Add(cell);
        }
        panel.Children.Add(days);
        DatePopupHost.Content = panel;
    }

    private Button PickerButton(string text, HorizontalAlignment alignment, Action onClick)
    {
        var button = new Button
        {
            Style = (Style)FindResource("PillTabButtonStyle"),
            Content = text,
            Height = 26,
            MinWidth = 28,
            Padding = new Thickness(0),
            Margin = new Thickness(1),
            HorizontalAlignment = alignment
        };
        button.Background = System.Windows.Media.Brushes.Transparent;
        button.Click += (_, _) => onClick();
        return button;
    }

    private void OnPickStartClicked(object sender, RoutedEventArgs e) => ShowTimes(StartPopup, StartPopupHost, StartTimeBox, moveEnd: true);

    private void OnPickEndClicked(object sender, RoutedEventArgs e) => ShowTimes(EndPopup, EndPopupHost, EndTimeBox, moveEnd: false);

    private static bool TryReadTime(string text, out TimeOnly time)
        => TimeOnly.TryParseExact(text.Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out time);

    private void ShowTimes(System.Windows.Controls.Primitives.Popup popup, ContentControl host, TextBox box, bool moveEnd)
    {
        var list = new StackPanel();
        bool hasCurrent = TryReadTime(box.Text, out var current);
        Button? nearest = null;
        for (int minutes = 0; minutes < 24 * 60; minutes += 15)
        {
            var time = new TimeOnly(minutes / 60, minutes % 60);
            var item = PickerButton(time.ToString("HH:mm", CultureInfo.InvariantCulture), HorizontalAlignment.Stretch, () =>
            {
                // Moving the start keeps the event the same length
                if (moveEnd && TryReadTime(StartTimeBox.Text, out var from) && TryReadTime(EndTimeBox.Text, out var to) && to > from)
                {
                    var end = time.Add(to - from, out int wrapped);
                    EndTimeBox.Text = (wrapped > 0 ? new TimeOnly(23, 59) : end).ToString("HH:mm", CultureInfo.InvariantCulture);
                }
                box.Text = time.ToString("HH:mm", CultureInfo.InvariantCulture);
                popup.IsOpen = false;
            });
            if (hasCurrent && time <= current)
                nearest = item;
            list.Children.Add(item);
        }
        if (nearest is not null)
            nearest.SetResourceReference(BackgroundProperty, "Brush.ElevatedCard");
        host.Content = new ScrollViewer { MaxHeight = 196, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = list };
        popup.IsOpen = true;
        if (nearest is not null)
            Dispatcher.BeginInvoke(new Action(nearest.BringIntoView), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void SelectReminderTag(string tag)
    {
        foreach (ComboBoxItem item in ReminderCombo.Items)
        {
            if (string.Equals(item.Tag?.ToString() ?? string.Empty, tag, StringComparison.Ordinal))
            {
                ReminderCombo.SelectedItem = item;
                return;
            }
        }
        ReminderCombo.SelectedIndex = 0;
    }

    private void OnAllDayChanged(object sender, RoutedEventArgs e) => UpdateAllDayVisibility();

    private void UpdateAllDayVisibility()
    {
        if (!IsInitialized) return;
        TimeRowGrid.Visibility = AllDayCheck.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnSaveClicked(object sender, RoutedEventArgs e)
    {
        ValidationBanner.Visibility = Visibility.Collapsed;

        if (!DateOnly.TryParseExact(DateBox.Text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
        {
            ShowValidationError("Enter a valid date in YYYY-MM-DD format.");
            return;
        }

        bool isAllDay = AllDayCheck.IsChecked == true;
        TimeOnly start = TimeOnly.MinValue;
        TimeOnly end = new(23, 59);

        if (!isAllDay)
        {
            if (!TimeOnly.TryParseExact(StartTimeBox.Text.Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out start))
            {
                ShowValidationError("Enter a valid start time (e.g. 09:30 or 9:30).");
                return;
            }
            if (!TimeOnly.TryParseExact(EndTimeBox.Text.Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out end))
            {
                ShowValidationError("Enter a valid end time (e.g. 10:30).");
                return;
            }
        }

        int? reminderMins = null;
        var remTag = (ReminderCombo.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        if (int.TryParse(remTag, out int mins))
            reminderMins = mins;

        var draft = new CalendarEventDraft(
            ExistingId: _editingId,
            Title: TitleBox.Text,
            Description: DescriptionBox.Text,
            Date: parsedDate,
            StartTime: start,
            EndTime: end,
            IsAllDay: isAllDay,
            Location: LocationBox.Text,
            ReminderMinutesBefore: reminderMins);

        var result = _editingId is null
            ? _calendarService.CreateEvent(draft)
            : _calendarService.UpdateEvent(draft);

        if (!result.Success)
        {
            ShowValidationError(result.Error);
            return;
        }

        SavedOrDeleted = true;
        Close();
    }

    private void OnDeleteClicked(object sender, RoutedEventArgs e)
    {
        if (_editingId is null) return;

        if (!_awaitingDeleteConfirm)
        {
            _awaitingDeleteConfirm = true;
            DeleteBtn.Content = "Confirm Delete";
            return;
        }

        if (_calendarService.DeleteEvent(_editingId))
        {
            SavedOrDeleted = true;
            Close();
        }
    }

    private void ShowValidationError(string message)
    {
        ValidationText.Text = message;
        ValidationBanner.Visibility = Visibility.Visible;
    }

    private void OnTitleBarDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void OnCancelClicked(object sender, RoutedEventArgs e) => Close();
}
