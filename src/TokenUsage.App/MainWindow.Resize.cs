using System.Diagnostics;
using Microsoft.UI.Xaml.Media;
using TokenUsage.App.Controls;
using TokenUsage.Platform.Windows.Placement;

namespace TokenUsage.App;

public sealed partial class MainWindow
{
    private void ApplyWindowBounds(PlatformRect bounds, uint dpi)
    {
        RootPage.MeasureRoot.Width = bounds.Width * 96d / dpi;
        RootPage.MeasureRoot.Height = bounds.Height * 96d / dpi;
        MoveTo(bounds);
    }

    /// <summary>
    /// Moves the window edges to <paramref name="target"/> on the resize spring. A new target
    /// while the window still moves keeps each edge's position and speed, so a quick second
    /// navigation bends the motion instead of restarting it.
    /// </summary>
    private void AnimateWindowBounds(PlatformRect target, uint dpi)
    {
        if (_resizeTarget == target) return;
        _resizeDpi = dpi;
        if (_resizeTarget is null)
        {
            var position = AppWindow.Position;
            var size = AppWindow.Size;
            var from = new PlatformRect(position.X, position.Y, position.X + size.Width, position.Y + size.Height);
            if (from == target)
            {
                ApplyWindowBounds(target, dpi);
                return;
            }

            _resizeEdges[0] = from.Left;
            _resizeEdges[1] = from.Top;
            _resizeEdges[2] = from.Right;
            _resizeEdges[3] = from.Bottom;
            Array.Clear(_resizeVelocity);
            _resizeLastFrame = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += OnWindowResizeFrame;
        }

        _resizeTarget = target;
    }

    private void OnWindowResizeFrame(object? sender, object e)
    {
        if (_resizeTarget is not { } target) return;
        if (_disposed || !_isFlyoutVisible || !MotionSettings.AreAnimationsEnabled())
        {
            StopWindowResize();
            ApplyWindowBounds(target, _resizeDpi);
            return;
        }

        long now = Stopwatch.GetTimestamp();
        // The spring follows wall time, so a busy UI thread drops frames instead of stretching the
        // resize; the 4 ms steps keep the critically damped edges stable across a long frame. A
        // stall past a quarter second (a suspended process) resumes from where it was.
        double elapsed = Math.Min(Stopwatch.GetElapsedTime(_resizeLastFrame, now).TotalSeconds, 0.25);
        _resizeLastFrame = now;
        double omega = 1 / MotionSettings.ResizePeriod.TotalSeconds;
        double damping = 2 * MotionSettings.ResizeDampingRatio * omega;
        double[] goals = [target.Left, target.Top, target.Right, target.Bottom];
        int steps = Math.Max(1, (int)Math.Ceiling(elapsed / 0.004));
        double step = elapsed / steps;
        bool settled = true;
        for (int edge = 0; edge < 4; edge++)
        {
            for (int index = 0; index < steps; index++)
            {
                double acceleration = (-omega * omega * (_resizeEdges[edge] - goals[edge])) - (damping * _resizeVelocity[edge]);
                _resizeVelocity[edge] += acceleration * step;
                _resizeEdges[edge] += _resizeVelocity[edge] * step;
            }

            settled &= Math.Abs(_resizeEdges[edge] - goals[edge]) < 0.5 && Math.Abs(_resizeVelocity[edge]) < 30;
        }

        if (settled)
        {
            StopWindowResize();
            ApplyWindowBounds(target, _resizeDpi);
            return;
        }

        ApplyWindowBounds(new PlatformRect(
            (int)Math.Round(_resizeEdges[0]), (int)Math.Round(_resizeEdges[1]),
            (int)Math.Round(_resizeEdges[2]), (int)Math.Round(_resizeEdges[3])), _resizeDpi);
    }

    private void StopWindowResize()
    {
        CompositionTarget.Rendering -= OnWindowResizeFrame;
        _resizeTarget = null;
    }
}
