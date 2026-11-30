using BenchmarkDotNet.Attributes;

using Puck.State.Rules;

namespace Puck.Cli.Bench;

/// <summary>The problem a constraint solver scenario solves: a lab's own, or one grown to the model's limits.</summary>
public enum SolverScale {
    /// <summary>The problem the lab authors (formation, loadout, seating).</summary>
    Lab,
    /// <summary>A seeded problem at the size the compiler admits at most.</summary>
    Grown,
}

// One solve of each finite constraint model, the lab's own problem beside one grown to the compiler's limits, so
// what a solve costs can be compared with the work units the rule sheet prices it at.
[MemoryDiagnoser]
public class ConstraintSolvers {
    private WeightedAssignment m_assignment = null!;
    private ulong m_targets;
    private WeightedAssignment.Solution m_solved = null!;
    private int m_withdrawn;
    private ChoiceKnapsack m_knapsack = null!;
    private int m_capacity;
    private int[] m_items = [];
    private long[] m_table = [];
    private FiniteConstraintPlan m_plan = null!;
    private ulong[] m_restrictions = [];
    private int[] m_assigned = [];

    /// <summary>Gets or sets the problem size.</summary>
    [Params(SolverScale.Lab, SolverScale.Grown)]
    public SolverScale Scale { get; set; }

    /// <summary>Builds every model and its scratch.</summary>
    [GlobalSetup]
    public void Setup() {
        var random = new Random(Seed: Operands.Seed);

        if (Scale == SolverScale.Lab) {
            m_assignment = new WeightedAssignment(costs: new int[,] {
                { 16, 20, 21, 27, 27, 24, 18, 16 }, { 14, 6, 11, 19, 15, 10, 12, 8 }, { 14, 8, 8, 14, 10, 6, 8, 6 },
                { 20, 16, 12, 18, 26, 20, 14, 4 }, { 14, 6, 11, 19, 15, 10, 12, 8 }, { 18, 14, 10, 20, 24, 18, 12, 6 },
            }, allowed: [255, 160, 255, 207, 247, 255]);
            m_targets = 255;
            m_knapsack = new ChoiceKnapsack(
                weights: [[0, 4, 3, 6], [0, 3, 6, 9], [0, 2, 5, 8], [0, 0, 0, 1, 1]],
                values: [[0, 7, 6, 10], [0, 5, 9, 12], [0, 3, 7, 9], [0, 2, -3, 4, 4]],
                domains: [15, 15, 14, 31]);
            m_capacity = 12;
            m_items = new int[4];
            ReadOnlyMemory<ulong> rivals = new ulong[] { 6, 5, 3 };
            ReadOnlyMemory<ulong> together = new ulong[] { 1, 2, 4 };
            m_plan = new FiniteConstraintPlan(domains: [7, 7, 7, 7, 7, 7], relations: [
                new(0, 1, rivals), new(1, 2, rivals), new(2, 0, rivals), new(3, 4, together),
                new(4, 5, rivals), new(5, 0, together), new(3, 2, rivals),
            ]);
            m_restrictions = [7, 7, 7, 7, 7, 7];
        } else {
            const int Sources = 16;
            const int Targets = 64;
            var costs = new int[Sources, Targets];
            var allowed = new ulong[Sources];
            for (var source = 0; source < Sources; source++) {
                for (var target = 0; target < Targets; target++) { costs[source, target] = random.Next(minValue: 0, maxValue: 1000); }
                allowed[source] = ulong.MaxValue;
            }
            m_assignment = new WeightedAssignment(costs: costs, allowed: allowed);
            m_targets = ulong.MaxValue;
            const int Groups = 16;
            var weights = new int[Groups][];
            var values = new int[Groups][];
            var domains = new ulong[Groups];
            for (var group = 0; group < Groups; group++) {
                weights[group] = new int[16];
                values[group] = new int[16];
                for (var item = 0; item < 16; item++) {
                    weights[group][item] = random.Next(minValue: 0, maxValue: 128);
                    values[group][item] = random.Next(minValue: -10, maxValue: 100);
                }
                domains[group] = 0xFFFF;
            }
            m_knapsack = new ChoiceKnapsack(weights: weights, values: values, domains: domains);
            m_capacity = ChoiceKnapsack.MaxCapacity;
            m_items = new int[Groups];
            // A ring of 24 variables over 4 values where neighbours differ, with chords: a colouring the search must
            // propagate and back out of.
            const int Variables = 24;
            ReadOnlyMemory<ulong> differ = new ulong[] { 0b1110, 0b1101, 0b1011, 0b0111 };
            var relations = new List<FiniteConstraintRelation>();
            for (var v = 0; v < Variables; v++) {
                relations.Add(new(v, (v + 1) % Variables, differ));
                relations.Add(new(v, (v + 5) % Variables, differ));
            }
            var doms = Enumerable.Repeat(element: 0b1111UL, count: Variables).ToArray();
            m_plan = new FiniteConstraintPlan(domains: doms, relations: [.. relations]);
            m_restrictions = doms;
        }
        m_assigned = new int[m_restrictions.Length];
        m_table = new long[m_knapsack.TableLength(capacity: m_capacity)];
        m_solved = m_assignment.Solve(available: m_targets, work: out _)!;
        m_withdrawn = m_solved.Targets[0];
    }

    /// <summary>Solves the assignment cold.</summary>
    [Benchmark]
    public long AssignmentCold() => m_assignment.Solve(available: m_targets, work: out var work)!.Cost + work.Total;
    /// <summary>Repairs the solved assignment after its first source's target closes.</summary>
    [Benchmark]
    public long AssignmentWithdraw() => m_assignment.Withdraw(previous: m_solved, target: m_withdrawn, work: out var work)?.Cost ?? work.Total;
    /// <summary>Fills the knapsack table and reads one choice back.</summary>
    [Benchmark]
    public long Knapsack() {
        _ = m_knapsack.Solve(capacity: m_capacity, items: m_items, budget: int.MaxValue, variant: 0, table: m_table, ties: out var ties);
        return ties;
    }
    /// <summary>Propagates and searches the compatibility plan.</summary>
    [Benchmark]
    public int Compatibility() {
        _ = m_plan.Solve(restrictions: m_restrictions, assignment: m_assigned, workLimit: int.MaxValue, workUsed: out var used);
        return used;
    }
}
