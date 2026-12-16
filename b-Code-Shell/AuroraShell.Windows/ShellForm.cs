using System.Net;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AuroraShell;

internal sealed class ShellForm : Form
{
    private const int WsMinimizeBox = 0x00020000;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    private readonly ShellSettings _settings;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    private readonly Panel _overlay = new() { Dock = DockStyle.Fill };
    private readonly Label _status = new() { AutoSize = false, TextAlign = ContentAlignment.MiddleCenter, Height = 28 };
    private readonly TextBox _address = new() { Width = 320, BorderStyle = BorderStyle.FixedSingle };
    private readonly Button _connect = new() { Text = "连接", Width = 88, Height = 32, FlatStyle = FlatStyle.Flat };

    private readonly HttpClient _directProbe = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = ProbeTimeout };
    private readonly HttpClient _defaultProbe = new() { Timeout = ProbeTimeout };

    private Task<CoreWebView2Environment>? _environmentTask;
    private Task<CoreWebView2>? _webReadyTask;
    private CancellationTokenSource? _connecting;
    private Uri? _serviceOrigin;
    private bool _clearCacheBeforeLoad;

    public ShellForm()
    {
        _settings = ShellSettings.Load();
        var dark = ShellSettings.IsDarkTheme();
        var bg = dark ? Color.FromArgb(0x12, 0x14, 0x14) : Color.FromArgb(0xFB, 0xFA, 0xF7);
        var fg = dark ? Color.FromArgb(0xDA, 0xD7, 0xCE) : Color.FromArgb(0x38, 0x35, 0x2F);
        var btnBg = dark ? Color.FromArgb(0xE2, 0xDA, 0xC6) : Color.FromArgb(0x26, 0x23, 0x1E);
        var btnFg = dark ? Color.FromArgb(0x12, 0x14, 0x14) : Color.FromArgb(0xFB, 0xFA, 0xF7);

        Text = "OneHistory · Aurora";
        FormBorderStyle = FormBorderStyle.None;
        MinimumSize = new Size(480, 320);
        BackColor = bg;
        _web.DefaultBackgroundColor = bg;
        if (Environment.ProcessPath is { Length: > 0 } exe && File.Exists(exe))
            Icon = Icon.ExtractAssociatedIcon(exe);

        if (_settings.TryReadBounds() is { } bounds)
        {
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
        }
        else
        {
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(1440, 900);
        }

        Font = new Font("Microsoft YaHei UI", 10f);
        _status.ForeColor = fg;
        _status.Width = 480;
        _address.BackColor = bg;
        _address.ForeColor = fg;
        _address.Text = _settings.Address;
        _address.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                Connect(_address.Text);
            }
        };

        _connect.BackColor = btnBg;
        _connect.ForeColor = btnFg;
        _connect.FlatAppearance.BorderSize = 0;
        _connect.Click += (_, _) => Connect(_address.Text);

        var stack = new TableLayoutPanel
        {
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = bg,
        };
        _status.Anchor = AnchorStyles.None;
        _address.Anchor = AnchorStyles.None;
        _connect.Anchor = AnchorStyles.None;
        _status.Margin = new Padding(0, 0, 0, 12);
        _address.Margin = new Padding(0, 0, 0, 12);
        stack.Controls.Add(_status, 0, 0);
        stack.Controls.Add(_address, 0, 1);
        stack.Controls.Add(_connect, 0, 2);

        _overlay.BackColor = bg;
        _overlay.Controls.Add(stack);
        _overlay.Layout += (_, _) =>
        {
            stack.Location = new Point(
                Math.Max(0, (_overlay.ClientSize.Width - stack.Width) / 2),
                Math.Max(0, (_overlay.ClientSize.Height - stack.Height) / 2));
        };

        Controls.Add(_web);
        Controls.Add(_overlay);
        _overlay.BringToFront();

        Load += (_, _) => StartConnectFlow();
        FormClosing += OnClosingForm;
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

    private void StartConnectFlow()
    {
        _webReadyTask ??= InitializeWebViewAsync();
        Connect(_address.Text);
    }

    private async Task<CoreWebView2> InitializeWebViewAsync()
    {
        var exePath = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "AuroraShell.exe");
        var userDataFolder = exePath + ".WebView2";
        var options = new CoreWebView2EnvironmentOptions("--disk-cache-size=1 --media-cache-size=1");
        _environmentTask ??= CoreWebView2Environment.CreateAsync(null, userDataFolder, options);
        var environment = await _environmentTask;
        await _web.EnsureCoreWebView2Async(environment);
        var core = await WindowChrome.AttachAsync(_web.CoreWebView2, this, () => _serviceOrigin, environment);
        core.NavigationCompleted += (_, e) =>
        {
            if (e.IsSuccess)
            {
                _overlay.Visible = false;
                return;
            }
            if (e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled)
                return;
            _clearCacheBeforeLoad = true;
            ShowOverlay($"页面加载失败，正在重试：{core.Source}");
            Connect(_settings.Address);
        };
        return core;
    }

    private void Connect(string? text)
    {
        var address = ShellSettings.Normalize(text);
        if (address == null)
        {
            ShowOverlay("地址无效：请填 http://主机:端口/");
            return;
        }
        _settings.Address = address;
        _address.Text = address;
        _connecting?.Cancel();
        _connecting?.Dispose();
        var connecting = _connecting = new CancellationTokenSource();
        _ = ProbeThenLoadAsync(address, connecting.Token);
    }

    private async Task ProbeThenLoadAsync(string address, CancellationToken cancellation)
    {
        var uri = new Uri(address);
        var probe = uri.IsLoopback ? _directProbe : _defaultProbe;
        var attempt = 0;
        while (!cancellation.IsCancellationRequested)
        {
            attempt++;
            ShowOverlay(attempt == 1
                ? $"正在连接：{address}"
                : $"服务未连接，第 {attempt} 次重试：{address}");
            try
            {
                if (await ProbeAsync(probe, uri, cancellation))
                {
                    var core = await (_webReadyTask ??= InitializeWebViewAsync());
                    if (cancellation.IsCancellationRequested)
                        return;
                    if (_clearCacheBeforeLoad)
                    {
                        _clearCacheBeforeLoad = false;
                        await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache);
                        if (cancellation.IsCancellationRequested)
                            return;
                    }
                    _serviceOrigin = uri;
                    core.Navigate(address);
                    return;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
            {
            }

            try
            {
                await Task.Delay(RetryDelay, cancellation);
            }
            catch (TaskCanceledException)
            {
                return;
            }
        }
    }

    private static async Task<bool> ProbeAsync(HttpClient client, Uri uri, CancellationToken cancellation)
    {
        using var head = new HttpRequestMessage(HttpMethod.Head, uri);
        using var headResponse = await client.SendAsync(head, HttpCompletionOption.ResponseHeadersRead, cancellation);
        if (headResponse.IsSuccessStatusCode)
            return true;
        if (headResponse.StatusCode != HttpStatusCode.MethodNotAllowed)
            return false;

        using var get = new HttpRequestMessage(HttpMethod.Get, uri);
        using var getResponse = await client.SendAsync(get, HttpCompletionOption.ResponseHeadersRead, cancellation);
        return getResponse.IsSuccessStatusCode;
    }

    private void ShowOverlay(string message)
    {
        if (IsDisposed)
            return;
        if (InvokeRequired)
        {
            BeginInvoke(() => ShowOverlay(message));
            return;
        }
        _status.Text = message;
        _overlay.Visible = true;
        _overlay.BringToFront();
    }

    private void OnClosingForm(object? sender, FormClosingEventArgs e)
    {
        _connecting?.Cancel();
        _connecting?.Dispose();
        _connecting = null;
        _settings.RecordBounds(WindowChrome.GetBoundsToSave(this));
        _settings.Save();
        _directProbe.Dispose();
        _defaultProbe.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _web.Dispose();
        base.Dispose(disposing);
    }
}
