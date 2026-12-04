using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using HistoryAurora.Shell.Neutral.Commands;
using HistoryVulcan.Core.Commands;
using HistoryVulcan.Core.Logging;
using HistoryVulcan.Core.Modules;

namespace HistoryAurora.Module;

/// <summary>
/// Aurora 交给宿主的唯一前端（2.1.0 起没有窗口）。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>确认：仅发起操作的 Aurora 浏览器会话可以确认。</item>
/// <item><c>vulcan.app.show / focusconsole</c>：通知已连接的网页，或打开系统默认浏览器。</item>
/// <item><see cref="UiContext"/>：为需要编组的命令提供串行 .NET 上下文。</item>
/// </list>
/// </remarks>
internal sealed class WebFrontend(SynchronizationContext uiContext, WebProcess web, IModuleLog log) : IFrontend
{
    private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RoutedConfirmTimeout = TimeSpan.FromSeconds(50);
    private const string ConfirmationParameter = "confirmationrequest";
    private const string ConfirmationSuffixPrefix = "\n[confirmationrequest=";

    private readonly ConcurrentDictionary<string, BrowserConfirmation> _confirmations = new(StringComparer.Ordinal);

    private sealed record BrowserConfirmation(string Session, long StartedAt, CancellationToken Cancellation);

    public SynchronizationContext UiContext { get; } = uiContext;

    internal static string? CurrentBrowserSession()
    {
        for (var activity = Activity.Current; activity is not null; activity = activity.Parent)
        {
            if (activity.GetCustomProperty("OneHistory.Aurora.BrowserSession") is string session)
                return session;
        }
        return null;
    }

    internal async Task<CommandResult> ExecuteBrowserCommandAsync(ICommandBus bus, ShellCatalog catalog,
        string text, string? session, CancellationToken cancellation)
    {
        const string source = "shell:AuroraWeb";
        if (session is not { Length: 64 } || !session.All(char.IsAsciiHexDigit))
            return await bus.ExecuteAsync(text, source, cancellation).ConfigureAwait(false);

        ParsedCommand parsed;
        try { parsed = CommandParser.Parse(text); }
        catch (CommandSyntaxException)
        {
            // Keep command syntax errors on the usual bus path.
            return await bus.ExecuteAsync(text, source, cancellation).ConfigureAwait(false);
        }
        if (!catalog.TryGet(parsed.Name, out var command)
            || !command.Parameters.Any(parameter => parameter.Name == ConfirmationParameter))
            return await bus.ExecuteAsync(text, source, cancellation).ConfigureAwait(false);

        if (parsed.Named.ContainsKey(ConfirmationParameter))
            return CommandResult.Fail("确认请求参数由发起网页自动设置。");

        var request = RandomNumberGenerator.GetBytes(32);
        var digest = Convert.ToHexString(SHA256.HashData(request));
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        if (!_confirmations.TryAdd(digest, new(session, Stopwatch.GetTimestamp(), lifetime.Token)))
            return CommandResult.Fail("未能登记网页确认请求。");
        try
        {
            return await bus.ExecuteAsync($"{text.TrimEnd()} {ConfirmationParameter}={Convert.ToHexString(request)}",
                source, cancellation).ConfigureAwait(false);
        }
        finally
        {
            _confirmations.TryRemove(digest, out _);
            lifetime.Cancel();
        }
    }

    public bool Confirm(string prompt)
    {
        var session = CurrentBrowserSession();
        var duration = ConfirmTimeout;
        var commandCancellation = CancellationToken.None;
        var suffix = prompt.LastIndexOf(ConfirmationSuffixPrefix, StringComparison.Ordinal);
        if (suffix >= 0 && prompt.EndsWith(']'))
        {
            // Node callbacks run outside the browser's Activity. A single pending request
            // identifies the original session. Never route an expired or unknown callback.
            var digest = prompt.AsSpan(suffix + ConfirmationSuffixPrefix.Length, prompt.Length - suffix - ConfirmationSuffixPrefix.Length - 1);
            if (digest.Length != 64 || !_confirmations.TryRemove(digest.ToString(), out var request)
                || (session != null && session != request.Session))
                return false;
            session = request.Session;
            duration = RoutedConfirmTimeout - Stopwatch.GetElapsedTime(request.StartedAt);
            commandCancellation = request.Cancellation;
            prompt = prompt[..suffix];
        }
        if (session is null || web.ClientCount == 0 || duration <= TimeSpan.Zero || commandCancellation.IsCancellationRequested)
        {
            log.Log(ShellLogLevel.Warn, "aurora", "没有可用的发起网页，确认按拒绝处理。");
            return false;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(commandCancellation);
        timeout.CancelAfter(duration);
        var args = new Dictionary<string, string>
        {
            ["kind"] = "confirm",
            ["title"] = "确认",
            ["body"] = prompt,
            ["timeout"] = Math.Ceiling(duration.TotalSeconds).ToString(CultureInfo.InvariantCulture),
            ["defaultcancel"] = suffix >= 0 ? "true" : "false",
        };
        // 不能在调用线程上等一个需要它自己的续体：InvokeAsync 全程 ConfigureAwait(false)，这里阻塞安全。
        var result = Task.Run(() => web.InvokeAsync("aurora.ui.dialog", args, timeout.Token, session)).GetAwaiter().GetResult();
        return result.Success;
    }

    public async Task<CommandResult> ExecuteAsync(string commandName, string source, CancellationToken cancellation)
    {
        if (commandName.Equals("vulcan.app.show", StringComparison.OrdinalIgnoreCase)
            || commandName.Equals("vulcan.app.focusconsole", StringComparison.OrdinalIgnoreCase))
        {
            web.EnsureStarted();
            if (web.ClientCount > 0)
                return await web.InvokeAsync(commandName.ToLowerInvariant(), new Dictionary<string, string>(), cancellation)
                    .ConfigureAwait(false);
            if (!await web.WaitReadyAsync(TimeSpan.FromSeconds(15)).ConfigureAwait(false))
                return CommandResult.Fail("Aurora Web 未就绪：端口可能被占用，详见宿主日志 aurora.web");
            return OpenBrowser(web.Url);
        }

        if (commandName.Equals("vulcan.app.hide", StringComparison.OrdinalIgnoreCase)
            || commandName.Equals("vulcan.app.close", StringComparison.OrdinalIgnoreCase))
            return CommandResult.Ok("Aurora 网页由浏览器管理，未关闭");

        // 不能转回总线：宿主正是经 IFrontend 把这条交过来的，再发回去就是一个来回弹的环。
        return CommandResult.Fail($"前端不处理 {commandName}");
    }

    /// <summary>用系统默认浏览器打开 Aurora。</summary>
    internal static CommandResult OpenBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
            return CommandResult.Ok($"已在浏览器打开 Aurora：{url}", new { url });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return CommandResult.Fail($"无法打开浏览器：{ex.Message}；请手动访问 {url}");
        }
    }
}
