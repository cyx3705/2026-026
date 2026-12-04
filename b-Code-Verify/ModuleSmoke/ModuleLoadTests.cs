using System.Net.Http.Json;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using HistoryAurora.Module;
using HistoryVulcan.Core.Logging;
using Xunit;

namespace HistoryAurora.Verify.ModuleSmoke;

/// <summary>
/// VERIFY-MODULE-LOAD：模块能被宿主发现、装载并取得宿主上下文；2.1.0 起再加 Aurora Web 子进程的真实往返。
/// </summary>
public sealed class ModuleLoadTests
{
    /// <summary>装配根接得住宿主上下文；宿主没来得及 Attach 就卸载时，Dispose 也不抛。</summary>
    [Fact]
    public void CompositionTakesTheHostContextAndDisposesWithoutAttach()
    {
        var composition = new AuroraBusinessComposition();

        Assert.IsAssignableFrom<HistoryVulcan.Core.Modules.IModuleContextAware>(composition);
        composition.Dispose();
    }

    /// <summary>VERIFY-HOST-CONTRACT：清单是宿主识别模块身份的唯一权威。2.1.0 起不再随包带任何界面库。</summary>
    [Fact]
    public void ManifestDeclaresHostModuleIdentity()
    {
        var manifestPath = Path.Combine(AppContext.BaseDirectory, "module.manifest.json");
        Assert.True(File.Exists(manifestPath), $"module.manifest.json 未随产物输出: {manifestPath}");

        using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = document.RootElement;

        Assert.Equal("HistoryVulcan.Module", root.GetProperty("type").GetString());
        Assert.Equal("HistoryAurora", root.GetProperty("name").GetString());
        Assert.Equal("HistoryAurora.dll", root.GetProperty("artifact").GetString());
        Assert.Equal("frontend", root.GetProperty("role").GetString());
        // ui=true 仍要：宿主据此只在有桌面运行时的执行目标里装它（它要拉起子进程、开浏览器）。
        Assert.True(root.GetProperty("ui").GetBoolean());
        // 可热重载：pinned 缺省即 false；写明是为了防止再被钉回 Default 而锁死 DLL。
        Assert.False(root.GetProperty("pinned").GetBoolean());
        Assert.Empty(root.GetProperty("deps").EnumerateArray());
    }

    /// <summary>模块在可回收上下文里装得上，内嵌的界面指令清单读得出来。</summary>
    [Fact]
    public void ModuleLoadsInACollectibleContextAndReadsItsCommandManifest()
    {
        var modulePath = Path.Combine(AppContext.BaseDirectory, "HistoryAurora.dll");
        Assert.True(File.Exists(modulePath), $"HistoryAurora.dll 不存在: {modulePath}");

        var context = new ModuleProbeLoadContext(modulePath);
        var assembly = context.LoadFromAssemblyPath(modulePath);
        Assert.True(assembly.IsCollectible);
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference =>
            reference.Name is "WindowsBase" or "PresentationCore" or "PresentationFramework" or "System.Xaml");
        using (var stream = assembly.GetManifestResourceStream(AuroraCommands.ManifestResource))
        {
            Assert.NotNull(stream);
            using var document = JsonDocument.Parse(stream!);
            Assert.True(document.RootElement.GetArrayLength() > 40);
        }
        context.Unload();
    }

    /// <summary>
    /// 真起一个 Aurora Web 子进程：标准输入输出协议能往返；网页本体从内嵌资源送出；
    /// 没有网页连着时界面指令明确失败而不是挂住；Dispose 后子进程退出、端口释放。
    /// </summary>
    [Fact]
    public async Task WebChildProcessAnswersOverStdioAndExitsOnDispose()
    {
        var executable = Path.Combine(RepositoryRoot(), "b-Code-Studio", "Module", "bin", "Release", "net8.0-windows", "web", "HistoryAurora.Web.exe");
        Assert.True(File.Exists(executable), $"模块构建没有带出 Aurora Web：{executable}");
        var port = FreePort();
        var log = new RecordingLog();

        using (var web = new WebProcess(executable, log, port))
        {
            web.EnsureStarted();
            Assert.True(await web.WaitReadyAsync(TimeSpan.FromSeconds(30)), "Aurora Web 未就绪：" + string.Join(" | ", log.Lines));

            using (var http = new HttpClient())
            {
                var page = await http.GetStringAsync(web.Url);
                Assert.Contains("<html", page, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("frontend-link", await http.GetStringAsync(web.Url + "app.js"), StringComparison.Ordinal);
                // REQ-WEB-043：热装后网页要立刻换新，静态文件一律不缓存。
                using var script = await http.GetAsync(web.Url + "app.js");
                Assert.True(script.Headers.CacheControl?.NoStore, "app.js 必须带 Cache-Control: no-store");
            }

            var result = await web.InvokeAsync("aurora.ui.dialog",
                new Dictionary<string, string> { ["kind"] = "confirm", ["body"] = "冒烟" }, CancellationToken.None);
            Assert.False(result.Success);
            Assert.Contains("没有打开的 Aurora 网页", result.Message, StringComparison.Ordinal);

            using var browser = new HttpClient();
            browser.DefaultRequestHeaders.Add("X-Aurora-Web", "1");
            using var stream = await browser.GetAsync(
                $"{web.Url}api/events?client=browsersmoke01&kind=desktop",
                HttpCompletionOption.ResponseHeadersRead);
            Assert.True(await web.WaitClientAsync(TimeSpan.FromSeconds(5)));
        }

        using var probe = new TcpListener(IPAddress.Loopback, port);
        probe.Start();
        probe.Stop();
    }

    [Fact]
    public async Task WebChildReleasesThePortWithAnActiveBrowserDuringHotReload()
    {
        var executable = Path.Combine(RepositoryRoot(), "b-Code-Studio", "Module", "bin", "Release", "net8.0-windows", "web", "HistoryAurora.Web.exe");
        var port = FreePort();
        using var old = new WebProcess(executable, new RecordingLog(), port);
        old.EnsureStarted();
        Assert.True(await old.WaitReadyAsync(TimeSpan.FromSeconds(15)));

        using var browser = new HttpClient();
        browser.DefaultRequestHeaders.Add("X-Aurora-Web", "1");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var events = await browser.GetAsync(old.Url + "api/events?client=hotreload01", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var reader = new StreamReader(await events.Content.ReadAsStreamAsync(timeout.Token));
        await ReadEventAsync(reader, "session", timeout.Token);

        old.Dispose();
        using var replacement = new WebProcess(executable, new RecordingLog(), port);
        replacement.EnsureStarted();
        Assert.True(await replacement.WaitReadyAsync(TimeSpan.FromSeconds(15)));
        Assert.Contains("<html", await browser.GetStringAsync(replacement.Url, timeout.Token), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task OnlyAnExpiredBrowserSessionMarksTheForbiddenResponseForReconnect()
    {
        var executable = Path.Combine(RepositoryRoot(), "b-Code-Studio", "Module", "bin", "Release", "net8.0-windows", "web", "HistoryAurora.Web.exe");
        using var web = new WebProcess(executable, new RecordingLog(), FreePort());
        web.EnsureStarted();
        Assert.True(await web.WaitReadyAsync(TimeSpan.FromSeconds(15)));
        using var http = new HttpClient();

        using var stale = new HttpRequestMessage(HttpMethod.Post, web.Url + "api/command")
        {
            Content = JsonContent.Create(new { text = "demo.item.update" }),
        };
        stale.Headers.Add("X-Aurora-Web", "1");
        stale.Headers.Add("X-Aurora-Session", new string('A', 64));
        using var expired = await http.SendAsync(stale);
        Assert.Equal(HttpStatusCode.Forbidden, expired.StatusCode);
        Assert.True(expired.Headers.TryGetValues("X-Aurora-Session-Expired", out var marker));
        Assert.Equal("1", Assert.Single(marker!));

        using var crossOrigin = new HttpRequestMessage(HttpMethod.Post, web.Url + "api/command")
        {
            Content = JsonContent.Create(new { text = "demo.item.update" }),
        };
        crossOrigin.Headers.Add("X-Aurora-Web", "1");
        crossOrigin.Headers.Add("Origin", "https://different.invalid");
        crossOrigin.Headers.Add("X-Aurora-Session", new string('A', 64));
        using var denied = await http.SendAsync(crossOrigin);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.False(denied.Headers.Contains("X-Aurora-Session-Expired"));
    }

    [Fact]
    public async Task BrowserConfirmationIsBoundToTheOriginatingStream()
    {
        var executable = Path.Combine(RepositoryRoot(), "b-Code-Studio", "Module", "bin", "Release", "net8.0-windows", "web", "HistoryAurora.Web.exe");
        using var web = new WebProcess(executable, new RecordingLog(), FreePort());
        web.EnsureStarted();
        Assert.True(await web.WaitReadyAsync(TimeSpan.FromSeconds(30)));
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Add("X-Aurora-Web", "1");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var first = await http.GetAsync($"{web.Url}api/events?client=browser01", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var firstReader = new StreamReader(await first.Content.ReadAsStreamAsync(timeout.Token));
        var firstSession = (await ReadEventAsync(firstReader, "session", timeout.Token)).GetProperty("token").GetString();
        using var second = await http.GetAsync($"{web.Url}api/events?client=browser02", HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var secondReader = new StreamReader(await second.Content.ReadAsStreamAsync(timeout.Token));
        var secondSession = (await ReadEventAsync(secondReader, "session", timeout.Token)).GetProperty("token").GetString();
        Assert.NotEqual(firstSession, secondSession);

        var result = web.InvokeAsync("aurora.ui.dialog",
            new Dictionary<string, string> { ["kind"] = "confirm" }, timeout.Token, firstSession);
        var delivered = await ReadEventAsync(firstReader, "invoke", timeout.Token);
        var id = delivered.GetProperty("id").GetString();
        var response = new { success = true, message = "已确认" };
        using var foreign = await http.PostAsJsonAsync(web.Url + "api/events/reply",
            new { id, session = secondSession, result = response }, timeout.Token);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, foreign.StatusCode);
        using var correct = await http.PostAsJsonAsync(web.Url + "api/events/reply",
            new { id, session = firstSession, result = response }, timeout.Token);
        Assert.True(correct.IsSuccessStatusCode);
        Assert.True((await result).Success);
        using var replay = await http.PostAsJsonAsync(web.Url + "api/events/reply",
            new { id, session = firstSession, result = response }, timeout.Token);
        Assert.Equal(System.Net.HttpStatusCode.NotFound, replay.StatusCode);
        var unknown = await web.InvokeAsync("aurora.ui.dialog",
            new Dictionary<string, string>(), timeout.Token, new string('A', 64));
        Assert.False(unknown.Success);
    }

    private static async Task<JsonElement> ReadEventAsync(StreamReader stream, string name, CancellationToken cancellation)
    {
        while (await stream.ReadLineAsync(cancellation) is { } line)
        {
            if (line != $"event: {name}")
                continue;
            var data = await stream.ReadLineAsync(cancellation);
            Assert.StartsWith("data: ", data);
            return JsonSerializer.Deserialize<JsonElement>(data![6..]);
        }
        throw new EndOfStreamException(name);
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string RepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null)
        {
            if (File.Exists(Path.Combine(current.FullName, "project.manifest.json")))
                return current.FullName;
            current = current.Parent;
        }

        throw new DirectoryNotFoundException("未找到 HistoryAurora 仓库根目录");
    }

    private sealed class RecordingLog : IModuleLog
    {
        public ConcurrentQueue<string> Lines { get; } = new();

        public void Log(ShellLogLevel level, string category, string message) => Lines.Enqueue($"{level} {category} {message}");
    }

    private sealed class ModuleProbeLoadContext(string modulePath)
        : AssemblyLoadContext(isCollectible: true)
    {
        private readonly string _directory = Path.GetDirectoryName(modulePath)!;

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (assemblyName.Name?.StartsWith("HistoryVulcan.", StringComparison.Ordinal) == true)
            {
                return Default.Assemblies.FirstOrDefault(item =>
                    AssemblyName.ReferenceMatchesDefinition(item.GetName(), assemblyName));
            }

            var candidate = Path.Combine(_directory, assemblyName.Name + ".dll");
            return File.Exists(candidate) ? LoadFromAssemblyPath(candidate) : null;
        }
    }
}
