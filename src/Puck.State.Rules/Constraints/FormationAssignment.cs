using System.Numerics;

namespace Puck.State.Rules;

/// <summary>Exact rectangular minimum-cost assignment for independent unit-to-tile costs.</summary>
/// <remarks>Only the declared edges are legal. The output is deterministic for a fixed solve history;
/// a warm and cold optimum can use different equally good tiles. One tile can be withdrawn without
/// rebuilding the rest of the matching. This planner kernel does not own world state.</remarks>
public sealed class FormationAssignment {
    private const long Infinity = long.MaxValue / 4;
    private readonly int[,] m_costs;
    private readonly ulong[] m_allowed;
    private readonly int m_tiles;

    /// <summary>Counts residual edges inspected, priority queue removals, and potential entries updated.</summary>
    public readonly record struct Work(int Edges, int Pops, int Potentials) {
        /// <summary>Gets the sum of these three counts, not an estimate in CPU cycles.</summary>
        public int Total => Edges + Pops + Potentials;
    }

    /// <summary>An immutable matching and its dual certificate, bound to the model that produced it.</summary>
    public sealed class Solution {
        internal readonly FormationAssignment Owner;
        internal readonly int[] Assignment;
        internal readonly long[] UnitPotential;
        internal readonly long[] TilePotential;

        internal Solution(FormationAssignment owner, ulong available, int[] assignment, long[] unitPotential, long[] tilePotential) {
            Owner = owner;
            Available = available;
            Assignment = assignment;
            UnitPotential = unitPotential;
            TilePotential = tilePotential;

            for (var unit = 0; unit < assignment.Length; unit++) {
                Cost += owner.m_costs[unit, assignment[unit]];
            }
        }

        /// <summary>Gets the tiles currently available.</summary>
        public ulong Available { get; }
        /// <summary>Gets the total integer cost.</summary>
        public long Cost { get; }
        /// <summary>Gets the tile assigned to each unit, in unit order.</summary>
        public ReadOnlySpan<int> Tiles => Assignment;
    }

    /// <summary>Creates a fixed model, copying the supplied costs and legal edges.</summary>
    /// <param name="costs">Integer costs, indexed by unit and tile.</param>
    /// <param name="allowed">One tile bit mask per unit. An unset bit disallows that edge.</param>
    public FormationAssignment(int[,] costs, ReadOnlySpan<ulong> allowed) {
        ArgumentNullException.ThrowIfNull(costs);
        m_tiles = costs.GetLength(1);
        if (m_tiles is < 1 or > 64 || allowed.Length != costs.GetLength(0) || allowed.Length > m_tiles) {
            throw new ArgumentException(message: "Expected at most 64 tiles and no more units than tiles.", paramName: nameof(costs));
        }

        m_costs = (int[,])costs.Clone();
        m_allowed = allowed.ToArray();
    }

    /// <summary>Finds a certified minimum-cost assignment, or returns null if not all units fit.</summary>
    /// <param name="available">The enabled tile bits.</param>
    /// <param name="work">The operations performed by the solver.</param>
    /// <returns>The optimum, if feasible.</returns>
    public Solution? Solve(ulong available, out Work work) {
        var units = m_allowed.Length;
        var assignment = new int[units];
        var dualUnits = new long[units];
        var dualTiles = new long[m_tiles];
        var owners = new int[m_tiles];
        Array.Fill(assignment, -1);
        Array.Fill(owners, -1);
        available &= TileMask;
        work = default;

        // This label is feasible for every int cost without a matrix pass.
        Array.Fill(dualUnits, int.MinValue);

        for (var unit = 0; unit < units; unit++) {
            if (!Augment(unit, available, assignment, owners, dualUnits, dualTiles, ref work)) {
                return null;
            }
        }

        return new Solution(this, available, assignment, dualUnits, dualTiles);
    }

    /// <summary>Withdraws one tile and repairs the existing optimum without solving the other assignments again.</summary>
    /// <param name="previous">A certificate produced by this model.</param>
    /// <param name="tile">The tile ordinal to close.</param>
    /// <param name="work">The operations performed by the repair.</param>
    /// <returns>A new optimum, or null if the reduced graph has no full assignment.</returns>
    public Solution? Withdraw(Solution previous, int tile, out Work work) {
        ArgumentNullException.ThrowIfNull(previous);
        if (!ReferenceEquals(previous.Owner, this) || (uint)tile >= (uint)m_tiles) {
            throw new ArgumentException(message: "Expected this model's solution and an admitted tile.");
        }

        var available = previous.Available & ~(1UL << tile);
        work = default;
        if (available == previous.Available) {
            return previous;
        }
        var displaced = Array.IndexOf(previous.Assignment, tile);
        if (displaced < 0) {
            // The closed tile was unused, so its label was zero and no matching edge changed.
            return new Solution(this, available, previous.Assignment, previous.UnitPotential, previous.TilePotential);
        }

        var assignment = (int[])previous.Assignment.Clone();
        var dualTiles = (long[])previous.TilePotential.Clone();
        var dualUnits = (long[])previous.UnitPotential.Clone();
        dualTiles[tile] = 0;
        var owners = new int[m_tiles];
        Array.Fill(owners, -1);
        assignment[displaced] = -1;
        for (var unit = 0; unit < assignment.Length; unit++) {
            if (assignment[unit] >= 0) {
                owners[assignment[unit]] = unit;
            }
        }

        return Augment(displaced, available, assignment, owners, dualUnits, dualTiles, ref work)
            ? new Solution(this, available, assignment, dualUnits, dualTiles)
            : null;
    }

    /// <summary>Checks whether manually chosen tiles form a legal assignment, without needing them to be optimal.</summary>
    /// <param name="assignment">One tile ordinal per unit.</param>
    /// <param name="available">The current tile mask.</param>
    /// <returns>Whether every unit has a distinct, available and allowed tile.</returns>
    public bool Satisfies(ReadOnlySpan<int> assignment, ulong available) {
        if (assignment.Length != m_allowed.Length) {
            return false;
        }

        var occupied = 0UL;
        for (var unit = 0; unit < assignment.Length; unit++) {
            var tile = assignment[unit];
            if ((uint)tile >= (uint)m_tiles) {
                return false;
            }
            var bit = 1UL << tile;
            if ((m_allowed[unit] & available & bit) == 0 || (occupied & bit) != 0) {
                return false;
            }
            occupied |= bit;
        }
        return true;
    }

    /// <summary>Verifies freshness, feasibility and optimality without running the solver.</summary>
    /// <param name="solution">The result to check.</param>
    /// <param name="currentAvailable">The current tile mask, not the mask previously submitted to the solver.</param>
    /// <returns>Whether its primal and dual are feasible with equal objective values.</returns>
    public bool Verify(Solution solution, ulong currentAvailable) {
        ArgumentNullException.ThrowIfNull(solution);
        if (!ReferenceEquals(solution.Owner, this) || solution.Available != (currentAvailable & TileMask) ||
            !Satisfies(solution.Assignment, currentAvailable)) {
            return false;
        }

        var occupied = 0UL;
        var dual = 0L;
        for (var unit = 0; unit < m_allowed.Length; unit++) {
            var tile = solution.Assignment[unit];
            var legal = m_allowed[unit] & solution.Available;
            occupied |= 1UL << tile;
            dual += solution.UnitPotential[unit];
            for (; legal != 0; legal &= legal - 1) {
                var candidate = BitOperations.TrailingZeroCount(legal);
                if (solution.UnitPotential[unit] + solution.TilePotential[candidate] > m_costs[unit, candidate]) {
                    return false;
                }
            }
        }
        for (var tile = 0; tile < m_tiles; tile++) {
            var label = solution.TilePotential[tile];
            if (label > 0 || ((occupied & (1UL << tile)) == 0 && label != 0)) {
                return false;
            }
            dual += label;
        }

        return dual == solution.Cost;
    }

    private ulong TileMask => m_tiles == 64 ? ulong.MaxValue : (1UL << m_tiles) - 1;

    private bool Augment(int start, ulong available, int[] assignment, int[] owners, long[] u, long[] v, ref Work work) {
        var units = assignment.Length;
        Span<long> distance = stackalloc long[units + m_tiles];
        Span<int> parent = stackalloc int[m_tiles];
        distance.Fill(Infinity);
        distance[start] = 0;
        var queue = new PriorityQueue<int, (long Distance, int Vertex)>();
        queue.Enqueue(start, (0, start));

        while (queue.TryDequeue(out var vertex, out var entry)) {
            work = work with { Pops = work.Pops + 1 };
            if (entry.Distance != distance[vertex]) {
                continue;
            }
            if (vertex < units) {
                for (var legal = m_allowed[vertex] & available; legal != 0; legal &= legal - 1) {
                    var tile = BitOperations.TrailingZeroCount(legal);
                    work = work with { Edges = work.Edges + 1 };
                    if (assignment[vertex] == tile) {
                        continue;
                    }
                    var next = units + tile;
                    var step = entry.Distance + m_costs[vertex, tile] - u[vertex] - v[tile];
                    if (step < distance[next]) {
                        distance[next] = step;
                        parent[tile] = vertex;
                        queue.Enqueue(next, (step, next));
                    }
                }
                continue;
            }

            var column = vertex - units;
            var owner = owners[column];
            if (owner >= 0) {
                work = work with { Edges = work.Edges + 1 };
                // A matched reverse arc is tight, so it adds zero reduced cost.
                if (entry.Distance < distance[owner]) {
                    distance[owner] = entry.Distance;
                    queue.Enqueue(owner, (entry.Distance, owner));
                }
                continue;
            }

            var shortest = entry.Distance;
            for (var i = 0; i < units; i++) {
                u[i] += shortest - Math.Min(shortest, distance[i]);
            }
            for (var i = 0; i < m_tiles; i++) {
                v[i] -= shortest - Math.Min(shortest, distance[units + i]);
            }
            work = work with { Potentials = work.Potentials + distance.Length };

            while (column >= 0) {
                var unit = parent[column];
                var prior = assignment[unit];
                assignment[unit] = column;
                owners[column] = unit;
                column = prior;
            }
            return true;
        }

        return false;
    }
}
