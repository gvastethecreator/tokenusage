using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace TokenUsage.App.Controls;

/// <summary>
/// Closes a live-quota tooltip when the pointer leaves its row. A tooltip opened from the
/// keyboard stays until focus moves on. Setting <see cref="ToolTip.IsOpen"/> keeps a tooltip
/// open, so the compact tiles cannot rely on the automatic timer.
/// </summary>
public static class QuotaToolTip
{
    private static readonly ConditionalWeakTable<FrameworkElement, Owner> Owners = new();
    private static ToolTip? _open;

    public static readonly DependencyProperty CloseOnExitProperty = DependencyProperty.RegisterAttached(
        "CloseOnExit", typeof(bool), typeof(QuotaToolTip), new PropertyMetadata(false, OnCloseOnExitChanged));

    public static bool GetCloseOnExit(DependencyObject element) => (bool)element.GetValue(CloseOnExitProperty);

    public static void SetCloseOnExit(DependencyObject element, bool value) => element.SetValue(CloseOnExitProperty, value);

    public static void Show(FrameworkElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (ToolTipService.GetToolTip(element) is not ToolTip tip) return;
        if (_open is not null && !ReferenceEquals(_open, tip)) _open.IsOpen = false;
        tip.PlacementTarget = element;
        tip.IsOpen = true;
        _open = tip;
    }

    private static void OnCloseOnExitChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        if (sender is not FrameworkElement element) return;
        if ((bool)args.NewValue)
        {
            if (!Owners.TryGetValue(element, out _)) Owners.Add(element, new Owner(element));
            return;
        }

        if (!Owners.TryGetValue(element, out Owner? owner)) return;
        owner.Dispose();
        Owners.Remove(element);
    }

    private sealed class Owner : IDisposable
    {
        private readonly FrameworkElement _element;
        private bool _pointer;
        private bool _keyboard;

        public Owner(FrameworkElement element)
        {
            _element = element;
            element.PointerEntered += OnEntered;
            element.PointerExited += OnExited;
            element.PointerCanceled += OnExited;
            element.GotFocus += OnGotFocus;
            element.LostFocus += OnLostFocus;
            element.Unloaded += OnUnloaded;
        }

        public void Dispose()
        {
            _element.PointerEntered -= OnEntered;
            _element.PointerExited -= OnExited;
            _element.PointerCanceled -= OnExited;
            _element.GotFocus -= OnGotFocus;
            _element.LostFocus -= OnLostFocus;
            _element.Unloaded -= OnUnloaded;
            Close();
        }

        private void OnEntered(object sender, PointerRoutedEventArgs args) => _pointer = true;

        private void OnExited(object sender, PointerRoutedEventArgs args)
        {
            _pointer = false;
            if (!_keyboard) Close();
        }

        private void OnGotFocus(object sender, RoutedEventArgs args) =>
            _keyboard = _element is Control { FocusState: FocusState.Keyboard };

        private void OnLostFocus(object sender, RoutedEventArgs args)
        {
            _keyboard = false;
            if (!_pointer) Close();
        }

        private void OnUnloaded(object sender, RoutedEventArgs args) => Close();

        private void Close()
        {
            if (ToolTipService.GetToolTip(_element) is not ToolTip tip) return;
            tip.IsOpen = false;
            if (ReferenceEquals(_open, tip)) _open = null;
        }
    }
}
