using Puck.Maths;
using Xunit;

namespace Puck.State.Rules.Tests;

/// <summary>CONTRACT UNDER TEST: an aggregate kept by <see cref="ArenaRowMirror"/> (the <c>bagOdds</c> distribution,
/// the <c>fingerprint</c> product, and any <see cref="IArenaRowFold"/>) equals the same aggregate recomputed from the
/// row after every edit: value writes, mints and removals, unscoped or inside nested scopes that commit or rewind, read
/// while a scope is still open. The oracle is the from-scratch construction over the row's live numbers
/// (<see cref="GeneratingFunction.FromBagDraw(ReadOnlySpan{long}, int, NumberTheoreticTransformPlan?, long)"/>,
/// <see cref="MultisetFingerprint.AddRange(ReadOnlySpan{long})"/>, a recount), never the incremental path.</summary>
public sealed class IncrementalAggregateLawTests {
    private const int DrawCount = 3;
    private const ulong FingerprintSeed = 42UL;

    // A fold that keeps the multiset it was handed, so the law sees every change the mirror delivered.
    private sealed class MultisetFold : IArenaRowAnswer<int> {
        public int Count { get; private set; }
        public Dictionary<long, int> Counts { get; } = [];

        public void Rebuild(ReadOnlySpan<CellKey> keys, ReadOnlySpan<long> values) {
            Counts.Clear();
            Count = 0;
            foreach (var value in values) { Add(value: value); }
        }
        public bool TryChange(CellKey key, bool removes, long removed, bool adds, long added) {
            if (removes) {
                Assert.True(condition: (Counts.TryGetValue(key: removed, value: out var held) && (held > 0)), userMessage: $"the mirror removed {removed}, which the fold does not hold");
                if (held == 1) { _ = Counts.Remove(key: removed); } else { Counts[removed] = (held - 1); }
                Count--;
            }
            if (adds) { Add(value: added); }
            return true;
        }
        public int Answer() => Count;

        private void Add(long value) {
            Counts[value] = (Counts.GetValueOrDefault(key: value) + 1);
            Count++;
        }
    }

    private static CompiledProgram Compile(RuleCompileContext context, string infix, CellKind kind) {
        Assert.True(
            condition: ExpressionSpelling.TryParse(error: out var error, program: out var program, text: infix),
            userMessage: $"parse failed for '{infix}': {error}"
        );

        return ((CompiledProgram)RuleCompiler.CompileExpression(context: context, expression: program, kind: kind, ruleName: "test", verb: "eval"));
    }
    private static long Evaluate(CompiledProgram program, IStateReader host, CellKind kind) {
        var outcome = RuleExpressions.EvaluateDetached(kind: kind, program: program, reader: host);

        Assert.True(condition: outcome.TryFinite(raw: out var value), userMessage: $"the program did not evaluate finite: {outcome}");
        return value;
    }
    private static List<(CellKey Key, long Value)> Cells(ArenaEffectHost host, int row) {
        var cells = new List<(CellKey, long)>();
        var cursor = 0;
        var time = host.Time;

        while (host.Arena.TryNextLiveNumber(cursor: ref cursor, key: out var key, rowOrdinal: row, time: in time, value: out var value)) {
            cells.Add(item: (key, value));
        }
        return cells;
    }
    // One seeded edit of the row: open a scope (up to three deep), commit or rewind the innermost, mint, remove,
    // reorder, insert at a position, or write a cell. Returns what it did to the scopes, empty when it edited the row.
    private static string Edit(ArenaEffectHost host, int row, Stack<int> scopes, ref Pcg32XshRr rng, ref int minted, long value) {
        var arena = host.Arena;
        var cells = Cells(host: host, row: row);
        var roll = (rng.NextUInt32() % 100U);

        if ((roll < 8) && (scopes.Count < 3)) {
            scopes.Push(item: arena.BeginScope());
            return "open";
        }
        if ((roll < 16) && (scopes.Count > 0)) {
            if ((rng.NextUInt32() % 2U) == 0U) { arena.Commit(mark: scopes.Pop()); return "commit"; }
            arena.Rewind(mark: scopes.Pop());
            return "rewind";
        }
        if ((roll < 30) && (cells.Count < 30)) {
            Assert.True(condition: arena.TryMint(key: out _, name: TransformFixture.Name(value: $"c{minted++}"), reason: out var reason, rowOrdinal: row, value: CellValue.Int(value: value)), userMessage: reason);
        } else if ((roll < 42) && (cells.Count > 0)) {
            Assert.True(condition: arena.TryRemove(key: cells[((int)(rng.NextUInt32() % ((uint)cells.Count)))].Key, reason: out var reason, rowOrdinal: row), userMessage: reason);
        } else if ((roll < 47) && (cells.Count > 1)) {
            var order = Enumerable.Range(start: 0, count: cells.Count).ToArray();

            for (var at = (order.Length - 1); (at > 0); --at) {
                var swap = ((int)(rng.NextUInt32() % ((uint)(at + 1))));

                (order[at], order[swap]) = (order[swap], order[at]);
            }
            Assert.True(condition: arena.TryReorder(order: order, reason: out var reason, rowOrdinal: row), userMessage: reason);
        } else if ((roll < 51) && (cells.Count < 30)) {
            Assert.True(condition: arena.TryInsert(key: out _, name: TransformFixture.Name(value: $"c{minted++}"), position: ((int)(rng.NextUInt32() % ((uint)(cells.Count + 1)))), reason: out var reason, rowOrdinal: row, value: CellValue.Int(value: value)), userMessage: reason);
        } else if (cells.Count > 0) {
            Assert.True(condition: arena.TryWrite(key: cells[((int)(rng.NextUInt32() % ((uint)cells.Count)))].Key, operand: value, reason: out var reason, rowOrdinal: row, write: StateWriteKind.Set), userMessage: reason);
        }
        return "";
    }

    [Fact]
    public void MirroredAggregatesEqualTheirRecomputeAfterEveryEdit() {
        var section = new StateSection(
            Rows: [
                new StateRow(Name: TransformFixture.Name(value: "target"), Kind: CellKind.Int, Cells: [TransformFixture.Cell(key: "v", value: 0L)]),
                new StateRow(
                    Name: TransformFixture.Name(value: "bag"),
                    Kind: CellKind.Int,
                    Capacity: 32,
                    Cells: [
                        TransformFixture.Cell(key: "c0", value: 1L),
                        TransformFixture.Cell(key: "c1", value: 4L),
                        TransformFixture.Cell(key: "c2", value: 4L),
                        TransformFixture.Cell(key: "c3", value: 9L),
                    ]
                ),
            ]
        );
        var context = TransformFixture.Context(section: section);
        var host = TransformFixture.Host(context: context, section: section);
        var arena = host.Arena;
        var bag = TransformFixture.Ordinal(context: context, name: "bag");
        var target = TransformFixture.Ordinal(context: context, name: "target");
        var targetKey = arena.Keys.Intern(name: TransformFixture.Name(value: "v"));
        var count = Compile(context: context, infix: $"bagOdds(count, bag, {DrawCount}, target[v])", kind: CellKind.Int);
        var expected = Compile(context: context, infix: $"bagOdds(expectedInt, bag, {DrawCount})", kind: CellKind.Int);
        var fingerprint = Compile(context: context, infix: $"fingerprint(bag, {FingerprintSeed})", kind: CellKind.Int);
        var mirror = new ArenaRowMirror(rowOrdinal: bag);
        var fold = new MultisetFold();
        var rng = Pcg32XshRr.Create(state: 0x1A6C_0DD5_0002UL, stream: 5UL);
        var scopes = new Stack<int>();
        var minted = 4;
        var changed = 0;

        // A slot freed and taken again by a member of the same value in one commit: the slot's key is the only thing
        // that moved, so the member that joined is named by nothing but that key's own move.
        _ = mirror.Sync(arena: arena, fold: fold, time: host.Time);
        var retaken = arena.BeginScope();

        Assert.True(condition: arena.TryRemove(key: arena.Keys.Intern(name: TransformFixture.Name(value: "c1")), reason: out var removal, rowOrdinal: bag), userMessage: removal);
        Assert.True(condition: arena.TryMint(key: out _, name: TransformFixture.Name(value: "retaken"), reason: out var mint, rowOrdinal: bag, value: CellValue.Int(value: 4L)), userMessage: mint);
        arena.Commit(mark: retaken);
        _ = mirror.Sync(arena: arena, fold: fold, time: host.Time);
        Assert.True(condition: ((fold.Count == 4) && (fold.Counts.GetValueOrDefault(key: 4L) == 2)), userMessage: $"the retaken slot left the mirror holding {fold.Count} numbers");

        for (var step = 0; (step < 600); ++step) {
            // Mostly a small spread, and now and then a value far outside it, so the distribution's table re-anchors.
            var value = (((rng.NextUInt32() % 16U) == 0U) ? (long)(rng.NextUInt32() % 200U) : (long)(rng.NextUInt32() % 13U));
            var scope = Edit(host: host, minted: ref minted, rng: ref rng, row: bag, scopes: scopes, value: value);

            if (((rng.NextUInt32() % 3U) == 0U) && (scope.Length == 0)) {
                // Read only every few edits, so a sync meets several changes at once.
                continue;
            }
            var values = Cells(host: host, row: bag).ConvertAll(converter: cell => cell.Value).ToArray();
            var where = $"step {step} ({scopes.Count} open{((scope.Length > 0) ? $", {scope}" : "")}) over [{string.Join(separator: ", ", values: values)}]";

            if (mirror.Sync(arena: arena, fold: fold, time: host.Time) == ArenaRowSync.Changed) { ++changed; }
            var recount = new Dictionary<long, int>();

            foreach (var held in values) { recount[held] = (recount.GetValueOrDefault(key: held) + 1); }
            Assert.True(condition: ((recount.Count == fold.Counts.Count) && recount.All(predicate: pair => (fold.Counts.GetValueOrDefault(key: pair.Key) == pair.Value))), userMessage: $"the mirrored multiset disagreed at {where}");

            var rebuilt = GeneratingFunction.FromBagDraw(drawCount: DrawCount, values: values);
            var greatest = ((values.Length == 0) ? 0L : (values.Max() * DrawCount));

            for (var sum = 0L; (sum <= greatest); sum += ((sum < 40L) ? 1L : (1L + (rng.NextUInt32() % 23U)))) {
                Assert.True(condition: arena.TryWrite(key: targetKey, operand: sum, reason: out var reason, rowOrdinal: target, write: StateWriteKind.Set), userMessage: reason);
                Assert.True(condition: (((long)rebuilt.CountAt(exponent: sum)) == Evaluate(host: host, kind: CellKind.Int, program: count)), userMessage: $"bagOdds count at {sum} disagreed at {where}");
            }
            Assert.True(condition: (rebuilt.RoundedExpectedValue() == Evaluate(host: host, kind: CellKind.Int, program: expected)), userMessage: $"bagOdds expectedInt disagreed at {where}");
            Assert.True(condition: (((long)MultisetFingerprint.Empty(seed: FingerprintSeed).AddRange(elements: values).Value) == Evaluate(host: host, kind: CellKind.Int, program: fingerprint)), userMessage: $"fingerprint disagreed at {where}");
        }
        // The incremental path carried most of the reads: changes outnumber rebuilds, and the keys the change door and
        // the open scopes named, mints and removals among them, found most of them without a walk. What walks remain
        // are reads whose named keys outnumber the row's cells, where the walk is the cheaper way.
        Assert.True(condition: ((changed > 100) && (mirror.Changes > mirror.Rebuilds) && ((mirror.Walks * 5) < changed)), userMessage: $"{changed} reads changed in place, {mirror.Changes} changes, {mirror.Rebuilds} rebuilds, {mirror.Walks} walks");
    }

    // 2^59: a member past 15 in magnitude overflows its scaled score (a fault), and a few large members of one sign
    // carry a sum's prefix out of the carrier, so the sum meets values, refusals and order-dependent refusals.
    private const long Scale = 576460752303423488L;

    // The ordered walk over the members in the row's order, written out here as the documented semantics: a sum refuses
    // where a prefix leaves the carrier, a fault anywhere is the fold's, and a choice keeps the first member on a tie.
    private static Outcome Walk(long[] members, Func<long, long?> score, ExpressionOp operation) {
        var choosing = (operation is ExpressionOp.ArgMinimum or ExpressionOp.ArgMaximum);
        var accumulator = ((Int128)((operation == ExpressionOp.All) ? 1 : 0));
        long? best = null;

        foreach (var member in members) {
            if (score(arg: member) is not { } applied) { return Outcome.Faulted(why: ExpressionFault.Domain); }
            if (choosing) {
                if ((best is null) || ((operation == ExpressionOp.ArgMinimum) ? (applied < best) : (applied > best))) {
                    best = applied;
                    accumulator = member;
                }
                continue;
            }
            switch (operation) {
                case ExpressionOp.All: if (applied == 0L) { return Outcome.Finite(raw: 0L); } break;
                case ExpressionOp.Any: if (applied != 0L) { return Outcome.Finite(raw: 1L); } break;
                case ExpressionOp.Count: accumulator += ((applied != 0L) ? 1 : 0); break;
                default:
                    accumulator += applied;
                    if ((accumulator < long.MinValue) || (accumulator > long.MaxValue)) { return Outcome.Faulted(why: ExpressionFault.Domain); }
                    break;
            }
        }
        return ((choosing && (best is null)) ? Outcome.Absent : Outcome.Finite(raw: ((long)accumulator)));
    }
    private static long? Scaled(long member) {
        var wide = (((Int128)member) * Scale);

        return (((wide < long.MinValue) || (wide > long.MaxValue)) ? null : (long)wide);
    }

    /// <summary>CONTRACT UNDER TEST: a row fold whose body reads only its member (kept by its changes) answers what the
    /// ordered walk over the row answers after every edit, its refusals and absences included: a sum that overflows
    /// only in some prefix, a score that faults, and a choice tied between different members.</summary>
    [Fact]
    public void KeptFoldsEqualTheOrderedWalkAfterEveryEdit() {
        var section = new StateSection(
            Rows: [
                new StateRow(Name: TransformFixture.Name(value: "target"), Kind: CellKind.Int, Cells: [TransformFixture.Cell(key: "v", value: 5L)]),
                new StateRow(
                    Name: TransformFixture.Name(value: "bag"),
                    Kind: CellKind.Int,
                    Capacity: 32,
                    Cells: [TransformFixture.Cell(key: "c0", value: 1L), TransformFixture.Cell(key: "c1", value: -4L), TransformFixture.Cell(key: "c2", value: 6L)]
                ),
            ]
        );
        var context = TransformFixture.Context(section: section);
        var host = TransformFixture.Host(context: context, section: section);
        var bag = TransformFixture.Ordinal(context: context, name: "bag");
        var folds = new (string Infix, ExpressionOp Operation, Func<long, long?> Score)[] {
            ($"sum(bag, x -> x * {Scale})", ExpressionOp.Sum, Scaled),
            ("sum(bag, x -> x * 3 - 7)", ExpressionOp.Sum, static x => ((x * 3) - 7)),
            ("count(bag, x -> x > 5)", ExpressionOp.Count, static x => ((x > 5) ? 1 : 0)),
            ("all(bag, x -> x != 0)", ExpressionOp.All, static x => ((x != 0) ? 1 : 0)),
            ("any(bag, x -> x > 10)", ExpressionOp.Any, static x => ((x > 10) ? 1 : 0)),
            ("argmin(bag, x -> (x - 2) * (x - 2))", ExpressionOp.ArgMinimum, static x => ((x - 2) * (x - 2))),
            ("argmax(bag, x -> (x - 2) * (x - 2))", ExpressionOp.ArgMaximum, static x => ((x - 2) * (x - 2))),
            ($"argmax(bag, x -> x * {Scale})", ExpressionOp.ArgMaximum, Scaled),
            // A body that reads another row is walked in order every time; it stands beside the kept ones as a control.
            ("count(bag, x -> x > target[v])", ExpressionOp.Count, static x => ((x > 5) ? 1 : 0)),
        };
        var programs = Array.ConvertAll(array: folds, converter: fold => Compile(context: context, infix: fold.Infix, kind: CellKind.Int));
        var rng = Pcg32XshRr.Create(state: 0x1A6C_0DD5_0003UL, stream: 7UL);
        var scopes = new Stack<int>();
        var minted = 3;
        var outcomes = new HashSet<string>();

        for (var step = 0; (step < 800); ++step) {
            // Mostly members of either sign that score without overflow, and now and then one that faults when scaled.
            var value = (((rng.NextUInt32() % 20U) == 0U) ? 40L : (((long)(rng.NextUInt32() % 25U)) - 12L));
            var scope = Edit(host: host, minted: ref minted, rng: ref rng, row: bag, scopes: scopes, value: value);

            if (((rng.NextUInt32() % 3U) == 0U) && (scope.Length == 0)) { continue; }
            var members = Cells(host: host, row: bag).ConvertAll(converter: cell => cell.Value).ToArray();
            var where = $"step {step} ({scopes.Count} open{((scope.Length > 0) ? $", {scope}" : "")}) over [{string.Join(separator: ", ", values: members)}]";

            for (var index = 0; (index < folds.Length); ++index) {
                var expected = Walk(members: members, operation: folds[index].Operation, score: folds[index].Score);
                var actual = RuleExpressions.EvaluateDetached(kind: CellKind.Int, program: programs[index], reader: host);

                Assert.True(condition: expected.Equals(other: actual), userMessage: $"'{folds[index].Infix}' answered {actual} where the walk answers {expected} at {where}");
                _ = outcomes.Add(item: $"{folds[index].Operation}:{expected.Case}");
            }
        }
        // The edits reached every case each fold can answer: values and refusals for the sums, and values for the rest.
        Assert.True(condition: (outcomes.Contains(item: "Sum:Faulted") && outcomes.Contains(item: "Sum:Finite") && outcomes.Contains(item: "ArgMaximum:Faulted")), userMessage: string.Join(separator: ", ", values: outcomes));
    }

    private sealed class SumFold : IArenaRowAnswer<long> {
        private long m_sum;

        public void Rebuild(ReadOnlySpan<CellKey> keys, ReadOnlySpan<long> values) {
            m_sum = 0L;
            foreach (var value in values) { m_sum += value; }
        }
        public bool TryChange(CellKey key, bool removes, long removed, bool adds, long added) {
            if (removes) { m_sum -= removed; }
            if (adds) { m_sum += added; }
            return true;
        }
        public long Answer() => m_sum;
    }

    private static long Walked(ArenaEffectHost host, int row) => Cells(host: host, row: row).Sum(selector: static cell => cell.Value);

    [Fact]
    public void KeptDistributionsFollowTransfersUndoAndRestoredImages() {
        const string Group = "turn";
        var leftRow = new StateRow(Name: TransformFixture.Name(value: "left"), Kind: CellKind.Int, Capacity: 8,
            Cells: [TransformFixture.Cell(key: "a", value: 1L), TransformFixture.Cell(key: "b", value: 2L)]);
        var rightRow = new StateRow(Name: TransformFixture.Name(value: "right"), Kind: CellKind.Int, Capacity: 8,
            Cells: [TransformFixture.Cell(key: "c", value: 5L), TransformFixture.Cell(key: "d", value: 10L)]);
        var section = new StateSection(Rows: [leftRow, rightRow]);
        var context = TransformFixture.Context(section: section);
        var host = TransformFixture.Host(context: context, section: section);
        var arena = host.Arena;
        int[] rows = [TransformFixture.Ordinal(context: context, name: "left"), TransformFixture.Ordinal(context: context, name: "right")];
        var selected = rows.ToHashSet();
        var kept = rows.Select(selector: row => new BagDrawDistribution(drawCount: 2, rowOrdinal: row)).ToArray();
        var rng = Pcg32XshRr.Create(state: 0x2E57_0715_143FUL, stream: 11UL);

        Check();
        for (var trial = 0; (trial < 48); trial++) {
            arena.ConfigureUndo(plans: [new ArenaUndoPlan(Depth: 1, Name: Group, Rows: rows)]);
            var image = arena.CaptureScope(rows: selected);
            var from = ((int)(rng.NextUInt32() & 1U));
            var candidates = Cells(host: host, row: rows[from]);
            var member = candidates[((int)(rng.NextUInt32() % ((uint)candidates.Count)))].Key;

            arena.BeginUndoTurn(group: Group);
            arena.BeginUndoPass(group: Group);
            var mark = arena.BeginScope();

            Assert.True(condition: arena.TryTransfer(fromOrdinal: rows[from], toOrdinal: rows[(1 - from)], key: member,
                insertFirst: ((rng.NextUInt32() & 1U) == 0U), reason: out var reason), userMessage: reason);
            Check();
            var value = (20L + (rng.NextUInt32() % 50U));

            Assert.True(condition: arena.TryWrite(rowOrdinal: rows[(1 - from)], key: member, operand: value, write: StateWriteKind.Set,
                reason: out reason), userMessage: reason);
            arena.Commit(mark: mark);
            arena.EndUndoPass(group: Group);
            arena.CommitUndoTurn(group: Group);
            Check();

            if ((rng.NextUInt32() & 1U) == 0U) {
                Assert.True(condition: arena.TryRewindGroup(group: Group, reason: out reason), userMessage: reason);
            } else {
                arena.RestoreScope(image: image);
            }
            Check();

            var capacity = (8 + (trial % 2));
            var relayout = new StateSection(Rows: [leftRow with { Capacity = capacity }, rightRow with { Capacity = capacity }]);

            Assert.True(condition: arena.TryRelayout(catalog: StateCatalog.Compile(section: relayout), section: relayout, time: host.Time,
                reason: out reason), userMessage: reason);
            Check();
        }

        void Check() {
            for (var index = 0; (index < rows.Length); index++) {
                var values = Cells(host: host, row: rows[index]).Select(selector: cell => cell.Value).ToArray();
                var expected = GeneratingFunction.FromBagDraw(values: values, drawCount: 2);

                Assert.Equal(expected: expected, actual: kept[index].Read(arena: arena, time: host.Time, scratch: arena.Scratch));
            }
        }
    }
    [Fact]
    public void DrawingNothingDoesNotBuildATableOverTheBagValueRange() {
        var section = new StateSection(Rows: [new StateRow(Name: TransformFixture.Name(value: "bag"), Kind: CellKind.Int,
            Cells: [TransformFixture.Cell(key: "a", value: long.MinValue), TransformFixture.Cell(key: "b", value: long.MaxValue)])]);
        var context = TransformFixture.Context(section: section);
        var host = TransformFixture.Host(context: context, section: section);
        var count = Compile(context: context, infix: "bagOdds(count, bag, 0, 0)", kind: CellKind.Int);

        Assert.Equal(expected: 1L, actual: Evaluate(host: host, kind: CellKind.Int, program: count));
    }
    /// <summary>CONTRACT UNDER TEST: a cell a projection import writes outside every scope is reported under the key the
    /// slot holds once the import lands: a slot whose key is replaced names the key that left and the one that joined,
    /// and a free slot taken names the key that joined, so a kept fold over the row answers what the walk answers.</summary>
    [Fact]
    public void AProjectionImportNamesTheKeysItInstalls() {
        var section = new StateSection(Rows: [new StateRow(Name: TransformFixture.Name(value: "bag"), Kind: CellKind.Int, Capacity: 4, Cells: [])]);
        var context = TransformFixture.Context(section: section);
        var host = TransformFixture.Host(context: context, section: section);
        var arena = host.Arena;
        var bag = TransformFixture.Ordinal(context: context, name: "bag");
        var sum = Compile(context: context, infix: "sum(bag, x -> x)", kind: CellKind.Int);
        var moves = new List<ArenaCellMove>();
        var place = -1L;

        arena.BeginProjectionRow(count: 2, rowOrdinal: bag);
        arena.ImportProjectionCell(image: new ArenaCellImage(Key: TransformFixture.Name(value: "a"), Value: CellValue.Int(value: 7L)), position: 0, rowOrdinal: bag);
        Assert.Equal(expected: 7L, actual: Walked(host: host, row: bag));
        Assert.Equal(expected: 7L, actual: Evaluate(host: host, kind: CellKind.Int, program: sum));
        _ = arena.TryReadCellMoves(into: moves, place: ref place);

        arena.ImportProjectionCell(image: new ArenaCellImage(Key: TransformFixture.Name(value: "b"), Value: CellValue.Int(value: 11L)), position: 0, rowOrdinal: bag);
        Assert.Equal(expected: 11L, actual: Walked(host: host, row: bag));
        Assert.Equal(expected: 11L, actual: Evaluate(host: host, kind: CellKind.Int, program: sum));

        arena.ImportProjectionCell(image: new ArenaCellImage(Key: TransformFixture.Name(value: "c"), Value: CellValue.Int(value: 5L)), position: 1, rowOrdinal: bag);
        Assert.Equal(expected: 16L, actual: Walked(host: host, row: bag));
        Assert.Equal(expected: 16L, actual: Evaluate(host: host, kind: CellKind.Int, program: sum));

        Assert.True(condition: arena.TryReadCellMoves(into: moves, place: ref place));
        var members = moves.Where(predicate: static move => (move.Kind == ArenaCellMoveKind.Member)).Select(selector: move => (move.Key.IsValid ? arena.Keys[move.Key].Value : "(none)")).ToHashSet();

        Assert.True(condition: members.SetEquals(other: ["a", "b", "c"]), userMessage: $"the member moves named [{string.Join(separator: ", ", values: members)}]");
    }
    /// <summary>CONTRACT UNDER TEST: a kept fold over a row whose clock nests on another answers what the walk answers
    /// after the parent alone is reloaded at the same tick, which moves the parent's line and so every nested value,
    /// though nothing of the nested row's own storage moved.</summary>
    [Fact]
    public void AFoldOverANestedClockFollowsItsParentsReload() {
        var parent = new StateRow(
            Name: TransformFixture.Name(value: "parent"),
            Kind: CellKind.Int,
            Advance: new StateAdvance(PerSecondNumerator: 1L, PerSecondDenominator: 1L),
            Cells: [new StateCell(Key: StateRow.SlotKey, Value: CellValue.Int(value: 0L))]
        );
        var section = new StateSection(Rows: [
            parent,
            new StateRow(
                Name: TransformFixture.Name(value: "child"),
                Kind: CellKind.Int,
                Advance: new StateAdvance(PerSecondNumerator: 1L, PerSecondDenominator: 1L, By: "parent"),
                Cells: [new StateCell(Key: StateRow.SlotKey, Value: CellValue.Int(value: 0L))]
            ),
        ]);
        var context = TransformFixture.Context(section: section);
        var host = TransformFixture.Host(context: context, section: section);
        var child = TransformFixture.Ordinal(context: context, name: "child");
        var sum = Compile(context: context, infix: "sum(child, x -> x)", kind: CellKind.Int);

        host.Advance(engineTick: FixedTickConversion.TicksPerSecond, tick: 30UL);
        Assert.Equal(expected: 1L, actual: Walked(host: host, row: child));
        Assert.Equal(expected: 1L, actual: Evaluate(host: host, kind: CellKind.Int, program: sum));

        Assert.True(condition: host.Arena.TryLoad(reason: out var reason, rows: [parent], time: host.Time), userMessage: reason);
        Assert.Equal(expected: Walked(host: host, row: child), actual: Evaluate(host: host, kind: CellKind.Int, program: sum));
    }

    // Rows read first by many threads at once, each fold on its own row, so their first reads meet; repeated over fresh
    // arenas, since a lost race shows only some of the time.
    private const int RacingRows = 16;
    private const int RaceTrials = 200;

    private static void Race(int threads, Action<int> read) {
        using var start = new Barrier(participantCount: threads);
        var failure = ((Exception?)null);
        var running = Enumerable.Range(count: threads, start: 0).Select(selector: index => new Thread(start: () => {
            try {
                start.SignalAndWait();
                read(obj: index);
            } catch (Exception caught) {
                _ = Interlocked.CompareExchange(comparand: null, location1: ref failure, value: caught);
            }
        })).ToArray();

        foreach (var thread in running) { thread.Start(); }
        foreach (var thread in running) { thread.Join(); }
        if (failure is not null) { throw new InvalidOperationException(innerException: failure, message: "a racing read failed"); }
    }

    /// <summary>CONTRACT UNDER TEST: folds on different rows whose first reads run at once each register their row with
    /// the arena's move feed, so a later write to any of them reaches its fold.</summary>
    [Fact]
    public void FoldsFirstReadAtOnceEachHearTheirRow() {
        var section = new StateSection(Rows: Enumerable.Range(count: RacingRows, start: 0).Select(selector: index => new StateRow(
            Name: TransformFixture.Name(value: $"r{index}"),
            Kind: CellKind.Int,
            Capacity: 4,
            Cells: [TransformFixture.Cell(key: "a", value: index), TransformFixture.Cell(key: "b", value: 1L)]
        )).ToArray());
        var context = TransformFixture.Context(section: section);
        var rows = Enumerable.Range(count: RacingRows, start: 0).Select(selector: index => TransformFixture.Ordinal(context: context, name: $"r{index}")).ToArray();

        for (var trial = 0; (trial < RaceTrials); ++trial) {
            var host = TransformFixture.Host(context: context, section: section);
            var arena = host.Arena;
            var time = host.Time;
            var key = arena.Keys.Intern(name: TransformFixture.Name(value: "a"));
            var aggregates = Array.ConvertAll(array: rows, converter: row => new ArenaRowAggregate<SumFold, long>(create: static () => new SumFold(), rowOrdinal: row));

            Race(read: index => aggregates[index].Read(arena: arena, scratch: Puck.Abstractions.Memory.ScratchContext.OfThread, time: in time), threads: RacingRows);
            for (var index = 0; (index < RacingRows); ++index) {
                Assert.True(condition: arena.TryWrite(key: key, operand: (100L + index), reason: out var reason, rowOrdinal: rows[index], write: StateWriteKind.Set), userMessage: reason);
            }
            for (var index = 0; (index < RacingRows); ++index) {
                Assert.True(condition: (Walked(host: host, row: rows[index]) == aggregates[index].Read(arena: arena, scratch: Puck.Abstractions.Memory.ScratchContext.OfThread, time: in time)), userMessage: $"row r{index} answered stale in trial {trial}");
            }
        }
    }
    /// <summary>CONTRACT UNDER TEST: readers walking a linked row at once, none having walked it before, each read the
    /// row's members in order, and leave the row's positions as a later reader finds them.</summary>
    [Fact]
    public void ReadersWalkingAColdLinkedRowAtOnceReadItsOrder() {
        const int Members = 40;
        var section = new StateSection(Rows: [new StateRow(Name: TransformFixture.Name(value: "bag"), Kind: CellKind.Int, Capacity: 48, Cells: [])]);
        var context = TransformFixture.Context(section: section);
        var bag = TransformFixture.Ordinal(context: context, name: "bag");
        var expected = Enumerable.Range(count: Members, start: 0).Select(selector: static index => ((long)index)).ToArray();

        for (var trial = 0; (trial < RaceTrials); ++trial) {
            var host = TransformFixture.Host(context: context, section: section);
            var walks = new long[8][];

            // Members appended at the tail: no write reads an interior position, so no reader has derived the positions.
            for (var index = 0; (index < Members); ++index) {
                Assert.True(condition: host.Arena.TryMint(key: out _, name: TransformFixture.Name(value: $"c{index}"), reason: out var reason, rowOrdinal: bag, value: CellValue.Int(value: index)), userMessage: reason);
            }

            Race(read: index => walks[index] = Cells(host: host, row: bag).ConvertAll(converter: static cell => cell.Value).ToArray(), threads: walks.Length);
            for (var index = 0; (index < walks.Length); ++index) {
                Assert.True(condition: walks[index].SequenceEqual(second: expected), userMessage: $"reader {index} walked [{string.Join(separator: ", ", values: walks[index])}] in trial {trial}");
            }
            Assert.True(condition: Cells(host: host, row: bag).ConvertAll(converter: static cell => cell.Value).SequenceEqual(second: expected), userMessage: $"the row walked out of order after trial {trial}");
        }
    }
}
