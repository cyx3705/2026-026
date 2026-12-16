using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AuroraShell;

internal sealed class PopupForm : Form
{
    private const int WsMinimizeBox = 0x00020000;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly TaskCompletionSource<CoreWebView2> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public PopupForm(Func<Uri?> serviceOrigin, CoreWebView2Environment environment)
    {
        var dark = ShellSettings.IsDarkTheme();
        var background = dark ? Color.FromArgb(0x12, 0x14, 0x14) : Color.FromArgb(0xFB, 0xFA, 0xF7);
        Text = "OneHistory";
        FormBorderStyle = FormBorderStyle.None;
        MinimumSize = new Size(320, 240);
        Size = new Size(960, 720);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = background;
        _web.DefaultBackgroundColor = background;
        if (Environment.ProcessPath is { Length: > 0 } exe && File.Exists(exe))
            Icon = Icon.ExtractAssociatedIcon(exe);

        Controls.Add(_web);

        Shown += async (_, _) =>
        {
            if (_ready.Task.IsCompleted)
                return;
            try
            {
                await _web.EnsureCoreWebView2Async(environment);
                _ready.TrySetResult(await WindowChrome.AttachAsync(_web.CoreWebView2, this, serviceOrigin, environment));
            }
            catch (Exception ex)
            {
                _ready.TrySetException(ex);
            }
        };
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.Style |= WsMinimizeBox;
            return cp;
        }
    }

    public Task<CoreWebView2> CoreReady => _ready.Task;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _web.Dispose();
        base.Dispose(disposing);
    }
}
