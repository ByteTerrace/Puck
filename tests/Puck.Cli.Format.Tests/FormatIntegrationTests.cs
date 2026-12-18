using System.Text.Json.Nodes;

using Puck.Testing;

using Xunit;

namespace Puck.Cli.Format.Tests;

// Synthetic source files let a reader keep a mapping across a real replacement.
public sealed class FormatIntegrationTests {
    [Fact]
    public async Task TheBuildTasksSharedSourcesBindAgainstTheSameFacadesAsCsc() {
        using var scratch = FormatNamedArgsClosureTests.PinnedScratch(prefix: "puck-format-build-task-");
        var root = scratch.RootPath;
        var task = Path.Combine(path1: root, path2: "PuckBuildTasks.targets");
        var source = Path.Combine(path1: root, path2: "SourceTreeStamp.cs");

        Directory.CreateDirectory(path: Path.Combine(path1: root, path2: ".git"));
        File.Copy(sourceFileName: RepositoryPaths.Resolve(relativePath: "build/PuckBuildTasks.targets"), destFileName: task);
        File.WriteAllText(path: Path.Combine(path1: root, path2: "PuckBuildTasks.cs"), contents: "internal class TaskBody {}");
        File.WriteAllText(path: Path.Combine(path1: root, path2: "ProjectArchitecture.cs"), contents: "internal class Architecture {}");
        File.WriteAllText(contents: """
            internal static class Stamp {
                internal static string Clean(string text) => text.Trim('"').Substring(1);
            }
            """, path: source);

        var (code, _, report) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["format", source]));

        Assert.True(condition: (code == 0), userMessage: report);
        var build = await CliProcess.RunAsync(
            arguments: ["msbuild", task, "-t:PuckCompileBuildTasks", "--disable-build-servers"],
            cancellationToken: TestContext.Current.CancellationToken,
            capture: true,
            fileName: "dotnet",
            workingDirectory: root
        );

        Assert.True(condition: (build.ExitCode == 0), userMessage: (build.Stdout + build.Stderr));
        Assert.Contains(actualString: File.ReadAllText(path: source), expectedSubstring: """Trim('"').Substring(startIndex: 1)""");
    }
    [Fact]
    public void AnInlineTaskResolvesSdkTasksWithoutExecutingItsBody() {
        using var scratch = new TemporaryDirectory(prefix: "puck-format-inline-task-");
        var source = Path.Combine(path1: scratch.RootPath, path2: "Probe.cs");

        File.WriteAllText(contents: """
            using System;
            using Microsoft.Build.Tasks;
            using Microsoft.Build.Utilities;

            public sealed class Probe : Task {
                public Exec Compiler { get; } = new Exec();
                public override bool Execute() => throw new InvalidOperationException("The formatter must never execute me.");
            }
            """, path: source);
        Assert.Equal(expected: 0, actual: FormatFileProject.Run(
            file: source, selected: FormatPasses.DefaultSelection(), check: false));
        var result = File.ReadAllText(path: source);

        Assert.Contains(actualString: result, comparisonType: StringComparison.Ordinal, expectedSubstring: "message:");
        Assert.Contains(actualString: result, comparisonType: StringComparison.Ordinal, expectedSubstring: "public Exec Compiler");
    }
    [Fact]
    public void SourceReplacementPreservesAnExistingReadersMappedView() {
        using var scratch = new TemporaryDirectory(prefix: "puck-format-mapped-");
        var root = scratch.RootPath;
        var path = Path.Combine(
            path1: root,
            path2: "Source.cs"
        );

        File.WriteAllText(
            contents: "old source",
            path: path
        );
        using var stream = new FileStream(
            access: FileAccess.Read,
            mode: FileMode.Open,
            path: path,
            share: FileShare.ReadWrite | FileShare.Delete
        );
        using var mapping = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(
            stream,
            null,
            0,
            System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read,
            HandleInheritability.None,
            leaveOpen: true
        );
        using var view = mapping.CreateViewStream(
            offset: 0,
            size: stream.Length,
            access: System.IO.MemoryMappedFiles.MemoryMappedFileAccess.Read
        );

        RewriteIo.WriteText(
            file: path,
            text: "new source\n"
        );
        Assert.Equal(
            expected: "new source\n",
            actual: File.ReadAllText(path: path)
        );
        using var reader = new StreamReader(stream: view);

        Assert.Equal(
            expected: "old source",
            actual: reader.ReadToEnd()
        );
        Assert.Single(collection: Directory.EnumerateFiles(path: root));
    }
}
public sealed class FormatStandaloneAppIntegrationTests {
    [Fact]
    public void TheLauncherCompilesWithOneCopyOfEachSharedSource() {
        // The SDK converts the launcher's helpers with and without Link metadata into local files.
        // Use the real launcher so the repository's file-app inputs participate on both builds.
        Assert.Equal(expected: 0, actual: FormatFileProject.Run(
            check: true,
            file: RepositoryPaths.Resolve(relativePath: "build/puck.cs"),
            selected: ["null-pattern"]
        ));
    }
    /// <summary>
    /// A root is formatted as the selection of every file under it, so a file-based app found there goes through its
    /// disposable project, rather than being parsed without its directives and reported as a syntax error and a file no
    /// project owns. The rewrite keeps the app's directives, compiles before it replaces the source, and never runs the
    /// app's body.
    /// </summary>
    [Fact]
    public void AStandaloneAppUnderAFormattedRootIsFormattedThroughItsProjectWithoutExecutingItsBody() {
        using var scratch = new TemporaryDirectory(prefix: "puck-format-root-file-app-");

        CliScratchDirectories.PinSdk(directory: scratch.RootPath);
        var root = scratch.RootPath;
        var source = Path.Combine(
            path1: root,
            path2: "Probe.cs"
        );
        const string Directives = "#!/usr/bin/env dotnet\n#:property PublishAot=false\n";

        File.WriteAllText(
            contents: (Directives + "throw new System.InvalidOperationException(\"The formatter must never execute me.\");\n"),
            path: source
        );

        var (code, _, report) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["format", root]));
        var result = File.ReadAllText(path: source);

        Assert.Equal(
            actual: code,
            expected: 0
        );
        Assert.DoesNotContain(
            actualString: report,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "syntax errors"
        );
        Assert.StartsWith(
            actualString: result,
            comparisonType: StringComparison.Ordinal,
            expectedStartString: Directives
        );
        Assert.Contains(
            actualString: result,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "message:"
        );
    }
}
public sealed class FormatSelectionIntegrationTests {
    [Fact]
    public void FormattingASelectedFileLeavesItsSiblingAndLinkedSourceUntouched() {
        using var scratch = new TemporaryDirectory(prefix: "puck-format-integration-");

        CliScratchDirectories.PinSdk(directory: scratch.RootPath);
        var root = scratch.RootPath;

        var project = Path.Combine(
            path1: root,
            path2: "Sample.csproj"
        );
        var selected = Path.Combine(
            path1: root,
            path2: "One.cs"
        );
        var sibling = Path.Combine(
            path1: root,
            path2: "Two.cs"
        );
        var linkedDirectory = Path.Combine(
            path1: root,
            path2: "linked"
        );

        Directory.CreateDirectory(path: linkedDirectory);
        var linked = Path.Combine(
            path1: linkedDirectory,
            path2: "Three.cs"
        );
        const string Other = "internal class Other{ public int Read( ) {return 3;} }\n";
        const string Linked = "internal class Linked{ public int Read( ) {return 4;} }\n";

        File.WriteAllText(
            contents: "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup><Compile Remove=\"linked/*.cs\"/><Compile Include=\"linked/Three.cs\" Link=\"Three.cs\"/></ItemGroup></Project>",
            path: project
        );
        File.WriteAllText(
            contents: "internal class One{ public void Read( ) {Console.WriteLine(\"hello\");} }\n",
            path: selected
        );
        File.WriteAllText(
            contents: Other,
            path: sibling
        );
        File.WriteAllText(
            contents: Linked,
            path: linked
        );
        var manifest = Path.Combine(
            path1: root,
            path2: "files.json"
        );

        File.WriteAllText(
            path: manifest,
            contents: new JsonArray("One.cs").ToJsonString()
        );
        FormatNamedArgsClosureTests.Build(
            configuration: "Release",
            project: project
        );
        Assert.Equal(
            expected: 0,
            actual: FormatSelection.Run(
                root: root,
                configuration: "Release",
                manifest: manifest,
                selected: FormatPasses.DefaultSelection(),
                check: false
            )
        );
        Assert.Contains(
            expectedSubstring: "value:",
            actualString: File.ReadAllText(path: selected),
            comparisonType: StringComparison.Ordinal
        );
        Assert.Equal(
            expected: Other,
            actual: File.ReadAllText(path: sibling)
        );
        Assert.Equal(
            expected: Linked,
            actual: File.ReadAllText(path: linked)
        );
        Assert.Equal(
            expected: 0,
            actual: FormatSelection.Run(
                root: root,
                configuration: "Release",
                manifest: manifest,
                selected: FormatPasses.DefaultSelection(),
                check: true
            )
        );
    }
}
