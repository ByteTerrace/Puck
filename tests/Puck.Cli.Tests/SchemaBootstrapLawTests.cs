using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Puck.Cli.Schema;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Tests;

/// <summary>A model rename can regenerate stale getters without admitting a bootstrap binary as an engine.</summary>
public sealed class SchemaBootstrapLawTests {
    private static CliProcessResult Result(int exitCode, string stdout = "", bool timedOut = false) => new(
        ExitCode: exitCode, OutputLines: [], Stderr: string.Empty, Stdout: stdout, TimedOut: timedOut
    );

    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void APrivateCurrentModelBuildPrecedesTheSameSchemaOperation(bool check) {
        using var directory = new TemporaryDirectory();
        var calls = new List<string[]>();
        var run = directory.PathOf(name: "run");
        var output = directory.PathOf(name: "schema.json");
        var exit = SchemaBootstrap.RunInDirectory(
            repositoryRoot: directory.RootPath, directory: run, bundle: !check, check: check,
            output: (check ? null : output), clock: TimeProvider.System,
            runner: (arguments, timeout) => {
                calls.Add(item: arguments.ToArray());
                if (arguments[0] == "build") {
                    // A build making progress has no wall budget; only its silence stops it.
                    Assert.Equal(expected: Timeout.InfiniteTimeSpan, actual: timeout);
                    Assert.Contains(collection: arguments, expected: "-p:PuckSchemaBootstrap=true");
                    Assert.Contains(collection: arguments, expected: "-p:UseArtifactsOutput=true");
                    // The artifacts stay in the checkout between runs, so a later bootstrap rebuilds only what changed.
                    Assert.Contains(expected: $"-p:ArtifactsPath={Puck.Abstractions.PuckPaths.Normalize(path: Path.Combine(path1: directory.RootPath, path2: SchemaBootstrap.ArtifactsDirectory))}", collection: arguments);
                    Assert.Contains(collection: arguments, expected: CliOptions.NoNodeReuse);
                    Assert.DoesNotContain(collection: arguments, filter: static argument => argument.Contains(comparisonType: StringComparison.Ordinal, value: "DesignTimeBuild"));
                    _ = directory.WriteText(name: "run/cli/Puck.Cli.dll", text: "private current-model build");
                    return Result(exitCode: 0, stdout: "bootstrap build complete");
                }
                Assert.True(condition: (timeout > TimeSpan.Zero));
                Assert.True(condition: File.Exists(path: arguments[0]));
                Assert.Equal(expected: "schema", actual: arguments[1]);
                Assert.DoesNotContain(collection: arguments, expected: "--bootstrap");
                Assert.Equal(expected: (check ? new[] { "--check" } : new[] { "--bundle", "--output", output }), actual: arguments.Skip(count: 2));
                return Result(exitCode: 0, stdout: "same schema generator complete");
            }
        );

        Assert.Equal(actual: exit, expected: 0);
        Assert.Equal(expected: 2, actual: calls.Count);
        Assert.Equal(expected: "bootstrap build complete", actual: File.ReadAllText(path: directory.PathOf(name: "run/logs/Puck.Cli.build.log")));
        Assert.Contains(expectedSubstring: "same schema generator complete", actualString: File.ReadAllText(path: directory.PathOf(name: "run/logs/schema.bootstrap.log")));
        Assert.False(condition: Directory.Exists(path: directory.PathOf(name: "src/Puck.Cli/obj")));
        Assert.False(condition: Directory.Exists(path: directory.PathOf(name: "src/Puck.Cli/bin")));
    }
    [InlineData(1)]
    [InlineData(0)]
    [Theory]
    public void AFailedOrMissingCurrentBuildCannotLaunchAStaleGenerator(int buildExit) {
        using var directory = new TemporaryDirectory();
        var calls = 0;
        var exit = SchemaBootstrap.RunInDirectory(
            repositoryRoot: directory.RootPath, directory: directory.PathOf(name: "run"), bundle: false, check: false,
            output: null, clock: TimeProvider.System,
            runner: (_, _) => {
                calls++;
                return Result(exitCode: buildExit, stdout: "current build diagnostic");
            }
        );

        Assert.Equal(actual: exit, expected: CliExit.Refused);
        Assert.Equal(actual: calls, expected: 1);
        Assert.Equal(expected: "current build diagnostic", actual: File.ReadAllText(path: directory.PathOf(name: "run/logs/Puck.Cli.build.log")));
        Assert.False(condition: File.Exists(path: directory.PathOf(name: "run/logs/schema.bootstrap.log")));
    }
    [Fact]
    public void ABootstrapRootCannotInvokeAModelTableConsumer() {
        var root = PuckRootCommand.Create(clock: TimeProvider.System, schemaBootstrap: true);

        Assert.Equal(expected: "schema", actual: Assert.Single(collection: root.Subcommands).Name);
        Assert.Empty(collection: root.Parse(args: ["schema", "--check"]).Errors);
        Assert.NotEmpty(collection: root.Parse(args: ["compile", "fixture.puck"]).Errors);
        var normal = PuckRootCommand.Create(clock: TimeProvider.System, schemaBootstrap: false);

        Assert.Contains(collection: normal.Subcommands, filter: static command => (command.Name == "compile"));
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void ABootstrapModelTableRefusesInsteadOfInventingAnEmptyShape(bool lookup) {
        var source = File.ReadAllText(path: RepositoryPaths.Resolve(relativePath: "src/Puck.World.Schema/WorldModelShape.cs"));
        var parse = new CSharpParseOptions(preprocessorSymbols: ["PUCK_SCHEMA_BOOTSTRAP"]);
        // The platform, and the Puck assemblies the shape's members name (its name fields, identifiers and attributes), as
        // the bootstrap build references them; the model's own types come from the bootstrap source alone, which wins
        // over the schema assembly's compiled copy of the same file.
        var puck = new[] { typeof(Puck.Abstractions.Documents.DocumentNameAttribute).Assembly, typeof(Puck.Assets.Documents.DocumentIdentifier).Assembly, typeof(Puck.World.WorldNameField).Assembly }
            .Select(selector: static assembly => assembly.Location);
        var references = ((string)AppContext.GetData(name: "TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(separator: Path.PathSeparator)
            .Where(predicate: static path => !Path.GetFileName(path: path).StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck."))
            .Concat(second: puck)
            .Select(selector: static path => MetadataReference.CreateFromFile(path: path));
        var compilation = CSharpCompilation.Create(
            assemblyName: "SchemaBootstrapLawModel",
            syntaxTrees: [
                CSharpSyntaxTree.ParseText(text: source, options: parse, cancellationToken: TestContext.Current.CancellationToken),
                CSharpSyntaxTree.ParseText(text: "global using System; global using System.Collections.Generic;", options: parse, cancellationToken: TestContext.Current.CancellationToken)
            ],
            references: references,
            options: new CSharpCompilationOptions(outputKind: OutputKind.DynamicallyLinkedLibrary)
        );
        using var image = new MemoryStream();
        var emitted = compilation.Emit(peStream: image, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(condition: emitted.Success, userMessage: string.Join(separator: "\n", values: emitted.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(isCollectible: true, name: "schema-bootstrap-law");

        try {
            var assembly = context.LoadFromStream(assembly: image);
            var shape = assembly.GetType(name: "Puck.World.WorldModelShape", throwOnError: true)!;
            var failure = Assert.Throws<TargetInvocationException>(testCode: () => {
                if (lookup) {
                    _ = shape.GetMethod(name: "Of")!.Invoke(obj: null, parameters: [assembly.GetType(name: "Puck.World.WorldDefinition", throwOnError: true)!]);
                } else {
                    _ = shape.GetProperty(name: "Types")!.GetValue(obj: null);
                }
            });
            var refusal = Assert.IsType<InvalidOperationException>(@object: failure.InnerException);

            Assert.Contains(expectedSubstring: "schema bootstrap assembly has no generated model table", actualString: refusal.Message);
        } finally {
            context.Unload();
        }
    }
}
