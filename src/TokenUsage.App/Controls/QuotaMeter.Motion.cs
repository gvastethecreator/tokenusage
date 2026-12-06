using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;

namespace TokenUsage.App.Controls;

// The fill's motion: the staggered reveal, the ease toward a new reading, and the color blend
// between levels. Each stop keeps the frame on screen, so a retarget never jumps.
public sealed partial class QuotaMeter
{
    /// <summary>
    /// Fills from empty after <paramref name="delay"/>, as part of a staggered data reveal.
    /// Without motion the fill stays where it is.
    /// </summary>
    public void PlayReveal(TimeSpan delay)
    {
        if (!IsLoaded || !ContentMotion.CanAnimate(this))
        {
            return;
        }

        if (_applyQueued || _shownKey is null)
        {
            // Land the pending bindings first, so the reveal fills to the current reading.
            ApplyCurrentValues();
        }

        StopFillAnimation();
        StopColorAnimation();
        _fillBrush.Color = ResolveLevelColor();
        double target = SpendDonutGeometry.ClampPercent(TargetValue);
        DisplayValue = 0;
        StartFill(0, target, delay);
    }

    private void StartFill(double from, double target, TimeSpan delay)
    {
        var animation = new DoubleAnimation
        {
            From = from,
            To = target,
            BeginTime = delay,
            Duration = MotionSettings.QuotaRevealDuration,
            // Fluent decelerate: quick start, long soft landing.
            EasingFunction = new ExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 5 },
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(animation, this);
        Storyboard.SetTargetProperty(animation, nameof(DisplayValue));
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_fillAnimation, storyboard)) return;
            _fillAnimation = null;
            storyboard.Stop();
            DisplayValue = target;
        };
        _fillAnimation = storyboard;
        storyboard.Begin();
    }

    private void BlendColor(Color color, bool animate)
    {
        StopColorAnimation();
        if (!animate || _fillBrush.Color == color)
        {
            _fillBrush.Color = color;
            return;
        }

        var animation = new ColorAnimation
        {
            From = _fillBrush.Color,
            To = color,
            Duration = ColorBlendDuration,
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(animation, _fillBrush);
        Storyboard.SetTargetProperty(animation, nameof(SolidColorBrush.Color));
        var storyboard = new Storyboard();
        storyboard.Children.Add(animation);
        storyboard.Completed += (_, _) =>
        {
            if (!ReferenceEquals(_colorAnimation, storyboard)) return;
            _colorAnimation = null;
            storyboard.Stop();
            _fillBrush.Color = color;
        };
        _colorAnimation = storyboard;
        storyboard.Begin();
    }

    private void StopAnimations()
    {
        StopFillAnimation();
        StopColorAnimation();
    }

    private void StopFillAnimation()
    {
        Storyboard? running = _fillAnimation;
        _fillAnimation = null;
        if (running is null) return;
        double current = DisplayValue;
        running.Stop();
        DisplayValue = current;
    }

    private void StopColorAnimation()
    {
        Storyboard? running = _colorAnimation;
        _colorAnimation = null;
        if (running is null) return;
        Color current = _fillBrush.Color;
        running.Stop();
        _fillBrush.Color = current;
    }
}
