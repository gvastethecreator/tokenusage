using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Composition;
using System.Numerics;
using System.Globalization;
using TokenUsage.App.ViewModels;
using TokenUsage.App.ViewModels.Sample;
using Windows.UI.ViewManagement;

using TokenUsage.App.ViewModels.Dashboard;

namespace TokenUsage.App.Controls;

public sealed class UsageHeatmapDayInvokedEventArgs : EventArgs
{
    public UsageHeatmapDayInvokedEventArgs(UsageHeatmapCell cell) =>
        Cell = cell ?? throw new ArgumentNullException(nameof(cell));

    public UsageHeatmapCell Cell { get; }
}

public sealed partial class UsageHeatmap : UserControl
{
    private const int ColumnCount = 7;
    private readonly AccessibilitySettings _accessibilitySettings = new();
    private readonly List<Button> _visuals = [];
    private ToolTip? _openToolTip;

    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(
            nameof(Data),
            typeof(UsageHeatmapModel),
            typeof(UsageHeatmap),
            new PropertyMetadata(UsageHeatmapModel.Empty, OnDataChanged));

    public static readonly DependencyProperty CellWidthProperty =
        DependencyProperty.Register(
            nameof(CellWidth),
            typeof(double),
            typeof(UsageHeatmap),
            new PropertyMetadata(24d, OnLayoutChanged));

    public static readonly DependencyProperty CellHeightProperty =
        DependencyProperty.Register(
            nameof(CellHeight),
            typeof(double),
            typeof(UsageHeatmap),
            new PropertyMetadata(24d, OnLayoutChanged));

    public static readonly DependencyProperty ShowDayLabelsProperty =
        DependencyProperty.Register(
            nameof(ShowDayLabels),
            typeof(bool),
            typeof(UsageHeatmap),
            new PropertyMetadata(false, OnLayoutChanged));

    public UsageHeatmap()
    {
        InitializeComponent();
        ActualThemeChanged += OnActualThemeChanged;
        Unloaded += OnUnloaded;
    }

    public UsageHeatmapModel Data
    {
        get => (UsageHeatmapModel)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    public double CellWidth
    {
        get => (double)GetValue(CellWidthProperty);
        set => SetValue(CellWidthProperty, value);
    }

    public double CellHeight
    {
        get => (double)GetValue(CellHeightProperty);
        set => SetValue(CellHeightProperty, value);
    }

    public bool ShowDayLabels
    {
        get => (bool)GetValue(ShowDayLabelsProperty);
        set => SetValue(ShowDayLabelsProperty, value);
    }

    public event EventHandler<UsageHeatmapDayInvokedEventArgs>? DayInvoked;

    /// <summary>
    /// Days arrive in one diagonal wave from the top-left, each diagonal a short step after the
    /// last, so the whole grid lands in about half a second. Runs on the compositor.
    /// </summary>
    public void PlayWave(TimeSpan delay)
    {
        if (_visuals.Count == 0 || !ContentMotion.CanAnimate(this))
        {
            return;
        }

        Compositor compositor = ElementCompositionPreview.GetElementVisual(this).Compositor;
        CompositionEasingFunction decelerate = ContentMotion.Decelerate(compositor);
        foreach (Button cell in _visuals)
        {
            int diagonal = Grid.GetRow(cell) + Grid.GetColumn(cell);
            TimeSpan start = delay + (MotionSettings.HeatmapWaveStep * diagonal);
            ElementCompositionPreview.SetIsTranslationEnabled(cell, true);
            Visual visual = ElementCompositionPreview.GetElementVisual(cell);
            ScalarKeyFrameAnimation fade = compositor.CreateScalarKeyFrameAnimation();
            fade.Duration = MotionSettings.HeatmapCellDuration;
            fade.DelayTime = start;
            fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, 1, decelerate);
            visual.StartAnimation(nameof(Visual.Opacity), fade);
            Vector3KeyFrameAnimation rise = compositor.CreateVector3KeyFrameAnimation();
            rise.Duration = MotionSettings.HeatmapCellDuration;
            rise.DelayTime = start;
            rise.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;
            rise.InsertKeyFrame(0, new Vector3(0, 6, 0));
            rise.InsertKeyFrame(1, Vector3.Zero, decelerate);
            visual.StartAnimation("Translation", rise);
        }
    }

    private static void OnDataChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs args) =>
        ((UsageHeatmap)dependencyObject).BuildCells();

    private static void OnLayoutChanged(
        DependencyObject dependencyObject,
        DependencyPropertyChangedEventArgs args) =>
        ((UsageHeatmap)dependencyObject).BuildCells();

    private void OnActualThemeChanged(FrameworkElement sender, object args) => BuildCells();

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        FinishReveal();
    }

    internal void FinishReveal()
    {
        CloseOpenToolTip();
        foreach (Button cell in _visuals) ContentMotion.Settle(cell);
    }

    private void BuildCells()
    {
        if (CellGrid is null)
        {
            return;
        }

        CloseOpenToolTip();
        _visuals.Clear();
        CellGrid.Children.Clear();
        CellGrid.ColumnDefinitions.Clear();
        CellGrid.RowDefinitions.Clear();
        // NaN cell width shares the available width, so the grid never overflows its card.
        bool stretch = double.IsNaN(CellWidth);
        CellGrid.HorizontalAlignment = stretch ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        for (int column = 0; column < ColumnCount; column++)
        {
            CellGrid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = stretch ? new GridLength(1, GridUnitType.Star) : new GridLength(CellWidth),
            });
        }

        // Columns are Monday-first, so each day lands under its own weekday.
        int offset = Data.Cells.Count == 0 ? 0 : ((int)Data.Cells[0].Date.DayOfWeek + 6) % 7;
        int rowCount = (int)Math.Ceiling((Data.Cells.Count + offset) / (double)ColumnCount);
        for (int row = 0; row < rowCount; row++)
        {
            CellGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(CellHeight) });
        }

        bool highContrast = _accessibilitySettings.HighContrast;
        for (int index = 0; index < Data.Cells.Count; index++)
        {
            UsageHeatmapCell cell = Data.Cells[index];
            bool today = index == Data.Cells.Count - 1;
            var thickness = new Thickness(today ? 1.5 : highContrast ? 1 : 0);
            Brush background = EmptyBrushProxy.Background;
            if (cell.HasActivity)
            {
                background = highContrast ? ActiveBrushProxy.Background
                    : IntensityBrushProxy.Background is SolidColorBrush intensity
                        ? new SolidColorBrush(intensity.Color) { Opacity = 0.22 * cell.Level }
                        : IntensityBrushProxy.Background;
            }

            var swatch = new Border
            {
                Width = stretch ? double.NaN : Math.Max(6, CellWidth - 4),
                Height = Math.Max(6, CellHeight - 4),
                CornerRadius = new CornerRadius(6),
                Background = background,
                BorderBrush = ActiveBrushProxy.Background,
                BorderThickness = thickness,
            };
            if (ShowDayLabels)
            {
                bool dark = ActualTheme == ElementTheme.Dark;
                bool invert = cell.HasActivity && (highContrast || cell.Level >= (dark ? 3 : 4));
                Brush foreground = invert ? ActiveTextBrushProxy.Background : EmptyTextBrushProxy.Background;
                var content = new StackPanel
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                };
                content.Children.Add(new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    FontSize = 12,
                    FontWeight = today ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = foreground,
                    Opacity = cell.HasActivity || highContrast || today ? 1 : 0.58,
                    Text = cell.Date.ToString(cell.Date.Day == 1 ? "d MMM" : "%d", CultureInfo.CurrentCulture),
                });
                if (cell.HasActivity)
                {
                    content.Children.Add(new TextBlock
                    {
                        HorizontalAlignment = HorizontalAlignment.Center,
                        FontSize = 10.5,
                        Foreground = foreground,
                        Text = UsageValueFormatter.CompactTokens(cell.TotalTokens),
                    });
                }

                swatch.Child = new Viewbox { Child = content, StretchDirection = StretchDirection.DownOnly };
            }
            var element = new Button
            {
                Width = CellWidth,
                Height = CellHeight,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(2),
                Background = null,
                BorderThickness = new Thickness(0),
                Content = swatch,
                CornerRadius = new CornerRadius(3),
                IsTabStop = true,
                UseSystemFocusVisuals = true,
            };
            AutomationProperties.SetAccessibilityView(element, AccessibilityView.Content);
            AutomationProperties.SetAutomationId(element, cell.AutomationId);
            AutomationProperties.SetName(element, cell.AccessibleName);
            // A steady minimum width keeps the card from jumping as the pointer crosses days.
            ToolTip toolTip = InfoTooltip.CreateToolTip(
                cell.Tooltip ?? TooltipContent.Text(string.IsNullOrWhiteSpace(cell.TooltipText) ? cell.AccessibleName : cell.TooltipText),
                PlacementMode.Top,
                minWidth: 236);
            ToolTipService.SetToolTip(element, toolTip);
            bool pointerOver = false;
            bool hasFocus = false;

            void OpenToolTip()
            {
                CloseOpenToolTip();
                _openToolTip = toolTip;
                toolTip.IsOpen = true;
                swatch.BorderThickness = new Thickness(2);
                element.Opacity = 1;
            }

            void CloseToolTipIfInactive()
            {
                if (pointerOver || hasFocus)
                {
                    return;
                }

                toolTip.IsOpen = false;
                if (ReferenceEquals(_openToolTip, toolTip))
                {
                    _openToolTip = null;
                }

                swatch.BorderThickness = thickness;
            }

            element.PointerEntered += (_, _) =>
            {
                pointerOver = true;
                OpenToolTip();
            };
            element.PointerExited += (_, _) =>
            {
                pointerOver = false;
                CloseToolTipIfInactive();
            };
            element.GotFocus += (_, _) =>
            {
                hasFocus = true;
                OpenToolTip();
            };
            element.LostFocus += (_, _) =>
            {
                hasFocus = false;
                CloseToolTipIfInactive();
            };
            element.Click += (_, _) =>
                DayInvoked?.Invoke(this, new UsageHeatmapDayInvokedEventArgs(cell));
            Grid.SetColumn(element, (index + offset) % ColumnCount);
            Grid.SetRow(element, (index + offset) / ColumnCount);
            CellGrid.Children.Add(element);
            _visuals.Add(element);
        }
    }

    private void CloseOpenToolTip()
    {
        if (_openToolTip is null)
        {
            return;
        }

        _openToolTip.IsOpen = false;
        _openToolTip = null;
    }
}
