using System.Text.Json;
using System.Text.Json.Serialization;
using HistoryAurora.Shell.Components.Actions;
using HistoryAurora.Shell.Components.Pages;
using HistoryAurora.Shell.HostedPages.Views;
using HistoryAurora.Shell.Neutral;
using HistoryAurora.Shell.Neutral.Commands;
using HistoryVulcan.Core.Commands;

namespace HistoryAurora.Module;

/// <summary>Builds the versioned page and action directory on the node serving Aurora.</summary>
internal sealed class WebRegistration(ICommandBus bus)
{
    private const string NativeOwner = "HistoryAurora";
    private static readonly TimeSpan ModuleTimeout = TimeSpan.FromSeconds(6);
    private static readonly JsonSerializerOptions TransportJson = new(JsonSerializerDefaults.Web)
    { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    private static readonly JsonSerializerOptions DefinitionJson = new(TransportJson)
    {
        IgnoreReadOnlyProperties = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };
    private readonly SemaphoreSlim _load = new(1);
    private (long Revision, JsonElement Data)? _cached;

    internal static void Register(CommandTable table, ICommandBus bus)
    {
        var registration = new WebRegistration(bus);
        table.Register(new CommandDescriptor
        {
            Name = "aurora.ui.registration",
            Domain = "aurora",
            CommandClass = "ui",
            Summary = "批量读取页面描述和动作登记",
            Example = "aurora.ui.registration",
            HiddenReason = "Aurora 网页启动协议，不对远程工具开放",
            Readonly = true,
            Parameters =
            [
                new ParameterSpec { Name = "refresh", Type = ParamType.Bool, Default = "false", Description = "重新读取模块页面声明" },
            ],
            Handler = context => registration.ReadAsync(context.GetBool("refresh"), context.Cancellation),
        }, FrontendCommandSource.Name);
    }

    internal async Task<CommandResult> ReadAsync(bool refresh, CancellationToken cancellation)
    {
        await _load.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var revision = await ReadRevisionAsync(cancellation).ConfigureAwait(false);
            if (!refresh && revision.HasValue && _cached is { } cached && cached.Revision == revision.Value)
                return CommandResult.Ok("页面登记", cached.Data);

            _cached = null;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var catalog = ReadPayload(await bus.InvokeAsync("vulcan.command.list", "", cancellation).ConfigureAwait(false));
                if (catalog.ValueKind != JsonValueKind.Array)
                    return CommandResult.Fail("指令目录返回了无法识别的数据");

                var rows = catalog.EnumerateArray().Select(row => new
                {
                    commandName = Text(row, "commandName"),
                    domain = Text(row, "domain"),
                    commandClass = Text(row, "commandClass"),
                    summary = Text(row, "summary"),
                    example = Text(row, "example"),
                    source = Text(row, "source"),
                    sourceDetail = Text(row, "sourceDetail"),
                    parameterCount = Number(row, "parameterCount"),
                    @readonly = Flag(row, "readonly"),
                    dangerous = Flag(row, "dangerous"),
                    hiddenReason = Text(row, "hiddenReason"),
                }).ToArray();
                var names = rows.Select(row => row.commandName ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
                using var limit = new SemaphoreSlim(6);
                var domains = names.Select(ContractDomain).OfType<string>()
                    .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
                var modules = await Task.WhenAll(domains.Select(domain => ReadModuleAsync(domain, names, limit, cancellation))).ConfigureAwait(false);
                var native = PageDescriptionReader.Read(HostedPageDescriptions.Json, NativeOwner).Value
                    ?? throw new InvalidOperationException("Aurora 自带页面描述无法读取");
                var data = JsonSerializer.SerializeToElement(new
                {
                    schemaVersion = 1,
                    revision,
                    catalog = rows,
                    modules,
                    native = new
                    {
                        pages = JsonSerializer.SerializeToElement(native.Pages, DefinitionJson),
                        actions = JsonSerializer.SerializeToElement(AuroraCommands.HostedActions, DefinitionJson),
                    },
                }, TransportJson);
                var current = await ReadRevisionAsync(cancellation).ConfigureAwait(false);
                if (revision == current)
                {
                    if (current.HasValue && modules.All(module => module.Errors.Count == 0))
                        _cached = (current.Value, data);
                    return CommandResult.Ok("页面登记", data);
                }
                revision = current;
            }
            return CommandResult.Fail("模块目录正在更新，请重新连接");
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or ArgumentException)
        {
            return CommandResult.Fail("无法加载页面登记：" + ex.Message);
        }
        finally { _load.Release(); }
    }

    private async Task<ModuleRegistration> ReadModuleAsync(
        string domain, HashSet<string> names, SemaphoreSlim limit, CancellationToken cancellation)
    {
        var owner = "History" + char.ToUpperInvariant(domain[0]) + domain[1..];
        var errors = new List<string>();
        JsonElement? pages = null, actions = null;
        await limit.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            if (names.Contains(domain + ".ui.describe"))
                pages = await ReadDefinitionAsync(domain + ".ui.describe", raw =>
                {
                    var parsed = PageDescriptionReader.Read(raw, owner);
                    return SerializeDefinition(parsed.Value?.Pages, parsed.Error);
                }, errors, cancellation).ConfigureAwait(false);
            if (names.Contains(domain + ".ui.actions"))
                actions = await ReadDefinitionAsync(domain + ".ui.actions", raw =>
                {
                    var parsed = ActionDeclarationReader.Read(raw, owner);
                    return SerializeDefinition(parsed.Value?.Actions, parsed.Error);
                }, errors, cancellation).ConfigureAwait(false);
        }
        finally { limit.Release(); }
        return new(domain, pages, actions, errors);
    }

    private async Task<JsonElement?> ReadDefinitionAsync(
        string command, Func<string, JsonElement> parse, List<string> errors, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(ModuleTimeout);
        try
        {
            var result = await bus.InvokeAsync(command, "", deadline.Token).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested)
                throw new InvalidOperationException("等待模块声明超时");
            var payload = ReadPayload(result);
            return parse(payload.ValueKind == JsonValueKind.String ? payload.GetString() ?? "" : payload.GetRawText());
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            errors.Add(command + "：等待模块声明超时");
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or ArgumentException)
        {
            errors.Add(command + "：" + ex.Message);
        }
        return null;
    }

    private async Task<long?> ReadRevisionAsync(CancellationToken cancellation)
    {
        var result = await bus.InvokeAsync("vulcan.command.revision", "", cancellation).ConfigureAwait(false);
        if (!result.Success)
            return null;
        var payload = ReadPayload(result);
        return payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("revision", out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var revision) ? revision : null;
    }

    private static JsonElement ReadPayload(CommandResult result)
    {
        if (!result.Success)
            throw new InvalidOperationException(result.Message);
        return result.Data switch
        {
            JsonElement element => element,
            not null => JsonSerializer.SerializeToElement(result.Data, TransportJson),
            _ => JsonSerializer.Deserialize<JsonElement>(result.Message),
        };
    }

    private static JsonElement SerializeDefinition<T>(IReadOnlyList<T>? items, string? error)
        => items is null ? throw new InvalidOperationException(error ?? "声明为空")
            : JsonSerializer.SerializeToElement(items, DefinitionJson);

    private static string? ContractDomain(string name)
    {
        var suffix = name.EndsWith(".ui.describe", StringComparison.OrdinalIgnoreCase) ? ".ui.describe"
            : name.EndsWith(".ui.actions", StringComparison.OrdinalIgnoreCase) ? ".ui.actions" : null;
        if (suffix is null)
            return null;
        var domain = name[..^suffix.Length].ToLowerInvariant();
        return domain is "" or "aurora" || !char.IsAsciiLetter(domain[0])
            || !domain.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') ? null : domain;
    }

    private static string? Text(JsonElement row, string name)
        => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Flag(JsonElement row, string name)
        => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static int Number(JsonElement row, string name)
        => row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
            ? number : 0;

    private sealed record ModuleRegistration(string Domain, JsonElement? Pages, JsonElement? Actions, IReadOnlyList<string> Errors);
}
