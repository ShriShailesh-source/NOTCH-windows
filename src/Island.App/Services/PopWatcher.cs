using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Island.App.Controls;
using Island.App.Views;
using Island.Core.Models;
using Island.Core.Services;
using Island.Core.SystemControl;
using Windows.Devices.Enumeration;
using Path = System.IO.Path;
using IconPath = System.Windows.Shapes.Path;

namespace Island.App.Services;

/// <summary>Watches for things worth a pop-up: power, audio device, volume, brightness, screenshots, meetings.</summary>
public sealed class PopWatcher : IDisposable
{
    private readonly AudioControlService _audio;
    private readonly CalendarService _calendar;
    private readonly Func<AppSettings> _settings;
    private readonly Func<(Point Top, Point Below, bool Open, bool Blocked)> _island;
    private readonly Action<bool> _micMuted;
    private readonly FontFamily _font;
    private readonly PopPill _pill = new();
    private readonly DispatcherTimer _timer;
    private readonly IDisposable? _brightnessWatch;
    private readonly string _shotFolder = Path.Combine(Path.GetTempPath(), "ISLAND-screenshots");
    private readonly HashSet<string> _announcedMeetings = new();

    private AudioQuickState? _lastAudio;
    private bool _readingAudio;
    private bool _pluggedIn;
    private uint _clipSequence;
    private DateTime _lastShotUtc;
    private int _lastShotPixels;
    private uint _shotSequence;
    private int _ticks;
    private bool _disposed;

    public PopWatcher(
        AudioControlService audio,
        CalendarService calendar,
        WindowsQuickControlsService quickControls,
        Func<AppSettings> settings,
        Func<(Point Top, Point Below, bool Open, bool Blocked)> island,
        Action<bool> micMuted,
        FontFamily font)
    {
        _audio = audio;
        _calendar = calendar;
        _settings = settings;
        _island = island;
        _micMuted = micMuted;
        _font = font;
        _pill.FontFamily = font;

        _pluggedIn = SystemParameters.PowerLineStatus == PowerLineStatus.Online;
        _clipSequence = GetClipboardSequenceNumber();
        ClearShots();

        var dispatcher = Dispatcher.CurrentDispatcher;
        _brightnessWatch = quickControls.WatchBrightness(percent => dispatcher.BeginInvoke(() => ShowLevel("brightness", percent, false)));

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _timer.Tick += OnTick;
        _timer.Start();
    }

    private async void OnTick(object? sender, EventArgs e)
    {
        try
        {
            _ticks++;
            if (_island().Blocked)
                HideNow();

            CheckPower();
            CheckClipboard();
            if (_ticks % 16 == 0)
                CheckMeetings();
            await CheckAudioAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Pop-up watcher: {ex.Message}");
        }
    }

    /// <summary>True while the pointer is on a pop-up, so the island underneath should not open.</summary>
    public bool PointerOnPopUp => _pill.IsVisible && _pill.IsMouseOver;

    /// <summary>An app went full screen: whatever is showing goes away at once.</summary>
    public void HideNow() => _pill.HideNow();

    private bool Allowed => _settings().NotificationsEnabled && !_island().Blocked;

    private void Pop(string key, UIElement content, TimeSpan duration)
    {
        var island = _island();
        if (island.Blocked)
            return;
        var settings = _settings();
        // Over the pill when it is closed, under the panel when it is open
        _pill.Pop(key, content, duration, island.Open ? island.Below : island.Top,
            settings.AnimationsEnabled && !settings.ReducedMotion);
    }

    // ---- Charging ----

    private void CheckPower()
    {
        bool pluggedIn = SystemParameters.PowerLineStatus == PowerLineStatus.Online;
        if (pluggedIn == _pluggedIn)
            return;
        _pluggedIn = pluggedIn;
        if (!pluggedIn || !Allowed || !GetSystemPowerStatus(out var power) || power.BatteryLifePercent > 100)
            return;

        int percent = power.BatteryLifePercent;
        var green = new SolidColorBrush(Color.FromRgb(0x5C, 0xD6, 0x9C));

        var fill = new Border { Height = 12, CornerRadius = new CornerRadius(3), Background = green, HorizontalAlignment = HorizontalAlignment.Left };
        var battery = new Grid { Width = 40, Height = 20, VerticalAlignment = VerticalAlignment.Center };
        battery.Children.Add(new Border
        {
            Width = 36, Height = 20, CornerRadius = new CornerRadius(6), HorizontalAlignment = HorizontalAlignment.Left,
            BorderThickness = new Thickness(1.5), BorderBrush = Soft(0x66), Padding = new Thickness(2.5, 2.5, 2.5, 2.5), Child = fill
        });
        battery.Children.Add(new Border { Width = 2.5, Height = 8, CornerRadius = new CornerRadius(1), Background = Soft(0x66), HorizontalAlignment = HorizontalAlignment.Right });
        fill.BeginAnimation(FrameworkElement.WidthProperty, new DoubleAnimation(0, 28.0 * percent / 100, TimeSpan.FromMilliseconds(900))
        {
            BeginTime = TimeSpan.FromMilliseconds(180),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });

        var row = new DockPanel { Width = 210, Height = 26 };
        var number = Label($"{percent}%", 16, FontWeights.SemiBold, green);
        DockPanel.SetDock(number, Dock.Right);
        DockPanel.SetDock(battery, Dock.Right);
        row.Children.Add(battery);
        number.Margin = new Thickness(0, 0, 8, 0);
        row.Children.Add(number);
        var words = Label(PowerWords(power.BatteryFlag, percent), 13, FontWeights.SemiBold, Brushes.White);
        row.Children.Add(words);
        Pop("power", row, TimeSpan.FromSeconds(3));
        _ = FollowChargingAsync(words);
    }

    // Plugged in is not the same as charging: the battery may be full, or held at a limit
    internal static string PowerWords(byte batteryFlag, int percent)
        => percent >= 100 ? "Fully charged" : (batteryFlag & 8) != 0 ? "Charging" : "Plugged in";

    // Windows takes a moment to notice that charging has begun
    private static async Task FollowChargingAsync(TextBlock words)
    {
        for (int i = 0; i < 5; i++)
        {
            await Task.Delay(500);
            if (GetSystemPowerStatus(out var now) && now.AcLineStatus == 1 && now.BatteryLifePercent <= 100)
                words.Text = PowerWords(now.BatteryFlag, now.BatteryLifePercent);
        }
    }

    // ---- Volume, headphones, mic ----

    private async Task CheckAudioAsync()
    {
        if (_readingAudio)
            return;
        _readingAudio = true;
        try
        {
            var now = await Task.Run(() => _audio.GetQuickState());
            if (now is null || _disposed)
                return;
            var before = _lastAudio;
            _lastAudio = now;
            _micMuted(now.HasMic && now.MicMuted);
            if (before is null)
                return;

            if (before.OutputId != now.OutputId)
                ShowDevice(now);
            else if (before.Volume != now.Volume || before.Muted != now.Muted)
                ShowLevel("volume", now.Volume, now.Muted);
        }
        finally
        {
            _readingAudio = false;
        }
    }

    /// <summary>Volume and brightness as a bar. Silent while the island is open unless asked for.</summary>
    public void ShowLevel(string kind, int percent, bool muted, bool evenIfOpen = false)
    {
        if (_disposed || !Allowed || (_island().Open && !evenIfOpen))
            return;
        // A device or charging card matters more than the level bar
        if (_pill.CurrentKey is "device" or "power" or "screenshot" or "meeting" && !evenIfOpen)
            return;

        bool sound = kind == "volume";
        var row = new StackPanel { Orientation = Orientation.Horizontal, Height = 22 };
        row.Children.Add(Icon(!sound ? SunIcon : muted ? MutedIcon : SpeakerIcon, 16));

        var track = new Grid { Width = 150, Height = 6, Margin = new Thickness(12, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
        track.Children.Add(new Border { CornerRadius = new CornerRadius(3), Background = Soft(0x22) });
        track.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(3), Background = muted ? Soft(0x55) : Brushes.White,
            Width = 150.0 * Math.Clamp(percent, 0, 100) / 100, HorizontalAlignment = HorizontalAlignment.Left
        });
        row.Children.Add(track);

        var number = Label(muted ? "Off" : $"{percent}", 13, FontWeights.SemiBold, Brushes.White);
        number.Width = 28;
        number.TextAlignment = TextAlignment.Right;
        row.Children.Add(number);
        Pop(kind, row, TimeSpan.FromSeconds(1.4));
    }

    private void ShowDevice(AudioQuickState state)
    {
        if (!Allowed)
            return;

        var name = state.OutputName;
        bool headphones = Regex.IsMatch(name, "head|buds|pods|airdopes|wh-|wf-", RegexOptions.IgnoreCase);
        var detail = Label(headphones ? "Connected" : "Sound now plays here", 12, FontWeights.Normal, Soft(0xB0));

        var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        var title = Label(name, 13, FontWeights.SemiBold, Brushes.White);
        title.MaxWidth = 230;
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        text.Children.Add(title);
        text.Children.Add(detail);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Disc(Icon(headphones ? HeadphonesIcon : SpeakerIcon, 18)));
        row.Children.Add(text);
        Pop("device", row, TimeSpan.FromSeconds(3.5));
        _ = AddBatteryAsync(name, detail);
    }

    // Windows only reports a battery level for some Bluetooth devices
    private static async Task AddBatteryAsync(string audioName, TextBlock detail)
    {
        try
        {
            const string batteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
            var match = Regex.Match(audioName, @"\(([^()]+)\)");
            var core = (match.Success ? match.Groups[1].Value : audioName)
                .Replace("Hands-Free", "", StringComparison.OrdinalIgnoreCase)
                .Replace("Stereo", "", StringComparison.OrdinalIgnoreCase)
                .Trim();
            if (core.Length < 3)
                return;

            var devices = await DeviceInformation.FindAllAsync(string.Empty, new[] { batteryKey }, DeviceInformationKind.Device);
            foreach (var device in devices)
            {
                if (device.Name.Contains(core, StringComparison.OrdinalIgnoreCase) &&
                    device.Properties.TryGetValue(batteryKey, out var value) && value is byte level)
                {
                    detail.Text = $"Connected · Battery {level}%";
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not read device battery: {ex.Message}");
        }
    }

    // ---- Screenshots ----

    private void CheckClipboard()
    {
        uint sequence = GetClipboardSequenceNumber();
        if (sequence == _clipSequence)
            return;

        try
        {
            if (!Allowed)
            {
                _clipSequence = sequence;
                return;
            }

            var data = Clipboard.GetDataObject();
            // A screenshot is a bare picture: copies from web pages and documents bring text or HTML with them
            if (data is null || !Clipboard.ContainsImage() || Clipboard.ContainsText() || Clipboard.ContainsFileDropList() ||
                data.GetDataPresent(DataFormats.Html) ||
                data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") ||
                data.GetDataPresent("Clipboard Viewer Ignore"))
            {
                _clipSequence = sequence;
                return;
            }

            var raw = Clipboard.GetImage();
            _clipSequence = sequence;
            if (raw is null)
                return;

            // Windows sometimes marks every pixel see-through, so drop the alpha channel
            var image = new FormatConvertedBitmap(raw, PixelFormats.Bgr24, null, 0);
            image.Freeze();

            int pixels = image.PixelWidth * image.PixelHeight;
            if (pixels == _lastShotPixels && DateTime.UtcNow - _lastShotUtc < TimeSpan.FromSeconds(1.5))
            {
                _shotSequence = sequence; // the same picture written twice
                return;
            }
            _shotSequence = sequence;
            _lastShotPixels = pixels;
            _lastShotUtc = DateTime.UtcNow;
            ShowShot(image);
        }
        catch (COMException)
        {
            // Another app still has the clipboard open; look again on the next tick
        }
    }

    private void ShowShot(BitmapSource image)
    {
        Directory.CreateDirectory(_shotFolder);
        var file = Path.Combine(_shotFolder, $"Screenshot {DateTime.Now:yyyy-MM-dd HHmmss}.png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(file))
            encoder.Save(stream);

        var thumb = new Image { Source = image, Stretch = Stretch.UniformToFill, Width = 96, Height = 60 };
        var frame = new Border
        {
            Width = 98, Height = 62, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            BorderBrush = Soft(0x40), Cursor = Cursors.Hand, ToolTip = "Drag me into a folder or a chat",
            Child = thumb
        };
        thumb.Clip = new RectangleGeometry(new Rect(0, 0, 96, 60), 7, 7);
        frame.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || !File.Exists(file))
                return;
            var drag = new DataObject(DataFormats.FileDrop, new[] { file });
            if (DragDrop.DoDragDrop(frame, drag, DragDropEffects.Copy) != DragDropEffects.None)
                _pill.Dismiss();
        };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(PillButton("Copy", () =>
        {
            Clipboard.SetImage(image);
            _clipSequence = GetClipboardSequenceNumber();
            _pill.Dismiss();
        }));
        buttons.Children.Add(PillButton("Delete", () =>
        {
            // Only empty the clipboard if it still holds this picture
            if (GetClipboardSequenceNumber() == _shotSequence)
            {
                Clipboard.Clear();
                _clipSequence = GetClipboardSequenceNumber();
            }
            TryDelete(file);
            _pill.Dismiss();
        }));
        buttons.Children.Add(PillButton("✕", _pill.Dismiss));

        var text = new StackPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Label("Screenshot", 13, FontWeights.SemiBold, Brushes.White));
        text.Children.Add(buttons);

        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(frame);
        row.Children.Add(text);
        Pop("screenshot", row, TimeSpan.FromSeconds(7));
    }

    private void ClearShots()
    {
        try
        {
            if (Directory.Exists(_shotFolder))
                foreach (var file in Directory.GetFiles(_shotFolder, "Screenshot *.png"))
                    TryDelete(file);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not clear old screenshot copies: {ex.Message}");
        }
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Could not delete a screenshot copy: {ex.Message}");
        }
    }

    // ---- Meetings ----

    private void CheckMeetings()
    {
        bool fullscreen = _island().Blocked;
        if (!_settings().NotificationsEnabled || !_settings().CalendarEnabled || _pill.CurrentKey == "screenshot")
            return;

        var now = DateTimeOffset.Now;
        foreach (var meeting in _calendar.GetUpcomingEvents())
        {
            var startsIn = meeting.StartTime - now;
            if (meeting.IsAllDay || startsIn > TimeSpan.FromSeconds(65) || startsIn < TimeSpan.FromMinutes(-5))
                continue;
            var link = meeting.JoinUrl ?? MeetingLink.Find(meeting.Location, meeting.Description);
            if (link is null || !_announcedMeetings.Add($"{meeting.Id}@{meeting.StartTime.UtcTicks}"))
                continue;
            if (fullscreen)
                continue; // it has had its turn, so it doesn't turn up late afterwards

            var title = Label(meeting.Subject, 13, FontWeights.SemiBold, Brushes.White);
            title.MaxWidth = 190;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var text = new StackPanel { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(title);
            text.Children.Add(Label(startsIn > TimeSpan.Zero ? "Starts in a minute" : "Happening now", 12, FontWeights.Normal, Soft(0xB0)));

            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(text);
            row.Children.Add(PillButton("Join", () =>
            {
                try
                {
                    Process.Start(new ProcessStartInfo(link) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"Could not open the meeting link: {ex.Message}");
                }
                _pill.Dismiss();
            }, Color.FromRgb(0x2E, 0xA8, 0x6B)));
            row.Children.Add(PillButton("✕", _pill.Dismiss));
            Pop("meeting", row, TimeSpan.FromSeconds(60));
            return;
        }
    }

    // ---- Small pieces ----

    private const string SpeakerIcon = "M3,9V15H7L12,20V4L7,9H3M16.5,12C16.5,10.23 15.5,8.71 14,7.97V16C15.5,15.29 16.5,13.76 16.5,12M14,3.23V5.29C16.89,6.15 19,8.83 19,12C19,15.17 16.89,17.84 14,18.7V20.77C18,19.86 21,16.28 21,12C21,7.72 18,4.14 14,3.23Z";
    private const string MutedIcon = "M3,9V15H7L12,20V4L7,9H3M15,9.4L16.4,8L19,10.6L21.6,8L23,9.4L20.4,12L23,14.6L21.6,16L19,13.4L16.4,16L15,14.6L17.6,12L15,9.4Z";
    private const string HeadphonesIcon = "M12,1C7,1 3,5 3,10V17A3,3 0 0,0 6,20H9V12H5V10A7,7 0 0,1 12,3A7,7 0 0,1 19,10V12H15V20H18A3,3 0 0,0 21,17V10C21,5 16.97,1 12,1Z";
    private const string SunIcon = "M12,7A5,5 0 0,1 17,12A5,5 0 0,1 12,17A5,5 0 0,1 7,12A5,5 0 0,1 12,7M11,1H13V4H11V1M11,20H13V23H11V20M1,11H4V13H1V11M20,11H23V13H20V11M3.5,4.9L4.9,3.5L7,5.6L5.6,7L3.5,4.9M17,18.4L18.4,17L20.5,19.1L19.1,20.5L17,18.4M19.1,3.5L20.5,4.9L18.4,7L17,5.6L19.1,3.5M5.6,17L7,18.4L4.9,20.5L3.5,19.1L5.6,17Z";

    private static SolidColorBrush Soft(byte alpha) => new(Color.FromArgb(alpha, 0xFF, 0xFF, 0xFF));

    private TextBlock Label(string text, double size, FontWeight weight, Brush colour) => new()
    {
        Text = text, FontSize = size, FontWeight = weight, Foreground = colour,
        FontFamily = _font, VerticalAlignment = VerticalAlignment.Center
    };

    private static IconPath Icon(string data, double size) => new()
    {
        Data = Geometry.Parse(data), Width = size, Height = size, Stretch = Stretch.Uniform,
        Fill = Brushes.White, VerticalAlignment = VerticalAlignment.Center
    };

    private static Border Disc(UIElement child) => new()
    {
        Width = 38, Height = 38, CornerRadius = new CornerRadius(19), Background = Soft(0x18), Child = child
    };

    private Border PillButton(string text, Action click, Color? colour = null)
    {
        var rest = colour is { } c ? new SolidColorBrush(c) : Soft(0x1C);
        var button = new Border
        {
            CornerRadius = new CornerRadius(12), Background = rest, Cursor = Cursors.Hand,
            Padding = new Thickness(11, 4, 11, 4), Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Label(text, 12, FontWeights.SemiBold, Brushes.White)
        };
        button.MouseEnter += (_, _) => button.Opacity = 0.8;
        button.MouseLeave += (_, _) => button.Opacity = 1;
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            try
            {
                click();
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Pop-up button failed: {ex.Message}");
            }
        };
        return button;
    }

    public void Dispose()
    {
        _disposed = true;
        _timer.Stop();
        _brightnessWatch?.Dispose();
        ClearShots();
        _pill.Close();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte AcLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
}
