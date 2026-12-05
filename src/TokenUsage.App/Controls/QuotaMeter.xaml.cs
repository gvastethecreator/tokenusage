using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using TokenUsage.Core.Usage;
using Windows.Foundation;
using Windows.UI;

namespace TokenUsage.App.Controls;

/// <summary>
/// Quota fill drawn as a thin ring or a rounded bar. A quota grows from empty the first time it
/// appears in a session; later readings ease from the value last shown for the same
/// <see cref="RevealKey"/>, even when a refresh recreates the element. The color follows the
/// remaining share and blends when it changes level.
/// </summary>
public sealed partial class QuotaMeter : UserControl
{
    public static readonly DependencyProperty AutomationNameProperty =
        DependencyProperty.Register(
            nameof(AutomationName),
            typeof(string),
            typeof(QuotaMeter),
            new PropertyMetadata(string.Empty, OnAutomationNameChanged));

    public static readonly DependencyProperty TargetValueProperty =
        DependencyProperty.Register(
            nameof(TargetValue),
            typeof(double),
            typeof(QuotaMeter),
            new PropertyMetadata(0d, OnValueChanged));

    public static readonly DependencyProperty RemainingValueProperty =
        DependencyProperty.Register(
            nameof(RemainingValue),
            typeof(double),
            typeof(QuotaMeter),
            new PropertyMetadata(0d, OnValueChanged));

    /// <summary>Stable identity of the quota shown, so a recreated meter continues from its last value.</summary>
    public static readonly DependencyProperty RevealKeyProperty =
        DependencyProperty.Register(
            nameof(RevealKey),
            typeof(string),
            typeof(QuotaMeter),
            new PropertyMetadata(string.Empty, OnRevealKeyChanged));

    public static readonly DependencyProperty IsBarProperty = DependencyProperty.Register(
        nameof(IsBar), typeof(bool), typeof(QuotaMeter), new PropertyMetadata(false, OnValueChanged));

    /// <summary>The fill on screen; it trails <see cref="TargetValue"/> during the ease.</summary>
    public static readonly DependencyProperty DisplayValueProperty = DependencyProperty.Register(
        nameof(DisplayValue), typeof(double), typeof(QuotaMeter),
        new PropertyMetadata(0d, (element, _) => ((QuotaMeter)element).Redraw()));

    /// <summary>Last value each quota settled on. UI thread only; one entry per quota window.</summary>
    private static readonly Dictionary<string, double> LastShownByKey = new(StringComparer.Ordinal);

    private static readonly TimeSpan ColorBlendDuration = TimeSpan.FromMilliseconds(240);

    private readonly SolidColorBrush _fillBrush = new();
    private readonly PathFigure _arcFigure = new() { IsClosed = false };
    private readonly ArcSegment _arcSegment = new() { SweepDirection = SweepDirection.Clockwise };
    private Storyboard? _fillAnimation;
    private Storyboard? _colorAnimation;
    private string? _shownKey;
    private bool _applyQueued;
    private bool _snapColor;

    public QuotaMeter()
    {
        InitializeComponent();
        _arcFigure.Segments.Add(_arcSegment);
        var geometry = new PathGeometry();
        geometry.Figures.Add(_arcFigure);
        RingArc.Data = geometry;
        RingArc.Stroke = RingFull.Stroke = BarFill.Background = _fillBrush;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += OnActualThemeChanged;
    }

    public bool IsBar
    {
        get => (bool)GetValue(IsBarProperty);
        set => SetValue(IsBarProperty, value);
    }

    public string AutomationName
    {
        get => (string)GetValue(AutomationNameProperty);
        set => SetValue(AutomationNameProperty, value);
    }

    public double TargetValue
    {
        get => (double)GetValue(TargetValueProperty);
        set => SetValue(TargetValueProperty, value);
    }

    public double RemainingValue
    {
        get => (double)GetValue(RemainingValueProperty);
        set => SetValue(RemainingValueProperty, value);
    }

    public string RevealKey
    {
        get => (string)GetValue(RevealKeyProperty);
        set => SetValue(RevealKeyProperty, value);
    }

    public double DisplayValue
    {
        get => (double)GetValue(DisplayValueProperty);
        set => SetValue(DisplayValueProperty, value);
    }

    /// <summary>Snaps the fill and color to their targets, for a capture that cannot wait for motion.</summary>
    public void Settle()
    {
        _applyQueued = false;
        StopAnimations();
        DisplayValue = SpendDonutGeometry.ClampPercent(TargetValue);
        _fillBrush.Color = ResolveLevelColor();
        Redraw();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _fillBrush.Color = ResolveLevelColor();
        ApplyCurrentValues();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => StopAnimations();

    private static void OnAutomationNameChanged(DependencyObject element, DependencyPropertyChangedEventArgs args) =>
        AutomationProperties.SetName(((QuotaMeter)element).MeterRoot, args.NewValue as string ?? string.Empty);

    private static void OnValueChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args)
    {
        _ = args;
        if (dependencyObject is QuotaMeter meter)
        {
            meter.QueueApply();
        }
    }

    /// <summary>
    /// A recycled element takes another quota: show that quota's last value at once, so no frame
    /// paints the previous quota's fill under the new label.
    /// </summary>
    private static void OnRevealKeyChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args)
    {
        var meter = (QuotaMeter)dependencyObject;
        if (meter.IsLoaded && meter._shownKey is not null)
        {
            string key = args.NewValue as string ?? string.Empty;
            meter.StopAnimations();
            meter._shownKey = key;
            meter.DisplayValue = key.Length > 0 && LastShownByKey.TryGetValue(key, out double last) ? last : 0;
            // Its color binding may land after the key; the queued apply sets it without a blend.
            meter._snapColor = true;
        }

        meter.QueueApply();
    }

    /// <summary>
    /// Bindings set the key, target, and color one at a time while an item is prepared. Applying once
    /// after they all land keeps a recycled element from easing one quota toward another's value.
    /// </summary>
    private void QueueApply()
    {
        if (_applyQueued) return;
        if (!IsLoaded || DispatcherQueue is null)
        {
            return;
        }

        _applyQueued = DispatcherQueue.TryEnqueue(() =>
        {
            _applyQueued = false;
            if (IsLoaded) ApplyCurrentValues();
        });
    }

    private void OnMeterSizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    private void ApplyCurrentValues()
    {
        RingHost.Visibility = IsBar ? Visibility.Collapsed : Visibility.Visible;
        BarHost.Visibility = IsBar ? Visibility.Visible : Visibility.Collapsed;

        bool animate = MotionSettings.AreAnimationsEnabled();
        string key = RevealKey ?? string.Empty;
        double target = SpendDonutGeometry.ClampPercent(TargetValue);
        StopFillAnimation();
        if (!string.Equals(_shownKey, key, StringComparison.Ordinal))
        {
            // A new quota for this element: continue from where it was last seen, or grow from empty.
            DisplayValue = key.Length > 0 && LastShownByKey.TryGetValue(key, out double last) ? last : 0;
            _fillBrush.Color = ResolveLevelColor();
            _shownKey = key;
        }
        else
        {
            BlendColor(ResolveLevelColor(), animate && !_snapColor);
        }

        _snapColor = false;

        if (key.Length > 0)
        {
            LastShownByKey[key] = target;
        }

        double from = DisplayValue;
        if (!animate || Math.Abs(target - from) < 0.25)
        {
            DisplayValue = target;
            Redraw();
            return;
        }

        var animation = new DoubleAnimation
        {
            From = from,
            To = target,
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

    private void Redraw()
    {
        double value = Math.Clamp(DisplayValue, 0, 100);
        if (IsBar)
        {
            double width = MeterRoot.ActualWidth;
            double height = MeterRoot.ActualHeight > 0 ? MeterRoot.ActualHeight : Height;
            var radius = new CornerRadius(double.IsFinite(height) ? height / 2 : 3);
            BarTrack.CornerRadius = BarFill.CornerRadius = radius;
            // Never narrower than the rounded cap, so a small share still reads as a pill.
            double fill = width > 0 ? width * value / 100 : 0;
            BarFill.Width = value > 0 && double.IsFinite(height) ? Math.Max(fill, Math.Min(height, width)) : fill;
            BarFill.Visibility = value > 0 ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        double size = Math.Min(MeterRoot.ActualWidth, MeterRoot.ActualHeight);
        if (!(size > 0))
        {
            return;
        }

        double thickness = Math.Max(2.5, Math.Round(size * 0.08 * 2) / 2);
        double radiusRing = (size - thickness) / 2;
        double center = size / 2;
        if (RingTrack.Width != size)
        {
            RingTrack.Width = RingTrack.Height = RingFull.Width = RingFull.Height = size;
            RingTrack.StrokeThickness = RingFull.StrokeThickness = RingArc.StrokeThickness = thickness;
        }

        RingFull.Visibility = value >= 99.95 ? Visibility.Visible : Visibility.Collapsed;
        RingArc.Visibility = value is > 0 and < 99.95 ? Visibility.Visible : Visibility.Collapsed;
        if (RingArc.Visibility != Visibility.Visible)
        {
            return;
        }

        // The arc objects are reused, so each animation frame only moves the end point.
        double angle = value / 100 * 2 * Math.PI;
        _arcFigure.StartPoint = new Point(center, center - radiusRing);
        _arcSegment.Point = new Point(center + radiusRing * Math.Sin(angle), center - radiusRing * Math.Cos(angle));
        _arcSegment.Size = new Size(radiusRing, radiusRing);
        _arcSegment.IsLargeArc = value > 50;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        StopColorAnimation();
        _fillBrush.Color = ResolveLevelColor();
    }

    private Color ResolveLevelColor()
    {
        Border proxy = QuotaUsageLevelPolicy.Evaluate((decimal)SpendDonutGeometry.ClampPercent(RemainingValue)) switch
        {
            QuotaUsageLevel.Healthy => HealthyBrushProxy,
            QuotaUsageLevel.Caution => CautionBrushProxy,
            QuotaUsageLevel.Warning => WarningBrushProxy,
            QuotaUsageLevel.Critical => CriticalBrushProxy,
            _ => throw new InvalidOperationException("Unknown quota usage level."),
        };
        return proxy.Background is SolidColorBrush brush ? brush.Color : _fillBrush.Color;
    }
}
