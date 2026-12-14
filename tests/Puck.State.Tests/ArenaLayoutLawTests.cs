using Xunit;

namespace Puck.State.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="ArenaLayout"/> gives every declared key of a stored row a cell offset;
/// sizes ring, ordered, vector, and draw rows from their own declarations; records which derived boards each token and
/// code row feeds; and gives a host-owned row a descriptor with no columns.</summary>
public sealed class ArenaLayoutLawTests {
    [Fact]
    public void EveryRowIsSizedFromItsOwnDeclaration() {
        var (_, arena) = ArenaFixture.Build();
        var layout = arena.Layout;

        Assert.Equal(
            expected: 1,
            actual: layout[ArenaFixture.Score].CellCapacity
        );
        Assert.Equal(
            expected: 4,
            actual: layout[ArenaFixture.Tokens].CellCapacity
        );
        Assert.Equal(
            expected: 4,
            actual: layout[ArenaFixture.Board].CellCapacity
        );
        Assert.Equal(
            expected: 3,
            actual: layout[ArenaFixture.History].CellCapacity
        );
        Assert.Equal(
            expected: 4,
            actual: layout[ArenaFixture.Deck].CellCapacity
        );
        Assert.Equal(
            expected: 8,
            actual: layout[ArenaFixture.Embed].Dimensions
        );
        Assert.Equal(
            expected: 8,
            actual: layout.VectorByteCount
        );
        Assert.Equal(
            expected: ArenaFixture.Tokens,
            actual: layout[ArenaFixture.Deck].DomainOrdinal
        );
        Assert.True(condition: (layout[ArenaFixture.Deal].MaskWordStart >= 0));
    }
    // A site's mask run is a function of its declaration: an inline source says how many masks its draws persist,
    // and a named source, which lives in a section the arena does not read, reserves the ceiling.
    [Fact]
    public void ADrawSiteReservesTheMasksItsDeclaredSourcePersists() {
        var (_, arena) = ArenaFixture.Build();
        var layout = arena.Layout;

        Assert.Equal(
            actual: layout[ArenaFixture.Deal].MaskCount,
            expected: 2
        );
        Assert.Equal(
            actual: layout.MaskWordCount,
            expected: 8
        );
        Assert.True(condition: arena.TryWriteDrawnMask(
            index: 1,
            mask: new ClosedBitset256(
                Word0: 3UL,
                Word1: 0UL,
                Word2: 0UL,
                Word3: 8UL
            ),
            rowOrdinal: ArenaFixture.Deal
        ));
        Assert.False(condition: arena.TryWriteDrawnMask(
            index: 2,
            mask: new ClosedBitset256(
                Word0: 1UL,
                Word1: 0UL,
                Word2: 0UL,
                Word3: 0UL
            ),
            rowOrdinal: ArenaFixture.Deal
        ));
        Assert.Equal(
            actual: arena.DrawnMask(
                index: 2,
                rowOrdinal: ArenaFixture.Deal
            ),
            expected: default
        );
    }
    [Fact]
    public void ANamedSourceReservesTheCeilingAndANonExhaustingSourceReservesNothing() {
        var section = new StateSection(Rows: [
            new StateRow(
                Name: ArenaFixture.Name(value: "named"),
                Kind: CellKind.Int,
                Draw: new Draw(Source: ArenaFixture.Name(value: "pool"))
            ),
            new StateRow(
                Name: ArenaFixture.Name(value: "dice"),
                Kind: CellKind.Int,
                Draw: new Draw(Generator: new StateGenerator(
                    RangeMax: 6L,
                    RangeMin: 1L,
                    Source: GeneratorSource.UniformRange
                ))
            ),
            new StateRow(
                Name: ArenaFixture.Name(value: "bag"),
                Kind: CellKind.Int,
                Draw: new Draw(Generator: (ArenaFixture.Walk() with { Mode = GeneratorMode.WithReplacement }))
            ),
        ]);
        var layout = ArenaLayout.Build(
            catalog: StateCatalog.Compile(section: section),
            options: null,
            section: section
        );

        Assert.Equal(
            actual: layout[0].MaskCount,
            expected: ArenaCapacity.MaxDrawnMasks
        );
        Assert.Equal(
            actual: layout[1].MaskCount,
            expected: 0
        );
        Assert.Equal(
            actual: layout[2].MaskCount,
            expected: 0
        );
        Assert.Equal(
            actual: layout.MaskWordCount,
            expected: (ArenaCapacity.MaxDrawnMasks * 4)
        );
    }
    [Fact]
    public void AuthoredMasksBeyondWhatTheDeclaredSourcePersistsRefuseByName() {
        var section = new StateSection(Rows: [
            new StateRow(
                Name: ArenaFixture.Name(value: "deal"),
                Kind: CellKind.Int,
                Draw: new Draw(Generator: ArenaFixture.Walk()),
                DrawnMasks: [
                    default,
                    default,
                    default,
                ]
            ),
        ]);
        var refusal = Assert.Throws<InvalidOperationException>(testCode: () => ArenaLayout.Build(
            catalog: StateCatalog.Compile(section: section),
            options: null,
            section: section
        ));

        Assert.Contains(
            actualString: refusal.Message,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "'deal' carries 3 drawn masks, more than the 2"
        );
    }
    [Fact]
    public void EveryDeclaredKeyOfAStoredRowHasACellOffset() {
        var (catalog, arena) = ArenaFixture.Build();
        var start = arena.Layout[ArenaFixture.Tokens].CellStart;

        Assert.True(condition: arena.TryCellSlot(
            key: ArenaFixture.Key(
                catalog: catalog,
                value: "a"
            ),
            rowOrdinal: ArenaFixture.Tokens,
            slot: out var first
        ));
        Assert.True(condition: arena.TryCellSlot(
            key: ArenaFixture.Key(
                catalog: catalog,
                value: "b"
            ),
            rowOrdinal: ArenaFixture.Tokens,
            slot: out var second
        ));
        Assert.Equal(
            actual: first,
            expected: start
        );
        Assert.Equal(
            actual: second,
            expected: (start + 1)
        );
        Assert.True(condition: arena.TryCellSlot(
            key: ArenaFixture.SlotKey(catalog: catalog),
            rowOrdinal: ArenaFixture.Score,
            slot: out _
        ));
        Assert.True(condition: arena.TryCellSlot(
            key: ArenaFixture.Key(
                catalog: catalog,
                value: "2"
            ),
            rowOrdinal: ArenaFixture.Board,
            slot: out var cell
        ));
        Assert.Equal(
            expected: (arena.Layout[ArenaFixture.Board].CellStart + 2),
            actual: cell
        );
    }
    [Fact]
    public void AHostOwnedRowHasADescriptorAndNoColumns() {
        var (catalog, arena) = ArenaFixture.Build();

        Assert.True(condition: catalog.Descriptors[ArenaFixture.Field].HostOwned);
        Assert.True(condition: arena.Layout[ArenaFixture.Field].HostOwned);
        Assert.False(condition: arena.Layout[ArenaFixture.Field].IsStored);
        Assert.Equal(
            expected: 0,
            actual: arena.Layout[ArenaFixture.Field].CellCapacity
        );
        Assert.False(condition: arena.TryWriteBoardCell(
            cell: 0,
            reason: out var reason,
            rowOrdinal: ArenaFixture.Field,
            value: 1L,
            write: StateWriteKind.Set
        ));
        Assert.Contains(
            actualString: reason,
            expectedSubstring: "field"
        );
    }
    [Fact]
    public void ADerivedBoardRecordsTheRowsItIsFedBy() {
        var (_, arena) = ArenaFixture.Build();
        var layout = arena.Layout;

        Assert.True(condition: layout[ArenaFixture.Board].IsDerivedBoard);
        Assert.Equal(
            expected: ArenaFixture.Tokens,
            actual: layout[ArenaFixture.Board].InverseTokensOrdinal
        );
        Assert.Equal(
            expected: ArenaFixture.Codes,
            actual: layout[ArenaFixture.Board].InverseCodesOrdinal
        );
        Assert.Equal(
            expected: ArenaFixture.Board,
            actual: Assert.Single(collection: layout.DependentBoardsOfTokens(tokensOrdinal: ArenaFixture.Tokens)!)
        );
        Assert.Equal(
            expected: ArenaFixture.Board,
            actual: Assert.Single(collection: layout.DependentBoardsOfCodes(codesOrdinal: ArenaFixture.Codes)!)
        );
    }
    [Fact]
    public void TheSectionsAuthoredValuesSeedTheColumnsWithEveryCounterAtZero() {
        var (catalog, arena) = ArenaFixture.Build();

        Assert.Equal(
            expected: CellValue.Int(value: 5L),
            actual: arena.Read(
                key: ArenaFixture.SlotKey(catalog: catalog),
                rowOrdinal: ArenaFixture.Score
            )
        );
        Assert.Equal(
            expected: CellValue.Text(value: "hi"),
            actual: arena.Read(
                key: ArenaFixture.SlotKey(catalog: catalog),
                rowOrdinal: ArenaFixture.Label
            )
        );
        Assert.Equal(
            expected: 2,
            actual: arena.CellCount(rowOrdinal: ArenaFixture.Deck)
        );

        for (var ordinal = 0; (ordinal < arena.Layout.RowCount); ordinal++) {
            Assert.Equal(
                expected: 0UL,
                actual: arena.RowGeneration(rowOrdinal: ordinal)
            );
            Assert.Equal(
                expected: 0UL,
                actual: arena.RowVersion(rowOrdinal: ordinal)
            );
        }
    }
    [Fact]
    public void CellSlotOwnersFollowGrowthMoveShrinkDetachAndCompact() {
        var section = new StateSection(Rows: [
            new StateRow(Name: CellName.Parse(candidate: "first"), Kind: CellKind.Int, Domain: StateDomain.Keys.Instance),
            new StateRow(Name: CellName.Parse(candidate: "fixed"), Kind: CellKind.Int, Capacity: 4, Cells: [
                new StateCell(Key: CellName.Parse(candidate: "f0"), Value: CellValue.Int(value: 0L)),
            ]),
            new StateRow(Name: CellName.Parse(candidate: "second"), Kind: CellKind.Int, Domain: StateDomain.Keys.Instance),
        ]);
        var catalog = StateCatalog.Compile(section: section);

        Assert.True(condition: catalog.TryResolve(handle: out var firstHandle, lane: StateLane.Document, name: "first"));
        Assert.True(condition: catalog.TryResolve(handle: out var fixedHandle, lane: StateLane.Document, name: "fixed"));
        Assert.True(condition: catalog.TryResolve(handle: out var secondHandle, lane: StateLane.Document, name: "second"));

        var first = firstHandle.Ordinal;
        var fixedRow = fixedHandle.Ordinal;
        var second = secondHandle.Ordinal;
        var arena = new StateArena(catalog: catalog, section: section, time: ArenaTime.Origin);

        void AssertSlotOwners() {
            var layout = arena.Layout;
            var expected = new int[layout.CellSlotCount];

            Array.Fill(array: expected, value: -1);
            for (var r = 0; (r < layout.RowCount); r++) {
                var rowLayout = layout[r];

                if (rowLayout.IsStored && (rowLayout.CellCapacity > 0)) {
                    expected.AsSpan(start: rowLayout.CellStart, length: rowLayout.CellCapacity).Fill(value: r);
                }
            }
            for (var slot = 0; (slot < layout.CellSlotCount); slot++) {
                Assert.Equal(expected: expected[slot], actual: layout.RowOf(column: ArenaColumn.Number, index: slot));
            }
            Assert.Equal(expected: -1, actual: layout.RowOf(column: ArenaColumn.Number, index: -1));
            Assert.Equal(expected: -1, actual: layout.RowOf(column: ArenaColumn.Number, index: layout.CellSlotCount));
        }
        void Mint(int row, int count, string prefix) {
            for (var i = 0; (i < count); i++) {
                var key = arena.Keys.Intern(name: CellName.Parse(candidate: $"{prefix}{i}"));

                Assert.True(condition: arena.TryWriteOrMint(rowOrdinal: row, key: key, value: CellValue.Int(value: i), evicted: out _, reason: out var reason), userMessage: reason);
            }
        }

        AssertSlotOwners();
        Assert.Equal(expected: fixedRow, actual: arena.Layout.RowOf(column: ArenaColumn.Number, index: arena.Layout[fixedRow].CellStart));

        // Grow first from 0 -> 3 (moves to end).
        Mint(row: first, count: 3, prefix: "a");
        AssertSlotOwners();

        // Grow second from 0 -> 2, then grow first past second (leaving a gap that returns -1).
        Mint(row: second, count: 2, prefix: "b");
        Mint(row: first, count: 10, prefix: "c");
        AssertSlotOwners();

        // Scope + rewind restores prior layout and cell ranges; snapshot restore builds compact ranges.
        var mark = arena.BeginScope();

        Mint(row: second, count: 8, prefix: "d");
        AssertSlotOwners();
        arena.Rewind(mark: mark);
        AssertSlotOwners();

        // Shrink first within a scope, then regrow in place within its extent.
        Assert.True(condition: arena.TryReserveCells(rowOrdinal: first, required: 4, reason: out _));
        AssertSlotOwners();
        Assert.True(condition: arena.TryReserveCells(rowOrdinal: first, required: 8, reason: out _));
        AssertSlotOwners();

        var snapshot = arena.CaptureSnapshot();
        var fresh = new StateArena(catalog: catalog, section: section, time: ArenaTime.Origin);

        fresh.RestoreSnapshot(snapshot: snapshot);
        for (var r = 0; (r < fresh.Layout.RowCount); r++) {
            var rl = fresh.Layout[r];

            if (rl.IsStored && (rl.CellCapacity > 0)) {
                for (var s = rl.CellStart; (s < (rl.CellStart + rl.CellCapacity)); s++) {
                    Assert.Equal(expected: r, actual: fresh.Layout.RowOf(column: ArenaColumn.Number, index: s));
                }
            }
        }
    }
}
