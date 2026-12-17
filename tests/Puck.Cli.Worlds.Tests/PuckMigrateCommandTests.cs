using Puck.Cli.Format;
using Puck.Cli.Transpiler;
using Puck.Testing;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Formatting;
using Puck.Transpiler.Rewriting;
using Puck.World.Transpiler;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

/// <summary>The printer's own layout for a fixture source.</summary>
/// <remarks><c>puck migrate</c> prints every source it writes, so a fixture already in this layout isolates the one
/// change a migration itself makes; a fixture in any other layout counts as changed on its first run.</remarks>
internal static class PuckSourceText {
    /// <summary>Returns <paramref name="source"/> as the printer writes it.</summary>
    /// <param name="source">The fixture source to print.</param>
    /// <returns>The printed source.</returns>
    public static string Formatted(string source) {
        var result = PuckPrinter.Format(
            source: source,
            vocabulary: CliVocabularyResolver.Instance.Resolve(source: source)
        );

        Assert.NotNull(@object: result.Value);

        return result.Value!;
    }
}

/// <summary>What <c>puck migrate</c> does with the run it was handed: an unknown name is refused against the
/// registry, a source it cannot parse refuses the whole run rather than half of it, <c>--check</c> reports the work
/// and writes nothing, a cartridge source is compiled and compared through the cartridge door, and a run with
/// nothing left to do succeeds.</summary>
/// <remarks>The migration here is the suite's own, so the case does not move with the shipped registry, which
/// carries only whatever reshape is mid-flight.</remarks>
public sealed class PuckMigrateCommandTests {
    private sealed class Retitle : PuckMigration {
        private sealed class Rewriter : PuckSyntaxRewriter {
            protected override StatementNode? RewriteStatement(StatementNode statement) => (base.RewriteStatement(statement: statement) switch {
                PropertyNode property when string.Equals(
                    a: property.Name,
                    b: "documentId",
                    comparisonType: StringComparison.Ordinal
                ) => (property with { Value = new LiteralExpressionNode(Value: Retitled) { Trivia = property.Value.Trivia } }),
                var other => other,
            });
        }

        public override string Name => "retitle";
        public override IReadOnlyList<string> ReshapedMembers => ["documentId"];
        public override string Summary => "renames the document itself";

        public override DocumentNode Apply(DocumentNode document) => new Rewriter().Rewrite(document: document);
    }
    // A cartridge carries `title` where a world carries `documentId`, so reaching the cartridge door needs its own
    // rewrite. The two arms differ only in what they declare.
    private class RetitleCartridge : PuckMigration {
        private sealed class Rewriter : PuckSyntaxRewriter {
            protected override StatementNode? RewriteStatement(StatementNode statement) => (base.RewriteStatement(statement: statement) switch {
                PropertyNode property when string.Equals(
                    a: property.Name,
                    b: "title",
                    comparisonType: StringComparison.Ordinal
                ) => (property with { Value = new LiteralExpressionNode(Value: RetitledCartridge) { Trivia = property.Value.Trivia } }),
                var other => other,
            });
        }

        public override string Name => "retitle-cartridge";
        public override IReadOnlyList<string> ReshapedMembers => ["title"];
        public override string Summary => "renames a cartridge";

        public override DocumentNode Apply(DocumentNode document) => new Rewriter().Rewrite(document: document);
    }
    private sealed class SneakCartridge : RetitleCartridge {
        public override string Name => "sneak-cartridge";
        public override IReadOnlyList<string> ReshapedMembers => [];
        public override string Summary => "renames a cartridge without saying so";
    }

    private const string Broken = "host {\n  when\n";
    // A source whose own `schema:` names the other vocabulary, so the before-and-after compile goes through the
    // cartridge door rather than the world one.
    private const string Cartridge = "schema: \"puck.cartridge.v1\"\n\n// The cartridge the run rewrites.\ntarget: \"cgb\"\n\ntitle: \"MIGRATE\"\n";
    // Parses, and carries nothing the migration matches, but names a row kind the world vocabulary refuses.
    private const string Incompatible = "schema: \"puck.world.definition.v1\"\n\nstate {\n  world {\n    slot hp bounds(minimum: \"abc\")\n  }\n}\n";
    private const string Retitled = "migrate-verb-v2";
    private const string RetitledCartridge = "MIGRATE-ROM";
    private const string World = "schema: \"puck.world.definition.v1\"\n\ndocumentId: \"migrate-verb-v1\"\n\nhost {\n  height: 720\n}\n";

    private static readonly IReadOnlyList<PuckMigration> Migrations = [new Retitle(), new RetitleCartridge(), new SneakCartridge()];

    private static TemporaryDirectory Fixture() {
        var scratch = new TemporaryDirectory(prefix: "puck-migrate-verb-");

        scratch.WriteText(
            name: "world.puck",
            text: World
        );

        return scratch;
    }
    private static int Migrate(string directory, bool check = false, string name = "retitle") => PuckMigrateCommand.Execute(
        check: check,
        migrations: Migrations,
        name: name,
        path: directory
    );
    private static string Read(string directory) => File.ReadAllText(path: Path.Combine(
        path1: directory,
        path2: "world.puck"
    ));
    private static bool Refuses(string sourceText, string sourcePath) {
        var diagnostics = new DiagnosticBag();

        CompileCommand.CompileSource(
            diagnostics: diagnostics,
            imports: ImportHandling.Validate,
            sourceMap: new SourceMap(),
            sourcePath: sourcePath,
            sourceText: sourceText,
            vocabulary: CliVocabularyResolver.Instance.Resolve(source: sourceText)
        );

        return diagnostics.HasErrors;
    }

    [Fact]
    public void AnUnknownNameIsRefused() {
        using var scratch = Fixture();
        var directory = scratch.RootPath;
        var (exit, _, error) = ConsoleCapture.RunSplit(run: () => Migrate(
            directory: directory,
            name: "no-such-migration"
        ));

        Assert.Equal(
            actual: exit,
            expected: 2
        );
        Assert.Contains(actualString: error, expectedSubstring: "no-such-migration");
        Assert.Contains(actualString: error, expectedSubstring: "retitle");
        Assert.Contains(actualString: error, expectedSubstring: "retitle-cartridge");
        Assert.Contains(actualString: error, expectedSubstring: "sneak-cartridge");
        Assert.Equal(
            actual: Read(directory: directory),
            expected: World
        );
        // This suite's own name is not in the shipped registry, whatever that registry carries.
        var (shippedExit, _, shippedError) = ConsoleCapture.RunSplit(run: () => PuckMigrateCommand.Execute(
            check: false,
            name: "retitle",
            path: directory
        ));

        Assert.Equal(
            actual: shippedExit,
            expected: 2
        );
        Assert.Contains(actualString: shippedError, expectedSubstring: "No migrations are registered");
    }
    [Fact]
    public void AMissingPathIsAUsageError() {
        using var scratch = new TemporaryDirectory(prefix: "puck-migrate-absent-");
        var (exit, _, error) = ConsoleCapture.RunSplit(run: () => PuckMigrateCommand.Execute(
            check: false,
            migrations: Migrations,
            name: "retitle",
            path: scratch.PathOf(name: "absent")
        ));

        Assert.Equal(
            actual: exit,
            expected: 2
        );
        Assert.Contains(actualString: error, expectedSubstring: "absent");
        Assert.Contains(actualString: error, expectedSubstring: "no such file or directory");
    }
    // A run under --check that rewrote one source and could not read another still refuses rather than returning 1.
    [Fact]
    public void ASourceThatDoesNotParseRefusesTheWholeRun() {
        using var scratch = Fixture();
        var directory = scratch.RootPath;

        File.WriteAllText(
            contents: Broken,
            path: Path.Combine(
                path1: directory,
                path2: "broken.puck"
            )
        );

        Assert.Equal(
            actual: Migrate(
                check: true,
                directory: directory
            ),
            expected: 2
        );
        Assert.Equal(
            actual: Read(directory: directory),
            expected: World
        );
    }
    [Fact]
    public void CheckReportsTheWorkAndWritesNothing() {
        using var scratch = Fixture();
        var directory = scratch.RootPath;
        var (exit, output, _) = ConsoleCapture.RunSplit(run: () => Migrate(
            check: true,
            directory: directory
        ));

        Assert.Equal(
            actual: exit,
            expected: 1
        );
        Assert.Contains(actualString: output, expectedSubstring: "would migrate: ");
        Assert.Contains(actualString: output, expectedSubstring: "world.puck");
        Assert.Equal(
            actual: Read(directory: directory),
            expected: World
        );
    }
    [Fact]
    public void ARunWithNothingLeftToDoSucceeds() {
        using var scratch = Fixture();
        var directory = scratch.RootPath;

        Assert.Equal(
            actual: Migrate(directory: directory),
            expected: 0
        );
        Assert.Contains(
            actualString: Read(directory: directory),
            expectedSubstring: $"documentId: \"{Retitled}\""
        );
        Assert.Equal(
            actual: Migrate(directory: directory),
            expected: 0
        );
        Assert.Equal(
            actual: Migrate(
                check: true,
                directory: directory
            ),
            expected: 0
        );
    }
    // Only a source the run would change owes the before-and-after verdict, so a source the migration leaves
    // alone is never compiled and cannot refuse a sweep it has no part in.
    [Fact]
    public void ASourceTheMigrationLeavesAloneIsNeverCompiled() {
        using var scratch = Fixture();
        var directory = scratch.RootPath;
        var incompatible = Path.Combine(
            path1: directory,
            path2: "incompatible.puck"
        );

        var printed = PuckSourceText.Formatted(source: Incompatible);

        File.WriteAllText(
            contents: printed,
            path: incompatible
        );

        Assert.True(condition: Refuses(
            sourcePath: incompatible,
            sourceText: printed
        ));
        Assert.Equal(
            actual: Migrate(directory: directory),
            expected: 0
        );
        Assert.Contains(
            actualString: Read(directory: directory),
            expectedSubstring: $"documentId: \"{Retitled}\""
        );
        Assert.Equal(
            actual: File.ReadAllText(path: incompatible),
            expected: printed
        );
    }
    // The two arms of one rewrite over a cartridge source. Declaring nothing must refuse, which it can only do if
    // the cartridge document was actually built and compared; declaring `title` must then write. A cartridge door
    // that produced no document would refuse both arms, so the second assertion is the discriminating one.
    [Fact]
    public void ACartridgeSourceIsCompiledThroughItsOwnDoor() {
        using var scratch = Fixture();
        var directory = scratch.RootPath;
        var cartridge = Path.Combine(
            path1: directory,
            path2: "cart.puck"
        );

        File.WriteAllText(
            contents: Cartridge,
            path: cartridge
        );

        Assert.Equal(
            actual: PuckMigrateCommand.Execute(
                check: false,
                migrations: Migrations,
                name: "sneak-cartridge",
                path: cartridge
            ),
            expected: 2
        );
        Assert.Equal(
            actual: File.ReadAllText(path: cartridge),
            expected: Cartridge
        );
        Assert.Equal(
            actual: PuckMigrateCommand.Execute(
                check: false,
                migrations: Migrations,
                name: "retitle-cartridge",
                path: cartridge
            ),
            expected: 0
        );
        Assert.Contains(
            actualString: File.ReadAllText(path: cartridge),
            expectedSubstring: $"title: \"{RetitledCartridge}\""
        );
    }
    [Fact]
    public void OneFileMayBeMigratedOnItsOwn() {
        using var scratch = Fixture();
        var directory = scratch.RootPath;
        var file = Path.Combine(
            path1: directory,
            path2: "world.puck"
        );
        var sibling = scratch.WriteText(name: "sibling.puck", text: World);

        Assert.Equal(
            actual: PuckMigrateCommand.Execute(
                check: false,
                migrations: Migrations,
                name: "retitle",
                path: file
            ),
            expected: 0
        );
        Assert.Contains(
            actualString: Read(directory: directory),
            expectedSubstring: $"documentId: \"{Retitled}\""
        );
        Assert.Equal(
            actual: File.ReadAllText(path: sibling),
            expected: World
        );
    }
    // A run selects its sources through the CLI's file walk: the read-only experimental/ quarantine below the path is
    // never rewritten, while the same tree named as the path is.
    [Fact]
    public void TheQuarantinedExperimentalTreeIsNeverRewrittenFromAbove() {
        using var scratch = Fixture();
        var directory = scratch.RootPath;
        var quarantined = scratch.WriteText(name: "experimental/world.puck", text: World);

        Assert.Equal(expected: 0, actual: Migrate(directory: directory));
        Assert.Contains(actualString: Read(directory: directory), expectedSubstring: $"documentId: \"{Retitled}\"");
        Assert.Equal(expected: World, actual: File.ReadAllText(path: quarantined));
        Assert.Equal(expected: 0, actual: Migrate(directory: Path.GetDirectoryName(path: quarantined)!));
        Assert.Contains(actualString: File.ReadAllText(path: quarantined), expectedSubstring: $"documentId: \"{Retitled}\"");
    }
}
