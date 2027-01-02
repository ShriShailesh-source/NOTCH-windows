using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace Island.App.Controls;

/// <summary>The one from under the island, hanging below the pill with a DONE sign in both paws. Its top is the pill's edge.</summary>
public sealed class SignPet : Canvas
{
    public const double DropSeconds = 0.8; // waits for the pill, comes down and settles
    public const double WaveSeconds = 3;
    private const double PillFirst = 0.34;
    private const double Up = -54; // out of sight behind the pill
    private const double Past = 5;
    private const double Lean = 6; // degrees to each side

    private readonly TranslateTransform _drop = new();
    private readonly RotateTransform _tilt = new() { CenterX = 48, CenterY = 14 };
    private readonly List<Shape> _skin = new();
    private readonly TextBlock _done;
    private int _run; // tells an animation that has been replaced from the one running now

    public SignPet()
    {
        Width = 96;
        Height = 58;
        ClipToBounds = true;
        Visibility = Visibility.Collapsed;

        var body = new Canvas { Width = 96, Height = 58, RenderTransform = _drop };
        // Reaches up behind the pill, so there is no gap when he dips
        var head = new Path { Data = Geometry.Parse("M0,-10 L36,-10 L36,7 A18,12 0 0 1 0,7 Z"), Fill = IslandPet.Plain };
        _skin.Add(head);
        IslandPet.Place(body, head, 30, 0);
        IslandPet.Place(body, IslandPet.Smile(), 40, 6);
        IslandPet.Place(body, IslandPet.Smile(), 51, 6);

        var held = new Canvas { Width = 96, Height = 58, RenderTransform = _tilt };
        IslandPet.Place(held, new Border
        {
            Width = 66, Height = 27, CornerRadius = new CornerRadius(5), Background = SplitFlapBoard.Green,
            Child = _done = new TextBlock
            {
                Text = Core.Models.FlapBoardText.Done, Foreground = IslandPet.Dark, FontSize = 16, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        }, 15, 16);
        foreach (double x in new[] { 10.0, 77.0 })
        {
            var paw = IslandPet.Paw();
            paw.Fill = IslandPet.Plain;
            _skin.Add(paw);
            IslandPet.Place(held, paw, x, 24);
        }
        body.Children.Add(held);
        Children.Add(body);
    }

    public void Dress(Themes.IslandStyle look)
    {
        foreach (var part in _skin)
            part.Fill = new SolidColorBrush(look.Pet);
        _done.FontFamily = look.TextFont;
    }

    public bool IsClimbing { get; private set; }
    internal double Drop => _drop.Y;
    internal double Tilt => _tilt.Angle;

    public void Show(bool animate, double speed)
    {
        Reset();
        Visibility = Visibility.Visible;
        if (!animate)
            return;

        double at = PillFirst / speed;
        var drop = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        drop.KeyFrames.Add(new DiscreteDoubleKeyFrame(Up, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        drop.KeyFrames.Add(new DiscreteDoubleKeyFrame(Up, At(at)));
        drop.KeyFrames.Add(Ease(Past, at += 0.3 / speed, EasingMode.EaseOut));
        drop.KeyFrames.Add(Ease(0, at += 0.16 / speed, EasingMode.EaseInOut));
        _drop.BeginAnimation(TranslateTransform.YProperty, drop);

        // Four times to each side, then straight again
        var wave = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromSeconds(at), FillBehavior = FillBehavior.Stop };
        wave.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        const int swings = 8;
        const double step = WaveSeconds / swings;
        for (int i = 0; i < swings; i++)
            wave.KeyFrames.Add(Ease(i % 2 == 0 ? Lean : -Lean, step * (i + 0.5), EasingMode.EaseInOut));
        wave.KeyFrames.Add(Ease(0, WaveSeconds, EasingMode.EaseInOut));
        _tilt.BeginAnimation(RotateTransform.AngleProperty, wave);
    }

    /// <summary>Goes back up behind the pill. <paramref name="gone"/> is not called when something else happens first.</summary>
    public void Climb(double speed, Action gone)
    {
        int run = ++_run;
        IsClimbing = true;
        var climb = new DoubleAnimation(Up, TimeSpan.FromSeconds(0.32 / speed)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
        climb.Completed += (_, _) =>
        {
            if (run != _run)
                return;
            Hide();
            gone();
        };
        _drop.BeginAnimation(TranslateTransform.YProperty, climb);
    }

    public void Hide()
    {
        Reset();
        Visibility = Visibility.Collapsed;
    }

    private void Reset()
    {
        _run++;
        IsClimbing = false;
        _drop.BeginAnimation(TranslateTransform.YProperty, null);
        _tilt.BeginAnimation(RotateTransform.AngleProperty, null);
    }

    private static KeyTime At(double seconds) => KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds));

    private static EasingDoubleKeyFrame Ease(double value, double seconds, EasingMode mode)
        => new(value, At(seconds), new SineEase { EasingMode = mode });
}
