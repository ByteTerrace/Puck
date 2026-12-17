using System.Text.Json;
using Puck.Cli.Transpiler;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

/// <summary>
/// <c>puck lint</c> answers everything <c>puck compile</c> validates for a root: a document its references reach
/// that a running World would refuse is refused, where lint once passed it. Its directory walk is the CLI's file walk,
/// so the read-only <c>experimental/</c> tree below the path is left out; a source it cannot read is a refusal no
/// finding elsewhere hides; and <c>--json</c> writes each finding as one object on standard output.
/// </summary>
public sealed class LintLawTests {
    // A root whose one reference reaches a document a World would refuse to admit: a seat with no kit to embody it.
    private const string Root = "schema: \"puck.world.definition.v1\"\n\ndocumentId: \"lint-root\"\n\nreferences [\n  { document: \"refused\", name: \"refused\" }\n]\n";
    private const string Refused = "schema: \"puck.world.definition.v1\"\n\nbodies {\n  localSeats: 1\n}\n";
    private const string Broken = "schema: \"puck.world.definition.v1\"\n\nhost {\n  when\n";

    [Fact]
    public void ARootReachingADocumentAWorldWouldRefuseFailsAsCompileValidateFails() {
        using var scratch = new TemporaryDirectory(prefix: "puck-lint-reach-");
        var root = scratch.WriteText(name: "root.puck", text: Root);

        scratch.WriteText(name: "refused.puck", text: Refused);

        var (exit, output) = ConsoleCapture.Run(run: () => LintCommand.Execute(path: root, strict: false));

        Assert.Equal(expected: 1, actual: exit);
        Assert.Contains(expectedSubstring: "PUCK030", actualString: output);
        Assert.Contains(expectedSubstring: "admission refuses it", actualString: output);
        Assert.Equal(expected: 1, actual: ConsoleCapture.Run(run: () => CompileCommand.Run(root, null, false, true)).ExitCode);
    }
    [Fact]
    public void JsonWritesEachFindingAsOneObject() {
        using var scratch = new TemporaryDirectory(prefix: "puck-lint-json-");
        var broken = scratch.WriteText(name: "broken.puck", text: Broken);

        var (exit, output, _) = ConsoleCapture.RunSplit(run: () => LintCommand.Execute(json: true, path: broken, strict: false));
        var records = output.Split(separator: '\n', options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).Select(selector: static line => JsonDocument.Parse(json: line).RootElement).ToArray();

        Assert.Equal(expected: 1, actual: exit);
        Assert.NotEmpty(collection: records);
        Assert.Contains(collection: records, filter: static record => ((record.GetProperty(propertyName: "severity").GetString() == "error") && record.GetProperty(propertyName: "path").GetString()!.EndsWith(value: "broken.puck", comparisonType: StringComparison.Ordinal) && (record.GetProperty(propertyName: "line").GetInt32() > 0)));
    }
    [Fact]
    public void AnUnreadableSourceIsARefusalThatFindingsDoNotHide() {
        // Synthetic fixture: broken sources before and after locked.puck prove ordinal order cannot hide the read failure.
        using var scratch = new TemporaryDirectory(prefix: "puck-lint-refuse-");

        scratch.WriteText(name: "broken.puck", text: Broken);
        var locked = scratch.WriteText(name: "locked.puck", text: Refused);
        scratch.WriteText(name: "z-broken.puck", text: Broken);

        using (new FileStream(path: locked, mode: FileMode.Open, access: FileAccess.Read, share: FileShare.None)) {
            var (exit, _, error) = ConsoleCapture.RunSplit(run: () => LintCommand.Execute(path: scratch.RootPath, strict: false));

            Assert.Equal(expected: 2, actual: exit);
            Assert.Contains(expectedSubstring: "locked.puck", actualString: error);
        }
        Assert.Equal(expected: 1, actual: ConsoleCapture.Run(run: () => LintCommand.Execute(path: scratch.RootPath, strict: false)).ExitCode);
    }
    [Fact]
    public void TheQuarantinedExperimentalTreeIsLeftOutFromAbove() {
        using var scratch = new TemporaryDirectory(prefix: "puck-lint-quarantine-");
        var quarantined = scratch.WriteText(name: "experimental/broken.puck", text: Broken);

        scratch.WriteText(name: "clean.puck", text: "let width = 2\n");

        var (exit, output) = ConsoleCapture.Run(run: () => LintCommand.Execute(path: scratch.RootPath, strict: true));

        Assert.True(condition: (exit == 0), userMessage: output);
        Assert.Equal(expected: 1, actual: ConsoleCapture.Run(run: () => LintCommand.Execute(path: Path.GetDirectoryName(path: quarantined)!, strict: false)).ExitCode);
    }
}
