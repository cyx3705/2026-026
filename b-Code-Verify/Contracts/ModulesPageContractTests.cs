using System.IO;
using System.Text.Json;
using HistoryAurora.Shell.HostedPages.Views;
using HistoryVulcan.Core.Commands;
using Xunit;
using HistoryAurora.Shell.Neutral.CommandSurface;
using HistoryAurora.Shell.Neutral.Commands;

namespace HistoryAurora.Verify;

/// <summary>
/// 模块管理页的形态契约（自宿主 ModuleCatalogSnapshotTests 迁入，REQ-A8）。
///
/// 1.9.0 之前这条用例读 <c>ModulesView.xaml</c> 的源文件做 XML 断言。那一页现在是
/// 描述式的（REQ-UI-052），XAML 不存在了，但**它守的三件事一件没变**：
///
/// <list type="number">
///   <item>显示刷新设备以及模块、刷新设备、设备管理和打开发现根；</item>
///   <item>页面上没有指令清单——那是命令集页的事，两页曾经混在一起过；</item>
///   <item>装载列走选择弹窗和 <c>vulcan.node.place</c>，**不得**直接开 WPF 的
///         <c>OpenFolderDialog</c> / <c>OpenFileDialog</c>。</item>
/// </list>
/// </summary>
public sealed class ModulesPageContractTests
{
    [Fact]
    public void ModulesPageDeclaresDeviceManagementAndNoCommandList()
    {
        using var document = JsonDocument.Parse(HostedPageDescriptions.Json);
        var page = document.RootElement
            .GetProperty("pages")
            .EnumerateArray()
            .Single(candidate => candidate.GetProperty("id").GetString() == "modules");

        var children = page.GetProperty("content").GetProperty("children").EnumerateArray().ToList();
        var panel = children.Single(child => child.GetProperty("type").GetString() == "panel");
        var actions = panel.GetProperty("rows")
            .EnumerateArray()
            .SelectMany(row => row.GetProperty("widgets").EnumerateArray())
            .Where(widget => widget.GetProperty("kind").GetString() == "button")
            .Select(widget => widget.GetProperty("action").GetString())
            .ToList();

        Assert.Equal(["modules.reload", "modules.refreshdevices", "modules.devices", "modules.opendir"], actions);
        Assert.Contains(HostedPageData.Actions, action => action.Id == "modules.devices" && action.Command == "aurora.ui.devices");

        // 表只有一张，列里没有任何指令清单——指令归命令集页。
        var table = children.Single(child => child.GetProperty("type").GetString() == "table");
        var columns = table.GetProperty("columns")
            .EnumerateArray()
            .Select(column => column.GetProperty("key").GetString())
            .ToList();
        Assert.Equal(["module", "version", "load", "surface"], columns);

        var load = table.GetProperty("columns").EnumerateArray()
            .Single(column => column.GetProperty("key").GetString() == "load");
        Assert.Equal("modules.place", load.GetProperty("cellAction").GetString());
        Assert.Equal("button", load.GetProperty("cellStyle").GetString());
        Assert.Contains(HostedPageData.Actions, action => action.Id == "modules.place"
                                                          && action.Command == "aurora.module.place"
                                                          && action.Args!["name"] == "{module}");

        var surface = table.GetProperty("columns").EnumerateArray()
            .Single(column => column.GetProperty("key").GetString() == "surface");
        Assert.Equal("modules.surface", surface.GetProperty("cellAction").GetString());
        Assert.Equal("button", surface.GetProperty("cellStyle").GetString());
        Assert.Contains(HostedPageData.Actions, action => action.Id == "modules.surface"
                                                          && action.Command == "aurora.module.surface"
                                                          && action.Args!["name"] == "{module}");
    }

    [Fact]
    public void SurfaceRowsUseDianaModuleDefaultAndKeepExplicitModes()
    {
        using var document = JsonDocument.Parse("""
            {
              "global": "full",
              "moduleDefault": "compact",
              "modules": [
                { "Module": "Norma", "Mode": "compact", "Override": "compact" },
                { "Module": "Usus", "Mode": "full", "Override": "inherit" }
              ]
            }
            """);
        var rows = new List<Dictionary<string, string>>
        {
            new() { ["module"] = "Norma" },
            new() { ["module"] = "Usus" },
            new() { ["module"] = "Echo" },
        };

        var applied = HostedPageData.ApplySurfaceRows(rows, document.RootElement);
        Assert.Equal(["精简", "完整", "精简"], applied.Select(row => row["surface"]));

        applied = HostedPageData.ApplySurfaceRows(rows, null);
        Assert.All(applied, row => Assert.Equal("—", row["surface"]));
    }

    [Fact]
    public void DeviceRefreshUsesTheLocalNodeCommandAndNotAWpfDialog()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot(), "b-Code-Studio", "Shell", "3-HostedPages", "Views", "HostedPageData.cs"));

        Assert.Contains("vulcan.node.refresh", source, StringComparison.Ordinal);
        Assert.Contains("aurora.ui.dialog kind=choice", source, StringComparison.Ordinal);
        Assert.Contains("vulcan.node.place module=", source, StringComparison.Ordinal);
        Assert.DoesNotContain("aurora.module.hotreload", source, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenFolderDialog", source, StringComparison.Ordinal);
        Assert.DoesNotContain("OpenFileDialog", source, StringComparison.Ordinal);
    }

    /// <summary>
    /// 装着的模块按归属显示设备名；界面也显示运行节点；
    /// 归属里有、本机没装上的模块留在表上，写成不装载或对端。
    /// </summary>
    [Fact]
    public void ModuleRowsNameTheDeviceOrStayUnloaded()
    {
        var aurora = new ModuleMeta("HistoryAurora", "前端", "", "1.35.1", false, "HistoryAurora.dll", 63);
        var janus = new ModuleMeta("HistoryJanus", "项目治理", "", "5.15.0", false, "HistoryJanus.dll", 54);
        var devices = new NodeDeviceInfo[]
        {
            new("local-id", "本机", "8.0.0", true, true),
            new("peer-id", "对端", "8.0.0", true, false),
        };
        var placements = new ModulePlacement[]
        {
            new("HistoryJanus", "local-id", false),
            new("HistoryJuno", null, false),
        };

        var rows = HostedPageData.ModuleRows([aurora, janus], placements, devices);
        Assert.Equal(["HistoryAurora", "HistoryJanus", "HistoryJuno"], rows.Select(row => row["module"]));
        Assert.Equal(["本机", "本机", "不装载"], rows.Select(row => row["load"]));
        Assert.StartsWith("（未在本机运行）", rows[2]["description"], StringComparison.Ordinal);

        placements =
        [
            new ModulePlacement("HistoryJanus", "local-id", false),
            new ModulePlacement("HistoryJuno", "peer-id", false),
        ];
        var juno = new ModuleMeta("HistoryJuno", "面板", "", "0.5.1", false, "HistoryJuno.dll", 10);
        rows = HostedPageData.ModuleRows([aurora, janus, juno], placements, devices);
        Assert.Equal(3, rows.Count);
        Assert.Equal("对端", rows.Single(row => row["module"] == "HistoryJuno")["load"]);
    }

    /// <summary>
    /// 宿主给了模块区扫描（installed）时，行只来自扫描和已装载模块：
    /// 归属账本里有、包已卸掉的模块（HistoryApollo）不再出现；包在但不装载的照样列出。
    /// </summary>
    [Fact]
    public void ModuleRowsComeFromTheScannedModuleAreaNotTheOwnershipLedger()
    {
        var aurora = new ModuleMeta("HistoryAurora", "前端", "", "1.42.0", false, "HistoryAurora.dll", 68);
        var devices = new NodeDeviceInfo[] { new("local-id", "本机", "0.0.0", true, true) };
        var placements = new ModulePlacement[]
        {
            new("HistoryApollo", null, false),
            new("HistoryJuno", null, false),
        };

        var rows = HostedPageData.ModuleRows([aurora], placements, devices, ["HistoryAurora", "HistoryJuno", "Ratio"]);
        Assert.Equal(["HistoryAurora", "HistoryJuno", "Ratio"], rows.Select(row => row["module"]));
        Assert.Equal("不装载", rows.Single(row => row["module"] == "HistoryJuno")["load"]);
        Assert.StartsWith("（未在本机运行）", rows.Single(row => row["module"] == "Ratio")["description"], StringComparison.Ordinal);
    }

    [Fact]
    public void ModuleRowsIncludeRemoteVersionsAndMarkOfflineDevices()
    {
        var aurora = new ModuleMeta("HistoryAurora", "前端", "", "2.3.9", false, "", 71);
        NodeDeviceInfo[] devices = [new("cloud", "GreenCloud", "8.0.3", true, true),
            new("desktop", "Desktop", "8.0.3", false, false)];
        ModulePlacement[] placements = [new("HistoryAurora", null, false),
            new("HistoryPortunus", "desktop", false), new("OldModule", null, false)];
        NodeModuleInventory[] remote = [new("desktop", new("HistoryPortunus", "1.7.1", "网关", false))];

        var rows = HostedPageData.ModuleRows([aurora], placements, devices, ["HistoryAurora"], remote);

        Assert.Equal(["HistoryAurora", "HistoryPortunus"], rows.Select(row => row["module"]));
        Assert.Equal(["GreenCloud", "Desktop（离线）"], rows.Select(row => row["load"]));
        Assert.Equal("1.7.1", rows[1]["version"]);
    }

    [Fact]
    public void PlaceChoosesADeviceAndRefusesToMoveAurora()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot(), "b-Code-Studio", "Shell", "3-HostedPages", "Views", "HostedPageData.cs"));

        Assert.Contains("vulcan.node.devices", source, StringComparison.Ordinal);
        Assert.Contains("value = \"none\"", source, StringComparison.Ordinal);
        Assert.Contains("name.Equals(SelfModule", source, StringComparison.Ordinal);
        Assert.DoesNotContain("vulcan.module.reload", source, StringComparison.Ordinal);
    }

    /// <summary>向上找到含 project.manifest.json 的目录，即仓库根。</summary>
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
}
