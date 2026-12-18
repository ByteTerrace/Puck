using Puck.Testing;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

/// <summary>CONTRACT UNDER TEST: <c>puck assemble worlds</c> is the one door that lays a runnable World folder's worlds
/// out, and <c>puck compile</c> keeps only compiling sources into their documents. An argument that names nothing an
/// assembly can ship is refused (exit 2), and a world that does not compose fails the assembly (exit 1), both before the
/// heavy lease is waited for and with nothing written; before <c>assemble</c>, <c>world prepare</c> let a composition's
/// failure escape as exit 2 and <c>compile --entry</c> refused it as 2.</summary>
public sealed class AssembleWorldsLawTests {
    private const string World = "schema: \"puck.world.definition.v1\"\n";
    private const string Manifest = "{\n  \"schema\": \"puck.asset-package.v1\",\n  \"id\": \"field\",\n  \"name\": \"Field\",\n  \"entry\": \"field\"\n}\n";

    [Fact]
    public void AnEntryInNoPackageIsRefusedAndNothingIsWritten() {
        using var directory = new TemporaryDirectory(prefix: "puck-assemble-");
        var loose = directory.WriteText(name: "loose/field.puck", text: World);
        var output = directory.PathOf(name: "out");
        var (exitCode, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["assemble", "worlds", loose, "--output", output]));

        Assert.True(condition: (exitCode == CliExit.Refused), userMessage: error);
        Assert.Contains(expectedSubstring: "lies in no asset package", actualString: error, comparisonType: StringComparison.Ordinal);
        Assert.False(condition: Directory.Exists(path: output));
    }
    [Fact]
    public void AWorldThatDoesNotComposeFailsTheAssemblyAndNothingIsWritten() {
        using var directory = new TemporaryDirectory(prefix: "puck-assemble-");
        _ = directory.WriteText(name: "worlds/field/manifest.json", text: Manifest);
        _ = directory.WriteText(name: "worlds/field/field.puck", text: (World + "host { mystery: 1 }\n"));
        var output = directory.PathOf(name: "out");
        var (exitCode, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["assemble", "worlds", directory.PathOf(name: "worlds/field"), "--output", output]));

        Assert.True(condition: (exitCode == CliExit.Failed), userMessage: error);
        Assert.StartsWith(expectedStartString: "puck assemble worlds: ", actualString: error, comparisonType: StringComparison.Ordinal);
        Assert.False(condition: Directory.Exists(path: output));
    }
    /// <summary>The template a world's characters start from is read when the world runs, not while it composes, so only the
    /// composition naming it keeps an installed World able to make a character.</summary>
    [Fact]
    public void TheCharacterTemplateAWorldNamesShipsWithIt() {
        using var directory = new TemporaryDirectory(prefix: "puck-assemble-");
        _ = directory.WriteText(name: "worlds/field/manifest.json", text: Manifest);
        _ = directory.WriteText(name: "worlds/field/unread.puck", text: World);
        var template = directory.WriteText(name: "worlds/field/person.puck", text: "identity {\n  id: \"player\"\n  name: \"Player\"\n  color: \"#C9A46A\"\n}\n");
        var entry = directory.WriteText(name: "worlds/field/field.puck", text: (World + "seatDefaults {\n  identityTemplate: \"person.puck\"\n}\n"));
        var shipment = Puck.Cli.Automation.WorldShipment.Of(composed: Puck.Cli.Automation.ComposedWorlds.Compose(primary: entry), tree: directory.PathOf(name: "worlds"));

        Assert.Equal(expected: new[] { entry, template }.Select(selector: Path.GetFullPath).Order(comparer: StringComparer.Ordinal), actual: shipment.Sources);
    }
    [InlineData("--hosted", "two")]
    [InlineData("--tree", "none")]
    [Theory]
    public void ASelectionThatNamesNothingToAssembleIsRefused(string option, string shape) {
        using var directory = new TemporaryDirectory(prefix: "puck-assemble-");
        var output = directory.PathOf(name: "out");
        string[] args = ((shape == "two")
            ? ["assemble", "worlds", "a", "b", option, "--output", output]
            : ["assemble", "worlds", "--output", output]);
        var (exitCode, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: args));

        Assert.True(condition: (exitCode == CliExit.Refused), userMessage: error);
        Assert.StartsWith(expectedStartString: "puck assemble worlds: ", actualString: error, comparisonType: StringComparison.Ordinal);
    }
    /// <summary>The shipment half left <c>compile</c>, and its validation switch went with the mode it hid: every
    /// compile validates, so a validated world's price sheet needs no switch beside <c>--budget</c>.</summary>
    [InlineData("--tree")]
    [InlineData("--entry")]
    [InlineData("--copy")]
    [InlineData("--written")]
    [InlineData("--check")]
    [InlineData("--validate")]
    [Theory]
    public void CompileHasNoShipmentOrValidationSwitch(string option) {
        using var directory = new TemporaryDirectory(prefix: "puck-compile-");
        var source = directory.WriteText(name: "field.puck", text: World);
        string[] args = ((option is "--check" or "--validate") ? ["compile", source, option] : ["compile", source, option, directory.PathOf(name: "x")]);

        Assert.Equal(expected: CliExit.Refused, actual: ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: args)).ExitCode);
        Assert.False(condition: File.Exists(path: directory.PathOf(name: "field.world.json")));
    }
    [Fact]
    public void EveryCompileValidatesSoItsPriceSheetPrints() {
        using var directory = new TemporaryDirectory(prefix: "puck-compile-");
        var source = directory.WriteText(name: "field.puck", text: World);
        var output = directory.PathOf(name: "out/field.world.json");
        var (exitCode, log) = ConsoleCapture.Run(run: () => SuiteRoot.Invoke(args: ["compile", source, "--output", output, "--budget", "3"]));

        Assert.True(condition: (exitCode == CliExit.Success), userMessage: log);
        Assert.Contains(expectedSubstring: "budget 'field':", actualString: log, comparisonType: StringComparison.Ordinal);
        Assert.True(condition: File.Exists(path: output), userMessage: log);
    }
}
