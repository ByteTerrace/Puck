using Puck.Abstractions.Counting;

namespace Puck.Abstractions.Tests;

/// <summary>
/// Laws for <see cref="IdleFold"/>: a node's family is the leading letters of its name, the closing line groups entries
/// by reason and then by family in the order first seen, and a rewind drops what a node folded as it was written.
/// </summary>
public sealed class IdleFoldLawTests {
    [Theory]
    [InlineData("session$65$70$64", "session")]
    [InlineData("source$machine$1f", "source")]
    [InlineData("view:main", "view")]
    [InlineData("world", "world")]
    [InlineData("$7", "node")]
    public void AFamilyIsTheLeadingLettersOfTheName(string name, string family) =>
        Assert.Equal(expected: family, actual: IdleFold.FamilyOf(name: name));

    [Fact]
    public void NothingFoldedWritesNoLine() =>
        Assert.Null(@object: new IdleFold().Describe());

    [Fact]
    public void TheLineGroupsByReasonThenFamilyInFirstSeenOrder() {
        var fold = new IdleFold();

        fold.Add(name: "source$machine$1", reason: "stale");
        fold.Add(name: "session$1", reason: "unavailable");
        fold.Add(name: "source$machine$2", reason: "stale");
        fold.Add(name: "session$2", reason: "stale");
        fold.Add(name: "session$3", reason: "unavailable");

        Assert.Equal(
            expected: "idle: stale 2 sources, 1 session; unavailable 2 sessions (… use 'all' to list)",
            actual: fold.Describe()
        );
    }

    [Fact]
    public void ARewindDropsTheEntriesFoldedSinceTheMark() {
        var fold = new IdleFold();

        fold.Add(name: "world", reason: "zero");

        var mark = fold.Mark();

        fold.Add(name: "world", reason: "skipped");
        fold.Add(name: "world", reason: "skipped");
        fold.Rewind(mark: mark);

        Assert.Equal(expected: 1, actual: fold.Count);
        Assert.Equal(expected: "idle: zero 1 world (… use 'all' to list)", actual: fold.Describe());
    }
}
