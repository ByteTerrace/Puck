using System.Collections;

namespace Puck.World;

// A persistent 64-way page table over placement rows so holding-only updates clone only touched pages rather than
// copying the entire row array on every swap.
internal sealed class PagedPlacementList : IReadOnlyList<WorldPlacement> {
    private const int PageShift = 6;
    private const int PageSize = (1 << PageShift);
    private const int PageMask = (PageSize - 1);

    // The first immutable list backs every untouched page, even after many swaps.
    // No revision points back through a chain of earlier page tables.
    private readonly IReadOnlyList<WorldPlacement> m_source;
    private readonly WorldPlacement[]?[] m_pages;

    private PagedPlacementList(IReadOnlyList<WorldPlacement> source, WorldPlacement[]?[] pages) {
        m_source = source;
        m_pages = pages;
        Count = source.Count;
    }

    public int Count { get; }

    public WorldPlacement this[int index] {
        get {
            if (((uint)index) >= ((uint)Count)) {
                throw new ArgumentOutOfRangeException(paramName: nameof(index));
            }
            return (m_pages[index >> PageShift] is { } page) ? page[index & PageMask] : m_source[index];
        }
    }

    public static PagedPlacementList From(IReadOnlyList<WorldPlacement> source) {
        if (source is PagedPlacementList existing) {
            return existing;
        }

        return new PagedPlacementList(source: source, pages: new WorldPlacement[((source.Count + PageMask) >> PageShift)][]);
    }

    public PagedPlacementList WithHoldings(ReadOnlySpan<(int Row, WorldResponseHolding Holding)> holdings, out Dictionary<WorldPlacement, WorldPlacement> replaced) {
        var pages = ((WorldPlacement[]?[])m_pages.Clone());

        replaced = new Dictionary<WorldPlacement, WorldPlacement>(capacity: holdings.Length, comparer: ReferenceEqualityComparer.Instance);
        foreach (var (row, holding) in holdings) {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: ((uint)row), other: ((uint)Count), paramName: nameof(holdings));

            var pageIndex = (row >> PageShift);
            var slot = (row & PageMask);

            var page = pages[pageIndex];
            if (page is null) {
                var start = (pageIndex << PageShift);
                page = new WorldPlacement[Math.Min(val1: PageSize, val2: (Count - start))];
                for (var index = 0; (index < page.Length); index++) {
                    page[index] = m_source[start + index];
                }
                pages[pageIndex] = page;
            } else if (ReferenceEquals(objA: page, objB: m_pages[pageIndex])) {
                pages[pageIndex] = page = (WorldPlacement[])page.Clone();
            }

            var prior = this[row];
            var next = (prior with { Holding = holding });

            page[slot] = next;
            replaced[prior] = next;
            WorldPlacementStamp.CarryAcrossHolding(before: prior, after: next);
        }

        return new PagedPlacementList(source: m_source, pages: pages);
    }

    public IEnumerator<WorldPlacement> GetEnumerator() {
        for (var index = 0; (index < Count); index++) { yield return this[index]; }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
