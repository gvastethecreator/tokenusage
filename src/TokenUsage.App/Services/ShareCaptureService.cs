using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.AccessCache;
using Windows.Storage.Pickers;
using Windows.Storage.Streams;
using WinRT.Interop;
using TokenUsage.App.Controls;

namespace TokenUsage.App.Services;

internal static class ShareCaptureService
{
    private const string DestinationToken = "TokenUsage.ShareCaptureDestination";
    private const int MaximumRenderDimension = 8192;
    private const double MinimumRenderScale = 2;
    private const int CapturePadding = 10;
    private static readonly SemaphoreSlim CaptureGate = new(1, 1);

    public static async Task<string> GetDestinationPathAsync()
    {
        StorageFolder folder = await ResolveDestinationFolderAsync();
        return folder.Path;
    }

    public static async Task<string?> PickDestinationAsync(nint ownerWindow)
    {
        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.Downloads,
        };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, ownerWindow);
        StorageFolder? folder = await picker.PickSingleFolderAsync();
        if (folder is null)
        {
            return null;
        }

        StorageApplicationPermissions.FutureAccessList.AddOrReplace(
            DestinationToken,
            folder);
        return folder.Path;
    }

    public static async Task<string> ResetDestinationAsync()
    {
        if (StorageApplicationPermissions.FutureAccessList.ContainsItem(DestinationToken))
        {
            StorageApplicationPermissions.FutureAccessList.Remove(DestinationToken);
        }

        return (await ResolveDownloadsFolderAsync()).Path;
    }

    public static Task<ShareCaptureResult> CaptureAsync(
        FrameworkElement captureRoot,
        string captureKind,
        Windows.UI.Color backgroundColor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(captureRoot);
        return CaptureAsync(
            new FrameworkElement[] { captureRoot },
            captureKind,
            backgroundColor,
            snapshotJson: null,
            cancellationToken);
    }

    public static async Task<ShareCaptureResult> CaptureAsync(
        IReadOnlyList<FrameworkElement> captureRoots,
        string captureKind,
        Windows.UI.Color backgroundColor,
        string? snapshotJson = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(captureRoots);
        if (captureRoots.Count == 0 || captureRoots.Any(captureRoot => captureRoot is null))
        {
            throw new ArgumentException("At least one capture surface is required.", nameof(captureRoots));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(captureKind);

        await CaptureGate.WaitAsync(cancellationToken);
        try
        {
            foreach (FrameworkElement captureRoot in captureRoots)
            {
                // Capturing a report materializes its offscreen rows on the next layout.
                captureRoot.UpdateLayout();
                DismissTransientOverlays(captureRoot);
                captureRoot.UpdateLayout();
                if (captureRoot.ActualWidth <= 0 || captureRoot.ActualHeight <= 0)
                {
                    throw new InvalidOperationException("The capture surface is not ready.");
                }
            }

            double width = captureRoots.Max(captureRoot => captureRoot.ActualWidth);
            double height = captureRoots.Sum(captureRoot => captureRoot.ActualHeight);
            double nativeScale = captureRoots[0].XamlRoot?.RasterizationScale ?? 1;
            // Leave room for rounding individual surfaces before stacking them.
            double pixelBudget = MaximumRenderDimension - (CapturePadding * 2) - captureRoots.Count;
            double scale = Math.Min(Math.Max(MinimumRenderScale, nativeScale), pixelBudget / Math.Max(width, height));

            var renderedSurfaces = new RenderedCaptureSurface[captureRoots.Count];
            // WinUI may clamp the largest surface to the GPU texture limit. Render it first
            // so smaller surfaces use the same effective pixel scale in the final image.
            foreach (int index in Enumerable.Range(0, captureRoots.Count).OrderByDescending(index =>
                Math.Max(captureRoots[index].ActualWidth, captureRoots[index].ActualHeight)))
            {
                FrameworkElement captureRoot = captureRoots[index];
                double rasterizationScale = captureRoot.XamlRoot?.RasterizationScale ?? 1;
                RenderedCaptureSurface surface = await RenderSurfaceAsync(
                    captureRoot,
                    scale / rasterizationScale,
                    backgroundColor);
                renderedSurfaces[index] = surface;
                scale = Math.Min(scale, Math.Min(surface.Width / captureRoot.ActualWidth, surface.Height / captureRoot.ActualHeight));
            }

            CornerRadius? cornerRadius = null;
            if (captureRoots is [Border shell])
            {
                RenderedCaptureSurface surface = renderedSurfaces[0];
                double shellScale = Math.Min(surface.Width / width, surface.Height / height);
                CornerRadius radius = shell.CornerRadius;
                cornerRadius = new CornerRadius(
                    radius.TopLeft * shellScale, radius.TopRight * shellScale,
                    radius.BottomRight * shellScale, radius.BottomLeft * shellScale);
            }

            return await SaveCaptureAsync(
                renderedSurfaces,
                captureKind,
                backgroundColor,
                cornerRadius,
                snapshotJson,
                destinationPath: null,
                cancellationToken);
        }
        finally
        {
            CaptureGate.Release();
        }
    }

    private static async Task<RenderedCaptureSurface> RenderSurfaceAsync(
        FrameworkElement captureRoot,
        double scale,
        Windows.UI.Color backgroundColor)
    {
        int renderWidth = Math.Max(1, (int)Math.Round(captureRoot.ActualWidth * scale));
        int renderHeight = Math.Max(1, (int)Math.Round(captureRoot.ActualHeight * scale));
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(captureRoot, renderWidth, renderHeight);
        IBuffer pixelBuffer = await bitmap.GetPixelsAsync();
        byte[] surfacePixels = new byte[pixelBuffer.Length];
        using (DataReader reader = DataReader.FromBuffer(pixelBuffer))
        {
            reader.ReadBytes(surfacePixels);
        }

        FlattenTransparency(surfacePixels, backgroundColor);
        return new RenderedCaptureSurface(
            surfacePixels,
            bitmap.PixelWidth,
            bitmap.PixelHeight);
    }

    private static async Task<ShareCaptureResult> SaveCaptureAsync(
        RenderedCaptureSurface[] renderedSurfaces,
        string captureKind,
        Windows.UI.Color backgroundColor,
        CornerRadius? cornerRadius,
        string? snapshotJson,
        string? destinationPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int outputWidth;
        int outputHeight;
        byte[] outputPixels;
        if (cornerRadius is { } radius)
        {
            RenderedCaptureSurface shell = renderedSurfaces[0];
            (outputPixels, outputWidth, outputHeight) = shell;
            ApplyRoundedCorners(shell, radius);
        }
        else
        {
            outputWidth = renderedSurfaces.Max(surface => surface.Width) + (CapturePadding * 2);
            outputHeight = renderedSurfaces.Sum(surface => surface.Height) + (CapturePadding * 2);
            outputPixels = StackWithPadding(renderedSurfaces, outputWidth, outputHeight, backgroundColor);
        }

        StorageFolder destination = await ResolveDestinationFolderAsync(destinationPath);
        string timestamp = DateTimeOffset.Now.ToString(
            "yyyy-MM-dd-HHmmss",
            System.Globalization.CultureInfo.InvariantCulture);
        StorageFile file = await destination.CreateFileAsync(
            $"TokenUsage-{captureKind}-{timestamp}.png",
            CreationCollisionOption.GenerateUniqueName);
        using (IRandomAccessStream stream = await file.OpenAsync(FileAccessMode.ReadWrite))
        {
            BitmapEncoder encoder = await BitmapEncoder.CreateAsync(
                BitmapEncoder.PngEncoderId,
                stream);
            encoder.SetPixelData(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                (uint)outputWidth,
                (uint)outputHeight,
                96,
                96,
                outputPixels);
            await encoder.FlushAsync();
        }

        bool copiedToClipboard = false;
        try
        {
            var package = new DataPackage
            {
                RequestedOperation = DataPackageOperation.Copy,
            };
            package.SetBitmap(RandomAccessStreamReference.CreateFromFile(file));
            Clipboard.SetContent(package);
            Clipboard.Flush();
            copiedToClipboard = true;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException
            or System.Runtime.InteropServices.COMException)
        {
        }
        string? snapshotPath = null;
        if (!string.IsNullOrWhiteSpace(snapshotJson))
        {
            StorageFile snapshot = await destination.CreateFileAsync(
                System.IO.Path.ChangeExtension(file.Name, ".json"),
                CreationCollisionOption.FailIfExists);
            await FileIO.WriteTextAsync(snapshot, snapshotJson);
            snapshotPath = snapshot.Path;
        }

        return new ShareCaptureResult(file.Path, outputWidth, outputHeight, copiedToClipboard, snapshotPath);
    }

    private static byte[] StackWithPadding(
        RenderedCaptureSurface[] surfaces,
        int width,
        int height,
        Windows.UI.Color background)
    {
        byte[] output = new byte[checked(width * height * 4)];
        FillBackground(output, background);
        int outputStride = width * 4;
        int top = CapturePadding;
        int left = CapturePadding * 4;
        foreach (RenderedCaptureSurface surface in surfaces)
        {
            int sourceStride = surface.Width * 4;
            for (int row = 0; row < surface.Height; row++)
            {
                System.Buffer.BlockCopy(
                    surface.Pixels,
                    row * sourceStride,
                    output,
                    (top + row) * outputStride + left,
                    sourceStride);
            }

            top += surface.Height;
        }

        return output;
    }

    private static void ApplyRoundedCorners(RenderedCaptureSurface shell, CornerRadius radius)
    {
        RoundCorner(radius.TopLeft, 0, 0, 1, 1);
        RoundCorner(radius.TopRight, shell.Width - 1, 0, -1, 1);
        RoundCorner(radius.BottomRight, shell.Width - 1, shell.Height - 1, -1, -1);
        RoundCorner(radius.BottomLeft, 0, shell.Height - 1, 1, -1);

        void RoundCorner(double requestedRadius, int edgeX, int edgeY, int stepX, int stepY)
        {
            double cornerRadius = Math.Min(requestedRadius, Math.Min(shell.Width, shell.Height) / 2d);
            int extent = (int)Math.Ceiling(cornerRadius);
            for (int y = 0; y < extent; y++)
            {
                for (int x = 0; x < extent; x++)
                {
                    double dx = Math.Max(0, cornerRadius - x - 0.5);
                    double dy = Math.Max(0, cornerRadius - y - 0.5);
                    double distance = Math.Sqrt(dx * dx + dy * dy);
                    int alpha = (int)Math.Round(Math.Clamp(cornerRadius + 0.5 - distance, 0d, 1d) * 255);
                    int index = ((edgeY + y * stepY) * shell.Width + edgeX + x * stepX) * 4;
                    // The render is already flattened to the theme color. Keep its edge
                    // colors premultiplied when restoring the rounded shell's transparency.
                    shell.Pixels[index] = (byte)((shell.Pixels[index] * alpha + 127) / 255);
                    shell.Pixels[index + 1] = (byte)((shell.Pixels[index + 1] * alpha + 127) / 255);
                    shell.Pixels[index + 2] = (byte)((shell.Pixels[index + 2] * alpha + 127) / 255);
                    shell.Pixels[index + 3] = (byte)alpha;
                }
            }
        }
    }

    private static void FlattenTransparency(byte[] pixels, Windows.UI.Color background)
    {
        for (int index = 0; index <= pixels.Length - 4; index += 4)
        {
            byte alpha = pixels[index + 3];
            if (alpha == byte.MaxValue)
            {
                continue;
            }

            int inverseAlpha = byte.MaxValue - alpha;
            pixels[index] = Composite(pixels[index], background.B, inverseAlpha);
            pixels[index + 1] = Composite(pixels[index + 1], background.G, inverseAlpha);
            pixels[index + 2] = Composite(pixels[index + 2], background.R, inverseAlpha);
            pixels[index + 3] = byte.MaxValue;
        }
    }

    private static void DismissTransientOverlays(DependencyObject root)
    {
        switch (root)
        {
            case UsageTrendChart chart:
                chart.DismissHover();
                break;
            case TokenHistoryChart history:
                history.DismissInspection();
                break;
            case UsageHeatmap heatmap:
                heatmap.FinishReveal();
                break;
            case SpendDonutChart donut:
                donut.FinishReveal();
                break;
        }

        int childCount = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int index = 0; index < childCount; index++)
        {
            DismissTransientOverlays(
                Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, index));
        }
    }

    private static void FillBackground(byte[] output, Windows.UI.Color background)
    {
        for (int index = 0; index < output.Length; index += 4)
        {
            output[index] = background.B;
            output[index + 1] = background.G;
            output[index + 2] = background.R;
            output[index + 3] = byte.MaxValue;
        }
    }

    private static byte Composite(byte foreground, byte background, int inverseAlpha) =>
        (byte)Math.Clamp(foreground + ((background * inverseAlpha + 127) / 255), 0, 255);

    private static async Task<StorageFolder> ResolveDestinationFolderAsync(string? destinationPath = null)
    {
        if (!string.IsNullOrWhiteSpace(destinationPath))
        {
            Directory.CreateDirectory(destinationPath);
            return await StorageFolder.GetFolderFromPathAsync(Path.GetFullPath(destinationPath));
        }

        if (StorageApplicationPermissions.FutureAccessList.ContainsItem(DestinationToken))
        {
            try
            {
                return await StorageApplicationPermissions.FutureAccessList.GetFolderAsync(
                    DestinationToken);
            }
            catch (Exception exception) when (exception is FileNotFoundException
                or UnauthorizedAccessException
                or System.Runtime.InteropServices.COMException)
            {
                StorageApplicationPermissions.FutureAccessList.Remove(DestinationToken);
            }
        }

        return await ResolveDownloadsFolderAsync();
    }

    private static async Task<StorageFolder> ResolveDownloadsFolderAsync()
    {
        string downloadsPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "Downloads");
        Directory.CreateDirectory(downloadsPath);
        return await StorageFolder.GetFolderFromPathAsync(downloadsPath);
    }
}

internal sealed record RenderedCaptureSurface(byte[] Pixels, int Width, int Height);

internal sealed record ShareCaptureResult(
    string FilePath,
    int PixelWidth,
    int PixelHeight,
    bool CopiedToClipboard,
    string? SnapshotPath = null);
