using Xunit;

namespace Puck.State.Tests;

/// <summary>CONTRACT UNDER TEST: admission is a function of logical state and input only (<c>StateArena.PriceOf</c>
/// and <see cref="StateArena.PriceCharged"/>). An arena whose rows grew in place and its compact restored twin admit
/// the same writes; a reservation's price is never below the work landing it performs, however many steps it has, and
/// a restore's lands on the administrative account; the retained journal ceiling holds at a reservation's peak, not
/// only its end; every installed replacement passes admission and is charged; and a checkpoint restore judges
/// everything only the live arena can before it writes, so a refusal leaves the arena untouched.</summary>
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
        var start = arena.PriceCharged(account: ArenaAccount.Play);
        var proposed = new List<long>();
        var landed = new bool[count - from];

        arena.GrowthAdmission = reservation => {
            proposed.Add(item: reservation.Price);
            return (((arena.PriceCharged(account: ArenaAccount.Play) - start) + reservation.Price) > budget) ? "the tick has no growth left" : null;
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
        var (livePrices, twinPrices) = (live.PriceCharged(account: ArenaAccount.Play), twin.PriceCharged(account: ArenaAccount.Play));
        var (_, liveProposed) = Grow(arena: live, row: row, from: 1, count: 40, budget: long.MaxValue);
        var (_, twinProposed) = Grow(arena: twin, row: row, from: 1, count: 40, budget: long.MaxValue);
        var (livePrice, twinPrice) = ((live.PriceCharged(account: ArenaAccount.Play) - livePrices), (twin.PriceCharged(account: ArenaAccount.Play) - twinPrices));

        Assert.Equal(expected: liveProposed, actual: twinProposed);
        Assert.Equal(expected: livePrice, actual: twinPrice);
        Assert.NotEqual(expected: (live.ReservationWorkCharged - liveWork), actual: (twin.ReservationWorkCharged - twinWork));
        // Each placement's price is the worst case of the work it can perform, so both stay at or under it.
        Assert.True(condition: ((live.ReservationWorkCharged - liveWork) <= livePrice));
        Assert.True(condition: ((twin.ReservationWorkCharged - twinWork) <= twinPrice));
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

    // What one change charges each account and the work it performs, beside what the arena charged before it.
    private static (long Play, long Administrative, long Work) Charged(StateArena arena, Action change) {
        var (play, administrative, work) = (arena.PriceCharged(account: ArenaAccount.Play), arena.PriceCharged(account: ArenaAccount.Administrative), arena.ReservationWorkCharged);

        change();
        return ((arena.PriceCharged(account: ArenaAccount.Play) - play), (arena.PriceCharged(account: ArenaAccount.Administrative) - administrative), (arena.ReservationWorkCharged - work));
    }

    [Fact]
    public void AMultiStepReservationIsPricedAtLeastItsWorkWhenItsRowsShareAnUndoGroup() {
        // Two growable rows and a fixed one after them, both growable rows retained by one deep undo group, so the
        // group's resize dominates each step's work and grows with the step before it.
        var fixedCells = Enumerable.Range(start: 0, count: 4).Select(selector: index => new StateCell(Key: CellName.Parse(candidate: $"f{index}"), Value: CellValue.Int(value: index))).ToArray();
        var section = new StateSection(Rows: [
            GrowingRow,
            new StateRow(Name: CellName.Parse(candidate: "second"), Kind: CellKind.Int, Domain: StateDomain.Keys.Instance),
            new StateRow(Name: CellName.Parse(candidate: "fixed"), Kind: CellKind.Int, Capacity: fixedCells.Length, Cells: fixedCells),
        ]);
        var catalog = StateCatalog.Compile(section: section);
        var arena = new StateArena(catalog: catalog, section: section, time: ArenaTime.Origin);
        int[] rows = [0, 1];

        arena.ConfigureUndo(plans: [new ArenaUndoPlan(Name: "turn", Rows: rows, Depth: 64)]);
        var empty = arena.CaptureScope(rows: rows.ToHashSet());

        foreach (var row in rows) {
            for (var index = 0; (index < 16); index++) { Assert.True(condition: Mint(arena: arena, row: row, index: index)); }
        }
        var full = arena.CaptureScope(rows: rows.ToHashSet());

        // Each restore is one reservation of two steps over the group, shrinking both rows and then growing both back,
        // charged to the administrative account alone and never below its work.
        var shrink = Charged(arena: arena, change: () => arena.RestoreScope(image: empty));
        var grow = Charged(arena: arena, change: () => arena.RestoreScope(image: full));

        Assert.All(collection: [shrink, grow], action: charged => {
            Assert.Equal(expected: 0L, actual: charged.Play);
            Assert.True(condition: ((charged.Work > 0L) && (charged.Work <= charged.Administrative)), userMessage: $"work {charged.Work} price {charged.Administrative}");
        });
        Assert.Equal(expected: full.Capacities, actual: rows.Select(selector: row => arena.Layout[row].CellCapacity).ToArray());
    }

    [Fact]
    public void AShrinkAndAGrowthInOneReservationAreJudgedAtTheirPeakRetainedJournal() {
        // Two rows declared alike, so either at a capacity retains the same share of their undo group.
        const int Members = 32;
        var section = new StateSection(Rows: [GrowingRow, (GrowingRow with { Name = CellName.Parse(candidate: "second") })]);
        var catalog = StateCatalog.Compile(section: section);
        var arena = new StateArena(catalog: catalog, section: section, time: ArenaTime.Origin);
        int[] rows = [0, 1];
        var empty = arena.CaptureScope(rows: rows.ToHashSet());

        for (var index = 0; (index < Members); index++) { Assert.True(condition: Mint(arena: arena, row: 0, index: index)); }
        var image = arena.CaptureScope(rows: rows.ToHashSet());
        // The deepest group whose worst case fits the retained journal ceiling with one row full: both full cannot fit.
        bool Fits(int depth) {
            try {
                arena.ConfigureUndo(plans: [new ArenaUndoPlan(Name: "turn", Rows: rows, Depth: depth)]);
                return true;
            } catch (ArgumentException) {
                return false;
            }
        }
        var (low, high) = (1, (1 << 20));

        Assert.False(condition: Fits(depth: high));
        while ((high - low) > 1) {
            var middle = (low + ((high - low) / 2));

            if (Fits(depth: middle)) { low = middle; } else { high = middle; }
        }
        Assert.True(condition: Fits(depth: low));

        // The first row empties and the second fills: the group holds the same share it held.
        arena.RestoreScope(image: empty);
        for (var index = 0; (index < Members); index++) { Assert.True(condition: Mint(arena: arena, row: 1, index: index)); }
        var (hash, placements) = (arena.ComputeHash(), Placements(arena: arena));

        // Restoring the image grows the first row, then shrinks the second: it ends at a share that fits, but holds both
        // rows full between its steps, so it is refused and changes nothing.
        var refusal = Assert.Throws<InvalidOperationException>(testCode: () => arena.RestoreScope(image: image));

        Assert.Contains(expectedSubstring: "retained journal ceiling", actualString: refusal.Message);
        Assert.Equal(expected: hash, actual: arena.ComputeHash());
        Assert.Equal(expected: placements, actual: Placements(arena: arena));
    }

    [Fact]
    public void AnEqualCapacityCompactionIsChargedThroughAdmission() {
        var (arena, row) = Build();

        for (var index = 0; (index < 3); index++) { Assert.True(condition: Mint(arena: arena, row: row, index: index)); }
        var snapshot = arena.CaptureSnapshot();
        var hash = arena.ComputeHash();
        var placements = Placements(arena: arena);
        long Charged() => arena.PriceCharged(account: ArenaAccount.Administrative);
        var charged = Charged();
        var play = arena.PriceCharged(account: ArenaAccount.Play);

        // A refused compaction changes nothing.
        arena.GrowthAdmission = _ => "refused";
        _ = Assert.Throws<InvalidOperationException>(testCode: () => arena.RestoreSnapshot(snapshot: snapshot));
        Assert.Equal(expected: hash, actual: arena.ComputeHash());
        Assert.Equal(expected: placements, actual: Placements(arena: arena));
        Assert.Equal(expected: charged, actual: Charged());

        // An admitted one is proposed once, as a replacement at the same capacities, and charged its price to the
        // administrative account, never play's.
        var proposed = new List<ArenaReservation>();

        arena.GrowthAdmission = reservation => {
            proposed.Add(item: reservation);
            return null;
        };
        arena.RestoreSnapshot(snapshot: snapshot);
        var compaction = Assert.Single(collection: proposed);

        Assert.Equal(expected: placements[row].Capacity, actual: compaction.CellCapacity(rowOrdinal: row));
        Assert.Equal(expected: ArenaAccount.Administrative, actual: compaction.Account);
        Assert.Equal(expected: (charged + compaction.Price), actual: Charged());
        Assert.Equal(expected: play, actual: arena.PriceCharged(account: ArenaAccount.Play));
        Assert.Equal(expected: placements.Sum(selector: placement => placement.Capacity), actual: arena.Layout.CellSlotCount);
        Assert.Equal(expected: hash, actual: arena.ComputeHash());

        // Restoring again onto the now compact arena proposes and charges the same price: placement never prices it.
        arena.RestoreSnapshot(snapshot: snapshot);
        Assert.Equal(expected: 2, actual: proposed.Count);
        Assert.Equal(expected: compaction.Price, actual: proposed[1].Price);
        Assert.Equal(expected: (charged + (2L * compaction.Price)), actual: Charged());
    }

    [Fact]
    public void AnAdministeredChangeIsChargedToTheAdministrativeAccount() {
        var (arena, row) = Build();

        using (arena.Administer()) {
            var administered = Charged(arena: arena, change: () => Assert.True(condition: Mint(arena: arena, row: row, index: 0)));

            Assert.Equal(expected: 0L, actual: administered.Play);
            Assert.True(condition: ((administered.Work > 0L) && (administered.Work <= administered.Administrative)));
        }
        var played = Charged(arena: arena, change: () => {
            for (var index = 1; (index < 8); index++) { Assert.True(condition: Mint(arena: arena, row: row, index: index)); }
        });

        Assert.Equal(expected: 0L, actual: played.Administrative);
        Assert.True(condition: (played.Play > 0L));
    }

    // A retained turn that mints into an empty growable row, so rewinding it gives the row's room back.
    private static (StateArena Arena, int Row, int Capacity) GrowingTurn() {
        var (arena, row) = Build();
        var capacity = arena.Layout[row].CellCapacity;

        arena.ConfigureUndo(plans: [new ArenaUndoPlan(Name: "turn", Rows: [row], Depth: 4)]);
        arena.BeginUndoTurn(group: "turn");
        arena.BeginUndoPass(group: "turn");
        var mark = arena.BeginScope();

        for (var index = 0; (index < 4); index++) { Assert.True(condition: Mint(arena: arena, row: row, index: index)); }
        arena.Commit(mark: mark);
        arena.EndUndoPass(group: "turn");
        arena.CommitUndoTurn(group: "turn");
        Assert.NotEqual(expected: capacity, actual: arena.Layout[row].CellCapacity);
        return (arena, row, capacity);
    }

    [Fact]
    public void ARewoundTurnGivesItsRoomBackThroughTheCommitDoor() {
        var (arena, row, capacity) = GrowingTurn();
        var hash = arena.ComputeHash();

        // Its change of room is admitted before anything is rewound, so a refusal leaves the turn and the arena as they were.
        arena.GrowthAdmission = reservation => ((reservation.Account == ArenaAccount.Administrative) ? "refused" : null);
        Assert.False(condition: arena.TryRewindGroup(group: "turn", reason: out var reason));
        Assert.Equal(expected: "refused", actual: reason);
        Assert.Equal(expected: hash, actual: arena.ComputeHash());
        arena.GrowthAdmission = null;

        var rewound = Charged(arena: arena, change: () => Assert.True(condition: arena.TryRewindGroup(group: "turn", reason: out _)));

        Assert.Equal(expected: capacity, actual: arena.Layout[row].CellCapacity);
        Assert.Equal(expected: 0L, actual: rewound.Play);
        Assert.True(condition: ((rewound.Work > 0L) && (rewound.Work <= rewound.Administrative)), userMessage: $"work {rewound.Work} price {rewound.Administrative}");
    }

    [Fact]
    public void AnImportedTurnCannotGrowARowOrLeaveAMemberPastItsRoom() {
        var (arena, row, _) = GrowingTurn();
        var snapshot = arena.ExportUndoSnapshot();
        ArenaUndoSnapshot Forge(Func<IReadOnlyList<ArenaUndoEntrySnapshot>, IEnumerable<ArenaUndoEntrySnapshot>> entries) => new(Groups: [.. snapshot.Groups.Select(selector: group =>
            (group with { Segments = [.. group.Segments.Select(selector: segment => (segment with { Entries = [.. entries(segment.Entries)] }))] }))]);

        Assert.True(condition: arena.ValidateUndoSnapshot(snapshot: snapshot, reason: out var reason), userMessage: reason);
        Assert.Contains(collection: snapshot.Groups.SelectMany(selector: group => group.Segments).SelectMany(selector: segment => segment.Entries), filter: entry => (entry.Column == ArenaColumn.CellCapacity));

        // Rewinding a turn only gives room back: a retained capacity above what the row holds would grow it.
        var grown = Forge(entries: entries => entries.Select(selector: entry => ((entry.Column == ArenaColumn.CellCapacity) ? (entry with { Number = (arena.Layout[row].CellCapacity + 1L) }) : entry)));

        Assert.False(condition: arena.ValidateUndoSnapshot(snapshot: grown, reason: out reason));
        Assert.Contains(expectedSubstring: "more room", actualString: reason);

        // A turn that keeps only its room's rewind would shrink the row under members whose count still agrees.
        var bare = Forge(entries: entries => entries.Where(predicate: entry => (entry.Column == ArenaColumn.CellCapacity)));

        Assert.False(condition: arena.ValidateUndoSnapshot(snapshot: bare, reason: out reason));
        Assert.Contains(expectedSubstring: "past its room", actualString: reason);
    }

    [Fact]
    public void AScopeRestoreAndALoadAreJudgedByTheTotalsTheyLeave() {
        var declared = new StateRow(Name: CellName.Parse(candidate: "held"), Kind: CellKind.Int, Domain: StateDomain.Keys.Instance, CellVisibility: true);
        var section = new StateSection(Rows: [declared]);
        var arena = new StateArena(catalog: StateCatalog.Compile(section: section), section: section, time: ArenaTime.Origin);
        var visibility = new StateVisibility(Readers: ["reader"]);
        StateRow Held(StateVisibility? visible) => (declared with {
            Cells = [.. Enumerable.Range(start: 0, count: 16).Select(selector: index => new StateCell(Key: CellName.Parse(candidate: $"c{index}"), Value: CellValue.Int(value: index), Visibility: visible))]
        });
        var watch = new ArenaHeadroomWatch();
        var rows = new HashSet<int> { 0 };

        Assert.True(condition: arena.TryLoad(rows: [Held(visible: null)], time: ArenaTime.Origin, reason: out var reason), userMessage: reason);
        var plain = arena.CaptureScope(rows: rows);
        var room = arena.Layout[0].CellCapacity;

        // Neither changes any row's room; each is judged by the visibility payload it leaves, through the watched door.
        arena.WatchHeadroom(watch: watch);
        Assert.True(condition: arena.TryValidateLoad(rows: [Held(visible: visibility)], reason: out reason), userMessage: reason);
        var judged = (watch.Consulted, watch.ByteRoom);

        Assert.True(condition: arena.TryLoad(rows: [Held(visible: visibility)], time: ArenaTime.Origin, reason: out reason), userMessage: reason);
        Assert.Equal(expected: (true, (ArenaCapacity.MaxBytes - arena.Bytes)), actual: judged);
        var visible = arena.CaptureScope(rows: rows);

        foreach (var image in new[] { plain, visible }) {
            watch.Clear();
            arena.RestoreScope(image: image);
            Assert.Equal(expected: (true, (ArenaCapacity.MaxBytes - arena.Bytes)), actual: (watch.Consulted, watch.ByteRoom));
        }
        Assert.Equal(expected: room, actual: arena.Layout[0].CellCapacity);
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
