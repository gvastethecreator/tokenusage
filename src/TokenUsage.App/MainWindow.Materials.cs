using Windows.UI.ViewManagement;

namespace TokenUsage.App;

public sealed partial class MainWindow
{
    // These events come from system threads. Update all open material targets on the UI queue.
    private void OnSystemColorsChanged(UISettings sender, object args) => QueueMaterialRefresh();

    private void QueueMaterialRefresh()
    {
        _ = DispatcherQueue.TryEnqueue(() =>
        {
            if (_disposed) return;
            ApplyAppearance();
            _reportWindow?.ApplyAppearance(RootPage.ViewModel.Appearance);
            UpdateVisibleTraySummary();
            ApplyBorderlessChrome();
        });
    }
}
