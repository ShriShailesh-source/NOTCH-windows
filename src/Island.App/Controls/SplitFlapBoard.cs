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
    private const double BlinkSeconds = 1.4; // both blinks together
    private const double FillSeconds = 0.2; // the colour coming up behind the word
    private const string Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ";

    // Dark tiles in every theme; the look only tints them
    private Brush _topHalf = Frozen(0x2B, 0x2D, 0x34);
    private Brush _bottomHalf = Frozen(0x22, 0x24, 0x2A);
    private Brush _nameBrush = Frozen(0xFF, 0xFF, 0xFF);
    private Typeface _letterFace = Face(new FontFamily("Cascadia Mono, Consolas"));
    private static readonly Brush DarkInk = Frozen(0x0A, 0x0B, 0x0F);
    public static readonly Brush Green = Frozen(0x5C, 0xD6, 0x9C);
    public static readonly Brush Orange = Frozen(0xF2, 0xB4, 0x5C);
    private static readonly Pen SplitLine = FrozenPen(0x0A, 0x0B, 0x0F);
    private static Typeface Face(FontFamily font) => new(font, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public Themes.IslandStyle Look
    {
        set
        {
            _topHalf = Frozen(value.BoardTop.R, value.BoardTop.G, value.BoardTop.B);
            _bottomHalf = Frozen(value.BoardBottom.R, value.BoardBottom.G, value.BoardBottom.B);
            _nameBrush = Frozen(value.BoardInk.R, value.BoardInk.G, value.BoardInk.B);
            _letterFace = Face(value.BoardFont);
            InvalidateVisual();
        }
    }

    private readonly Random _random = new();
    private string _name = string.Empty;
    private string _word = string.Empty;
    private Brush _wordBrush = Green;
    private string _letters = string.Empty; // the text without its spaces, one tile each
    private double[] _tileX = Array.Empty<double>();
    private double[] _lockAt = Array.Empty<double>();
    private char[][] _reels = Array.Empty<char[]>(); // per tile: the final letter first, then the ones shown before it
    private TimeSpan? _startedAt;
    private double _elapsed = FlipSeconds;
    private double _runsFrom;
    private double _runsFor;
    private bool _blink;
    private bool _fill;
    private bool _running;

    public SplitFlapBoard()
    {
        Height = TileHeight;
        Unloaded += (_, _) => Stop();
    }

    public string Text => $"{_name} {_word}".Trim();
    public bool IsFlipping => _running;

    /// <summary>How far the word's tiles have turned to its colour, from 0 to 1.</summary>
    internal double Filled => !_fill ? 0 : _elapsed >= EndsAt ? 1 : Math.Max(0, (_elapsed - FlipSeconds) / FillSeconds);

    private double EndsAt => FlipSeconds + (_fill ? FillSeconds : 0);

    public void Show(string name, string word, Brush wordBrush, bool animate, bool blink = false, bool fill = false, double delay = 0)
    {
        Stop();
        _name = name;
        _word = word;
        _wordBrush = wordBrush;
        _fill = fill;
        _elapsed = EndsAt;
        _letters = Text.Replace(" ", string.Empty);
        _tileX = new double[_letters.Length];
        double x = 0;
        int tile = 0;
        foreach (char c in Text)
        {
            if (c == ' ')
            {
                x += WordGap - TileGap;
                continue;
            }
            _tileX[tile++] = x;
            x += TileWidth + TileGap;
        }
        Width = x - TileGap;
        AutomationProperties.SetName(this, Text);

        SpinFrom(0, startOnText: false);
        if (animate)
            Run(blink, from: -delay);
        InvalidateVisual();
    }

    /// <summary>Flips the coloured words away and back; the name stays still.</summary>
    public void FlipWordAgain()
    {
        Stop();
        SpinFrom(_name.Length, startOnText: true);
        Run(blink: false);
        InvalidateVisual();
    }

    /// <summary>Two more soft dips, with the letters in place.</summary>
    public void BlinkAgain()
    {
        Stop();
        Run(blink: true, from: FlipSeconds);
    }

    private void SpinFrom(int first, bool startOnText)
    {
        int last = _letters.Length - 1;
        _lockAt = new double[_letters.Length];
        _reels = new char[_letters.Length][];
        for (int i = 0; i < _letters.Length; i++)
        {
            if (i >= first)
                _lockAt[i] = last == first ? FlipSeconds : FirstLock + (FlipSeconds - FirstLock) * (i - first) / (last - first);
            var reel = new char[(int)Math.Ceiling(_lockAt[i] / OneFlip) + 1];
            reel[0] = _letters[i];
            for (int k = 1; k < reel.Length; k++)
            {
                do reel[k] = Letters[_random.Next(Letters.Length)];
                while (reel[k] == reel[k - 1] || reel[k] == reel[0]);
            }
            if (startOnText)
                reel[^1] = _letters[i];
            _reels[i] = reel;
        }
    }

    private void Run(bool blink, double from = 0)
    {
        _blink = blink;
        _runsFor = blink ? FlipSeconds + BlinkSeconds : EndsAt;
        _elapsed = _runsFrom = from;
        _startedAt = null;
        _running = true;
        AmbientFrames.Add(OnFrame);
    }

    public void Stop()
    {
        if (!_running)
            return;
        _running = false;
        AmbientFrames.Remove(OnFrame);
        _blink = false;
        _elapsed = EndsAt;
        InvalidateVisual();
    }

    /// <summary>How strongly the board shows at a moment: two soft dips once the letters are in.</summary>
    internal static double BlinkOpacity(double seconds)
    {
        double t = (seconds - FlipSeconds) / BlinkSeconds;
        return t is <= 0 or >= 1 ? 1 : 1 - 0.5 * Math.Pow(Math.Sin(t * 2 * Math.PI), 2);
    }

    /// <summary>The letters on the board at a moment, for tests.</summary>
    internal string LettersAt(double seconds)
    {
        var shown = new char[_reels.Length];
        for (int i = 0; i < shown.Length; i++)
            shown[i] = _reels[i][Math.Min((int)Math.Ceiling(Math.Max(0, _lockAt[i] - seconds) / OneFlip - 1e-6), _reels[i].Length - 1)];
        return new string(shown);
    }

    private void OnFrame(TimeSpan now)
    {
        _startedAt ??= now;
        _elapsed = _runsFrom + (now - _startedAt.Value).TotalSeconds;
        if (_elapsed >= _runsFor)
            Stop();
        else
            InvalidateVisual();
    }

    protected override Size MeasureOverride(Size availableSize) => new(double.IsNaN(Width) ? 0 : Width, TileHeight);

    protected override void OnRender(DrawingContext dc)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (_blink)
            dc.PushOpacity(BlinkOpacity(_elapsed));
        for (int i = 0; i < _reels.Length; i++)
        {
            bool word = i >= _name.Length;
            DrawTile(dc, _tileX[i], _reels[i], _lockAt[i] - _elapsed, word ? _wordBrush : _nameBrush, dpi);
            if (!word || Filled <= 0)
                continue;
            dc.PushOpacity(Filled);
            DrawLetter(dc, _tileX[i], _reels[i][0], DarkInk, _wordBrush, dpi);
            DrawSplit(dc, _tileX[i]);
            dc.Pop();
        }
        if (_blink)
            dc.Pop();
    }

    private void DrawTile(DrawingContext dc, double x, char[] reel, double remaining, Brush ink, double dpi)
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
        DrawSplit(dc, x);
    }

    private static void DrawSplit(DrawingContext dc, double x)
        => dc.DrawLine(SplitLine, new Point(x, TileHeight / 2), new Point(x + TileWidth, TileHeight / 2));

    private void DrawLetter(DrawingContext dc, double x, char letter, Brush ink, Brush tile, double dpi)
    {
        dc.DrawRoundedRectangle(tile, null, new Rect(x, 0, TileWidth, TileHeight), 3.5, 3.5);
        var glyph = new FormattedText(letter.ToString(), CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _letterFace, 17, ink, dpi);
        dc.DrawText(glyph, new Point(x + (TileWidth - glyph.Width) / 2, (TileHeight - glyph.Height) / 2));
    }

    private void DrawHalf(DrawingContext dc, double x, char letter, Brush ink, double dpi, bool top, double scale)
    {
        if (scale <= 0.01)
            return;
        const double middle = TileHeight / 2;
        dc.PushTransform(new ScaleTransform(1, scale, 0, middle));
        dc.PushClip(new RectangleGeometry(new Rect(x, top ? 0 : middle, TileWidth, middle)));
        DrawLetter(dc, x, letter, ink, top ? _topHalf : _bottomHalf, dpi);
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
