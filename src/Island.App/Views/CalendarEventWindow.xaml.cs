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
