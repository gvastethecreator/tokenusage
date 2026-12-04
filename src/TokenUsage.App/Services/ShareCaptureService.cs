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
                DismissTransientOverlays(captureRoot);
                captureRoot.UpdateLayout();
                if (captureRoot.ActualWidth <= 0 || captureRoot.ActualHeight <= 0)
                {
                    throw new InvalidOperationException("The capture surface is not ready.");
                }
            }

            double scale = CalculateScale(
                captureRoots.Max(captureRoot => captureRoot.ActualWidth),
                captureRoots.Sum(captureRoot => captureRoot.ActualHeight),
                captureRoots[0].XamlRoot?.RasterizationScale ?? 1);

            var renderedSurfaces = new List<RenderedCaptureSurface>(captureRoots.Count);
            foreach (FrameworkElement captureRoot in captureRoots)
            {
                renderedSurfaces.Add(await RenderSurfaceAsync(
                    captureRoot,
                    scale,
                    backgroundColor));
            }

            return await SaveCaptureAsync(
                renderedSurfaces,
                captureKind,
                backgroundColor,
                snapshotJson,
                destinationPath: null,
                cancellationToken);
        }
        finally
        {
            CaptureGate.Release();
        }
    }

    private static double CalculateScale(double width, double height, double dpiScale) => Math.Min(
        dpiScale,
        (MaximumRenderDimension - (CapturePadding * 2d)) / Math.Max(width, height));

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
        IReadOnlyList<RenderedCaptureSurface> renderedSurfaces,
        string captureKind,
        Windows.UI.Color backgroundColor,
        string? snapshotJson,
        string? destinationPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int renderedWidth = renderedSurfaces.Max(surface => surface.Width);
        int renderedHeight = renderedSurfaces.Sum(surface => surface.Height);
        byte[] combinedPixels = StackVertically(
            renderedSurfaces,
            renderedWidth,
            renderedHeight,
            backgroundColor);
        byte[] paddedPixels = AddPadding(
            combinedPixels,
            renderedWidth,
            renderedHeight,
            backgroundColor);
        int outputWidth = renderedWidth + (CapturePadding * 2);
        int outputHeight = renderedHeight + (CapturePadding * 2);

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
                paddedPixels);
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

    private static byte[] StackVertically(
        IReadOnlyList<RenderedCaptureSurface> surfaces,
        int width,
        int height,
        Windows.UI.Color background)
    {
        byte[] output = new byte[checked(width * height * 4)];
        FillBackground(output, background);
        int outputStride = width * 4;
        int top = 0;
        foreach (RenderedCaptureSurface surface in surfaces)
        {
            int sourceStride = surface.Width * 4;
            for (int row = 0; row < surface.Height; row++)
            {
                System.Buffer.BlockCopy(
                    surface.Pixels,
                    row * sourceStride,
                    output,
                    (top + row) * outputStride,
                    sourceStride);
            }

            top += surface.Height;
        }

        return output;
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

    private static byte[] AddPadding(
        byte[] pixels,
        int width,
        int height,
        Windows.UI.Color background)
    {
        int outputWidth = width + (CapturePadding * 2);
        int outputHeight = height + (CapturePadding * 2);
        byte[] output = new byte[checked(outputWidth * outputHeight * 4)];
        FillBackground(output, background);

        int sourceStride = width * 4;
        int outputStride = outputWidth * 4;
        int leftOffset = CapturePadding * 4;
        for (int row = 0; row < height; row++)
        {
            System.Buffer.BlockCopy(
                pixels,
                row * sourceStride,
                output,
                ((row + CapturePadding) * outputStride) + leftOffset,
                sourceStride);
        }

        return output;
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
