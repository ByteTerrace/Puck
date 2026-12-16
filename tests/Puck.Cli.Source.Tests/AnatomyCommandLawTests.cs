using Puck.Testing;
using Xunit;

namespace Puck.Cli.Source.Tests;

/// <summary>
/// THE LAW: <c>puck anatomy</c> measures a type whole, whatever number of files declares it, parts its state by the members
/// that use it together, and counts every tie a group has to the rest: a member that uses both, a member it calls, and a
/// type that reaches its state directly, a nested one included. State a constructor alone sets joins no group.
/// </summary>
public sealed class AnatomyCommandLawTests {
    private const string Screens = """
        public sealed partial class Tables {
            private int m_screenCount;
            private int m_screenBase;
            private int m_screenLimit;
            private readonly int m_seed;
            public Tables(int seed) { m_seed = seed; m_screenCount = 1; m_motionCount = 1; }
            public void AddScreen() { if (m_screenCount < m_screenLimit) { m_screenCount++; } m_screenBase = m_screenCount; }
            public void ResetScreens() { m_screenCount = 0; m_screenBase = 0; m_screenLimit = 8; }
            private sealed class Cursor(Tables owner) { public int Read() => owner.m_motionBase; }
        }
        """;
    private const string Motion = """
        public sealed partial class Tables {
            private int m_motionCount;
            private int m_motionBase;
            private int m_motionLimit;
            public void AddMotion() { if (m_motionCount < m_motionLimit) { m_motionCount++; } m_motionBase = m_motionCount; }
            public void ResetMotion() { m_motionCount = 0; m_motionBase = 0; m_motionLimit = 8; }
        }
        public sealed class Caller { public void Run(Tables tables) => tables.AddScreen(); }
        """;

    [Fact]
    public async Task ATypeInSeveralFilesIsPartedByTheStateItsMembersUseTogether() {
        using var scratch = new TemporaryDirectory(prefix: "puck-anatomy-");

        CliScratchDirectories.PinSdk(directory: scratch.RootPath);
        var project = Path.Combine(path1: scratch.RootPath, path2: "Probe.csproj");

        foreach (var (name, contents) in new[] {
            ("Probe.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>"""),
            ("Tables.Screens.cs", Screens),
            ("Tables.Motion.cs", Motion),
        }) {
            await File.WriteAllTextAsync(cancellationToken: TestContext.Current.CancellationToken, contents: contents, path: Path.Combine(path1: scratch.RootPath, path2: name));
        }
        _ = await CliProcess.RunCheckedAsync(
            arguments: ["restore", "--disable-build-servers", project],
            cancellationToken: TestContext.Current.CancellationToken,
            capture: true,
            fileName: "dotnet",
            workingDirectory: scratch.RootPath
        );

        var (exitCode, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: ["anatomy", "Tables", "--project", project]));

        Assert.True(condition: (exitCode == 0), userMessage: $"anatomy exited {exitCode}:{Environment.NewLine}{error}");
        Assert.Contains(actualString: output, expectedSubstring: "2 files,");
        Assert.Contains(actualString: output, expectedSubstring: "7 pieces of state, 6 of them writable after construction");
        Assert.Contains(actualString: output, expectedSubstring: "used only while constructing, or from outside: m_seed");

        var groups = output.Split(separator: "  group ", options: StringSplitOptions.None)[1..];

        Assert.Equal(actual: groups.Length, expected: 2);
        Assert.Contains(actualString: groups[0], expectedSubstring: "state: m_screenBase, m_screenCount, m_screenLimit");
        Assert.Contains(actualString: groups[0], expectedSubstring: "0 ties to the rest");
        Assert.Contains(actualString: groups[0], expectedSubstring: "called by: Caller");
        Assert.Contains(actualString: groups[1], expectedSubstring: "state: m_motionBase, m_motionCount, m_motionLimit");
        Assert.Contains(actualString: groups[1], expectedSubstring: "1 ties to the rest");
        Assert.Contains(actualString: groups[1], expectedSubstring: "state used directly by: Cursor");
    }
}
