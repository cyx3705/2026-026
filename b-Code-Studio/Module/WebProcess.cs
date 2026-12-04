using System.IO;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using HistoryVulcan.Core.Commands;
using HistoryVulcan.Core.Logging;
using HistoryVulcan.Core.Modules;

namespace HistoryAurora.Module;

/// <summary>
/// Aurora Web 子进程（REQ-WEB-041）：模块拉起它、经标准输入输出对话，宿主退出时它随 stdin 关闭而退出。
/// </summary>
/// <remarks>
/// 协议与 <c>b-Code-Web/ParentLink.cs</c> 一一对应：发 <c>{"id","op","command","args"}</c>，
/// 收带 <see cref="Prefix"/> 前缀的 <c>{"id","result"}</c>、<c>{"id","op":"log.snapshot","text"}</c>
/// 与 <c>{"event":"ready"|"clients"}</c>。日志快照由 <see cref="QuietCommand"/> 安静执行，再把结果写回 stdin。
/// 子进程意外退出不自动拉回：下一次需要它（推送或 vulcan.app.show）时再起，避免端口被占时反复重启。
/// </remarks>
internal sealed class WebProcess : IDisposable
{
    internal const string Prefix = "@aurora ";
    internal const int DefaultPort = 5280;

    private static readonly JsonSerializerOptions BrowserReplyJson = new(JsonSerializerDefaults.Web);
    private readonly string _executable;
    private readonly IModuleLog _log;
    private readonly bool _useParentCommands;
    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _waiting = new(StringComparer.Ordinal);
    private Process? _process;
    private TaskCompletionSource<bool> _ready = NewReady();
    private bool _disposed;

    public WebProcess(string executable, IModuleLog log, int port = DefaultPort, bool useParentCommands = false)
    {
        _executable = executable;
        _log = log;
        _useParentCommands = useParentCommands;
        Port = port;
        Url = $"http://127.0.0.1:{port}/";
    }

    /// <summary>网页地址。</summary>
    public string Url { get; }

    /// <summary>监听端口。</summary>
    public int Port { get; }

    /// <summary>当前连着推送通道的网页数（子进程上报）。</summary>
    public int ClientCount { get; private set; }

    /// <summary>壳里的网页连上时触发，参数是壳报来的自身路径（REQ-WEB-045）。</summary>
    public event Action<string>? ShellSeen;

    /// <summary>网页拉取控制台时的安静执行。不设置时回失败，不改走会写日志的通道。</summary>
    internal Func<string, CancellationToken, Task<CommandResult>>? QuietCommand { get; set; }
    internal Func<string, string?, CancellationToken, Task<CommandResult>>? BrowserCommand { get; set; }

    /// <summary>等到至少一个网页连上推送通道；超时返回 false。</summary>
    public async Task<bool> WaitClientAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (ClientCount == 0)
        {
            if (DateTime.UtcNow >= deadline || !Running)
                return false;
            await Task.Delay(200).ConfigureAwait(false);
        }
        return true;
    }

    /// <summary>子进程是否在跑。</summary>
    public bool Running
    {
        get
        {
            lock (_gate)
                return _process is { HasExited: false };
        }
    }

    /// <summary>确保子进程在跑；已在跑时立即返回。</summary>
    public void EnsureStarted()
    {
        lock (_gate)
        {
            if (_disposed || _process is { HasExited: false })
                return;
            if (!File.Exists(_executable))
            {
                _log.Log(ShellLogLevel.Error, "aurora.web", $"找不到 Aurora Web：{_executable}");
                _ready.TrySetResult(false);
                return;
            }

            _process?.Dispose();
            _process = null;
            _ready = NewReady();
            ClientCount = 0;
            var managed = Path.GetExtension(_executable).Equals(".dll", StringComparison.OrdinalIgnoreCase);
            var start = new ProcessStartInfo(managed ? "dotnet" : _executable)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(_executable)!,
            };
            if (managed)
                start.ArgumentList.Add(_executable);
            start.ArgumentList.Add("--parent-stdio");
            if (_useParentCommands)
                start.ArgumentList.Add("--parent-commands");
            start.ArgumentList.Add("--port");
            start.ArgumentList.Add(Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            var process = new Process { StartInfo = start, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) => OnLine(process, e.Data);
            process.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                    _log.Log(ShellLogLevel.Warn, "aurora.web", e.Data);
            };
            process.Exited += (_, _) => OnExited(process);
            try
            {
                process.Start();
            }
            catch
            {
                process.Dispose();
                throw;
            }
            // Own the child before starting the pumps, so a partial startup can still be retired.
            _process = process;
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            _log.Log(ShellLogLevel.Info, "aurora.web", $"Aurora Web 已启动（进程 {process.Id}）：{Url}");
        }
    }

    /// <summary>等子进程报告监听就绪；超时或进程退出返回 false。</summary>
    public Task<bool> WaitReadyAsync(TimeSpan timeout)
    {
        Task<bool> ready;
        lock (_gate)
            ready = _ready.Task;
        return Task.WhenAny(ready, Task.Delay(timeout))
            .ContinueWith(done => done.Result == ready && ready.Result, TaskScheduler.Default);
    }

    /// <summary>推一条界面指令给最近活跃的网页并等结果。</summary>
    public async Task<CommandResult> InvokeAsync(string command, IReadOnlyDictionary<string, string> args, CancellationToken cancellation, string? session = null)
    {
        EnsureStarted();
        if (!await WaitReadyAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false))
            return CommandResult.Fail("Aurora Web 未就绪：端口可能被占用，详见宿主日志 aurora.web");

        var id = Guid.NewGuid().ToString("N");
        var waiter = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _waiting[id] = waiter;
        try
        {
            if (!Send(new { id, op = "invoke", command, args, session }))
                return CommandResult.Fail("Aurora Web 已退出");
            using var registration = cancellation.Register(() => waiter.TrySetCanceled(cancellation));
            return ToResult(await waiter.Task.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            return CommandResult.Fail($"{command} 已取消");
        }
        finally
        {
            _waiting.TryRemove(id, out _);
        }
    }

    /// <summary>不等结果、推给全部网页。子进程没在跑时什么也不做。</summary>
    public void Broadcast(string command, IReadOnlyDictionary<string, string>? args = null)
    {
        if (Running)
            Send(new { op = "broadcast", command, args = args ?? new Dictionary<string, string>() });
    }

    /// <summary>把网页回执（success/message/data）还原成宿主回执。</summary>
    internal static CommandResult ToResult(JsonElement result)
    {
        var success = result.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True;
        var message = result.TryGetProperty("message", out var text) && text.ValueKind == JsonValueKind.String
            ? text.GetString() ?? ""
            : success ? "操作完成" : "执行失败";
        if (!success)
            return CommandResult.Fail(message);
        return result.TryGetProperty("data", out var data) && data.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)
            ? CommandResult.Ok(message, data.Clone())
            : CommandResult.Ok(message);
    }

    public void Dispose()
    {
        Process? process;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            process = _process;
            _process = null;
            _ready.TrySetResult(false);
            ClientCount = 0;
        }

        FailAll("Aurora 模块已卸载");
        if (process == null)
            return;
        try
        {
            try { process.StandardInput.Close(); }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                // A broken pipe must not skip the exit check.
            }
            if (process.WaitForExit(3000))
                return;

            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            if (!process.WaitForExit(5000))
                throw new InvalidOperationException($"Aurora Web 进程 {process.Id} 未退出，端口 {Port} 可能仍被占用。");
        }
        finally
        {
            process.Dispose();
        }
    }

    private bool Send(object message)
    {
        var line = JsonSerializer.Serialize(message);
        try
        {
            lock (_gate)
            {
                if (_process is not { HasExited: false } process)
                    return false;
                process.StandardInput.WriteLine(line);
                process.StandardInput.Flush();
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            return false;
        }
    }

    private void OnLine(Process process, string? line)
    {
        if (line == null || !line.StartsWith(Prefix, StringComparison.Ordinal))
            return;
        lock (_gate)
            if (!ReferenceEquals(_process, process))
                return;
        try
        {
            using var document = JsonDocument.Parse(line.AsMemory(Prefix.Length));
            var root = document.RootElement;
            if (root.TryGetProperty("event", out var kind))
            {
                switch (kind.GetString())
                {
                    case "ready":
                        lock (_gate)
                            if (ReferenceEquals(_process, process))
                                _ready.TrySetResult(true);
                        break;
                    case "clients" when root.TryGetProperty("count", out var count) && count.TryGetInt32(out var value):
                        ClientCount = value;
                        break;
                    case "shell" when root.TryGetProperty("path", out var path) && path.GetString() is { Length: > 0 } shell:
                        ShellSeen?.Invoke(shell);
                        break;
                }
                return;
            }
            if (root.TryGetProperty("op", out var operation) && operation.GetString() is "log.snapshot" or "browser.command")
            {
                var requestId = root.TryGetProperty("id", out var requestIdValue) ? requestIdValue.GetString() : null;
                var text = root.TryGetProperty("text", out var textValue) && textValue.ValueKind == JsonValueKind.String
                    ? textValue.GetString() ?? ""
                    : "";
                var session = root.TryGetProperty("session", out var sessionValue) && sessionValue.ValueKind == JsonValueKind.String
                    ? sessionValue.GetString() : null;
                // Requests from this child are new browser calls, even if a node command started the child.
                ThreadPool.UnsafeQueueUserWorkItem(
                    request => _ = request.Web.ReplyBrowserAsync(request.Id, request.Text, request.Session, request.Quiet),
                    (Web: this, Id: requestId, Text: text, Session: session, Quiet: operation.GetString() == "log.snapshot"),
                    preferLocal: false);
                return;
            }
            if (root.TryGetProperty("id", out var id) && id.GetString() is { } key
                && root.TryGetProperty("result", out var result)
                && _waiting.TryRemove(key, out var waiter))
                waiter.TrySetResult(result.Clone());
        }
        catch (JsonException ex)
        {
            _log.Log(ShellLogLevel.Warn, "aurora.web", $"无法解析 Aurora Web 回执：{ex.Message}");
        }
    }

    private async Task ReplyBrowserAsync(string? id, string text, string? session, bool quiet)
    {
        if (id == null)
            return;
        CommandResult result;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        try
        {
            var operation = quiet ? QuietCommand?.Invoke(text, timeout.Token)
                : BrowserCommand?.Invoke(text, session, timeout.Token);
            result = operation is null ? CommandResult.Fail("此 Aurora 进程未启用该命令通道")
                : await operation.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            result = CommandResult.Fail("Aurora 命令请求失败: " + ex.GetType().Name);
        }
        Send(new
        {
            id,
            result = JsonSerializer.SerializeToElement(result, BrowserReplyJson),
        });
    }

    private void OnExited(Process process)
    {
        lock (_gate)
        {
            if (!ReferenceEquals(_process, process))
                return;
            _ready.TrySetResult(false);
            ClientCount = 0;
            FailAll("Aurora Web 已退出");
            _log.Log(ShellLogLevel.Error, "aurora.web", $"Aurora Web 意外退出（代码 {SafeExitCode(process)}）；下次需要时会重新启动");
        }
    }

    private void FailAll(string reason)
    {
        foreach (var key in _waiting.Keys)
            if (_waiting.TryRemove(key, out var waiter))
                waiter.TrySetResult(JsonSerializer.SerializeToElement(new { success = false, message = reason }));
    }

    private static int? SafeExitCode(Process process)
    {
        try
        {
            return process.ExitCode;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static TaskCompletionSource<bool> NewReady() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}
