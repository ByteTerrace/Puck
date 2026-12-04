using Puck.Maths;
using Xunit;

namespace Puck.State.Vectors.Tests;

public sealed class VectorRankOptimizationLawTests {
    [Fact]
    public void WarmNormsFollowSpeculativeWritesAndCheckpointRestore() {
        var arena = VectorArenaFixture.Arena(catalog: out _);
        var key = VectorArenaFixture.Key(arena: arena, value: "north");
        var row = VectorArenaFixture.Memories;
        var before = VectorArenaFixture.Unit(axis: 0);
        var during = VectorArenaFixture.Blend(first: 0, second: 1, firstWeight: 3, secondWeight: 2);
        var initial = ReadNorm();
        var snapshot = arena.CaptureSnapshot();
        var mark = arena.BeginScope();

        Write(during);
        var updated = ReadNorm();
        Assert.NotEqual(expected: initial, actual: updated);
        Assert.Equal(expected: SignedByteVectorFunctions.SumOfSquares(components: during.Components), actual: updated);
        arena.Rewind(mark: mark);
        Assert.Equal(expected: initial, actual: ReadNorm());

        Write(during);
        Assert.Equal(expected: updated, actual: ReadNorm());
        arena.RestoreSnapshot(snapshot: snapshot);
        Assert.Equal(expected: SignedByteVectorFunctions.SumOfSquares(components: before.Components), actual: ReadNorm());

        long ReadNorm() {
            Assert.True(condition: arena.TryReadVectorMemory(rowOrdinal: row, key: key, withNorm: true, components: out _, norm: out var norm));

            return norm;
        }

        void Write(StateVector vector) =>
            Assert.True(condition: arena.TryWriteVector(rowOrdinal: row, key: key, components: vector.Components, reason: out var reason), userMessage: reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HeapBoundaryPreservesExactScoresFiltersAndOrdinalTies(bool farthest) {
        var north = VectorArenaFixture.Unit(axis: 0);
        var east = VectorArenaFixture.Unit(axis: 1);
        var candidates = Enumerable.Range(start: 0, count: 40).Reverse().Select(selector: i =>
            (
                Key: CellName.Parse(candidate: $"k{i:D2}"),
                Components: (i % 2 == 0 ? north.Memory : east.Memory),
                Admitted: i != 9
            )
        ).ToArray();
        var expected = candidates.Where(predicate: c => c.Admitted)
            .Select(selector: c => new VectorTransforms.NearestMatch(
                Key: c.Key,
                Score: SignedByteVectorFunctions.CosineQ16(left: c.Components.Span, right: north.Components)
            ))
            .OrderBy(keySelector: match => farthest ? match.Score : -match.Score)
            .ThenBy(comparer: StringComparer.Ordinal, keySelector: match => match.Key.Value)
            .Take(count: 20)
            .ToArray();
        var actual = new VectorTransforms.NearestMatch[20];

        var selection = new VectorTransforms.NearestSelection(query: north.Components, results: actual, isFixedScore: true, farthest: farthest, threshold: null);

        foreach (var candidate in candidates.Where(predicate: static c => c.Admitted)) {
            selection.Consider(key: candidate.Key, vector: candidate.Components.Span);
        }

        var count = selection.Finish();

        Assert.Equal(expected: expected.Length, actual: count);
        Assert.Equal(expected: expected, actual: actual);
    }
}
