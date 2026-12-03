using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace AuroraShell;

internal static class WebViewCapture
{
    private const uint MaxDimension = 1600;
    private const int MaxPngBytes = 3_000_000;

    public static void Attach(CoreWebView2 view, Func<Uri?> serviceOrigin)
    {
        long navigation = 0;
        view.NavigationStarting += (_, _) => navigation++;
        view.WebMessageReceived += CaptureAsync;

        async void CaptureAsync(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
        {
            if (!CanCapture(e.Source, serviceOrigin()) || !CanCapture(view.Source, serviceOrigin()))
                return;

            using var message = JsonDocument.Parse(e.WebMessageAsJson);
            if (message.RootElement.ValueKind != JsonValueKind.Object
                || !message.RootElement.TryGetProperty("oneHistoryCapture", out var request)
                || request.ValueKind != JsonValueKind.String
                || !Guid.TryParseExact(request.GetString(), "N", out var id))
                return;

            var document = navigation;
            string reply;
            try
            {
                var png = await CapturePngAsync(view);
                reply = JsonSerializer.Serialize(new { oneHistoryCapture = id.ToString("N"), png });
            }
            catch (Exception ex)
            {
                var error = ex is InvalidDataException ? ex.Message : "桌面板无法截取当前页面。";
                reply = JsonSerializer.Serialize(new { oneHistoryCapture = id.ToString("N"), error });
            }

            try
            {
                if (document == navigation && CanCapture(view.Source, serviceOrigin()))
                    view.PostWebMessageAsJson(reply);
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // The WebView may have closed while the image was being encoded.
            }
        }
    }

    private static bool CanCapture(string source, Uri? allowed)
        => allowed is not null && Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && Uri.Compare(allowed, uri, UriComponents.SchemeAndServer,
                UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;

    private static async Task<string> CapturePngAsync(CoreWebView2 view)
    {
        using var capture = new InMemoryRandomAccessStream();
        await view.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, capture);
        capture.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(capture);
        var longest = Math.Max(decoder.PixelWidth, decoder.PixelHeight);
        if (longest <= MaxDimension)
            return await EncodeAsync(capture);

        var scale = (double)MaxDimension / longest;
        var transform = new BitmapTransform
        {
            ScaledWidth = Math.Max(1, (uint)Math.Round(decoder.PixelWidth * scale)),
            ScaledHeight = Math.Max(1, (uint)Math.Round(decoder.PixelHeight * scale)),
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
            transform, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        using var resized = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, resized);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, transform.ScaledWidth,
            transform.ScaledHeight, 96, 96, pixels.DetachPixelData());
        await encoder.FlushAsync();
        return await EncodeAsync(resized);
    }

    private static async Task<string> EncodeAsync(IRandomAccessStream image)
    {
        if (image.Size is 0 or > MaxPngBytes)
            throw new InvalidDataException("桌面板截图大小无效。");
        var png = new byte[(int)image.Size];
        using var stream = image.GetInputStreamAt(0).AsStreamForRead();
        await stream.ReadExactlyAsync(png);
        return Convert.ToBase64String(png);
    }
}
