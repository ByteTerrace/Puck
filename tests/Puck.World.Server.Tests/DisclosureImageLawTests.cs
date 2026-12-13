using System.Text.Json;
using Puck.Abstractions;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Documents;
using Puck.Commands;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>The row images a stream is disclosed: what a steady tick costs, that an image is shared only between
/// audiences disclosed the same cells, that its identity moves exactly when its content does, and that a cell policy
/// equal to one the store already holds still re-deals.</summary>
public sealed class DisclosureImageLawTests(ITestOutputHelper output) {
    private static CellName Name(string value) => CellName.Parse(candidate: value);
    private static string Token(int seat) => Principal.Seat(slot: seat).Describe();
    private static StateVisibility Readers(params int[] seats) => new(Readers: [.. seats.Select(selector: Token)]);

    // A score every recipient reads whole, and a hand whose cells differ in who reads them: `open` everyone, `ours`
    // seats 0 and 1, `mine` seat 0 alone. A reader the hand's policy admits is told how many cells it may not read.
    private static WorldDefinition Table(HiddenCells hidden = HiddenCells.Count) => Fixtures.BuildDocument() with {
        StateRaw = new WorldStateSection(World: [
            new WorldStateRow(Name: Name(value: "score"), Kind: CellKind.Int, Capacity: 4,
                Cells: [StateFixtures.Cell(key: "home", value: 1), StateFixtures.Cell(key: "away", value: 2)]),
            new WorldStateRow(Name: Name(value: "hand"), Kind: CellKind.Int, Capacity: 8, CellVisibility: true, Visibility: new StateVisibility(Hidden: hidden),
                Cells: [
                    StateFixtures.Cell(key: "open", value: 1) with { Observation = new StateObservation(Tick: 0L, Visible: true) },
                    StateFixtures.Cell(key: "ours", value: 2) with { Visibility = Readers(0, 1), Advance = new StateAdvance(PerSecondNumerator: 1L, PerSecondDenominator: 1L) },
                    StateFixtures.Cell(key: "mine", value: 3) with { Visibility = Readers(0) },
                ]),
        ]),
        Rules = [],
    };
    private static WorldRecipientView View(WorldDefinition definition, StateArena arena, WorldDisclosureImages images, int seat,
        WorldDisclosureTier tier = WorldDisclosureTier.Replica) => new(() => definition, () => arena, Principal.Seat(slot: seat), tier,
        static () => true, images, "test", static () => ArenaTime.Origin);
    private static int Row(StateArena arena, string name) {
        Assert.True(condition: arena.Catalog.TryResolve(lane: StateLane.Document, name: name, handle: out var handle));
        return handle.Ordinal;
    }
    private static CellKey Key(StateArena arena, string name) {
        Assert.True(condition: arena.Keys.TryResolve(name: Name(value: name), key: out var key));
        return key;
    }
    private static void Commit(StateArena arena, Action write) {
        var mark = arena.BeginScope();

        write();
        arena.Commit(mark: mark);
    }
    private static long Read(WorldDisclosureImages images, WorkKind kind) {
        Assert.True(condition: images.Work.TryRead(kind: kind, value: out var value));
        return value;
    }

    [Fact]
    public void SegmentUpdatesAgreeWithAColdReconnectAndWithheldWritesAreInvisible() {
        var table = Table();
        var definition = table.WithWorldState([
            .. table.AuthoredState,
            .. Enumerable.Range(0, 1093).Select(index => new WorldStateRow(Name($"row{index}"), CellKind.Int,
                CellVisibility: true, Cells: [StateFixtures.Cell("value", 0)])),
            new WorldStateRow(Name("private"), CellKind.Int, Visibility: Readers(31), Cells: [StateFixtures.Cell("value", 0)]),
        ]);
        var arena = Fixtures.Store(definition);
        var images = new WorldDisclosureImages();
        var view = View(definition, arena, images, seat: 2);
        var cursor = new WorldDeliveryCursor();
        Assert.NotNull(cursor.DeliverDefinition(view));
        _ = view.Advance(cursor, []);
        var value = Key(arena, "value");
        var hidden = Row(arena, "private");
        void Write(int row, long number) => Assert.True(arena.TryWrite(row, value, CellValue.Int(number), out var reason), reason);

        // Exercise adjacent segments, a partial last segment, several writes before a read, and a write back.
        int[][] writes = [[0, 1, 29], [30, 31, 32], [1021, 1022, 1092], [30, 1022, 30], [1092]];
        for (var step = 0; step < writes.Length; step++) {
            var rows = writes[step].Select(index => Row(arena, $"row{index}")).ToArray();
            foreach (var row in rows) { Write(row, step == writes.Length - 1 ? 0 : step + 1); }
            Assert.False(cursor.Holds(view));
            Assert.Equal(rows.Distinct().Order(), view.Advance(cursor, rows).Select(replacement => replacement.Row));
            cursor.DeliveredRows(view);

            var rejoined = View(definition, arena, new WorldDisclosureImages(), seat: 2);
            var reconnect = new WorldDeliveryCursor();
            var delivered = Assert.IsType<WorldDefinition>(reconnect.DeliverDefinition(rejoined));
            Assert.Equal(CanonicalJsonDocument.SerializeCompact(view.Replica()!, WorldJsonContext.Default.WorldDefinition),
                CanonicalJsonDocument.SerializeCompact(delivered, WorldJsonContext.Default.WorldDefinition));
            Assert.True(cursor.Holds(rejoined));
            Assert.True(reconnect.Holds(view));
            _ = rejoined.Advance(reconnect, []);
            Assert.Empty(rejoined.Advance(reconnect, rows));
        }

        var bytes = Read(images, WorldDisclosureImages.IdentityBytes);
        Write(hidden, 19);
        Assert.True(cursor.Holds(view));
        Assert.Empty(view.Advance(cursor, [hidden]));
        Assert.Null(cursor.DeliverDefinition(view));
        Assert.Equal(bytes, Read(images, WorldDisclosureImages.IdentityBytes));
    }

    [Fact]
    public void OneVisibleWriteHashesOnlyOneSegmentPathPerDisclosureMask() {
        var rowCount = 4096;
        var audiences = 4;
        var streams = 8;
        var changedRow = rowCount / 2;
        var definition = Fixtures.BuildDocument().WithWorldState(Enumerable.Range(0, rowCount).Select(index =>
            new WorldStateRow(Name($"row{index}"), CellKind.Int, CellVisibility: index == changedRow,
                Visibility: index < audiences - 1 ? Readers(index) : index == rowCount - 1 ? Readers(31) : null,
                Cells: [StateFixtures.Cell("value", 0)])).ToArray());
        var arena = Fixtures.Store(definition);
        var images = new WorldDisclosureImages();
        var views = Enumerable.Range(0, streams).Select(seat => View(definition, arena, images, seat)).ToArray();
        var cursors = views.Select(view => {
            var cursor = new WorldDeliveryCursor();
            Assert.NotNull(cursor.DeliverDefinition(view));
            _ = view.Advance(cursor, []);
            return cursor;
        }).ToArray();
        Assert.Equal(audiences, images.DefinitionsComposed);

        var row = Row(arena, $"row{changedRow}");
        var hidden = Row(arena, $"row{rowCount - 1}");
        var key = Key(arena, "value");
        var before = Read(images, WorldDisclosureImages.IdentityBytes);
        Assert.True(arena.TryWrite(row, key, CellValue.Int(1), out var reason), reason);
        for (var stream = 0; stream < streams; stream++) {
            Assert.Equal(row, Assert.Single(views[stream].Advance(cursors[stream], [row])).Row);
            cursors[stream].DeliveredRows(views[stream]);
            Assert.True(cursors[stream].Holds(views[stream]));
        }

        var after = Read(images, WorldDisclosureImages.IdentityBytes) - before;
        // 32 row pairs, 32 segment digests, 4 parent digests, then the row count, the frame, and the root.
        var changedPath = ((32 * 2 + 32 + 4 + 2) * Sha256Digest.SizeInBytes) + sizeof(int);
        Assert.Equal(audiences * changedPath, after);
        Assert.Equal(audiences, images.DefinitionsComposed);
        var flat = (long)audiences * (1 + (2 * rowCount)) * Sha256Digest.SizeInBytes;
        output.WriteLine($"{rowCount} rows, {streams} streams, {audiences} masks, identity bytes before {flat}, after {after}");

        Assert.True(arena.TryWrite(hidden, key, CellValue.Int(1), out reason), reason);
        for (var stream = 0; stream < streams; stream++) {
            Assert.Empty(views[stream].Advance(cursors[stream], [hidden]));
            Assert.True(cursors[stream].Holds(views[stream]));
        }
        Assert.Equal(before + after, Read(images, WorldDisclosureImages.IdentityBytes));
    }
    // Everything a recipient is handed of a row, spelled by the document's own serializer: the reference an image's
    // digest is checked against.
    private static string Content(WorldRecipientImage image) => JsonSerializer.Serialize(
        value: new WorldStateRow(Name: Name(value: "row"), Kind: CellKind.Int, Capacity: 64, Cells: image.Cells),
        jsonTypeInfo: WorldJsonContext.Default.WorldStateRow) + "|" +
        ((image.Observation is { } observation) ? JsonSerializer.Serialize(value: observation, jsonTypeInfo: WorldJsonContext.Default.For<WorldObservedRow>()) : "-");

    // A delivery whose carrier names a row its stream may not read copies the rest into the rows' scratch. A whole
    // delivery (a sink's first, a cut's, a whole-cells tick's) grows one to the world's cells; settled, it is kept for
    // the next delivery that needs it, so the whole deliveries between a stream's few-cell ticks borrow it and allocate
    // nothing, where a scratch let go once a delivery filled little of it was grown again by the next whole one.
    [Fact]
    public void AWholeDeliveryAfterAFewCellTickBorrowsItsScratchWithoutAllocating() {
        const int Whole = 4096;
        const int Tick = 8;
        var definition = Table();
        var arena = Fixtures.Store(definition: definition);
        var images = new WorldDisclosureImages();
        var view = View(definition: definition, arena: arena, images: images, seat: 2);
        var cursor = new WorldDeliveryCursor();
        var (score, hand) = (Row(arena: arena, name: "score"), Row(arena: arena, name: "hand"));
        var whole = new DocumentCellDelta[(Whole + 1)];
        var tick = new DocumentCellDelta[(Tick + 1)];
        var rows = new WorldDeliveryRows();

        Assert.NotNull(@object: cursor.DeliverDefinition(view: view));
        Assert.Single(collection: view.Advance(cursor: cursor, rows: []));
        for (var index = 0; (index < Whole); index++) { whole[index] = new DocumentCellDelta(Row: score, Cell: (index % 2), Raw: index); }
        whole[Whole] = new DocumentCellDelta(Row: hand, Cell: 0);
        whole.AsSpan(start: 0, length: Tick).CopyTo(destination: tick);
        tick[Tick] = whole[Whole];
        void Deliver(DocumentCellDelta[] cells) {
            if (rows.Advance(view: view, cursor: cursor, changes: cells, rows: true).Length != (cells.Length - 1)) { throw new InvalidOperationException(message: "The stream was not delivered the cells it reads whole."); }
            rows.Settle();
        }
        void WholeThenTick() {
            Deliver(cells: whole);
            Deliver(cells: tick);
        }

        WholeThenTick();
        Assert.Equal(expected: 0L, actual: AllocationWindow.Least(window: WholeThenTick));
    }
    // A tick that writes a row its stream reads whole and a cell its stream may not read moves the stream's document
    // identity and builds nothing: no image, no export, no pin. The row a stream reads whole is digested once from the
    // store, and the hidden write is proven to leave the stream's reading of the hand as it was.
    [Fact]
    public void ASteadyTickAdvancesAStreamWithoutAllocating() {
        var definition = Table();
        var arena = Fixtures.Store(definition: definition);
        var images = new WorldDisclosureImages();
        var view = View(definition: definition, arena: arena, images: images, seat: 2);
        var cursor = new WorldDeliveryCursor();
        var (score, hand) = (Row(arena: arena, name: "score"), Row(arena: arena, name: "hand"));
        var (home, mine) = (Key(arena: arena, name: "home"), Key(arena: arena, name: "mine"));
        var changes = new ArenaChangedKeys();
        var flags = new bool[arena.Rows.Count];
        var rows = new int[arena.Rows.Count];
        var value = 10L;
        var replacements = 0;
        var scenes = new HashSet<Puck.Assets.ContentPin>();

        Assert.NotNull(@object: cursor.DeliverDefinition(view: view));
        Assert.Single(collection: view.Advance(cursor: cursor, rows: []));
        void Tick() {
            changes.Clear();
            images.BeginTick(changes: changes);
            value++;
            var mark = arena.BeginScope();

            if (!arena.TryWrite(rowOrdinal: score, key: home, value: CellValue.Int(value: value), reason: out _) ||
                !arena.TryWrite(rowOrdinal: hand, key: mine, value: CellValue.Int(value: value), reason: out _)) { throw new InvalidOperationException(message: "The write was refused."); }
            arena.Commit(mark: mark);
            changes.Include(other: arena.ChangedKeys);
            Array.Clear(array: flags);
            arena.CopyChangedRows(rows: flags, clear: true);
            var count = 0;

            for (var row = 0; row < flags.Length; row++) { if (flags[row]) { rows[count++] = row; } }
            replacements += view.Advance(cursor: cursor, rows: rows.AsSpan(start: 0, length: count)).Count;
            cursor.DeliveredRows(view: view);
            if (cursor.FrameMoved(view: view) || !cursor.Holds(view: view)) { throw new InvalidOperationException(message: "The stream fell out of step."); }
            scenes.Add(item: view.SceneIdentity!.Value);
        }

        for (var warm = 0; warm < 8; warm++) { Tick(); }
        var compositions = Read(images: images, kind: WorldDisclosureImages.RowCompositions);
        var skips = Read(images: images, kind: WorldDisclosureImages.RowSkips);
        var built = Read(images: images, kind: WorldDisclosureImages.RowImages);
        var ticks = value;

        Assert.Equal(expected: 0L, actual: AllocationWindow.Least(window: Tick));
        ticks = (value - ticks);
        Assert.Equal(expected: 0, actual: replacements);
        Assert.Single(collection: scenes);
        // Each tick digested the score once, proved the hand's hidden write irrelevant, and built no image.
        Assert.Equal(expected: (compositions + ticks), actual: Read(images: images, kind: WorldDisclosureImages.RowCompositions));
        Assert.Equal(expected: (skips + ticks), actual: Read(images: images, kind: WorldDisclosureImages.RowSkips));
        Assert.Equal(expected: built, actual: Read(images: images, kind: WorldDisclosureImages.RowImages));
        // The stream still follows what it may read: a write to `open` is delivered, with the count of what it may not.
        Commit(arena: arena, write: () => Assert.True(condition: arena.TryWrite(rowOrdinal: hand, key: Key(arena: arena, name: "open"), value: CellValue.Int(value: 77L), reason: out _)));
        var replacement = Assert.Single(collection: view.Advance(cursor: cursor, rows: [hand]));

        Assert.Equal(expected: 77L, actual: Assert.Single(collection: replacement.Image.Cells).Value.Raw);
        Assert.Equal(expected: 2, actual: replacement.Image.Observation!.HiddenCount);
    }

    // Seats 1 and 2 differ in one cell of the hand: seat 1 reads `ours` and seat 2 does not. Each is handed its own
    // image and its own document identity. Seats 2 and 3 are disclosed the same cells, and share one image though no
    // policy names either: the image is found by what an audience is disclosed, never by who it is.
    [Theory]
    [InlineData(HiddenCells.Omit)]
    [InlineData(HiddenCells.Count)]
    [InlineData(HiddenCells.Placeholder)]
    public void AudiencesThatDifferInOneHiddenCellAreHandedDifferentImagesAndIdentities(HiddenCells hidden) {
        var definition = Table(hidden: hidden);
        var arena = Fixtures.Store(definition: definition);
        var images = new WorldDisclosureImages();
        var hand = Row(arena: arena, name: "hand");
        var views = Enumerable.Range(start: 0, count: 4).Select(selector: seat => View(definition: definition, arena: arena, images: images, seat: seat)).ToArray();
        var held = views.Select(selector: view => view.Image(row: hand)).ToArray();
        string Keys(WorldRecipientImage image) => string.Join(separator: ",", values: image.Cells.Select(selector: cell => cell.Key.Value));

        Assert.Equal(expected: "open,ours,mine", actual: Keys(image: held[0]));
        Assert.Equal(expected: "open,ours", actual: Keys(image: held[1]));
        Assert.Equal(expected: "open", actual: Keys(image: held[2]));
        Assert.NotSame(expected: held[1], actual: held[2]);
        Assert.NotEqual(expected: held[1].Identity, actual: held[2].Identity);
        Assert.NotEqual(expected: held[0].Identity, actual: held[1].Identity);
        Assert.Same(expected: held[2], actual: held[3]);
        // No image carries a cell its audience may not read, in its replica cells or in its observation.
        for (var seat = 1; seat < 4; seat++) {
            Assert.DoesNotContain(expectedSubstring: "\"mine\"", actualString: Content(image: held[seat]), comparisonType: StringComparison.Ordinal);
            Assert.Equal(expected: (hidden == HiddenCells.Omit) ? 0 : (seat == 1 ? 1 : 2), actual: held[seat].Observation!.HiddenCount);
        }
        Assert.DoesNotContain(expectedSubstring: "\"ours\"", actualString: Content(image: held[2]), comparisonType: StringComparison.Ordinal);
        // A stream seeded for one audience does not hold another's document.
        var cursors = views.Select(selector: _ => new WorldDeliveryCursor()).ToArray();
        var documents = views.Select(selector: (view, seat) => cursors[seat].DeliverDefinition(view: view)!).ToArray();

        Assert.True(condition: cursors[1].Holds(view: views[1]));
        Assert.False(condition: cursors[1].Holds(view: views[2]));
        Assert.False(condition: cursors[2].Holds(view: views[1]));
        Assert.True(condition: cursors[2].Holds(view: views[3]));
        Assert.Equal(expected: 2, actual: WorldDefinitionRows.FindStateRow(documents[1].State, "hand")!.Cells!.Count);
        Assert.Single(collection: WorldDefinitionRows.FindStateRow(documents[2].State, "hand")!.Cells!);
        // A write to the cell that tells them apart moves seat 1's image and leaves seat 2's as it stood.
        Commit(arena: arena, write: () => Assert.True(condition: arena.TryWrite(rowOrdinal: hand, key: Key(arena: arena, name: "ours"), value: CellValue.Int(value: 9L), reason: out _)));
        Assert.NotEqual(expected: held[1].Identity, actual: views[1].Image(row: hand).Identity);
        Assert.Equal(expected: held[2].Identity, actual: views[2].Image(row: hand).Identity);
        Assert.False(condition: cursors[1].Holds(view: views[1]));
        Assert.True(condition: cursors[2].Holds(view: views[2]));
    }

    // An image's identity is the digest of the bytes one writer reads from the store. Over a run of writes of every
    // kind the hand can take (a value, a cell's audience, a stamp, a behaviour, a clock, a new cell, a removed cell),
    // two readings of the hand share an identity exactly when a recipient is handed the same cells and observation:
    // nothing an image carries is missing from its identity, and nothing hidden from an audience moves it.
    [Theory]
    [InlineData(HiddenCells.Omit)]
    [InlineData(HiddenCells.Count)]
    [InlineData(HiddenCells.Placeholder)]
    public void AnImagesIdentityMovesExactlyWhenWhatItsAudienceIsHandedDoes(HiddenCells hidden) {
        var definition = Table(hidden: hidden);
        var arena = Fixtures.Store(definition: definition);
        var images = new WorldDisclosureImages();
        var hand = Row(arena: arena, name: "hand");
        var views = Enumerable.Range(start: 0, count: 4).Select(selector: seat => View(definition: definition, arena: arena, images: images, seat: seat)).ToArray();
        var readings = new List<(string Content, Puck.Assets.ContentPin Identity)>();
        void Sample() {
            foreach (var view in views) {
                var image = view.Image(row: hand);

                readings.Add(item: (Content(image: image), image.Identity));
            }
        }
        var (open, ours, mine) = (Key(arena: arena, name: "open"), Key(arena: arena, name: "ours"), Key(arena: arena, name: "mine"));
        Action[] writes = [
            () => Assert.True(condition: arena.TryWrite(rowOrdinal: hand, key: open, value: CellValue.Int(value: 5L), reason: out _)),
            () => Assert.True(condition: arena.TryWrite(rowOrdinal: hand, key: mine, value: CellValue.Int(value: 6L), reason: out _)),
            () => Assert.True(condition: arena.TryWrite(rowOrdinal: hand, key: ours, value: CellValue.Int(value: 7L), reason: out _)),
            () => Assert.True(condition: arena.TryWriteVisibility(rowOrdinal: hand, key: open, visibility: arena.Visibility(rowOrdinal: hand, key: mine))),
            () => Assert.True(condition: arena.TryWriteVisibility(rowOrdinal: hand, key: open, visibility: null)),
            () => Assert.True(condition: arena.TryWriteVisibility(rowOrdinal: hand, key: mine, visibility: Readers(0, 2))),
            () => Assert.True(condition: arena.TryWriteObservation(rowOrdinal: hand, key: open, observation: new StateObservation(Tick: 4L, Visible: true))),
            () => Assert.True(condition: arena.TryWriteObservation(rowOrdinal: hand, key: mine, observation: new StateObservation(Tick: 9L, Visible: false))),
            () => Assert.True(condition: arena.TryWriteBehavior(rowOrdinal: hand, key: ours, behavior: StateCellBehavior.None)),
            () => Assert.True(condition: arena.TryWriteClock(rowOrdinal: hand, key: ours, epochTick: 3L, epochEngineTick: 5L, y0: 7L, v0: 11L, substepTicks: 0L, reason: out _)),
            () => Assert.True(condition: arena.TryMint(rowOrdinal: hand, name: Name(value: "late"), value: CellValue.Int(value: 8L), key: out _, reason: out _)),
            () => Assert.True(condition: arena.TryWriteVisibility(rowOrdinal: hand, key: Key(arena: arena, name: "late"), visibility: Readers(0))),
            () => Assert.True(condition: arena.TryRemove(rowOrdinal: hand, key: ours, reason: out _)),
            () => Assert.True(condition: arena.TryRemove(rowOrdinal: hand, key: Key(arena: arena, name: "late"), reason: out _)),
            () => Assert.True(condition: arena.TryWrite(rowOrdinal: hand, key: open, value: CellValue.Int(value: 5L), reason: out _)),
        ];

        Sample();
        foreach (var write in writes) {
            Commit(arena: arena, write: write);
            Sample();
        }
        Assert.True(condition: readings.Select(selector: reading => reading.Content).Distinct().Count() > 8);
        for (var left = 0; left < readings.Count; left++) {
            for (var right = (left + 1); right < readings.Count; right++) {
                Assert.True(
                    condition: ((readings[left].Content == readings[right].Content) == (readings[left].Identity == readings[right].Identity)),
                    userMessage: $"Readings {left} and {right} disagree: content {(readings[left].Content == readings[right].Content ? "equal" : "differs")}, identity {(readings[left].Identity == readings[right].Identity ? "equal" : "differs")}.\n{readings[left].Content}\n{readings[right].Content}"
                );
            }
        }
        // A table that has composed nothing reads the same identities from the same store: an identity is content.
        var fresh = new WorldDisclosureImages();

        for (var seat = 0; seat < views.Length; seat++) {
            Assert.Equal(expected: views[seat].Image(row: hand).Identity, actual: View(definition: definition, arena: arena, images: fresh, seat: seat).Image(row: hand).Identity);
        }
    }

    // Row versions settle when the outermost journal scope commits, so inside one the table cannot tell what it keeps
    // from what the store holds. A cell only seat 0 reads is inserted ahead of the hand's cells inside a scope: seat 2,
    // whose kept mask says it reads the first cell, is still handed `open` alone, read from the store as it stands, and
    // nothing of that reading outlives the rewind. Every other reading the table keeps follows the same rule.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ARowReadInsideAnOpenScopeIsReadAsTheStoreStandsAndLeavesNothingBehind(bool commit, bool held) {
        var definition = Table();
        var arena = Fixtures.Store(definition: definition);
        var images = new WorldDisclosureImages();
        var hand = Row(arena: arena, name: "hand");
        var owner = View(definition: definition, arena: arena, images: images, seat: 0);
        var view = View(definition: definition, arena: arena, images: images, seat: 2);
        var cursor = new WorldDeliveryCursor();
        static string Keys(WorldRecipientImage image) => string.Join(separator: ",", values: image.Cells.Select(selector: cell => cell.Key.Value));

        Assert.NotNull(@object: cursor.DeliverDefinition(view: view));
        var before = view.Image(row: hand);
        var scene = view.SceneIdentity;

        Assert.Equal(expected: "open", actual: Keys(image: before));
        Assert.Equal(expected: "open,ours,mine", actual: Keys(image: owner.Image(row: hand)));
        if (!held) {
            // A committed write seat 2 may not read moves the row's version: its composition is written again and holds
            // its mask and digest and no image, so the read inside the scope is the one that would build it.
            Commit(arena: arena, write: () => Assert.True(condition: arena.TryWrite(rowOrdinal: hand, key: Key(arena: arena, name: "mine"), value: CellValue.Int(value: 5L), reason: out _)));
            Assert.True(condition: cursor.Holds(view: view));
        }
        var mark = arena.BeginScope();

        Assert.True(condition: arena.TryInsert(rowOrdinal: hand, name: Name(value: "first"), value: CellValue.Int(value: 9L), position: 0, key: out var first, reason: out var reason), userMessage: reason);
        Assert.True(condition: arena.TryWriteVisibility(rowOrdinal: hand, key: first, visibility: Readers(0)));
        var inside = view.Image(row: hand);

        Assert.Equal(expected: "open", actual: Keys(image: inside));
        Assert.DoesNotContain(expectedSubstring: "first", actualString: Content(image: inside), comparisonType: StringComparison.Ordinal);
        Assert.Equal(expected: 3, actual: inside.Observation!.HiddenCount);
        Assert.Equal(expected: "first,open,ours,mine", actual: Keys(image: owner.Image(row: hand)));
        // The stream's document, its scene and its placements are read through the same store, and none is kept.
        Assert.False(condition: cursor.Holds(view: view));
        Assert.Single(collection: WorldDefinitionRows.FindStateRow(view.Definition.State, "hand")!.Cells!);
        _ = view.SceneIdentity;
        _ = view.Placements;
        if (commit) { arena.Commit(mark: mark); } else { arena.Rewind(mark: mark); }

        var after = view.Image(row: hand);

        Assert.Equal(expected: "open", actual: Keys(image: after));
        Assert.Equal(expected: (commit ? 3 : 2), actual: after.Observation!.HiddenCount);
        Assert.Equal(expected: (commit ? "first,open,ours,mine" : "open,ours,mine"), actual: Keys(image: owner.Image(row: hand)));
        Assert.Equal(expected: commit, actual: !cursor.Holds(view: view));
        if (!commit) {
            // The rewind left the table as the scope found it: the image it held before, when it held one, and the
            // same content and scene either way.
            if (held) { Assert.Same(expected: before, actual: after); }
            Assert.Equal(expected: before.Identity, actual: after.Identity);
            Assert.Equal(expected: scene, actual: view.SceneIdentity);
        }
    }

    // The policy index is walked again only when a policy can have changed: a committed value write to the hand, and a
    // member joining and leaving the score, whose cells carry no audience, walk nothing. An audience written inside an
    // open scope is answered inside it (seats 2 and 3, alike until `open` names seat 2 alone), and the rewind takes the
    // answer back, each with one walk.
    [Fact]
    public void ThePolicyIndexIsWalkedOnlyWhenAPolicyCanHaveChangedAndAnswersInsideAScope() {
        var definition = Table();
        var arena = Fixtures.Store(definition: definition);
        var images = new WorldDisclosureImages();
        var view = View(definition: definition, arena: arena, images: images, seat: 2);
        var other = View(definition: definition, arena: arena, images: images, seat: 3);
        var hand = Row(arena: arena, name: "hand");
        var score = Row(arena: arena, name: "score");

        Assert.True(condition: view.DisclosesAlike(other: other));
        var walks = Read(images: images, kind: WorldDisclosureImages.IndexWalks);

        Commit(arena: arena, write: () => Assert.True(condition: arena.TryWrite(rowOrdinal: hand, key: Key(arena: arena, name: "open"), value: CellValue.Int(value: 7L), reason: out _)));
        Commit(arena: arena, write: () => Assert.True(condition: arena.TryInsert(rowOrdinal: score, name: Name(value: "extra"), value: CellValue.Int(value: 3L), position: 0, key: out _, reason: out _)));
        Commit(arena: arena, write: () => Assert.True(condition: arena.TryRemove(rowOrdinal: score, key: Key(arena: arena, name: "extra"), reason: out _)));
        Assert.True(condition: view.DisclosesAlike(other: other));
        Assert.Equal(expected: walks, actual: Read(images: images, kind: WorldDisclosureImages.IndexWalks));

        var mark = arena.BeginScope();

        Assert.True(condition: arena.TryWriteVisibility(rowOrdinal: hand, key: Key(arena: arena, name: "open"), visibility: Readers(2)));
        Assert.False(condition: view.DisclosesAlike(other: other));
        Assert.Equal(expected: (walks + 1L), actual: Read(images: images, kind: WorldDisclosureImages.IndexWalks));
        arena.Rewind(mark: mark);
        Assert.True(condition: view.DisclosesAlike(other: other));
        Assert.Equal(expected: (walks + 2L), actual: Read(images: images, kind: WorldDisclosureImages.IndexWalks));
    }

    // Below a replica a row no policy restricts crosses only while the document presents it. Whether it does is read
    // when the row is asked for, so a document that begins to bind the row is imaged with it at once, over the same
    // store and with no write to the row, and one that stops binding it is imaged without.
    [Fact]
    public void ARowADocumentBeginsToPresentIsImagedAtOnce() {
        var plain = Fixtures.BuildDocument() with {
            StateRaw = new WorldStateSection(World: [new WorldStateRow(Name: Name(value: "level"), Kind: CellKind.Fixed, Cells: [new StateCell(WorldStateRow.SlotKey, CellValue.Fixed(3L))])]),
            Rules = [],
        };
        var bound = plain with {
            RenderRaw = new WorldRenderDefaults(Atmosphere: new WorldRenderAtmosphere(Fog: new WorldRenderFog(Density: new BindableScalar(binding: "state.level")))),
        };
        var arena = Fixtures.Store(definition: plain);
        var current = plain;
        var view = new WorldRecipientView(() => current, () => arena, Principal.Seat(slot: 1), WorldDisclosureTier.Presentation,
            static () => true, new WorldDisclosureImages(), "test", static () => ArenaTime.Origin);

        Assert.Null(@object: view.Image(row: 0).Observation);
        Assert.Empty(collection: view.Image(row: 0).Cells);
        current = bound;
        Assert.Equal(expected: 3L, actual: Assert.Single(collection: view.Image(row: 0).Observation!.Cells).Value);
        Assert.Single(collection: view.Image(row: 0).Cells);
        current = plain;
        Assert.Null(@object: view.Image(row: 0).Observation);
    }

    // A hand dealt into a rack: seat 1 is shown the king and the queen and not the ace, which only seat 0 reads. The
    // queen then takes the very policy object the ace holds, so the set of policies the store holds does not change and
    // the table's policy index is not rebuilt. The stream still loses the queen: its frame moves, its document is dealt
    // again without her, and it cuts.
    [Fact]
    public void ACellPolicyEqualToOneTheStoreAlreadyHoldsStillReDealsAndCuts() {
        static StateCell Card(string key, bool hidden) => StateFixtures.Cell(key: key, kind: CellKind.Bool) with { Visibility = (hidden ? Readers(0) : null) };
        var template = new WorldPlacement(
            Id: "rack", PrototypeId: "back", Position: new System.Numerics.Vector3(x: 0f, y: 1f, z: 0f), YawDegrees: 0f, Scale: 1f,
            Distribution: new WorldDistribution(
                Region: new WorldDistributionRegion.Lattice(StepA: new System.Numerics.Vector3(x: 0.25f, y: 0f, z: 0f), CountA: 4, StepB: new System.Numerics.Vector3(x: 0f, y: 0f, z: 1f), CountB: 1),
                Fill: new WorldSequence(Name: WorldSequence.None, Offset: 0, Step: 0f)),
            Deal: new WorldPlacementDeal(Row: "hand", Preserve: new WorldPlacementDealPreserve(Prototype: true)));
        WorldPlacement Child(string key, int slot) => WorldPlacementDeal.Child(id: WorldPlacementDeal.ChildId(template: "rack", key: key), prototype: key, slot: slot, template: template);
        var definition = Fixtures.BuildDocument() with {
            StateRaw = new(World: [
                new(Name(value: "hand"), CellKind.Bool, Cells: [Card(key: "ace", hidden: true), Card(key: "king", hidden: false), Card(key: "queen", hidden: false)],
                    Capacity: 4, Visibility: new(Hidden: HiddenCells.Omit)),
            ]),
            PlacementRowsRaw = [template, Child(key: "ace", slot: 0), Child(key: "king", slot: 1), Child(key: "queen", slot: 2)],
            Rules = [],
        };
        var arena = Fixtures.Store(definition: definition);
        var images = new WorldDisclosureImages();
        var view = View(definition: definition, arena: arena, images: images, seat: 1);
        var cursor = new WorldDeliveryCursor();
        var hand = Row(arena: arena, name: "hand");
        static string Ids(WorldDefinition document) => string.Join(separator: ",", values: document.Placements.Select(selector: placement => placement.Id));

        Assert.Equal(expected: "rack,rack/king,rack/queen", actual: Ids(document: cursor.DeliverDefinition(view: view)!));
        Assert.Single(collection: view.Advance(cursor: cursor, rows: []));
        Assert.False(condition: cursor.FrameMoved(view: view));
        var rebuilds = Read(images: images, kind: WorldDisclosureImages.IndexRebuilds);
        var generation = cursor.Generation;
        var held = arena.Visibility(rowOrdinal: hand, key: Key(arena: arena, name: "ace"));

        Assert.NotNull(@object: held);
        Commit(arena: arena, write: () => Assert.True(condition: arena.TryWriteVisibility(rowOrdinal: hand, key: Key(arena: arena, name: "queen"), visibility: held)));

        Assert.True(condition: cursor.FrameMoved(view: view));
        Assert.Equal(expected: rebuilds, actual: Read(images: images, kind: WorldDisclosureImages.IndexRebuilds));
        Assert.Equal(expected: "rack,rack/king", actual: string.Join(separator: ",", values: view.Placements.Select(selector: placement => placement.Id)));
        Assert.Equal(expected: "rack,rack/king", actual: Ids(document: view.Definition));
        var replacement = Assert.Single(collection: view.Advance(cursor: cursor, rows: [hand]));

        Assert.Equal(expected: "king", actual: Assert.Single(collection: replacement.Image.Cells).Key.Value);
        Assert.Equal(expected: (generation + 1L), actual: cursor.Generation);
        Assert.True(condition: cursor.TakeCut());
        cursor.ForgetDocument();
        Assert.Equal(expected: "rack,rack/king", actual: Ids(document: cursor.DeliverDefinition(view: view)!));
    }
}
