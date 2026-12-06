using System.Runtime.CompilerServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace TokenUsage.App.Controls;

/// <summary>Reveal a diagnostic glyph only while its row is hovered or keyboard focused.
/// Opacity leaves the row's measured geometry unchanged; the owner retains its accessible name.</summary>
public static class QuotaAttention
{
    private static readonly ConditionalWeakTable<FrameworkElement, Tracker> Trackers = new();

    public static readonly DependencyProperty IsOwnerProperty = DependencyProperty.RegisterAttached(
        "IsOwner", typeof(bool), typeof(QuotaAttention), new PropertyMetadata(false));
    public static bool GetIsOwner(DependencyObject element) => (bool)element.GetValue(IsOwnerProperty);
    public static void SetIsOwner(DependencyObject element, bool value) => element.SetValue(IsOwnerProperty, value);

    public static readonly DependencyProperty TrackProperty = DependencyProperty.RegisterAttached(
        "Track", typeof(bool), typeof(QuotaAttention), new PropertyMetadata(false, OnTrackChanged));
    public static bool GetTrack(DependencyObject element) => (bool)element.GetValue(TrackProperty);
    public static void SetTrack(DependencyObject element, bool value) => element.SetValue(TrackProperty, value);

    private static void OnTrackChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not FrameworkElement glyph) return;
        if ((bool)args.NewValue)
        {
            glyph.Opacity = 0;
            glyph.Loaded += OnLoaded;
            glyph.Unloaded += OnUnloaded;
            if (glyph.IsLoaded) Attach(glyph);
        }
        else
        {
            glyph.Loaded -= OnLoaded;
            glyph.Unloaded -= OnUnloaded;
            Detach(glyph);
        }
    }

    private static void OnLoaded(object sender, RoutedEventArgs args) => Attach((FrameworkElement)sender);
    private static void OnUnloaded(object sender, RoutedEventArgs args) => Detach((FrameworkElement)sender);

    private static void Attach(FrameworkElement glyph)
    {
        if (Trackers.TryGetValue(glyph, out _)) return;
        for (DependencyObject? parent = VisualTreeHelper.GetParent(glyph); parent is not null;
            parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is not FrameworkElement owner || !GetIsOwner(owner)) continue;
            Trackers.Add(glyph, new Tracker(owner, glyph));
            break;
        }
    }

    private static void Detach(FrameworkElement glyph)
    {
        if (Trackers.TryGetValue(glyph, out Tracker? tracker))
        {
            tracker.Dispose();
            Trackers.Remove(glyph);
        }
    }

    private sealed class Tracker : IDisposable
    {
        private readonly FrameworkElement _owner;
        private readonly Visual _visual;
        private bool _hovered;
        private bool _shown;
        private bool _disposed;

        public Tracker(FrameworkElement owner, FrameworkElement glyph)
        {
            _owner = owner;
            _visual = ElementCompositionPreview.GetElementVisual(glyph);
            _visual.Opacity = 0;
            owner.PointerEntered += OnEntered;
            owner.PointerExited += OnExited;
            owner.PointerCanceled += OnExited;
            owner.GotFocus += OnFocusChanged;
            owner.LostFocus += OnFocusChanged;
            Update();
        }

        private void OnEntered(object sender, PointerRoutedEventArgs args)
        {
            _hovered = true;
            Update();
        }

        private void OnExited(object sender, PointerRoutedEventArgs args)
        {
            _hovered = false;
            Update();
        }

        private void OnFocusChanged(object sender, RoutedEventArgs args) =>
            _ = _owner.DispatcherQueue.TryEnqueue(Update);

        private void Update()
        {
            if (_disposed) return;
            bool shown = _hovered || _owner is Control { FocusState: FocusState.Keyboard };
            if (shown == _shown) return;
            _shown = shown;
            float opacity = shown ? 1 : 0;
            if (!MotionSettings.AreAnimationsEnabled())
            {
                _visual.StopAnimation(nameof(Visual.Opacity));
                _visual.Opacity = opacity;
                return;
            }

            using ScalarKeyFrameAnimation fade = _visual.Compositor.CreateScalarKeyFrameAnimation();
            fade.Duration = TimeSpan.FromMilliseconds(120);
            fade.InsertKeyFrame(1, opacity);
            _visual.StartAnimation(nameof(Visual.Opacity), fade);
        }

        public void Dispose()
        {
            _disposed = true;
            _owner.PointerEntered -= OnEntered;
            _owner.PointerExited -= OnExited;
            _owner.PointerCanceled -= OnExited;
            _owner.GotFocus -= OnFocusChanged;
            _owner.LostFocus -= OnFocusChanged;
            _visual.StopAnimation(nameof(Visual.Opacity));
            _visual.Opacity = 0;
        }
    }
}
