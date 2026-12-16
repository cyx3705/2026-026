using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace AuroraShell;

internal static class WebViewCapture
{
    private const int MaxDimension = 1600;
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

            string? captureId;
            try
            {
                using var message = JsonDocument.Parse(e.WebMessageAsJson);
                if (message.RootElement.ValueKind != JsonValueKind.Object
                    || !message.RootElement.TryGetProperty("oneHistoryCapture", out var request)
                    || request.ValueKind != JsonValueKind.String
                    || !Guid.TryParseExact(request.GetString(), "N", out var id))
                    return;
                captureId = id.ToString("N");
            }
            catch (JsonException)
            {
                return;
            }

            var document = navigation;
            string reply;
            try
            {
                var png = await CapturePngAsync(view);
                reply = JsonSerializer.Serialize(new { oneHistoryCapture = captureId, png });
            }
            catch (Exception ex)
            {
                var error = ex is InvalidDataException ? ex.Message : "桌面板无法截取当前页面。";
                reply = JsonSerializer.Serialize(new { oneHistoryCapture = captureId, error });
            }

            try
            {
                if (document == navigation && CanCapture(view.Source, serviceOrigin()))
                    view.PostWebMessageAsJson(reply);
            }
            catch (Exception ex) when (ex is InvalidOperationException or COMException)
            {
            }
        }
    }

    private static bool CanCapture(string source, Uri? allowed)
        => allowed is not null && Uri.TryCreate(source, UriKind.Absolute, out var uri)
            && Uri.Compare(allowed, uri, UriComponents.SchemeAndServer,
                UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) == 0;

    private static async Task<string> CapturePngAsync(CoreWebView2 view)
    {
        using var capture = new MemoryStream();
        await view.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, capture);
        capture.Position = 0;
        using var bitmap = new Bitmap(capture);
        var longest = Math.Max(bitmap.Width, bitmap.Height);
        if (longest <= MaxDimension)
            return Encode(capture);

        var scale = (double)MaxDimension / longest;
        var scaledWidth = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
        var scaledHeight = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
        using var resized = new Bitmap(scaledWidth, scaledHeight, PixelFormat.Format32bppArgb);
        resized.SetResolution(96, 96);
        using (var graphics = Graphics.FromImage(resized))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.SmoothingMode = SmoothingMode.HighQuality;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(bitmap, 0, 0, scaledWidth, scaledHeight);
        }

        using var output = new MemoryStream();
        resized.Save(output, ImageFormat.Png);
        return Encode(output);
    }

    private static string Encode(MemoryStream image)
    {
        if (image.Length is 0 or > MaxPngBytes)
            throw new InvalidDataException("桌面板截图大小无效。");
        return Convert.ToBase64String(image.GetBuffer(), 0, (int)image.Length);
    }
}
