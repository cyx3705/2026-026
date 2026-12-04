using System.Text.Json;
using HistoryAurora.Module;
using HistoryVulcan.Core.Commands;
using Xunit;

namespace HistoryAurora.Contracts;

public sealed class WebRegistrationTests
{
    [Fact]
    public async Task RegistrationCachesByVersionAndRefreshBypassesCache()
    {
        var host = new CatalogBus();
        var registration = new WebRegistration(host);
        var first = Assert.IsType<JsonElement>((await registration.ReadAsync(false, default)).Data);
        var modules = first.GetProperty("modules").EnumerateArray().ToArray();
        Assert.Equal(new[] { "alpha", "beta" }, modules.Select(module => module.GetProperty("domain").GetString()));
        Assert.Equal("alpha-view", modules[0].GetProperty("pages")[0].GetProperty("id").GetString());
        Assert.Equal("beta.run", modules[1].GetProperty("actions")[0].GetProperty("id").GetString());
        Assert.False(first.GetProperty("catalog")[0].TryGetProperty("parameters", out _));

        await registration.ReadAsync(false, default);
        Assert.Equal(1, host.CatalogReads);
        await registration.ReadAsync(true, default);
        Assert.Equal(2, host.CatalogReads);
        host.Revision++;
        await registration.ReadAsync(false, default);
        Assert.Equal(3, host.CatalogReads);
    }

    [Fact]
    public async Task AnInvalidModuleDoesNotBlockOtherModulesOrPoisonTheCache()
    {
        var host = new CatalogBus { BetaOwner = "WrongOwner" };
        var registration = new WebRegistration(host);
        var first = Assert.IsType<JsonElement>((await registration.ReadAsync(false, default)).Data);
        var modules = first.GetProperty("modules");
        Assert.Equal(1, modules[0].GetProperty("pages").GetArrayLength());
        Assert.False(modules[1].TryGetProperty("actions", out _));
        Assert.Contains("beta.ui.actions", modules[1].GetProperty("errors")[0].GetString());

        host.BetaOwner = "HistoryBeta";
        var retry = Assert.IsType<JsonElement>((await registration.ReadAsync(false, default)).Data);
        Assert.Equal(1, retry.GetProperty("modules")[1].GetProperty("actions").GetArrayLength());
    }

    private sealed class CatalogBus : ICommandBus
    {
        internal long Revision { get; set; } = 42;
        internal int CatalogReads { get; private set; }
        internal string BetaOwner { get; set; } = "HistoryBeta";

        public Task<CommandResult> InvokeAsync(string text, string source, CancellationToken cancellation = default)
        {
            if (text == "vulcan.command.list")
                CatalogReads++;
            return Task.FromResult(text switch
            {
                "vulcan.command.revision" => CommandResult.Ok(data: new { revision = Revision }),
                "vulcan.command.list" => CommandResult.Ok(data: new[]
                {
                    new { commandName = "alpha.ui.describe", parameters = new[] { "ignored" } },
                    new { commandName = "beta.ui.actions", parameters = Array.Empty<string>() },
                }),
                "alpha.ui.describe" => CommandResult.Ok(data: new
                {
                    schemaVersion = 1, owner = "HistoryAlpha",
                    pages = new[] { new { id = "alpha-view", title = "Alpha", content = new { type = "text", text = "Alpha" } } },
                }),
                "beta.ui.actions" => CommandResult.Ok(data: new
                {
                    schemaVersion = 1, owner = BetaOwner,
                    actions = new[] { new { id = "beta.run", title = "Beta", command = "beta.run" } },
                }),
                _ => CommandResult.Fail(text),
            });
        }

        public Task<CommandResult> ExecuteAsync(string text, string source, CancellationToken cancellation = default)
            => InvokeAsync(text, source, cancellation);

        public bool RequestConfirmation(string prompt) => false;
    }
}
