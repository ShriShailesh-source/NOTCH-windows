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
    Munch,
    Tired
}

/// <summary>A tiny liquid drop with two eyes that lives in the island and shows what is going on.</summary>
public sealed class IslandPet : Canvas
{
    private readonly Canvas _body = new() { Width = 24, Height = 20, RenderTransformOrigin = new Point(0.5, 1) };
    private readonly Rectangle _leftEye = Eye();
    private readonly Rectangle _rightEye = Eye();
    private readonly Ellipse _leftFoot = Foot();
    private readonly Ellipse _rightFoot = Foot();
    private readonly TextBlock _snore;
    private readonly ScaleTransform _scale = new();
    private readonly RotateTransform _tilt = new();
    private readonly TranslateTransform _move = new();
    private PetMood _mood = PetMood.Sleep;
    private bool _animate = true;

    public IslandPet()
    {
        Width = 24;
        Height = 20;
        Background = Brushes.Transparent;

        var shape = new Path
        {
            Fill = new LinearGradientBrush(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xAE, 0xB7, 0xC8), 90),
            // A drop of water: a soft point on top, round underneath
            Data = Geometry.Parse("M12,0 C13,0 20.5,7.5 20.5,12 C20.5,16.5 16.7,19.5 12,19.5 C7.3,19.5 3.5,16.5 3.5,12 C3.5,7.5 11,0 12,0 Z")
        };
        _body.Children.Add(shape);
        _body.Children.Add(_leftEye);
        _body.Children.Add(_rightEye);
        SetLeft(_leftEye, 8.2);
        SetLeft(_rightEye, 13.4);

        var transforms = new TransformGroup();
        transforms.Children.Add(_scale);
        transforms.Children.Add(_tilt);
        transforms.Children.Add(_move);
        _body.RenderTransform = transforms;

        _snore = new TextBlock
        {
            Text = "z", FontSize = 9, FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF))
        };

        Children.Add(_leftFoot);
        Children.Add(_rightFoot);
        Children.Add(_body);
        Children.Add(_snore);
        SetLeft(_leftFoot, 6);
        SetLeft(_rightFoot, 14);
        SetTop(_leftFoot, 17);
        SetTop(_rightFoot, 17);
        SetLeft(_snore, 22);
        SetTop(_snore, -5);

        // Nothing moves while it can't be seen
        IsVisibleChanged += (_, _) => Apply();
        Apply();
    }

    public PetMood Mood => _mood;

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
        // Back to a still, neutral pose first
        foreach (var (target, property) in new (IAnimatable, DependencyProperty)[]
        {
            (_scale, ScaleTransform.ScaleXProperty), (_scale, ScaleTransform.ScaleYProperty),
            (_tilt, RotateTransform.AngleProperty),
            (_move, TranslateTransform.XProperty), (_move, TranslateTransform.YProperty),
            (_leftEye, HeightProperty), (_rightEye, HeightProperty),
            (_leftFoot, TopProperty), (_rightFoot, TopProperty),
            (_snore, OpacityProperty)
        })
        {
            target.BeginAnimation(property, null);
        }

        _tilt.CenterX = 12;
        _tilt.CenterY = 19;

        double eye = _mood switch { PetMood.Sleep => 1.2, PetMood.Tired => 2.2, _ => 3.6 };
        _leftEye.Height = _rightEye.Height = eye;
        SetTop(_leftEye, 12.5 - eye / 2);
        SetTop(_rightEye, 12.5 - eye / 2);
        _leftFoot.Visibility = _rightFoot.Visibility = _mood == PetMood.Run ? Visibility.Visible : Visibility.Collapsed;
        _snore.Visibility = _mood == PetMood.Sleep ? Visibility.Visible : Visibility.Collapsed;

        if (!_animate || !IsVisible)
            return;

        switch (_mood)
        {
            case PetMood.Sleep:
                // Breathing is left off on battery, where redrawing all day would matter
                if (SystemParameters.PowerLineStatus == PowerLineStatus.Offline)
                    break;
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, Loop(1, 0.86, 1500, 12));
                _snore.BeginAnimation(OpacityProperty, Loop(0.2, 1, 1500, 12));
                break;
            case PetMood.Awake:
                Blink(_leftEye);
                Blink(_rightEye);
                break;
            case PetMood.Run:
                _move.BeginAnimation(TranslateTransform.XProperty, Loop(-3, 3, 420, 30));
                _move.BeginAnimation(TranslateTransform.YProperty, Loop(0, -2.5, 140, 30));
                _leftFoot.BeginAnimation(TopProperty, Loop(17, 14, 140, 30));
                _rightFoot.BeginAnimation(TopProperty, Loop(14, 17, 140, 30));
                break;
            case PetMood.Hop:
                _move.BeginAnimation(TranslateTransform.YProperty, Loop(0, -5, 300, 30));
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, Loop(0.92, 1.08, 300, 30));
                break;
            case PetMood.Celebrate:
                _move.BeginAnimation(TranslateTransform.YProperty, Loop(0, -5, 220, 30));
                _tilt.BeginAnimation(RotateTransform.AngleProperty, Loop(-14, 14, 440, 30));
                break;
            case PetMood.Munch:
                _scale.BeginAnimation(ScaleTransform.ScaleYProperty, Loop(1, 0.82, 200, 30));
                _scale.BeginAnimation(ScaleTransform.ScaleXProperty, Loop(1, 1.08, 200, 30));
                break;
        }
    }

    private static DoubleAnimation Loop(double from, double to, int milliseconds, int framesPerSecond)
    {
        var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Timeline.SetDesiredFrameRate(animation, framesPerSecond);
        return animation;
    }

    private static void Blink(Rectangle eye)
    {
        var blink = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(3.6, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.8))));
        blink.KeyFrames.Add(new DiscreteDoubleKeyFrame(3.6, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(2.95))));
        Timeline.SetDesiredFrameRate(blink, 20);
        eye.BeginAnimation(HeightProperty, blink);
    }

    private static Rectangle Eye() => new()
    {
        Width = 2.4, Height = 3.6, RadiusX = 1.2, RadiusY = 1.2,
        Fill = new SolidColorBrush(Color.FromRgb(0x0A, 0x0B, 0x0F))
    };

    private static Ellipse Foot() => new()
    {
        Width = 4, Height = 3,
        Fill = new SolidColorBrush(Color.FromRgb(0xC4, 0xCC, 0xDA))
    };
}
