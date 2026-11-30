using Xunit;

namespace Puck.State.Rules.Tests;

public sealed class FiniteConstraintLawTests {
    [Fact]
    public void TriangleColoringAgreesWithExhaustiveEnumeration() {
        // Distinct colors on every edge, including a cycle that local propagation cannot decide.
        ulong[] distinct = [0b110, 0b101, 0b011];
        var plan = new FiniteConstraintPlan(
            domains: [0b111, 0b111, 0b111],
            relations: [new(0, 1, distinct), new(1, 2, distinct), new(2, 0, distinct)]
        );
        Span<int> assignment = stackalloc int[3];
        Span<int> repeat = stackalloc int[3];
        Span<ulong> masks = stackalloc ulong[3];

        for (ulong a = 0; a < 8; a++) {
            for (ulong b = 0; b < 8; b++) {
                for (ulong c = 0; c < 8; c++) {
                    masks[0] = a;
                    masks[1] = b;
                    masks[2] = c;
                    assignment.Fill(-1);
                    var exists = false;

                    for (var x = 0; x < 3; x++) {
                        for (var y = 0; y < 3; y++) {
                            for (var z = 0; z < 3; z++) {
                                exists |= (x != y && y != z && x != z &&
                                    (a & (1UL << x)) != 0 && (b & (1UL << y)) != 0 && (c & (1UL << z)) != 0);
                            }
                        }
                    }

                    var result = plan.Solve(restrictions: masks, assignment: assignment, workLimit: 1_000, workUsed: out var used);

                    Assert.Equal(exists ? FiniteConstraintResult.Solved : FiniteConstraintResult.Unsatisfiable, result);
                    if (!exists) {
                        Assert.True(assignment.SequenceEqual([-1, -1, -1]));
                        continue;
                    }

                    Assert.True(assignment[0] != assignment[1] && assignment[1] != assignment[2] && assignment[0] != assignment[2]);
                    for (var i = 0; i < 3; i++) {
                        Assert.NotEqual(0UL, masks[i] & (1UL << assignment[i]));
                    }

                    Assert.Equal(result, plan.Solve(restrictions: masks, assignment: repeat, workLimit: used, workUsed: out var usedAgain));
                    Assert.Equal(used, usedAgain);
                    Assert.True(assignment.SequenceEqual(repeat));
                    repeat.Fill(-1);
                    Assert.Equal(FiniteConstraintResult.WorkLimit,
                        plan.Solve(restrictions: masks, assignment: repeat, workLimit: used - 1, workUsed: out var shortUsed));
                    Assert.Equal(used - 1, shortUsed);
                    Assert.True(repeat.SequenceEqual([-1, -1, -1]));
                }
            }
        }
    }

    [Fact]
    public void AsymmetricSupportsAreCopiedAndReversedIncludingBit63() {
        const ulong High = 1UL << 63;
        ulong[] allowed = [High, 1UL];
        var plan = new FiniteConstraintPlan(
            domains: [3, High | 1],
            relations: [new(0, 1, allowed)]
        );
        allowed[0] = 0;
        Span<int> assignment = stackalloc int[2];

        Assert.Equal(FiniteConstraintResult.Solved,
            plan.Solve(restrictions: [3, High], assignment: assignment, workLimit: 8, workUsed: out _));
        Assert.True(assignment.SequenceEqual([0, 63]));
        Assert.Equal(FiniteConstraintResult.Unsatisfiable,
            plan.Solve(restrictions: [2, High], assignment: assignment, workLimit: 8, workUsed: out _));
        Assert.True(assignment.SequenceEqual([0, 63]));
    }

    [Fact]
    public void TransformReadsLiveRestrictionsAndPublishesOnlyACompleteAssignment() {
        StateRow Slot(string name, long value) => new(Name: TransformFixture.Name(value: name), Kind: CellKind.Int,
            Cells: [new StateCell(Key: StateRow.SlotKey, Value: CellValue.Int(value: value))]);

        var section = new StateSection(Rows: [Slot("allowed", 2), Slot("north", -1), Slot("east", -1), Slot("south", -1)]);
        var context = TransformFixture.Context(section: section);
        var host = TransformFixture.Host(section: section, context: context);
        var arena = host.Arena;
        var key = arena.Keys.Intern(name: StateRow.SlotKey);
        var source = TransformFixture.Ordinal(context: context, name: "allowed");
        var input = new StateTransform.SolveFinite(
            Variables: [new("north", 7, "allowed"), new("east", 7), new("south", 7)],
            Relations: [new(0, 1, [6, 5, 3]), new(1, 2, [6, 5, 3]), new(2, 0, [6, 5, 3])],
            Budget: 40
        );

        long Read(string name) {
            Assert.True(arena.TryReadLiveNumber(rowOrdinal: TransformFixture.Ordinal(context: context, name: name),
                key: key, time: ArenaTime.Origin, value: out var result));
            return result;
        }

        bool Apply(StateTransform.SolveFinite transform, out EffectRefusal refusal) {
            Assert.True(RuleCompiler.TryResolveTransform(context: context, transform: transform, resolved: out var compiled,
                reason: out var reason), reason);
            return host.TryTransform(binding: ArenaTransformBinding.None, moved: out _, refusal: out refusal, transform: compiled!);
        }

        Assert.False(Apply(input with { Budget = 1 }, out var exhausted));
        Assert.Equal(TransformRefusal.FiniteConstraintsUnknown, Assert.IsType<TransformRefusal>(exhausted.Code));
        Assert.Equal(-1L, Read("north"));
        Assert.Equal(-1L, Read("east"));
        Assert.Equal(-1L, Read("south"));

        Assert.True(Apply(input, out var applied), applied.Reason);
        Assert.Equal(1L, Read("north"));
        Assert.Equal(0L, Read("east"));
        Assert.Equal(2L, Read("south"));

        Assert.True(arena.TryWriteLive(rowOrdinal: source, key: key, operand: 0, write: StateWriteKind.Set,
            time: ArenaTime.Origin, reason: out var refused), refused);
        Assert.False(Apply(input, out var impossible));
        Assert.Equal(TransformRefusal.FiniteConstraintsInfeasible, Assert.IsType<TransformRefusal>(impossible.Code));
        Assert.Equal(1L, Read("north"));
        Assert.Equal(0L, Read("east"));
        Assert.Equal(2L, Read("south"));
    }

    [Fact]
    public void AVerdictSlotRecordsEachRefusalAndTheOptimumSlotTheBestValue() {
        StateRow Slot(string name, long value) => new(Name: TransformFixture.Name(value: name), Kind: CellKind.Int,
            Cells: [new StateCell(Key: StateRow.SlotKey, Value: CellValue.Int(value: value))]);

        var section = new StateSection(Rows: [Slot("capacity", 5), Slot("first", -1), Slot("second", -1), Slot("best", -1), Slot("verdict", -1)]);
        var context = TransformFixture.Context(section: section);
        var host = TransformFixture.Host(section: section, context: context);
        var arena = host.Arena;
        var key = arena.Keys.Intern(name: StateRow.SlotKey);
        var knapsack = new StateTransform.SolveFinite(
            Variables: [new("first", 3), new("second", 2)],
            Relations: [],
            Budget: 64,
            Knapsack: new KnapsackModel(Weights: [[0, 2], [0, 3]], Values: [[0, 5], [0, 4]], Capacity: "capacity", Optimum: "best"),
            Refusal: "verdict"
        );

        long Read(string name) {
            Assert.True(arena.TryReadLiveNumber(rowOrdinal: TransformFixture.Ordinal(context: context, name: name),
                key: key, time: ArenaTime.Origin, value: out var result));
            return result;
        }

        void Write(string name, long value) => Assert.True(arena.TryWriteLive(rowOrdinal: TransformFixture.Ordinal(context: context, name: name),
            key: key, operand: value, write: StateWriteKind.Set, time: ArenaTime.Origin, reason: out var reason), reason);

        bool Apply(StateTransform.SolveFinite transform) {
            Assert.True(RuleCompiler.TryResolveTransform(context: context, transform: transform, resolved: out var compiled,
                reason: out var reason), reason);
            var applied = host.TryTransform(binding: ArenaTransformBinding.None, moved: out _, refusal: out var refusal, transform: compiled!);
            Assert.True(applied, refusal.Reason);
            return applied;
        }

        // The second group must take its one item (3 of the capacity 5), so the first takes its item (2) and the value is 9.
        Apply(knapsack);
        Assert.Equal([1L, 1L, 9L, 0L], [Read("first"), Read("second"), Read("best"), Read("verdict")]);

        // Capacity 2 cannot hold the required second item: the firing is not refused, the verdict says so, and the
        // picks and best value stand.
        Write("capacity", 2);
        Apply(knapsack);
        Assert.Equal([1L, 1L, 9L, 1L], [Read("first"), Read("second"), Read("best"), Read("verdict")]);

        // A budget too small for the table is a different verdict from an impossible one.
        Write("capacity", 5);
        Apply(knapsack with { Budget = 1 });
        Assert.Equal([1L, 1L, 9L, 2L], [Read("first"), Read("second"), Read("best"), Read("verdict")]);

        // Answering again clears the verdict.
        Apply(knapsack);
        Assert.Equal(0L, Read("verdict"));
    }
}
