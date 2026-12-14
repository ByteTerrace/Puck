using System.Reflection;
using Xunit;

namespace Puck.State.Tests;

/// <summary>CONTRACT UNDER TEST: while a fence is installed (<see cref="StateArena.ExchangeFence"/>) the arena serves a
/// row, for reading or for writing, only when every audience of the fence may read it by declaration
/// (<see cref="ArenaFence"/>), and refuses before it reads or writes anything. Every public member of the arena either
/// refuses a withheld row, or is listed here as naming none, so a member added later is judged or is classified.</summary>
public sealed class ArenaFenceLawTests {
    private static CellName Name(string value) => CellName.Parse(candidate: value);
    private static readonly StateVisibility Seat = new(Readers: [], ReadersFrom: "seat");
    private static readonly StateVisibility Other = new(Readers: [], ReadersFrom: "other");
    private static readonly StateVisibility Authority = new(Readers: []);

    // A seat's readers, a row each policy answers for, an ordered zone and an attribute row over one token domain whose
    // other zone is another seat's, a row whose cells may carry policies of their own, a paced row, a public row whose
    // clock is nested on a withheld one, a pool, and an undo group over a withheld row.
    private static (StateArena Arena, StateCatalog Catalog) Arrange() {
        static StateRow Slot(string name, StateVisibility? visibility) => new(
            Name: Name(value: name), Kind: CellKind.Int, Visibility: visibility, Cells: [new StateCell(Key: StateRow.SlotKey, Value: CellValue.Int(value: 3L))]);
        static StateRow Zone(string name, string domain, StateVisibility? visibility) => new(
            Name: Name(value: name), Kind: CellKind.Bool, Capacity: 4, Visibility: visibility, Domain: new StateDomain.KeysOf(Ordered: true, Row: Name(value: domain)), Cells: []);
        static StateRow Tokens(string name, StateVisibility? visibility = null) => new(
            Name: Name(value: name), Kind: CellKind.Int, Capacity: 4, Visibility: visibility, Cells: [new StateCell(Key: Name(value: "a"), Value: CellValue.Int(value: 1L))]);

        var record = new StateRecord(Name: Name(value: "piece"), Fields: [new StatePoolField(Name: Name(value: "rank"))]);
        var section = new StateSection(
            Pools: [new StatePool(Capacity: 4, Name: Name(value: "pieces"), Record: record.Name)],
            Records: [record],
            Rows: [
                new StateRow(Name: Name(value: "seat"), Kind: CellKind.Text, Capacity: 1),
                new StateRow(Name: Name(value: "other"), Kind: CellKind.Text, Capacity: 1),
                Slot(name: "open", visibility: null),
                Slot(name: "own", visibility: Seat),
                Slot(name: "theirs", visibility: Other),
                new StateRow(Name: Name(value: "sealed"), Kind: CellKind.Int, Capacity: 4, Visibility: Authority,
                    Cells: [new StateCell(Key: Name(value: "a"), Value: CellValue.Int(value: 9L))]),
                Tokens(name: "cards"),
                Zone(name: "hand", domain: "cards", visibility: Seat),
                Tokens(name: "deck"),
                Zone(name: "mine", domain: "deck", visibility: Seat),
                Zone(name: "yours", domain: "deck", visibility: Other),
                new StateRow(Name: Name(value: "worth"), Kind: CellKind.Int, Capacity: 4, Domain: new StateDomain.KeysOf(Ordered: false, Row: Name(value: "deck")), Cells: []),
                Tokens(name: "vault", visibility: Authority),
                new StateRow(Name: Name(value: "keyed"), Kind: CellKind.Int, Capacity: 4, Domain: new StateDomain.KeysOf(Ordered: false, Row: Name(value: "vault")), Cells: []),
                new StateRow(Name: Name(value: "marked"), Kind: CellKind.Int, Capacity: 4, CellVisibility: true, Cells: []),
                new StateRow(Name: Name(value: "best"), Kind: CellKind.Int, Capacity: 4, Visibility: Seat, Cells: []) { Paced = true },
                new StateRow(Name: Name(value: "pulse"), Kind: CellKind.Int, Visibility: Authority, Advance: new StateAdvance(PerSecondDenominator: 1L, PerSecondNumerator: 1L),
                    Cells: [new StateCell(Key: StateRow.SlotKey, Value: CellValue.Int(value: 0L))]),
                new StateRow(Name: Name(value: "paced"), Kind: CellKind.Int, Advance: new StateAdvance(By: "pulse", PerSecondDenominator: 1L, PerSecondNumerator: 1L),
                    Cells: [new StateCell(Key: StateRow.SlotKey, Value: CellValue.Int(value: 0L))]),
            ]
        );
        var catalog = StateCatalog.Compile(section: section);

        return (new StateArena(catalog: catalog, section: section, time: ArenaTime.Origin), catalog);
    }
    private static int Ordinal(StateCatalog catalog, string name) =>
        (catalog.TryResolve(handle: out var handle, lane: StateLane.Document, name: name) ? handle.Ordinal : throw new InvalidOperationException(message: name));
    private static ArenaFence Fence(params StateVisibility[] audiences) => new(audiences: audiences, name: "seat");

    [Fact]
    public void ARowIsAdmittedByDeclarationsAlone() {
        var (arena, catalog) = Arrange();
        var fence = Fence(Seat);
        bool Admits(string row) => arena.FenceAdmits(fence: fence, rowOrdinal: Ordinal(catalog: catalog, name: row));

        Assert.True(condition: Admits(row: "open"));
        Assert.True(condition: Admits(row: "own"));
        Assert.False(condition: Admits(row: "theirs"));
        Assert.False(condition: Admits(row: "sealed"));
        // A zone over a domain every zone of which the readers may read, and what else is keyed over it.
        Assert.True(condition: Admits(row: "hand"));
        Assert.True(condition: Admits(row: "cards"));
        // A token lying in another seat's zone is no token the readers may place, so no row over that domain is served.
        Assert.False(condition: Admits(row: "mine"));
        Assert.False(condition: Admits(row: "worth"));
        Assert.False(condition: Admits(row: "deck"));
        // A mint consults the row's token domain.
        Assert.False(condition: Admits(row: "keyed"));
        // A nested clock's live value follows its parent's line.
        Assert.False(condition: Admits(row: "paced"));
        // A cell policy is a value, which no declaration answers for.
        Assert.False(condition: Admits(row: "marked"));
        // A paced row's walk rows are authority-only so no stream carries them, and are judged as the row they serve.
        Assert.True(condition: Admits(row: "best"));
        Assert.True(condition: Admits(row: StatePace.FieldRow(field: StatePace.Fields[0], row: Name(value: "best")).Value));
        // A joined fence serves what every one of its audiences may read.
        Assert.False(condition: arena.FenceAdmits(fence: ArenaFence.Join(fences: [fence, Fence(Other)], name: "both"), rowOrdinal: Ordinal(catalog: catalog, name: "own")));
        Assert.True(condition: arena.FenceAdmits(fence: ArenaFence.Join(fences: [fence, Fence(Other)], name: "both"), rowOrdinal: Ordinal(catalog: catalog, name: "open")));
    }
    [Fact]
    public void ARefusalComesBeforeAnythingIsReadOrWritten() {
        var (arena, catalog) = Arrange();
        var own = Ordinal(catalog: catalog, name: "own");
        var theirs = Ordinal(catalog: catalog, name: "theirs");
        var slot = catalog.Keys.Intern(name: StateRow.SlotKey);
        var version = arena.RowGeneration(rowOrdinal: theirs);

        Assert.Null(@object: arena.ExchangeFence(fence: Fence(Seat)));
        Assert.True(condition: arena.TryRead(key: slot, rowOrdinal: own, value: out var served));
        Assert.Equal(expected: 3L, actual: served.AsInt);
        Assert.True(condition: arena.TryWrite(key: slot, operand: 4L, reason: out _, rowOrdinal: own, write: StateWriteKind.Set));
        Assert.False(condition: arena.FenceFaulted);
        _ = Assert.Throws<StateFenceException>(testCode: () => arena.TryRead(key: slot, rowOrdinal: theirs, value: out _));
        Assert.True(condition: arena.FenceFaulted);
        // A replacing write into another's slot is refused as its read is: the row is served on one set of terms.
        _ = Assert.Throws<StateFenceException>(testCode: () => arena.TryWrite(key: slot, operand: 4L, reason: out _, rowOrdinal: theirs, write: StateWriteKind.Set));
        _ = Assert.Throws<StateFenceException>(testCode: () => arena.RowVersion(rowOrdinal: theirs));
        // An ordinal that names no row is no row's content, and the member answers as it does unfenced.
        Assert.False(condition: arena.TryRead(key: slot, rowOrdinal: -1, value: out _));
        Assert.True(condition: arena.TakeFenceFault());
        Assert.False(condition: arena.FenceFaulted);
        Assert.NotNull(@object: arena.ExchangeFence(fence: null));
        Assert.Equal(expected: version, actual: arena.RowGeneration(rowOrdinal: theirs));
        Assert.True(condition: arena.TryRead(key: slot, rowOrdinal: theirs, value: out var kept));
        Assert.Equal(expected: 3L, actual: kept.AsInt);
    }
    // Closing or rewinding a scope names no row and answers nothing, and settles every row the scope reached, so it
    // runs whatever fence is installed.
    [Fact]
    public void AScopeClosesUnderAFence() {
        var (arena, catalog) = Arrange();
        var own = Ordinal(catalog: catalog, name: "own");
        var slot = catalog.Keys.Intern(name: StateRow.SlotKey);

        _ = arena.ExchangeFence(fence: Fence(Seat));
        foreach (var commits in new[] { true, false }) {
            var mark = arena.BeginScope();

            Assert.True(condition: arena.TryWrite(key: slot, operand: (commits ? 5L : 6L), reason: out _, rowOrdinal: own, write: StateWriteKind.Set));
            if (commits) { arena.Commit(mark: mark); } else { arena.Rewind(mark: mark); }
        }
        Assert.True(condition: arena.TryRead(key: slot, rowOrdinal: own, value: out var held));
        Assert.Equal(expected: 5L, actual: held.AsInt);
        Assert.False(condition: arena.FenceFaulted);
    }

    // A feed names rows whoever reads it, so a fenced arena leaves out the rows its fence withholds.
    [Fact]
    public void AFeedLeavesOutWithheldRows() {
        var (arena, catalog) = Arrange();
        var own = Ordinal(catalog: catalog, name: "own");
        var theirs = Ordinal(catalog: catalog, name: "theirs");
        var slot = catalog.Keys.Intern(name: StateRow.SlotKey);
        var place = arena.MoveSequence;
        var mark = arena.BeginScope();

        foreach (var row in new[] { own, theirs }) {
            Assert.True(condition: arena.TryWrite(key: slot, operand: 8L, reason: out _, rowOrdinal: row, write: StateWriteKind.Set));
        }
        _ = arena.ExchangeFence(fence: Fence(Seat));

        var flags = new bool[catalog.Count];
        var written = new List<int>();

        arena.FlagOpenRows(rows: flags, written: written);
        Assert.Equal(expected: [own], actual: written);
        arena.Commit(mark: mark);

        var moved = new List<int>();

        Assert.True(condition: arena.TryReadMoves(into: moved, place: ref place));
        Assert.Equal(expected: [own], actual: moved);
        _ = Assert.Throws<StateFenceException>(testCode: () => arena.ChangedKeys);
    }

    // The members that name no row: what a scheduler and a host keep their books by, and the fence's own.
    private static readonly HashSet<string> NamesNoRow = [
        "BeginScope()", "Commit(Int32)", "Rewind(Int32)",
        "BeginChangeWindow()",
        // The feeds leave out the rows the fence withholds.
        "FlagOpenRows(Span`1)", "FlagOpenRows(Span`1,List`1)", "TryReadMoves(Int64&,List`1)", "TryReadCellMoves(Int64&,List`1)",
        "PriceCharged(ArenaAccount)", "Administer()", "WatchHeadroom(ArenaHeadroomWatch)",
        "AddKeyLedgerTo(ProbeHash&)",
        "WatchLaneTouches(ArenaLaneTouches,ReadOnlySpan`1)",
        "ConfigureUndo(IReadOnlyList`1)",
        "ExchangeFence(ArenaFence)", "TakeFenceFault()", "FenceAdmits(ArenaFence,Int32)",
        // Frees the arena's native storage whole; it reads no row.
        "Dispose()",
        "ReserveProjectionSlots(Int32)",
        // Its reads go through the arena's own members.
        "RestrictReads(Func`2)",
        // Declarations, never what a row holds.
        "StoresCells(Int32)", "DeclaresCellVisibility(Int32)", "TryPoolKey(Int32,CellKey&)",
        // Judges each relation it examines, which AWriteIntoATokenDomainIsJudgedWithItsZones shows.
        "TryValidateRelations(String&)", "TryValidateRelations(ReadOnlySpan`1,String&)",
    ];

    [Fact]
    public void EveryMemberThatNamesARowRefusesAWithheldOne() {
        var (arena, catalog) = Arrange();
        var row = Ordinal(catalog: catalog, name: "sealed");
        var pool = catalog.Pools[0].Ordinal;

        Assert.True(condition: arena.TryClaim(handle: out var handle, poolOrdinal: pool, reason: out var claimed), userMessage: claimed);
        arena.ConfigureUndo(plans: [new ArenaUndoPlan(Depth: 1, Name: "turn", Rows: [row])]);

        // The members a reflected call cannot reach, since each takes or answers a span, or needs its own setting.
        var byHand = new Dictionary<string, Action>(comparer: StringComparer.Ordinal) {
            ["EndChangeWindow(CellSet)"] = () => {
                arena.BeginChangeWindow();
                _ = arena.EndChangeWindow(rows: CellSet.Empty(length: catalog.Count).Add(index: row));
            },
            ["CopyChangedRows(Span`1,Boolean)"] = () => arena.CopyChangedRows(rows: default),
            ["TryReadBoardPlanes(Int32,Int64,Int64,Span`1)"] = () => arena.TryReadBoardPlanes(lower: 0L, mask: default, rowOrdinal: row, upper: 0L),
            ["TryReadBoardRange(Int32,Int64,Int64,Span`1)"] = () => arena.TryReadBoardRange(lower: 0L, mask: default, rowOrdinal: row, upper: 0L),
            ["TryWriteBoardCells(Int32,ReadOnlySpan`1,Int64,String&)"] = () => arena.TryWriteBoardCells(cells: default, reason: out _, rowOrdinal: row, value: 0L),
            ["TryReadBoard(Int32,Span`1)"] = () => arena.TryReadBoard(rowOrdinal: row, values: default),
            ["TryCollectOpenKeys(ReadOnlySpan`1,List`1,Boolean)"] = () => arena.TryCollectOpenKeys(keys: [], rows: [row]),
            ["CaptureContent(ReadOnlySpan`1,Span`1)"] = () => arena.CaptureContent(into: new ulong[1], rows: [row]),
            ["ContentMatches(ReadOnlySpan`1,ReadOnlySpan`1)"] = () => arena.ContentMatches(captured: new ulong[1], rows: [row]),
            ["TryReorder(Int32,ReadOnlySpan`1,String&)"] = () => arena.TryReorder(order: default, reason: out _, rowOrdinal: row),
            ["CollectOpenLaneOrdinals(ReadOnlySpan`1,List`1)"] = () => arena.CollectOpenLaneOrdinals(ordinals: [], rows: [row]),
            ["TryReadVector(Int32,CellKey,ReadOnlySpan`1&)"] = () => arena.TryReadVector(components: out _, key: default, rowOrdinal: row),
            ["TryWriteVector(Int32,CellKey,ReadOnlySpan`1,String&)"] = () => arena.TryWriteVector(components: default, key: default, reason: out _, rowOrdinal: row),
            ["ReadWord(Int32,ArenaTime&,Span`1,Int32)"] = () => arena.ReadWord(rowOrdinal: row, time: ArenaTime.Origin, word: default),
            ["ReadWord(Int32,Int32,ArenaTime&,Span`1,Int32)"] = () => arena.ReadWord(attributeOrdinal: -1, rowOrdinal: row, time: ArenaTime.Origin, word: default),
            ["CopyPoolSnapshot(Int32,Span`1)"] = () => arena.CopyPoolSnapshot(destination: default, poolOrdinal: pool),
            ["TryReadVector(StateInstanceHandle,Int32,ReadOnlySpan`1&)"] = () => arena.TryReadVector(components: out _, fieldOrdinal: 0, handle: handle),
            ["TryWriteVector(StateInstanceHandle,Int32,ReadOnlySpan`1,String&)"] = () => arena.TryWriteVector(components: default, fieldOrdinal: 0, handle: handle, reason: out _),
        };
        var unjudged = new List<string>();

        _ = arena.ExchangeFence(fence: Fence(Seat));
        foreach (var method in typeof(StateArena).GetMethods(bindingAttr: (BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))) {
            if (method.IsSpecialName) {
                continue;
            }

            var parameters = method.GetParameters();
            var signature = $"{method.Name}({string.Join(separator: ',', values: parameters.Select(selector: static parameter => parameter.ParameterType.Name))})";

            if (NamesNoRow.Contains(item: signature)) {
                continue;
            }

            Exception? thrown = null;

            if (byHand.TryGetValue(key: signature, value: out var call)) {
                thrown = Record.Exception(testCode: call);
            } else if (method.ReturnType.IsByRefLike || parameters.Any(predicate: static parameter => ((parameter.ParameterType.IsByRef ? parameter.ParameterType.GetElementType()! : parameter.ParameterType).IsByRefLike))) {
                unjudged.Add(item: $"{signature}: takes a span, so it is called by hand here or listed as naming no row");

                continue;
            } else {
                var arguments = parameters.Select(selector: parameter => {
                    var type = (parameter.ParameterType.IsByRef ? parameter.ParameterType.GetElementType()! : parameter.ParameterType);

                    return ((type == typeof(int)) ? (parameter.Name is "poolOrdinal" ? pool : row)
                        : ((type == typeof(StateInstanceHandle)) ? handle
                        : ((type == typeof(string)) ? (parameter.Name is "group" ? "turn" : "sealed")
                        : (type.IsValueType ? Activator.CreateInstance(type: type) : null))));
                }).ToArray();

                thrown = (Record.Exception(testCode: () => method.Invoke(obj: arena, parameters: arguments)) as TargetInvocationException)?.InnerException;
            }
            if (thrown is not StateFenceException) {
                unjudged.Add(item: $"{signature}: {(thrown?.GetType().Name ?? "answered")}");
            }
        }

        Assert.True(condition: (unjudged.Count == 0), userMessage: $"These members served a fenced arena's withheld row, or are unclassified:\n{string.Join(separator: '\n', values: unjudged)}");
    }
    // A write that changes a token domain's members is validated against every row keyed over it, so the relation check
    // judges each row it examines.
    [Fact]
    public void AWriteIntoATokenDomainIsJudgedWithItsZones() {
        var (arena, catalog) = Arrange();
        var changed = new bool[catalog.Count];

        changed[Ordinal(catalog: catalog, name: "deck")] = true;
        Assert.True(condition: arena.TryValidateRelations(changedRows: changed, reason: out _));
        _ = arena.ExchangeFence(fence: Fence(Seat));
        _ = Assert.Throws<StateFenceException>(testCode: () => arena.TryValidateRelations(changedRows: changed, reason: out _));
        Array.Clear(array: changed);
        changed[Ordinal(catalog: catalog, name: "cards")] = true;
        Assert.True(condition: arena.TryValidateRelations(changedRows: changed, reason: out _));
    }
}
