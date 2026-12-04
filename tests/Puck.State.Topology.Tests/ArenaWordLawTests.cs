using Puck.Testing;
using Xunit;

namespace Puck.State.Topology.Tests;

/// <summary>CONTRACT UNDER TEST: the arena-facing board reads and pattern words answer off the arena's own columns
/// exactly what the span kernels answer off a caller's scratch — an ordered row's cells in pile order, the same
/// cells read through an attribute row, a ring's slots oldest push first, a lattice's cells in topology order, and
/// a ray walked from one cell. A board query addressing another topology refuses by name.</summary>
public sealed class ArenaWordLawTests {
    private static StateArena Seeded() {
        var (_, arena) = TopologyArenaFixture.Build();

        for (var cell = 0; (cell < TopologyArenaFixture.BoardCells); cell++) {
            Assert.True(
                condition: arena.TryWriteBoardCell(
                    cell: cell,
                    reason: out var reason,
                    rowOrdinal: TopologyArenaFixture.Board,
                    value: (cell % 3),
                    write: StateWriteKind.Set
                ),
                userMessage: reason
            );
        }

        return arena;
    }

    [Fact]
    public void AnOrderedRowsWordIsItsCellsInPileOrder() {
        var (catalog, arena) = TopologyArenaFixture.Build();
        // The pile's own cells are membership, so its order shows in the keys: the attribute row reads them back.
        int[] members = [2, 0, 1, 3];

        for (var index = 0; (index < members.Length); index++) {
            Assert.True(condition: arena.TryMint(
                key: out _,
                name: TopologyArenaFixture.Name(value: $"t{members[index]}"),
                reason: out var reason,
                rowOrdinal: TopologyArenaFixture.Pile,
                value: CellValue.Bool(value: true)
            ), userMessage: reason);
        }

        var buffer = new long[16];

        Assert.Equal(
            actual: arena.ReadWord(
                time: ArenaTime.Origin,
                rowOrdinal: TopologyArenaFixture.Pile,
                word: buffer
            ).ToArray(),
            expected: [1L, 1L, 1L, 1L]
        );

        var tail = arena.ReadWord(
            time: ArenaTime.Origin,
            rowOrdinal: TopologyArenaFixture.Pile,
            start: 2,
            word: buffer
        );

        Assert.Equal(
            actual: tail.Length,
            expected: 2
        );
        Assert.Equal(
            actual: tail.ToArray(),
            expected: [1L, 1L]
        );

        // The same pile read through the attribute row is that row's value for each of the pile's keys, in pile order.
        var through = arena.ReadWord(
            time: ArenaTime.Origin,
            attributeOrdinal: TopologyArenaFixture.Attribute,
            rowOrdinal: TopologyArenaFixture.Pile,
            word: buffer
        );

        Assert.Equal(
            actual: through.ToArray(),
            expected: [2L, 0L, 1L, 3L]
        );
        Assert.True(condition: arena.TryWrite(
            key: catalog.Keys.Intern(name: TopologyArenaFixture.Name(value: "t2")),
            operand: 9L,
            reason: out _,
            rowOrdinal: TopologyArenaFixture.Attribute,
            write: StateWriteKind.Set
        ));
        Assert.Equal(
            actual: arena.ReadWord(
                time: ArenaTime.Origin,
                attributeOrdinal: TopologyArenaFixture.Attribute,
                rowOrdinal: TopologyArenaFixture.Pile,
                word: buffer
            )[0],
            expected: 9L
        );
    }
    [Fact]
    public void ARingsWordRunsFromTheOldestLivePushToTheNewest() {
        var (_, arena) = TopologyArenaFixture.Build();
        var buffer = new long[16];

        Assert.Equal(
            actual: arena.ReadWord(
                time: ArenaTime.Origin,
                rowOrdinal: TopologyArenaFixture.History,
                word: buffer
            ).Length,
            expected: 0
        );

        for (var value = 1L; (value <= 6L); value++) {
            Assert.True(condition: arena.TryPush(
                reason: out var reason,
                rowOrdinal: TopologyArenaFixture.History,
                value: value
            ), userMessage: reason);
        }

        var ring = arena.ReadWord(
            time: ArenaTime.Origin,
            rowOrdinal: TopologyArenaFixture.History,
            start: 2,
            word: buffer
        );

        // A ring reads its whole live span whatever start it is handed.
        Assert.Equal(
            actual: ring.ToArray(),
            expected: [3L, 4L, 5L, 6L]
        );
    }
    [Fact]
    public void ALatticesWordAndItsRayReadTheSameCellsTheSpanKernelDoes() {
        var arena = Seeded();
        var topology = arena.Layout[TopologyArenaFixture.Board].Topology;

        Assert.NotNull(@object: topology);

        var scratch = new long[TopologyArenaFixture.BoardCells];

        Assert.True(condition: arena.TryReadBoard(
            rowOrdinal: TopologyArenaFixture.Board,
            values: scratch
        ));

        var buffer = new long[TopologyArenaFixture.BoardCells];

        Assert.Equal(
            actual: arena.ReadWord(
                time: ArenaTime.Origin,
                rowOrdinal: TopologyArenaFixture.Board,
                word: buffer
            ).ToArray(),
            expected: scratch
        );

        var direction = topology!.Direction("E");
        var cells = new int[TopologyArenaFixture.BoardCells];
        Assert.True(ArenaBoards.TryReadRay(arena, TopologyArenaFixture.Board, 0, direction, buffer, out var ray, out var reason, cells), reason);
        Assert.Equal(new[] { 1, 2, 3 }, cells[..ray.Length]);
        Assert.Equal(new[] { 1L, 2L, 0L }, ray.ToArray());

        // A ray steps in one of the topology's directions, so no ray reads the word a row read answers.
        Assert.False(condition: ArenaBoards.TryReadRay(
            arena: arena,
            direction: -1,
            origin: 0,
            ray: out _,
            reason: out var refusal,
            rowOrdinal: TopologyArenaFixture.Board,
            word: buffer
        ));
        Assert.Contains(
            actualString: refusal,
            expectedSubstring: "direction ordinal"
        );
    }
    [Fact]
    public void ArenaRaysRefuseHostOwnedLattices() {
        var section = TopologyArenaFixture.Section();
        var rows = section.Rows!.ToArray();
        var board = TopologyArenaFixture.Board;
        rows[board] = rows[board] with { HostOwned = true };
        var (_, arena) = TopologyArenaFixture.Build(section with { Rows = rows });
        var topology = arena.Layout[board].Topology!;
        var east = topology.Direction("E");
        var attacks = new BoardAttacksQuery(topology, 1L, 2L, [east]);

        Assert.False(ArenaBoards.TryReadRay(arena, board, 0, east, new long[topology.CellCount], out _, out _));
        Assert.False(ArenaBoards.TryQuery(arena, board, attacks, 0, default, out _, out _));
    }
    [Fact]
    public void ABoardsValuePlanesAnswerWhatItsCellsHoldThroughWritesRewindsAndCommits() {
        var section = TopologyArenaFixture.Section();
        var rows = section.Rows!.ToArray();
        var board = TopologyArenaFixture.Board;
        rows[board] = rows[board] with { Min = -2L, Max = 5L };
        var (_, arena) = TopologyArenaFixture.Build(section with { Rows = rows });
        var topology = arena.Layout[board].Topology!;
        var scratch = new long[TopologyArenaFixture.BoardCells];

        void Agree(string stage) {
            Assert.True(arena.TryReadBoard(board, scratch));
            for (var lower = -4L; lower <= 7L; lower++) {
                for (var upper = (lower - 1L); upper <= 7L; upper++) {
                    var words = new ulong[topology.CellWords];
                    Assert.True(arena.TryReadBoardPlanes(board, lower, upper, words), stage);
                    var planes = words[0];
                    var expected = BoardQueries.Evaluate(new BoardMaskQuery(topology, lower, upper), scratch, arena.Layout[board].Empty, 0);
                    Assert.True(expected == (long)planes, $"{stage}: {lower}..{upper} planes {planes:X} cells {expected:X}");
                }
            }
        }
        void Write(int cell, long value) {
            Assert.True(arena.TryWriteBoardCell(board, cell, value, StateWriteKind.Set, out var reason), reason);
        }

        Agree(stage: "empty");
        for (var cell = 0; cell < TopologyArenaFixture.BoardCells; cell++) {
            Write(cell, (cell % 8) - 2);
        }
        Agree(stage: "written");

        var mark = arena.BeginScope();
        Write(3, 5);
        Write(4, -2);
        Write(3, 0);
        Agree(stage: "in scope");
        arena.Rewind(mark);
        Agree(stage: "rewound");

        mark = arena.BeginScope();
        Write(7, 4);
        arena.Commit(mark);
        Agree(stage: "committed");
    }
    [Fact]
    public void ABoardQueryOverAnArenaRowAnswersWhatTheSpanKernelAnswers() {
        var arena = Seeded();
        var topology = arena.Layout[TopologyArenaFixture.Board].Topology!;
        var query = new BoardMaskQuery(
            lower: 0L,
            topology: topology,
            upper: 0L
        );
        var scratch = new long[TopologyArenaFixture.BoardCells];

        Assert.True(condition: arena.TryReadBoard(
            rowOrdinal: TopologyArenaFixture.Board,
            values: scratch
        ));
        Assert.True(condition: ArenaBoards.TryQuery(
            arena: arena,
            query: query,
            reason: out var reason,
            result: out var result,
            rowOrdinal: TopologyArenaFixture.Board,
            source: 0,
            values: new long[TopologyArenaFixture.BoardCells]
        ), userMessage: reason);
        Assert.Equal(
            actual: result,
            expected: BoardQueries.Evaluate(
                empty: arena.Layout[TopologyArenaFixture.Board].Empty,
                query: query,
                source: 0,
                values: scratch
            )
        );
        Assert.False(condition: ArenaBoards.TryQuery(
            arena: arena,
            query: query,
            reason: out var refusal,
            result: out _,
            rowOrdinal: TopologyArenaFixture.Pile,
            source: 0,
            values: new long[TopologyArenaFixture.BoardCells]
        ));
        Assert.Contains(
            actualString: refusal,
            expectedSubstring: "lattice"
        );
    }
    [Fact]
    public void ANumberReadAnswersOnlyForANumericCellThatIsPresent() {
        var (catalog, arena) = TopologyArenaFixture.Build();
        var time = ArenaTime.Origin;

        Assert.False(condition: arena.TryReadRawAt(position: 0, raw: out var absent, rowOrdinal: TopologyArenaFixture.Pile));
        Assert.False(condition: arena.TryReadLiveNumberAt(position: 0, rowOrdinal: TopologyArenaFixture.Pile, time: time, value: out var absentLive));
        Assert.Equal(actual: absent, expected: 0L);
        Assert.Equal(actual: absentLive, expected: 0L);
        Assert.True(condition: arena.TryMint(
            key: out var key,
            name: TopologyArenaFixture.Name(value: "t7"),
            reason: out _,
            rowOrdinal: TopologyArenaFixture.Pile,
            value: CellValue.Bool(value: true)
        ));
        Assert.True(condition: arena.TryReadLiveNumber(key: key, rowOrdinal: TopologyArenaFixture.Pile, time: time, value: out var keyed));
        Assert.True(condition: arena.TryReadLiveNumberAt(position: 0, rowOrdinal: TopologyArenaFixture.Pile, time: time, value: out var positioned));
        Assert.True(condition: arena.TryReadRawAt(position: 0, raw: out var stored, rowOrdinal: TopologyArenaFixture.Pile));
        Assert.Equal(actual: new long[] { keyed, positioned, stored }, expected: new long[] { 1L, 1L, 1L });
        Assert.False(condition: arena.TryReadLiveNumber(
            key: catalog.Keys.Intern(name: TopologyArenaFixture.Name(value: "t8")),
            rowOrdinal: TopologyArenaFixture.Pile,
            time: time,
            value: out _
        ));
    }
}
