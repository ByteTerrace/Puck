using System.Collections;

namespace Puck.World;

// A persistent 64-way page table over placement rows so holding-only updates clone only touched pages rather than
// copying the entire row array on every swap.
internal sealed class PagedPlacementList : IReadOnlyList<WorldPlacement> {
    private const int PageShift = 6;
    private const int PageSize = (1 << PageShift);
    private const int PageMask = (PageSize - 1);

    private readonly WorldPlacement[][] m_pages;

    private PagedPlacementList(WorldPlacement[][] pages, int count) {
        m_pages = pages;
        Count = count;
    }

    public int Count { get; }

    public WorldPlacement this[int index] {
        get {
            if (((uint)index) >= ((uint)Count)) {
                throw new ArgumentOutOfRangeException(paramName: nameof(index));
            }
            return m_pages[(index >> PageShift)][(index & PageMask)];
        }
    }

    public static PagedPlacementList From(IReadOnlyList<WorldPlacement> source) {
        if (source is PagedPlacementList existing) {
            return existing;
        }

        var count = source.Count;

        if (count == 0) {
            return new PagedPlacementList(pages: [], count: 0);
        }

        var pageCount = ((count + PageMask) >> PageShift);
        var pages = new WorldPlacement[pageCount][];

        for (var page = 0; (page < pageCount); page++) {
            var start = (page << PageShift);
            var length = Math.Min(val1: PageSize, val2: (count - start));
            var items = new WorldPlacement[length];

            for (var slot = 0; (slot < length); slot++) {
                items[slot] = source[(start + slot)];
            }
            pages[page] = items;
        }

        return new PagedPlacementList(pages: pages, count: count);
    }

    public PagedPlacementList WithHoldings(ReadOnlySpan<(int Row, WorldResponseHolding Holding)> holdings, out Dictionary<WorldPlacement, WorldPlacement> replaced) {
        var pages = ((WorldPlacement[][])m_pages.Clone());

        replaced = new Dictionary<WorldPlacement, WorldPlacement>(capacity: holdings.Length, comparer: ReferenceEqualityComparer.Instance);
        foreach (var (row, holding) in holdings) {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value: ((uint)row), other: ((uint)Count), paramName: nameof(holdings));

            var pageIndex = (row >> PageShift);
            var slot = (row & PageMask);

            if (ReferenceEquals(objA: pages[pageIndex], objB: m_pages[pageIndex])) {
                pages[pageIndex] = ((WorldPlacement[])m_pages[pageIndex].Clone());
            }

            var prior = m_pages[pageIndex][slot];
            var next = (prior with { Holding = holding });

            pages[pageIndex][slot] = next;
            replaced[prior] = next;
            WorldPlacementStamp.CarryAcrossHolding(before: prior, after: next);
        }

        return new PagedPlacementList(pages: pages, count: Count);
    }

    public IEnumerator<WorldPlacement> GetEnumerator() {
        for (var page = 0; (page < m_pages.Length); page++) {
            var items = m_pages[page];

            for (var slot = 0; (slot < items.Length); slot++) {
                yield return items[slot];
            }
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
