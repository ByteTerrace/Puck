using System.Xml.Linq;
using Puck.Cli.Analysis;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Source.Tests;

// Reduced xUnit TRX shape from a Puck suite. Synthetic outcomes exercise inconsistent and incomplete hosts.
public sealed class MutationRunLawTests {
    [Fact]
    public async Task ExplicitRepositoryWritesReachOnlyTheCopyIncludingFromALinkedWorktree() {
        using var checkout = new GitScratchCheckout();
        using var copy = new TemporaryDirectory();
        var token = TestContext.Current.CancellationToken;

        checkout.Write(name: "tracked", text: "original");
        var head = checkout.Commit(message: "base");
        var linked = checkout.AddWorktree(name: "second tree", revision: head, detached: true);
        var path = Path.Combine(path1: linked, path2: "tracked");
        File.WriteAllText(path: path, contents: "staged");
        Assert.Equal(0, CliGit.Run(linked, "add", "tracked").ExitCode);
        File.WriteAllText(path: path, contents: "unstaged");
        File.WriteAllText(path: Path.Combine(path1: linked, path2: "new"), contents: "untracked");
        var before = checkout.Read(name: ".git/config");

        await MutationCheckout.CreateAsync(root: linked, scratch: copy.RootPath, cancellationToken: token);
        Assert.Equal(head, await CliGit.CommitAsync(repository: copy.RootPath));
        Assert.Equal("staged", CliGit.Run(copy.RootPath, "show", ":tracked").Stdout);
        Assert.Equal("unstaged", File.ReadAllText(path: copy.PathOf(name: "tracked")));
        Assert.Equal("untracked", File.ReadAllText(path: copy.PathOf(name: "new")));
        Assert.Empty(CliGit.Run(copy.RootPath, "remote").Stdout);
        var common = await CliGit.CommonDirectoryAsync(repository: copy.RootPath, cancellationToken: token);
        Assert.NotNull(common);
        Assert.True(CliPaths.Same(left: copy.PathOf(name: ".git"), right: common));
        Assert.Equal(0, CliGit.Run(copy.RootPath, "config", "--local", "core.hooksPath", "changed").ExitCode);
        File.WriteAllText(path: copy.PathOf(name: "tracked"), contents: "changed");
        Assert.Equal(before, checkout.Read(name: ".git/config"));
        Assert.Equal("unstaged", File.ReadAllText(path: path));

        // A failed clone must not adopt a repository that already occupies the destination.
        Assert.Equal(0, CliGit.Run(copy.RootPath, "remote", "add", "origin", "occupied").ExitCode);
        var occupied = File.ReadAllText(path: copy.PathOf(name: ".git/config"));

        await Assert.ThrowsAsync<IOException>(() => MutationCheckout.CreateAsync(root: linked, scratch: copy.RootPath, cancellationToken: token));
        Assert.Equal(occupied, File.ReadAllText(path: copy.PathOf(name: ".git/config")));
        Assert.Equal("changed", File.ReadAllText(path: copy.PathOf(name: "tracked")));
    }

    // The extra case is one the control skipped, as a law whose environment check the edit changed.
    private static MutationRun Run(int exit = 0, string outcome = "Passed", int failed = 0, string name = "a", string extra = "NotExecuted") =>
        MutationRun.Read(exit: exit, milliseconds: 10, report: XDocument.Parse(text: $$"""
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <Results>
                <UnitTestResult testName="b" outcome="Passed" />
                <UnitTestResult testName="{{name}}" outcome="{{outcome}}" />
                <UnitTestResult testName="explicit" outcome="NotRunnable" />
                <UnitTestResult testName="extra" outcome="{{extra}}" />
              </Results>
              <ResultSummary><Counters total="4" executed="{{((extra == "NotExecuted") ? 2 : 3)}}" failed="{{failed}}" /></ResultSummary>
            </TestRun>
            """));

    [Fact]
    public void AFailedHostMustNameItsFailuresAndRunTheSameCasesAsTheControl() {
        var control = Run();
        var mutant = Run(exit: CliTestRun.TestsFailed, outcome: "Failed", failed: 1);

        mutant.RequireSameTests(control: control);
        Assert.Equal(expected: ["a"], actual: mutant.Failed);
        Assert.Throws<InvalidDataException>(testCode: () => Run(name: "c").RequireSameTests(control: control));
        Assert.Throws<InvalidDataException>(testCode: () => Run(exit: CliTestRun.TestsFailed));
        Assert.Throws<InvalidDataException>(testCode: () => Run(outcome: "Failed", failed: 1));
        Assert.Throws<InvalidDataException>(testCode: () => Run(exit: CliTestRun.TestsFailed, outcome: "Failed"));
        Assert.Throws<InvalidDataException>(testCode: () => Run(outcome: "NotExecuted"));
    }
    [Fact]
    public void AFailedCaseTheControlPassedDetectsTheEditAndOnlyTheControlsCasesProveSurvival() {
        var control = Run();

        Assert.Equal(expected: ["a"], actual: Run(exit: CliTestRun.TestsFailed, extra: "Passed", failed: 1, outcome: "Failed").Detections(control: control));
        Assert.Empty(collection: Run().Detections(control: control));
        Assert.Throws<InvalidDataException>(testCode: () => Run(extra: "Passed").Detections(control: control));
        Assert.Throws<InvalidDataException>(testCode: () => Run(exit: CliTestRun.TestsFailed, extra: "Failed", failed: 1).Detections(control: control));
    }
}
