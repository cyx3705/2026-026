using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Timer = System.Windows.Forms.Timer;

namespace AuroraShell;

internal static class WindowChrome
{
    private static readonly string Marker = "globalThis.oneHistoryShell = Object.freeze({ version: 1, capture: true, launch: "
        + JsonSerializer.Serialize(Environment.ProcessPath ?? "") + " });";

    private static readonly ConditionalWeakTable<Form, StrongBox<Rectangle>> Restored = new();

    public static async Task<CoreWebView2> AttachAsync(
        CoreWebView2 core,
        Form host,
        Func<Uri?> serviceOrigin,
        CoreWebView2Environment environment)
    {
        core.Settings.IsStatusBarEnabled = false;
        await core.AddScriptToExecuteOnDocumentCreatedAsync(Marker);
        core.WebMessageReceived += (_, e) => OnMessage(host, e);
        WebViewCapture.Attach(core, serviceOrigin);
        core.NewWindowRequested += (_, e) => OpenPopup(e, serviceOrigin, environment);
        core.WindowCloseRequested += (_, _) =>
        {
            if (!host.IsDisposed)
                host.Close();
        };
        return core;
    }

    internal static Rectangle GetBoundsToSave(Form form)
        => Restored.TryGetValue(form, out var previous) ? previous.Value : form.Bounds;

    private static void OnMessage(Form host, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (host.IsDisposed)
            return;
        string? verb, edge = null;
        try
        {
            using var message = JsonDocument.Parse(e.WebMessageAsJson);
            var root = message.RootElement;
            verb = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("oneHistoryWindow", out var value)
                ? value.GetString()
                : null;
            if (verb == "resize" && root.TryGetProperty("edge", out var side) && side.ValueKind == JsonValueKind.String)
                edge = side.GetString();
        }
        catch (JsonException)
        {
            return;
        }

        switch (verb)
        {
            case "minimize":
                host.WindowState = FormWindowState.Minimized;
                break;
            case "maximize":
                ToggleMaximize(host);
                break;
            case "close":
                host.Close();
                break;
            case "drag":
                FollowCursor(host);
                break;
            case "resize" when edge is "n" or "s" or "e" or "w" or "ne" or "nw" or "se" or "sw":
                ResizeWithCursor(host, edge);
                break;
        }
    }

    private static void ToggleMaximize(Form host)
    {
        if (Restored.TryGetValue(host, out var previous))
        {
            Restored.Remove(host);
            host.Bounds = previous.Value;
            return;
        }
        Restored.Add(host, new StrongBox<Rectangle>(host.Bounds));
        host.Bounds = Screen.FromHandle(host.Handle).WorkingArea;
    }

    private static void FollowCursor(Form host)
    {
        if (!GetCursorPos(out var start))
            return;
        var origin = host.Location;
        if (Restored.TryGetValue(host, out var previous))
        {
            Restored.Remove(host);
            var ratio = (start.X - origin.X) / (double)Math.Max(1, host.Width);
            origin = new Point(start.X - (int)(previous.Value.Width * ratio), origin.Y);
            host.Bounds = new Rectangle(origin.X, origin.Y, previous.Value.Width, previous.Value.Height);
        }
        var timer = new Timer { Interval = 8 };
        timer.Tick += (_, _) =>
        {
            if (host.IsDisposed || (GetAsyncKeyState(VkLeftButton) & 0x8000) == 0 || !GetCursorPos(out var now))
            {
                timer.Stop();
                timer.Dispose();
                return;
            }
            host.Location = new Point(origin.X + now.X - start.X, origin.Y + now.Y - start.Y);
        };
        timer.Start();
    }

    private static void ResizeWithCursor(Form host, string edge)
    {
        const int minWidth = 480, minHeight = 320;
        if (!GetCursorPos(out var start))
            return;
        Restored.Remove(host);
        var origin = host.Bounds;
        var timer = new Timer { Interval = 8 };
        timer.Tick += (_, _) =>
        {
            if (host.IsDisposed || (GetAsyncKeyState(VkLeftButton) & 0x8000) == 0 || !GetCursorPos(out var now))
            {
                timer.Stop();
                timer.Dispose();
                return;
            }
            int dx = now.X - start.X, dy = now.Y - start.Y;
            int left = origin.X, top = origin.Y, width = origin.Width, height = origin.Height;
            if (edge.Contains('e'))
                width = Math.Max(minWidth, origin.Width + dx);
            if (edge.Contains('s'))
                height = Math.Max(minHeight, origin.Height + dy);
            if (edge.Contains('w'))
            {
                width = Math.Max(minWidth, origin.Width - dx);
                left = origin.X + origin.Width - width;
            }
            if (edge.Contains('n'))
            {
                height = Math.Max(minHeight, origin.Height - dy);
                top = origin.Y + origin.Height - height;
            }
            host.Bounds = new Rectangle(left, top, width, height);
        };
        timer.Start();
    }

    private static async void OpenPopup(
        CoreWebView2NewWindowRequestedEventArgs e,
        Func<Uri?> serviceOrigin,
        CoreWebView2Environment environment)
    {
        var deferral = e.GetDeferral();
        try
        {
            var popup = new PopupForm(serviceOrigin, environment);
            var features = e.WindowFeatures;
            if (features.HasSize)
                popup.Size = new Size(Math.Max(320, (int)features.Width), Math.Max(240, (int)features.Height));
            if (features.HasPosition)
            {
                popup.StartPosition = FormStartPosition.Manual;
                popup.Location = new Point((int)features.Left, (int)features.Top);
            }
            popup.Show();
            e.NewWindow = await popup.CoreReady;
            e.Handled = true;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private const int VkLeftButton = 0x01;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
}
