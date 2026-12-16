using System.Text.Json;
using Puck.Cli.Vocabulary;
using Puck.Commands;
using Puck.World;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

/// <summary>
/// <c>puck generate verbs --check --headless-only</c> carries from the catalog only the verbs it marks as registered by a
/// rendered World alone, so a headless verb the engine dropped leaves the expected catalog and the check sees drift,
/// while a rendered verb the headless boot cannot see stays, still marked.
/// </summary>
public sealed class VerbsHeadlessLawTests {
    private static CommandMetadata Verb(string name) => new(Bindability: CommandBindability.Bindable, Name: name, Routing: CommandRouting.Immediate, ValueKind: CommandValueKind.Digital);

    [Fact]
    public void AHeadlessBootCarriesOnlyTheRenderedVerbsItCannotSee() {
        using var catalog = JsonDocument.Parse(json: WorldConsoleVerbCatalog.Render(renderedOnly: new HashSet<string>(collection: ["presentation.only"], comparer: StringComparer.Ordinal), verbs: [Verb(name: "dropped.headless"), Verb(name: "kept.headless"), Verb(name: "presentation.only")]));
        var booted = new Dictionary<string, CommandMetadata>(comparer: StringComparer.Ordinal) { ["kept.headless"] = Verb(name: "kept.headless") };
        var rendered = new HashSet<string>(comparer: StringComparer.Ordinal);

        VerbsCommand.KeepRendered(booted: booted, existing: catalog, renderedOnly: rendered);

        Assert.Equal(expected: ["kept.headless", "presentation.only"], actual: booted.Keys.Order(comparer: StringComparer.Ordinal));
        Assert.Equal(expected: ["presentation.only"], actual: rendered);
        Assert.Equal(expected: ["presentation.only"], actual: WorldConsoleVerbCatalog.RenderedOnly(json: catalog));
    }
}
