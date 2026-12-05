using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using TokenUsage.Core.Usage;
using Windows.Foundation;

namespace TokenUsage.App.Controls;

/// <summary>
/// Quota fill drawn as a thin ring or a rounded bar. The fill eases to a new value when Windows
/// animations are enabled; the color follows the remaining share.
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

    public static readonly DependencyProperty IsBarProperty = DependencyProperty.Register(
        nameof(IsBar), typeof(bool), typeof(QuotaMeter), new PropertyMetadata(false, OnValueChanged));

    /// <summary>The fill on screen; it trails <see cref="TargetValue"/> during the ease.</summary>
    public static readonly DependencyProperty DisplayValueProperty = DependencyProperty.Register(
        nameof(DisplayValue), typeof(double), typeof(QuotaMeter),
        new PropertyMetadata(0d, (element, _) => ((QuotaMeter)element).Redraw()));

    private Storyboard? _fillAnimation;
    private bool _hasShownValue;

    public QuotaMeter()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += (_, _) => StopFillAnimation();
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

    public double DisplayValue
    {
        get => (double)GetValue(DisplayValueProperty);
        set => SetValue(DisplayValueProperty, value);
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => ApplyCurrentValues();

    private static void OnAutomationNameChanged(DependencyObject element, DependencyPropertyChangedEventArgs args) =>
        AutomationProperties.SetName(((QuotaMeter)element).MeterRoot, args.NewValue as string ?? string.Empty);

    private static void OnValueChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args)
    {
        _ = args;
        if (dependencyObject is QuotaMeter meter)
        {
            meter.ApplyCurrentValues();
        }
    }

    private void OnMeterSizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    private void ApplyCurrentValues()
    {
        if (MeterRoot is null)
        {
            return;
        }

        RingHost.Visibility = IsBar ? Visibility.Collapsed : Visibility.Visible;
        BarHost.Visibility = IsBar ? Visibility.Visible : Visibility.Collapsed;
        UpdateForeground(SpendDonutGeometry.ClampPercent(RemainingValue));

        double target = SpendDonutGeometry.ClampPercent(TargetValue);
        StopFillAnimation();
        if (!IsLoaded || !MotionSettings.AreAnimationsEnabled() || Math.Abs(target - DisplayValue) < 0.5)
        {
            _hasShownValue |= IsLoaded;
            DisplayValue = target;
            Redraw();
            return;
        }

        // The first reveal grows from empty; later updates ease from the value on screen.
        double from = _hasShownValue ? DisplayValue : 0;
        _hasShownValue = true;
        var animation = new DoubleAnimation
        {
            From = from,
            To = target,
            Duration = MotionSettings.QuotaRevealDuration,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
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

    private void StopFillAnimation()
    {
        Storyboard? running = _fillAnimation;
        _fillAnimation = null;
        if (running is null) return;
        double current = DisplayValue;
        running.Stop();
        DisplayValue = current;
    }

    private void Redraw()
    {
        if (MeterRoot is null)
        {
            return;
        }

        double value = Math.Clamp(DisplayValue, 0, 100);
        if (IsBar)
        {
            double width = MeterRoot.ActualWidth;
            double height = MeterRoot.ActualHeight > 0 ? MeterRoot.ActualHeight : Height;
            var radius = new CornerRadius(double.IsFinite(height) ? height / 2 : 3);
            BarTrack.CornerRadius = BarFill.CornerRadius = radius;
            BarFill.Width = width > 0 ? width * value / 100 : 0;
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
        RingTrack.Width = RingTrack.Height = RingFull.Width = RingFull.Height = size;
        RingTrack.StrokeThickness = RingFull.StrokeThickness = RingArc.StrokeThickness = thickness;
        RingFull.Visibility = value >= 99.95 ? Visibility.Visible : Visibility.Collapsed;
        RingArc.Visibility = value is > 0 and < 99.95 ? Visibility.Visible : Visibility.Collapsed;
        if (RingArc.Visibility != Visibility.Visible)
        {
            return;
        }

        double angle = value / 100 * 2 * Math.PI;
        var figure = new PathFigure { StartPoint = new Point(center, center - radiusRing), IsClosed = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = new Point(center + radiusRing * Math.Sin(angle), center - radiusRing * Math.Cos(angle)),
            Size = new Size(radiusRing, radiusRing),
            IsLargeArc = value > 50,
            SweepDirection = SweepDirection.Clockwise,
        });
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);
        RingArc.Data = geometry;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args) =>
        UpdateForeground(SpendDonutGeometry.ClampPercent(RemainingValue));

    private void UpdateForeground(double remainingPercent)
    {
        Brush brush = QuotaUsageLevelPolicy.Evaluate((decimal)remainingPercent) switch
        {
            QuotaUsageLevel.Healthy => HealthyBrushProxy.Background,
            QuotaUsageLevel.Caution => CautionBrushProxy.Background,
            QuotaUsageLevel.Warning => WarningBrushProxy.Background,
            QuotaUsageLevel.Critical => CriticalBrushProxy.Background,
            _ => throw new InvalidOperationException("Unknown quota usage level."),
        };
        RingArc.Stroke = RingFull.Stroke = BarFill.Background = brush;
    }
}
