using Xunit;

namespace Puck.State.Tests;

/// <summary>CONTRACT UNDER TEST: admission is a function of logical state and input only (<c>StateArena.PriceOf</c>
/// and <see cref="StateArena.ReservationPriceCharged"/>). An arena whose rows grew in place and its compact restored
/// twin admit the same writes; every installed replacement passes admission and is charged; and a checkpoint restore
/// judges everything only the live arena can before it writes, so a refusal leaves the arena untouched.</summary>
public sealed class ArenaGrowthAdmissionLawTests {
    private static readonly StateRow GrowingRow = new(Name: CellName.Parse(candidate: "first"), Kind: CellKind.Int, Domain: StateDomain.Keys.Instance);

    // A growable row declared before a fixed one: built compact, its first growth moves it past the fixed row, after
    // which it ends the cell section and grows in place.
    private static (StateArena Arena, int Row) Build() {
        var cells = new StateCell[8];

        for (var index = 0; (index < cells.Length); index++) {
            cells[index] = new StateCell(Key: CellName.Parse(candidate: $"f{index}"), Value: CellValue.Int(value: index));
        }
        var section = new StateSection(Rows: [GrowingRow, new StateRow(Name: CellName.Parse(candidate: "fixed"), Kind: CellKind.Int, Capacity: cells.Length, Cells: cells)]);
        var catalog = StateCatalog.Compile(section: section);

        Assert.True(condition: catalog.TryResolve(handle: out var first, lane: StateLane.Document, name: "first"));
        return (new StateArena(catalog: catalog, section: section, time: ArenaTime.Origin), first.Ordinal);
    }
    private static bool Mint(StateArena arena, int row, int index) =>
        arena.TryWriteOrMint(rowOrdinal: row, key: arena.Keys.Intern(name: CellName.Parse(candidate: $"k{index}")), value: CellValue.Int(value: (index + 1)), evicted: out _, reason: out _);
    private static (int Start, int Capacity)[] Placements(StateArena arena) =>
        [.. Enumerable.Range(start: 0, count: arena.Layout.RowCount).Select(selector: row => (arena.Layout[row].CellStart, arena.Layout[row].CellCapacity))];

    // Mints keys from `from` up to `count`, admitting growth against a budget of committed prices as a host does, and
    // returns which mints landed and the price of every reservation proposed.
    private static (bool[] Landed, long[] Proposed) Grow(StateArena arena, int row, int from, int count, long budget) {
        var start = arena.ReservationPriceCharged;
        var proposed = new List<long>();
        var landed = new bool[count - from];

        arena.GrowthAdmission = reservation => {
            proposed.Add(item: reservation.Price);
            return (((arena.ReservationPriceCharged - start) + reservation.Price) > budget) ? "the tick has no growth left" : null;
        };
        for (var index = from; (index < count); index++) { landed[index - from] = Mint(arena: arena, row: row, index: index); }
        arena.GrowthAdmission = null;
        return (landed, [.. proposed]);
    }

    [Fact]
    public void AnArenaGrownInPlaceAndItsCompactRestoredTwinAdmitTheSameWrites() {
        var (live, row) = Build();

        Assert.True(condition: Mint(arena: live, row: row, index: 0));
        Assert.Equal(expected: live.Layout.CellSlotCount, actual: (live.Layout[row].CellStart + live.Layout[row].CellCapacity));
        var (twin, _) = Build();

        twin.RestoreSnapshot(snapshot: live.CaptureSnapshot());
        Assert.Equal(expected: live.ComputeHash(), actual: twin.ComputeHash());
        Assert.NotEqual(expected: twin.Layout.CellSlotCount, actual: (twin.Layout[row].CellStart + twin.Layout[row].CellCapacity));

        // Unbudgeted, the two arenas propose the same prices while their storage does different work: the live row grows
        // in place and the twin's first growth moves its row past the fixed one.
        var (liveWork, twinWork) = (live.ReservationWorkCharged, twin.ReservationWorkCharged);
        var (livePrices, twinPrices) = (live.ReservationPriceCharged, twin.ReservationPriceCharged);
        var (_, liveProposed) = Grow(arena: live, row: row, from: 1, count: 40, budget: long.MaxValue);
        var (_, twinProposed) = Grow(arena: twin, row: row, from: 1, count: 40, budget: long.MaxValue);

        Assert.Equal(expected: liveProposed, actual: twinProposed);
        Assert.Equal(expected: (live.ReservationPriceCharged - livePrices), actual: (twin.ReservationPriceCharged - twinPrices));
        Assert.NotEqual(expected: (live.ReservationWorkCharged - liveWork), actual: (twin.ReservationWorkCharged - twinWork));
        Assert.Equal(expected: live.ComputeHash(), actual: twin.ComputeHash());

        // Budgeted between two growths, both refuse the same mint and land the same state.
        var (budgetedLive, _) = Build();

        Assert.True(condition: Mint(arena: budgetedLive, row: row, index: 0));
        var (budgetedTwin, _) = Build();

        budgetedTwin.RestoreSnapshot(snapshot: budgetedLive.CaptureSnapshot());
        var budget = (liveProposed[0] + liveProposed[1] + liveProposed[2]);
        var (liveLanded, _) = Grow(arena: budgetedLive, row: row, from: 1, count: 40, budget: budget);
        var (twinLanded, _) = Grow(arena: budgetedTwin, row: row, from: 1, count: 40, budget: budget);

        Assert.Contains(expected: false, collection: liveLanded);
        Assert.Equal(expected: liveLanded, actual: twinLanded);
        Assert.Equal(expected: budgetedLive.ComputeHash(), actual: budgetedTwin.ComputeHash());
    }

    [Fact]
    public void AnEqualCapacityCompactionIsChargedThroughAdmission() {
        var (arena, row) = Build();

        for (var index = 0; (index < 3); index++) { Assert.True(condition: Mint(arena: arena, row: row, index: index)); }
        var snapshot = arena.CaptureSnapshot();
        var hash = arena.ComputeHash();
        var placements = Placements(arena: arena);
        var charged = arena.ReservationPriceCharged;

        // A refused compaction changes nothing.
        arena.GrowthAdmission = _ => "refused";
        _ = Assert.Throws<InvalidOperationException>(testCode: () => arena.RestoreSnapshot(snapshot: snapshot));
        Assert.Equal(expected: hash, actual: arena.ComputeHash());
        Assert.Equal(expected: placements, actual: Placements(arena: arena));
        Assert.Equal(expected: charged, actual: arena.ReservationPriceCharged);

        // An admitted one is proposed once, as a replacement at the same capacities, and charged its price.
        var proposed = new List<ArenaReservation>();

        arena.GrowthAdmission = reservation => {
            proposed.Add(item: reservation);
            return null;
        };
        arena.RestoreSnapshot(snapshot: snapshot);
        var compaction = Assert.Single(collection: proposed);

        Assert.Equal(expected: placements[row].Capacity, actual: compaction.CellCapacity(rowOrdinal: row));
        Assert.Equal(expected: (charged + compaction.Price), actual: arena.ReservationPriceCharged);
        Assert.Equal(expected: placements.Sum(selector: placement => placement.Capacity), actual: arena.Layout.CellSlotCount);
        Assert.Equal(expected: hash, actual: arena.ComputeHash());

        // Restoring again onto the now compact arena proposes and charges the same price: placement never prices it.
        arena.RestoreSnapshot(snapshot: snapshot);
        Assert.Equal(expected: 2, actual: proposed.Count);
        Assert.Equal(expected: compaction.Price, actual: proposed[1].Price);
        Assert.Equal(expected: (charged + (2L * compaction.Price)), actual: arena.ReservationPriceCharged);
    }

    // A3's witness: a source arena whose large key ledger fits beside no visibility, and a live arena of the same
    // declarations whose per-cell visibility payloads fit beside its own small ledger. The source's snapshot fits on
    // its own, but its ledger beside the live arena's current payloads passes the byte ceiling.
    private static (StateArena Source, StateArena Live) VisibilityWitness() {
        var declared = new StateRow(Name: CellName.Parse(candidate: "held"), Kind: CellKind.Int, Domain: StateDomain.Keys.Instance, CellVisibility: true);
        var section = new StateSection(Rows: [declared]);
        var catalog = StateCatalog.Compile(section: section);
        var source = new StateArena(catalog: catalog, section: section, time: ArenaTime.Origin);
        var live = new StateArena(catalog: catalog, section: section, time: ArenaTime.Origin);
        var reader = new string(c: 'r', count: StateCapacity.MaxVisibilityReaderLength);
        var visibility = new StateVisibility(Readers: [.. Enumerable.Repeat(element: reader, count: StateCapacity.MaxVisibilityReaders)]);
        var cells = new StateCell[2_800];

        for (var index = 0; (index < cells.Length); index++) {
            cells[index] = new StateCell(Key: CellName.Parse(candidate: $"c{index}"), Value: CellValue.Int(value: index), Visibility: visibility);
        }
        Assert.True(condition: live.TryLoad(rows: [declared with { Cells = cells }], time: ArenaTime.Origin, reason: out var reason), userMessage: reason);
        Assert.True(condition: source.TryLoad(rows: [declared with { Cells = [.. cells.Select(selector: cell => (cell with { Visibility = null }))] }], time: ArenaTime.Origin, reason: out reason), userMessage: reason);
        // The live arena differs from the source only by its visibility payloads until the source's ledger grows.
        var payloads = (live.Bytes - source.Bytes);
        var padding = new string(c: 'o', count: 190);

        for (var index = 0; (index < 40_000); index++) { _ = source.Keys.Intern(name: CellName.Parse(candidate: $"o{index}{padding}")); }
        Assert.True(condition: ((source.Bytes + payloads) > ArenaCapacity.MaxBytes));
        return (source, live);
    }

    [Fact]
    public void ASnapshotIsJudgedBesideItsOwnPayloadsAndARefusalLeavesTheArenaUntouched() {
        var (source, live) = VisibilityWitness();
        var snapshot = source.CaptureSnapshot();
        var hash = live.ComputeHash();
        var placements = Placements(arena: live);
        var (layout, keys, bytes, work) = (live.Layout, live.Keys.Count, live.Bytes, live.ReservationWorkCharged);

        // A refusal only the live arena makes (its host's admission) leaves its hash (every row's cells and the key
        // ledger), its layout and its payloads as they were: no storage was replaced before it.
        live.GrowthAdmission = _ => "refused";
        _ = Assert.Throws<InvalidOperationException>(testCode: () => live.RestoreSnapshot(snapshot: snapshot));
        Assert.Equal(expected: hash, actual: live.ComputeHash());
        Assert.Same(expected: layout, actual: live.Layout);
        Assert.Equal(expected: placements, actual: Placements(arena: live));
        Assert.Equal(expected: (keys, bytes, work), actual: (live.Keys.Count, live.Bytes, live.ReservationWorkCharged));

        // Admitted, the ledger is judged beside the payload the snapshot leaves, not the one it replaces, so it restores.
        live.GrowthAdmission = null;
        live.RestoreSnapshot(snapshot: snapshot);
        Assert.Equal(expected: source.ComputeHash(), actual: live.ComputeHash());
        Assert.True(condition: (live.Bytes <= ArenaCapacity.MaxBytes));
    }
}
