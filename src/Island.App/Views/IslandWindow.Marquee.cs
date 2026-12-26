using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Island.App.Themes;

namespace Island.App.Views;

// Text too long for the pill glides along so all of it can be read
public partial class IslandWindow
{
    private double _marqueeOverflow;

    private void SetUpMarquee()
    {
        CompactPrimaryText.SizeChanged += (_, _) => UpdateMarquee();
        CompactTextClip.SizeChanged += (_, _) => UpdateMarquee();
        CompactTextClip.IsVisibleChanged += (_, _) =>
        {
            _marqueeOverflow = 0;
            UpdateMarquee();
        };
    }

    private void UpdateMarquee()
    {
        bool animate = _settings.AnimationsEnabled && !_settings.ReducedMotion && !ThemePalette.IsSystemReducedMotionEnabled();

        // Without motion, fall back to cutting the text short with dots
        CompactPrimaryText.MaxWidth = animate ? double.PositiveInfinity : CompactTextClip.MaxWidth;
        CompactPrimaryText.TextTrimming = animate ? TextTrimming.None : TextTrimming.CharacterEllipsis;

        double overflow = animate && CompactTextClip.IsVisible
            ? Math.Max(0, Math.Ceiling(CompactPrimaryText.ActualWidth - CompactTextClip.ActualWidth))
            : 0;
        if (Math.Abs(overflow - _marqueeOverflow) < 1)
            return;
        _marqueeOverflow = overflow;

        if (CompactPrimaryText.RenderTransform is not TranslateTransform slide || slide.IsFrozen)
            CompactPrimaryText.RenderTransform = slide = new TranslateTransform();
        slide.BeginAnimation(TranslateTransform.XProperty, null);
        if (overflow <= 0)
            return;

        // Wait, glide to the end, wait, glide back
        double wait = 1.6, glide = Math.Max(0.8, overflow / 32);
        var path = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever };
        void At(double value, double seconds)
            => path.KeyFrames.Add(new LinearDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds))));
        At(0, 0);
        At(0, wait);
        At(-overflow, wait + glide);
        At(-overflow, wait * 2 + glide);
        At(0, wait * 2 + glide * 2);
        Timeline.SetDesiredFrameRate(path, 30);
        slide.BeginAnimation(TranslateTransform.XProperty, path);
    }
}
