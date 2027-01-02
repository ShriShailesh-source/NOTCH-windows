using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Island.App.Controls;

public enum PetMood
{
    Sleep,
    Awake,
    Run,
    Hop,
    Celebrate,
    Tired
}

/// <summary>Someone peeking out from under the island, holding the edge. The top 4px overlap the pill.</summary>
public sealed class IslandPet : Canvas
{
    internal static readonly Brush Dark = Frozen(Color.FromRgb(0x0A, 0x0B, 0x0F));
    internal static readonly Brush Plain = Frozen(Color.FromRgb(0xF5, 0xF7, 0xFA));
    private static readonly Brush Asking = Frozen(Color.FromRgb(0xFF, 0xB4, 0x5C));
    private static readonly Brush Done = Frozen(Color.FromRgb(0x8F, 0xF0, 0xBF));

    private readonly Canvas _head = new() { Width = 36, Height = 22 };
    private readonly Path _face;
    private readonly Rectangle _leftEye = Eye();
    private readonly Rectangle _rightEye = Eye();
    private readonly Path _leftSmile = Smile();
    private readonly Path _rightSmile = Smile();
    private readonly Rectangle _leftPaw = Paw();
    private readonly Rectangle _rightPaw = Paw();
    private readonly TranslateTransform _move = new();
    private Brush _body = Plain;
    private PetMood _mood = PetMood.Sleep;
    private bool _animate = true;

    public IslandPet()
    {
        Width = 52;
        Height = 28;

        // Flat on top (hidden behind the edge), round underneath
        _face = new Path { Data = Geometry.Parse("M0,0 L36,0 L36,7 A18,12 0 0 1 0,7 Z") };
        _head.Children.Add(_face);
        Place(_head, _leftEye, 11, 6);
        Place(_head, _rightEye, 22, 6);
        Place(_head, _leftSmile, 10, 7);
        Place(_head, _rightSmile, 21, 7);
        _head.RenderTransform = _move;

        // The head only shows below the pill's edge
        var below = new Canvas { Width = 52, Height = 24, ClipToBounds = true };
        Place(below, _head, 8, 0);
        Place(this, below, 0, 4);
        Place(this, _leftPaw, 4, 0);
        Place(this, _rightPaw, 39, 0);

        // Nothing moves while it can't be seen
        IsVisibleChanged += (_, _) => Apply();
        Apply();
    }

    public PetMood Mood => _mood;

    /// <summary>His usual colour; orange and green keep meaning "asking" and "done".</summary>
    public Brush Body
    {
        set { _body = value; Apply(); }
    }

    public void SetMood(PetMood mood, bool animate)
    {
        if (mood == _mood && animate == _animate)
            return;
        _mood = mood;
        _animate = animate;
        Apply();
    }

    private void Apply()
    {
        double from = _move.Y;
        _move.BeginAnimation(TranslateTransform.YProperty, null);
        _leftEye.BeginAnimation(HeightProperty, null);
        _rightEye.BeginAnimation(HeightProperty, null);
        _leftPaw.BeginAnimation(TopProperty, null);
        _rightPaw.BeginAnimation(TopProperty, null);

        var colour = _mood switch { PetMood.Hop => Asking, PetMood.Celebrate => Done, _ => _body };
        _face.Fill = _leftPaw.Fill = _rightPaw.Fill = colour;

        bool happy = _mood == PetMood.Celebrate;
        _leftEye.Visibility = _rightEye.Visibility = happy ? Visibility.Collapsed : Visibility.Visible;
        _leftSmile.Visibility = _rightSmile.Visibility = happy ? Visibility.Visible : Visibility.Collapsed;
        double eye = _mood switch { PetMood.Sleep => 1.2, PetMood.Tired => 2.4, _ => 4.8 };
        _leftEye.Height = _rightEye.Height = eye;
        SetTop(_leftEye, 9 - eye / 2);
        SetTop(_rightEye, 9 - eye / 2);

        // How far it leans out: barely while asleep, furthest when it needs you
        double rest = _mood switch { PetMood.Sleep => -5, PetMood.Tired => -3, PetMood.Hop => 2, _ => 0 };
        _move.Y = rest;
        if (!_animate || !IsVisible)
            return;

        switch (_mood)
        {
            case PetMood.Run:
                _move.BeginAnimation(TranslateTransform.YProperty, Loop(-1, 2, 420));
                _leftPaw.BeginAnimation(TopProperty, Loop(0, -1.5, 210));
                _rightPaw.BeginAnimation(TopProperty, Loop(-1.5, 0, 210));
                Blink(_leftEye);
                Blink(_rightEye);
                break;
            case PetMood.Hop:
                // Hops to catch your eye, then waits leaning out: an agent can wait for hours, and
                // hopping all that time kept the processor busy
                var hop = Loop(-2, 3, 300);
                hop.RepeatBehavior = new RepeatBehavior(TimeSpan.FromSeconds(10));
                hop.FillBehavior = FillBehavior.Stop;
                _move.BeginAnimation(TranslateTransform.YProperty, hop);
                break;
            case PetMood.Celebrate:
                _move.BeginAnimation(TranslateTransform.YProperty, Loop(-3, 2, 220));
                break;
            default:
                // Slides to its new place, then stays still apart from blinking
                var slide = new DoubleAnimation(from, rest, TimeSpan.FromMilliseconds(260))
                {
                    FillBehavior = FillBehavior.Stop,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                _move.BeginAnimation(TranslateTransform.YProperty, slide);
                if (_mood == PetMood.Awake)
                {
                    Blink(_leftEye);
                    Blink(_rightEye);
                }
                break;
        }
    }

    internal static void Place(Canvas canvas, UIElement child, double left, double top)
    {
        SetLeft(child, left);
        SetTop(child, top);
        canvas.Children.Add(child);
    }

    private static DoubleAnimation Loop(double from, double to, int milliseconds)
    {
        var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Timeline.SetDesiredFrameRate(animation, 30);
        return animation;
    }

    private static void Blink(Rectangle eye)
    {
        var blink = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(4.8, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.8))));
        blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(4.8, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.95))));
        Timeline.SetDesiredFrameRate(blink, 20);
        eye.BeginAnimation(HeightProperty, blink);
    }

    private static SolidColorBrush Frozen(Color colour)
    {
        var brush = new SolidColorBrush(colour);
        brush.Freeze();
        return brush;
    }

    private static Rectangle Eye() => new() { Width = 3.4, Height = 4.8, RadiusX = 1.7, RadiusY = 1.7, Fill = Dark };

    internal static Path Smile() => new()
    {
        Data = Geometry.Parse("M0,3 Q2.5,-1 5,3"), Stroke = Dark, StrokeThickness = 1.5,
        StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
    };

    internal static Rectangle Paw() => new()
    {
        Width = 9, Height = 8, RadiusX = 4, RadiusY = 4, Stroke = Dark, StrokeThickness = 1
    };
}
