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
        public Dictionary<long, int> Counts { get; } = [];
        public int Count { get; private set; }

        public void Rebuild(ReadOnlySpan<long> values) {
            Counts.Clear();
            Count = 0;
            foreach (var value in values) { Add(value: value); }
        }
        public bool TryChange(bool removes, long removed, bool adds, long added) {
            if (removes) {
                Assert.True(condition: Counts.TryGetValue(key: removed, value: out var held) && (held > 0), userMessage: $"the mirror removed {removed}, which the fold does not hold");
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

        Assert.True(condition: outcome.TryFinite(out var value), userMessage: $"the program did not evaluate finite: {outcome}");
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

        for (var step = 0; (step < 600); ++step) {
            var cells = Cells(host: host, row: bag);
            var roll = (rng.NextUInt32() % 100U);
            // Mostly a small spread, and now and then a value far outside it, so the distribution's table re-anchors.
            var value = (((rng.NextUInt32() % 16U) == 0U) ? (long)(rng.NextUInt32() % 200U) : (long)(rng.NextUInt32() % 13U));
            var scope = "";

            if ((roll < 8) && (scopes.Count < 3)) {
                scopes.Push(item: arena.BeginScope());
                scope = "open";
            } else if ((roll < 16) && (scopes.Count > 0)) {
                if ((rng.NextUInt32() % 2U) == 0U) { arena.Commit(mark: scopes.Pop()); scope = "commit"; } else { arena.Rewind(mark: scopes.Pop()); scope = "rewind"; }
            } else if ((roll < 30) && (cells.Count < 30)) {
                Assert.True(condition: arena.TryMint(key: out _, name: TransformFixture.Name(value: $"c{minted++}"), reason: out var reason, rowOrdinal: bag, value: CellValue.Int(value: value)), userMessage: reason);
            } else if ((roll < 42) && (cells.Count > 0)) {
                Assert.True(condition: arena.TryRemove(key: cells[(int)(rng.NextUInt32() % (uint)cells.Count)].Key, reason: out var reason, rowOrdinal: bag), userMessage: reason);
            } else if (cells.Count > 0) {
                Assert.True(condition: arena.TryWrite(key: cells[(int)(rng.NextUInt32() % (uint)cells.Count)].Key, operand: value, reason: out var reason, rowOrdinal: bag, write: StateWriteKind.Set), userMessage: reason);
            }
            if (((rng.NextUInt32() % 3U) == 0U) && (scope.Length == 0)) {
                // Read only every few edits, so a sync meets several changes at once.
                continue;
            }
            var values = Cells(host: host, row: bag).ConvertAll(converter: cell => cell.Value).ToArray();
            var where = $"step {step} ({scopes.Count} open{((scope.Length > 0) ? $", {scope}" : "")}) over [{string.Join(separator: ", ", values: values)}]";

            if (mirror.Sync(arena: arena, fold: fold, time: host.Time) == ArenaRowSync.Changed) { ++changed; }
            var recount = new Dictionary<long, int>();

            foreach (var held in values) { recount[held] = (recount.GetValueOrDefault(key: held) + 1); }
            Assert.True(condition: (recount.Count == fold.Counts.Count) && recount.All(predicate: pair => (fold.Counts.GetValueOrDefault(key: pair.Key) == pair.Value)), userMessage: $"the mirrored multiset disagreed at {where}");

            var rebuilt = GeneratingFunction.FromBagDraw(drawCount: DrawCount, values: values);
            var greatest = ((values.Length == 0) ? 0L : (values.Max() * DrawCount));

            for (var sum = 0L; (sum <= greatest); sum += ((sum < 40L) ? 1L : (1L + (rng.NextUInt32() % 23U)))) {
                Assert.True(condition: arena.TryWrite(key: targetKey, operand: sum, reason: out var reason, rowOrdinal: target, write: StateWriteKind.Set), userMessage: reason);
                Assert.True(condition: ((long)rebuilt.CountAt(exponent: sum)) == Evaluate(host: host, kind: CellKind.Int, program: count), userMessage: $"bagOdds count at {sum} disagreed at {where}");
            }
            Assert.True(condition: rebuilt.RoundedExpectedValue() == Evaluate(host: host, kind: CellKind.Int, program: expected), userMessage: $"bagOdds expectedInt disagreed at {where}");
            Assert.True(condition: ((long)MultisetFingerprint.Empty(seed: FingerprintSeed).AddRange(elements: values).Value) == Evaluate(host: host, kind: CellKind.Int, program: fingerprint), userMessage: $"fingerprint disagreed at {where}");
        }
        // The incremental path carried most of the reads: changes outnumber rebuilds, and keys named by the change door
        // and the open scopes, not walks of the row, found part of them (a mint or removal is reported as the whole row).
        Assert.True(condition: (changed > 100) && (mirror.Changes > mirror.Rebuilds) && (mirror.Walks < changed), userMessage: $"{changed} reads changed in place, {mirror.Changes} changes, {mirror.Rebuilds} rebuilds, {mirror.Walks} walks");
    }
}
