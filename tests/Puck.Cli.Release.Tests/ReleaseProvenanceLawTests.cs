using Puck.Cli.Channel;
using Xunit;

namespace Puck.Cli.Release.Tests;

/// <summary>A release made from a branch that lacks commits of the branch everybody tests says so, counting them and naming the
/// newest: a Steam Deck once installed a test release made before the controller work landed, and nobody could tell.</summary>
public sealed class ReleaseProvenanceLawTests {
    [Fact]
    public void ABranchBehindItsBaseIsCountedAndAMergedOneIsNamed() {
        using var checkout = new GitScratchCheckout();

        checkout.Write(name: "a.txt", text: "a");
        _ = checkout.Commit(message: "start");
        _ = checkout.Git("branch", "lane");
        _ = checkout.Git("checkout", "--quiet", "-b", "controls");
        checkout.Write(name: "b.txt", text: "b");
        _ = checkout.Commit(message: "the sticks move the camera");
        _ = checkout.Git("checkout", "--quiet", "main");
        _ = checkout.Git("-c", "user.name=law", "-c", "user.email=law@example.invalid", "merge", "--quiet", "--no-ff", "-m", "Merge branch 'controls' into main", "controls");
        // A commit to the documentation alone changes no release, so a release made without it is not behind.
        checkout.Write(name: "docs/guide.md", text: "how to play");
        _ = checkout.Commit(message: "say how to play");
        _ = checkout.Git("checkout", "--quiet", "lane");

        Assert.True(condition: ReleaseProvenance.TryRead(baseBranch: "main", provenance: out var behind, repository: checkout.Root, why: out var why), userMessage: why);
        Assert.Equal(expected: 2, actual: behind!.Behind);
        Assert.Contains(actualString: behind.Line, expectedSubstring: "2 commit(s) behind main");

        _ = checkout.Git("-c", "user.name=law", "-c", "user.email=law@example.invalid", "merge", "--quiet", "--no-ff", "-m", "Merge branch 'main' into lane", "main");
        Assert.True(condition: ReleaseProvenance.TryRead(baseBranch: "main", provenance: out var current, repository: checkout.Root, why: out why), userMessage: why);
        Assert.Equal(expected: 0, actual: current!.Behind);
        // What came in with the base is named, not the base itself.
        Assert.Equal(expected: ["controls"], actual: current.Merged);
        Assert.Contains(actualString: current.Line, expectedSubstring: "up to date with main; last merged controls");
        Assert.False(condition: ReleaseProvenance.TryRead(baseBranch: "nowhere", provenance: out _, repository: checkout.Root, why: out why));
    }
}
