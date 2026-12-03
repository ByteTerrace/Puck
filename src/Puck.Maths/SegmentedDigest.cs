namespace Puck.Maths;

/// <summary>Caches ordered digests of consecutive segments and their parent segments.</summary>
/// <typeparam name="T">The digest type.</typeparam>
/// <remarks>Only <see cref="Set"/> changes a leaf digest. It invalidates its path to the root, and reads fold
/// only the invalid nodes they need. The caller excludes concurrent readers and writers.</remarks>
public sealed class SegmentedDigest<T> where T : struct, IEquatable<T> {
    /// <summary>The fanout of a segment.</summary>
    public const int SegmentSize = 32;

    /// <summary>Folds consecutive child digests, in order, into their parent's digest.</summary>
    /// <param name="children">The child digests.</param>
    /// <returns>The parent digest.</returns>
    public delegate T Fold(ReadOnlySpan<T> children);

    private sealed class Level(int count) {
        public readonly T[] Digests = new T[count];
        public readonly bool[] Known = new bool[count];
    }

    private readonly T[] m_leaves;
    private readonly Level[] m_levels;
    private readonly Fold m_fold;
    private readonly int m_leafSegmentSize;

    /// <summary>Creates a tree with a fixed number of leaf digests, initially set to their default value.</summary>
    /// <param name="leafCount">The number of digest slots.</param>
    /// <param name="fold">The ordered fold used at each level.</param>
    /// <param name="digestsPerRow">The number of consecutive digest slots each row contributes.</param>
    public SegmentedDigest(int leafCount, Fold fold, int digestsPerRow = 1) {
        ArgumentOutOfRangeException.ThrowIfNegative(leafCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(digestsPerRow);
        m_fold = fold;
        m_leafSegmentSize = checked(SegmentSize * digestsPerRow);
        m_leaves = new T[leafCount];

        var levels = new List<Level>();
        var count = leafCount.CeilingDivide(m_leafSegmentSize);
        while (count > 0) {
            levels.Add(new Level(count));
            if (count == 1) { break; }
            count = count.CeilingDivide(SegmentSize);
        }
        m_levels = [.. levels];
    }

    /// <summary>Gets the number of first-level segments.</summary>
    public int SegmentCount => m_levels.Length == 0 ? 0 : m_levels[0].Digests.Length;
    /// <summary>Gets the digest of the whole sequence.</summary>
    public T Root => m_levels.Length == 0 ? m_fold([]) : Read(m_levels.Length - 1, 0);

    /// <summary>Reads one leaf digest.</summary>
    /// <param name="index">The digest's ordinal.</param>
    public T this[int index] => m_leaves[index];

    /// <summary>Sets one leaf digest and invalidates the segments that depend on it.</summary>
    /// <param name="index">The digest's ordinal.</param>
    /// <param name="digest">The new digest.</param>
    /// <returns>Whether the leaf changed.</returns>
    public bool Set(int index, T digest) {
        if (m_leaves[index].Equals(digest)) { return false; }
        m_leaves[index] = digest;
        for (var level = 0; level < m_levels.Length; level++) {
            index /= level == 0 ? m_leafSegmentSize : SegmentSize;
            var known = m_levels[level].Known;
            // A cached parent can only depend on cached children.
            if (!known[index]) { break; }
            known[index] = false;
        }
        return true;
    }

    /// <summary>Reads one first-level segment, folding its leaves if needed.</summary>
    /// <param name="index">The segment's ordinal.</param>
    /// <returns>The segment digest.</returns>
    public T Segment(int index) => Read(0, index);

    /// <summary>Checks a cached first-level segment against its current leaves.</summary>
    /// <param name="index">The segment's ordinal.</param>
    /// <returns>Whether the segment is uncached or its digest agrees with a fresh fold.</returns>
    public bool SegmentAgrees(int index) {
        var (start, count) = SegmentRange(index, m_leaves.Length, m_leafSegmentSize);
        return !m_levels[0].Known[index] || m_levels[0].Digests[index].Equals(m_fold(m_leaves.AsSpan(start, count)));
    }

    /// <summary>Gets the leaf range of a segment with one digest per row.</summary>
    /// <param name="index">The segment's ordinal.</param>
    /// <param name="count">The total number of rows.</param>
    /// <returns>The first row and the number of rows in the segment.</returns>
    public static (int Start, int Count) Rows(int index, int count) =>
        SegmentRange(index, count, SegmentSize);

    private static (int Start, int Count) SegmentRange(int index, int count, int width) {
        var start = index * width;
        return (start, Math.Min(width, count - start));
    }

    private T Read(int depth, int index) {
        var level = m_levels[depth];
        if (level.Known[index]) { return level.Digests[index]; }
        var children = depth == 0 ? m_leaves : m_levels[depth - 1].Digests;
        var width = depth == 0 ? m_leafSegmentSize : SegmentSize;
        var (start, length) = SegmentRange(index, children.Length, width);
        if (depth != 0) {
            for (var child = start; child < start + length; child++) { _ = Read(depth - 1, child); }
        }
        var digest = m_fold(children.AsSpan(start, length));
        level.Digests[index] = digest;
        level.Known[index] = true;
        return digest;
    }
}
