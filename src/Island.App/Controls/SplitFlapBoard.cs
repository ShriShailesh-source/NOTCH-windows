using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Media;
using Island.App.Animation;

namespace Island.App.Controls;

/// <summary>A small station board: each letter flips through random ones, then they lock in from left to right.
/// The size is fixed by the final text, so nothing moves while it flips.</summary>
public sealed class SplitFlapBoard : FrameworkElement
{
    public const double FlipSeconds = 1.2;

    private const double TileWidth = 19, TileHeight = 26, TileGap = 2, WordGap = 9;
    private const double FirstLock = 0.4;
    private const double OneFlip = 0.08;
    private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    // The tiles are dark in every theme, so their colours are fixed too
    private static readonly Brush TopHalf = Frozen(0x2B, 0x2D, 0x34);
    private static readonly Brush BottomHalf = Frozen(0x22, 0x24, 0x2A);
    private static readonly Brush NameBrush = Frozen(0xFF, 0xFF, 0xFF);
    private static readonly Brush DoneBrush = Frozen(0x5C, 0xD6, 0x9C); // the green of a finished agent
    private static readonly Pen SplitLine = FrozenPen(0x0A, 0x0B, 0x0F);
    private static readonly Typeface Mono = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    private readonly Random _random = new();
    private string _name = string.Empty;
    private string _word = string.Empty;
    private char[][] _reels = Array.Empty<char[]>(); // per tile: the final letter first, then the ones shown before it
    private TimeSpan? _startedAt;
    private double _elapsed = FlipSeconds;
    private bool _running;

    public SplitFlapBoard()
    {
        Height = TileHeight;
        Unloaded += (_, _) => Stop();
    }

    public string Text => $"{_name} {_word}";
    public bool IsFlipping => _running;

    public void Show(string name, string word, bool animate)
    {
        Stop();
        _name = name;
        _word = word;
        int count = name.Length + word.Length;
        Width = count * (TileWidth + TileGap) - TileGap * 2 + WordGap;
        AutomationProperties.SetName(this, Text);

        _reels = new char[count][];
        for (int i = 0; i < count; i++)
        {
            var reel = new char[(int)Math.Ceiling(LockTime(i) / OneFlip) + 1];
            reel[0] = i < name.Length ? name[i] : word[i - name.Length];
            for (int k = 1; k < reel.Length; k++)
            {
                do reel[k] = Letters[_random.Next(Letters.Length)];
                while (reel[k] == reel[k - 1]);
            }
            _reels[i] = reel;
        }

        _elapsed = animate ? 0 : FlipSeconds;
        if (animate)
        {
            _startedAt = null;
            _running = true;
            AmbientFrames.Add(OnFrame);
        }
        InvalidateVisual();
    }

    public void Stop()
    {
        if (!_running)
            return;
        _running = false;
        AmbientFrames.Remove(OnFrame);
        _elapsed = FlipSeconds;
        InvalidateVisual();
    }

    /// <summary>The letters on the board at a moment, for tests.</summary>
    internal string LettersAt(double seconds)
    {
        var shown = new char[_reels.Length];
        for (int i = 0; i < shown.Length; i++)
            shown[i] = _reels[i][Math.Min((int)Math.Ceiling(Math.Max(0, LockTime(i) - seconds) / OneFlip - 1e-6), _reels[i].Length - 1)];
        return new string(shown);
    }

    internal void HoldAtForTest(double seconds)
    {
        Stop();
        _elapsed = seconds;
        InvalidateVisual();
    }

    private double LockTime(int tile)
    {
        int last = _name.Length + _word.Length - 1;
        return last <= 0 ? FlipSeconds : FirstLock + (FlipSeconds - FirstLock) * tile / last;
    }

    private void OnFrame(TimeSpan now)
    {
        _startedAt ??= now;
        _elapsed = (now - _startedAt.Value).TotalSeconds;
        if (_elapsed >= FlipSeconds)
            Stop();
        else
            InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(double.IsNaN(Width) ? 0 : Width, TileHeight);

    protected override void OnRender(DrawingContext dc)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int i = 0; i < _reels.Length; i++)
        {
            bool isWord = i >= _name.Length;
            double x = i * (TileWidth + TileGap) + (isWord ? WordGap - TileGap : 0);
            DrawTile(dc, x, _reels[i], LockTime(i) - _elapsed, isWord ? DoneBrush : NameBrush, dpi);
        }
    }

    private static void DrawTile(DrawingContext dc, double x, char[] reel, double remaining, Brush ink, double dpi)
    {
        const double middle = TileHeight / 2;
        if (remaining <= 0)
        {
            DrawHalf(dc, x, reel[0], ink, dpi, top: true, 1);
            DrawHalf(dc, x, reel[0], ink, dpi, top: false, 1);
        }
        else
        {
            // Falling from the old letter to the next: its top half folds down, then the new bottom half drops
            double flips = remaining / OneFlip;
            int old = Math.Clamp((int)Math.Ceiling(flips), 1, reel.Length - 1);
            double p = Math.Clamp(old - flips, 0, 1);
            DrawHalf(dc, x, reel[old - 1], ink, dpi, top: true, 1);
            DrawHalf(dc, x, reel[old], ink, dpi, top: false, 1);
            if (p < 0.5)
                DrawHalf(dc, x, reel[old], ink, dpi, top: true, 1 - 2 * p);
            else
                DrawHalf(dc, x, reel[old - 1], ink, dpi, top: false, 2 * p - 1);
        }
        dc.DrawLine(SplitLine, new Point(x, middle), new Point(x + TileWidth, middle));
    }

    private static void DrawHalf(DrawingContext dc, double x, char letter, Brush ink, double dpi, bool top, double scale)
    {
        if (scale <= 0.01)
            return;
        const double middle = TileHeight / 2;
        var tile = new Rect(x, 0, TileWidth, TileHeight);
        dc.PushTransform(new ScaleTransform(1, scale, 0, middle));
        dc.PushClip(new RectangleGeometry(new Rect(x, top ? 0 : middle, TileWidth, middle)));
        dc.DrawRoundedRectangle(top ? TopHalf : BottomHalf, null, tile, 3.5, 3.5);
        var glyph = new FormattedText(letter.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Mono, 17, ink, dpi);
        dc.DrawText(glyph, new Point(x + (TileWidth - glyph.Width) / 2, (TileHeight - glyph.Height) / 2));
        dc.Pop();
        dc.Pop();
    }

    private static Brush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(byte r, byte g, byte b)
    {
        var pen = new Pen(Frozen(r, g, b), 1);
        pen.Freeze();
        return pen;
    }
}
