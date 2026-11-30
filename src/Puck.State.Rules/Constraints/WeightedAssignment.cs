using System.Buffers.Binary;
using System.Numerics;

namespace Puck.State.Rules;

/// <summary>Exact rectangular minimum-cost assignment for independent source-to-target costs.</summary>
/// <remarks>Only the declared edges are legal. The output is deterministic for a fixed solve history;
/// a warm and cold optimum can use different equally good targets. One target can be withdrawn without
/// rebuilding the rest of the matching. This planner kernel does not own world state.</remarks>
public sealed class WeightedAssignment {
    private const long Infinity = long.MaxValue / 4;
    private const long MaxCheckpointLabel = 1L << 47;
    private const byte CheckpointFormat = 1;
    private readonly int[,] m_costs;
    private readonly ulong[] m_allowed;
    private readonly int m_targets;
    private DecodedCheckpoint? m_decoded;

    private sealed record DecodedCheckpoint(string Text, Solution Solution);

    /// <summary>Counts residual edges inspected, vertices settled, and potential entries updated.</summary>
    public readonly record struct Work(int Edges, int Pops, int Potentials, bool Exhausted = false) {
        /// <summary>Gets the sum of these three counts, not an estimate in CPU cycles.</summary>
        public int Total => Edges + Pops + Potentials;
    }

    /// <summary>An immutable matching and its dual certificate, bound to the model that produced it.</summary>
    public sealed class Solution {
        internal readonly WeightedAssignment Owner;
        internal readonly int[] Assignment;
        internal readonly long[] SourcePotential;
        internal readonly long[] TargetPotential;

        internal Solution(WeightedAssignment owner, ulong available, int[] assignment, long[] sourcePotential, long[] targetPotential) {
            Owner = owner;
            Available = available;
            Assignment = assignment;
            SourcePotential = sourcePotential;
            TargetPotential = targetPotential;

            for (var source = 0; source < assignment.Length; source++) {
                Cost += owner.m_costs[source, assignment[source]];
            }
        }

        /// <summary>Gets the targets currently available.</summary>
        public ulong Available { get; }
        /// <summary>Gets the total integer cost.</summary>
        public long Cost { get; }
        /// <summary>Gets the target assigned to each source, in source order.</summary>
        public ReadOnlySpan<int> Targets => Assignment;
    }

    /// <summary>Creates a fixed model, copying the supplied costs and legal edges.</summary>
    /// <param name="costs">Integer costs, indexed by source and target.</param>
    /// <param name="allowed">One target bit mask per source. An unset bit disallows that edge.</param>
    public WeightedAssignment(int[,] costs, ReadOnlySpan<ulong> allowed) {
        ArgumentNullException.ThrowIfNull(costs);
        m_targets = costs.GetLength(1);
        if (m_targets is < 1 or > 64 || allowed.Length != costs.GetLength(0) || allowed.Length > m_targets) {
            throw new ArgumentException(message: "Expected at most 64 targets and no more sources than targets.", paramName: nameof(costs));
        }

        m_costs = (int[,])costs.Clone();
        m_allowed = allowed.ToArray();
    }

    /// <summary>Finds a certified minimum-cost assignment, or returns null if not all sources fit.</summary>
    /// <param name="available">The enabled target bits.</param>
    /// <param name="work">The operations performed by the solver.</param>
    /// <returns>The optimum, if feasible.</returns>
    /// <param name="budget">Maximum counted solver operations.</param>
    public Solution? Solve(ulong available, out Work work, int budget = int.MaxValue) {
        ArgumentOutOfRangeException.ThrowIfNegative(budget);
        var sources = m_allowed.Length;
        var assignment = new int[sources];
        var dualSources = new long[sources];
        var dualTargets = new long[m_targets];
        Span<int> owners = stackalloc int[m_targets];
        Array.Fill(assignment, -1);
        owners.Fill(-1);
        available &= TargetMask;
        work = default;

        // This label is feasible for every int cost without a matrix pass.
        Array.Fill(dualSources, int.MinValue);

        for (var source = 0; source < sources; source++) {
            if (!Augment(source, available, assignment, owners, dualSources, dualTargets, ref work, budget)) {
                return null;
            }
        }

        return new Solution(this, available, assignment, dualSources, dualTargets);
    }

    /// <summary>Withdraws one target and repairs the existing optimum without solving the other assignments again.</summary>
    /// <param name="previous">A certificate produced by this model.</param>
    /// <param name="target">The target ordinal to close.</param>
    /// <param name="work">The operations performed by the repair.</param>
    /// <returns>A new optimum, or null if the reduced graph has no full assignment.</returns>
    /// <param name="budget">Maximum counted solver operations.</param>
    public Solution? Withdraw(Solution previous, int target, out Work work, int budget = int.MaxValue) {
        ArgumentOutOfRangeException.ThrowIfNegative(budget);
        ArgumentNullException.ThrowIfNull(previous);
        if (!ReferenceEquals(previous.Owner, this) || (uint)target >= (uint)m_targets) {
            throw new ArgumentException(message: "Expected this model's solution and an admitted target.");
        }

        var available = previous.Available & ~(1UL << target);
        work = default;
        if (available == previous.Available) {
            return previous;
        }
        var displaced = Array.IndexOf(previous.Assignment, target);
        if (displaced < 0) {
            // The closed target was unused, so its label was zero and no matching edge changed.
            return new Solution(this, available, previous.Assignment, previous.SourcePotential, previous.TargetPotential);
        }

        var assignment = (int[])previous.Assignment.Clone();
        var dualTargets = (long[])previous.TargetPotential.Clone();
        var dualSources = (long[])previous.SourcePotential.Clone();
        dualTargets[target] = 0;
        Span<int> owners = stackalloc int[m_targets];
        owners.Fill(-1);
        assignment[displaced] = -1;
        for (var source = 0; source < assignment.Length; source++) {
            if (assignment[source] >= 0) {
                owners[assignment[source]] = source;
            }
        }

        return Augment(displaced, available, assignment, owners, dualSources, dualTargets, ref work, budget)
            ? new Solution(this, available, assignment, dualSources, dualTargets)
            : null;
    }

    /// <summary>Steps a solution to other assignments of the same least cost. Turn <c>k</c> (from 0) moves the matching
    /// along the first alternating cycle or path whose edges the certificate proves tight, searching from source
    /// <c>k</c> modulo the source count onward, then in target order: a cycle trades
    /// targets among sources, and a path ends at a free target and frees one whose label is zero. Every target the
    /// solution holds with a nonzero label stays held, so each turn's matching is optimal under the same certificate.
    /// Turns are a deterministic sequence and can return to an earlier matching.</summary>
    /// <param name="solution">A certificate produced by this model.</param>
    /// <param name="turns">The turns to take; zero or fewer takes none.</param>
    /// <param name="probe">Whether to search for one turn when <paramref name="turns"/> takes none, to learn
    /// <paramref name="alternative"/>.</param>
    /// <param name="work">The operations the turns performed.</param>
    /// <param name="alternative">Whether another assignment of the same cost exists; meaningful only when a turn was
    /// taken or <paramref name="probe"/> is set.</param>
    /// <param name="budget">The maximum counted operations.</param>
    /// <returns>The turned solution, <paramref name="solution"/> itself when no turn was taken or none exists, or
    /// <see langword="null"/> when <paramref name="budget"/> ran out first.</returns>
    /// <exception cref="ArgumentException"><paramref name="solution"/> came from another model.</exception>
    public Solution? Turn(Solution solution, long turns, bool probe, out Work work, out bool alternative, int budget = int.MaxValue) {
        ArgumentNullException.ThrowIfNull(solution);
        if (!ReferenceEquals(solution.Owner, this)) {
            throw new ArgumentException(message: "Expected this model's solution.", paramName: nameof(solution));
        }
        work = default;
        alternative = false;
        if (turns <= 0 && !probe) {
            return solution;
        }

        var assignment = (int[])solution.Assignment.Clone();
        Span<int> owners = stackalloc int[m_targets];
        owners.Fill(-1);
        for (var source = 0; source < assignment.Length; source++) {
            owners[assignment[source]] = source;
        }
        for (var taken = 0L; taken < Math.Max(turns, 1L); taken++) {
            switch (FindTurn(assignment, owners, (int)(taken % assignment.Length), solution.Available, solution.SourcePotential,
                solution.TargetPotential, ref work, budget)) {
                case TurnSearch.Exhausted:
                    return null;
                case TurnSearch.None:
                    return solution;
            }
            alternative = true;
        }

        return turns <= 0 ? solution : new Solution(this, solution.Available, assignment, solution.SourcePotential, solution.TargetPotential);
    }

    private enum TurnSearch : byte { None, Turned, Exhausted }

    // From each source in order, beginning at `first` so successive turns move different sources, a breadth-first
    // search over tight edges that leave it for another target, through each reached target's owner, ends at the
    // start's own target (a cycle) or at a free target when the start's target may be freed (its label is zero). The
    // path found is applied in place.
    private TurnSearch FindTurn(int[] assignment, Span<int> owners, int first, ulong available, long[] u, long[] v, ref Work work, int budget) {
        var sources = assignment.Length;
        Span<int> reachedBy = stackalloc int[m_targets];
        Span<int> frontier = stackalloc int[sources];
        for (var offset = 0; offset < sources; offset++) {
            var start = (first + offset) % sources;
            var released = assignment[start];
            var reached = 0UL;
            var head = 0;
            var tail = 0;
            var end = -1;
            frontier[tail++] = start;
            while (head < tail && end < 0) {
                var source = frontier[head++];
                for (var legal = m_allowed[source] & available & ~reached; legal != 0; legal &= legal - 1) {
                    var target = BitOperations.TrailingZeroCount(legal);
                    if (!Charge(ref work, budget, edges: 1)) { return TurnSearch.Exhausted; }
                    if (target == assignment[source] || u[source] + v[target] != m_costs[source, target]) {
                        continue;
                    }
                    reached |= 1UL << target;
                    reachedBy[target] = source;
                    var owner = owners[target];
                    if (target == released || (owner < 0 && v[released] == 0)) {
                        end = target;
                        break;
                    }
                    if (owner >= 0) {
                        frontier[tail++] = owner;
                    }
                }
            }
            if (end < 0) {
                continue;
            }

            for (var column = end; ;) {
                var source = reachedBy[column];
                var prior = assignment[source];
                assignment[source] = column;
                owners[column] = source;
                if (source == start) {
                    break;
                }
                column = prior;
            }
            if (end != released) {
                owners[released] = -1;
            }
            return TurnSearch.Turned;
        }
        return TurnSearch.None;
    }

    /// <summary>Checks whether manually chosen targets form a legal assignment, without needing them to be optimal.</summary>
    /// <param name="assignment">One target ordinal per source.</param>
    /// <param name="available">The current target mask.</param>
    /// <returns>Whether every source has a distinct, available and allowed target.</returns>
    public bool Satisfies(ReadOnlySpan<int> assignment, ulong available) {
        if (assignment.Length != m_allowed.Length) {
            return false;
        }

        var occupied = 0UL;
        for (var source = 0; source < assignment.Length; source++) {
            var target = assignment[source];
            if ((uint)target >= (uint)m_targets) {
                return false;
            }
            var bit = 1UL << target;
            if ((m_allowed[source] & available & bit) == 0 || (occupied & bit) != 0) {
                return false;
            }
            occupied |= bit;
        }
        return true;
    }

    /// <summary>Verifies freshness, feasibility and optimality without running the solver.</summary>
    /// <param name="solution">The result to check.</param>
    /// <param name="currentAvailable">The current target mask, not the mask previously submitted to the solver.</param>
    /// <returns>Whether its primal and dual are feasible with equal objective values.</returns>
    public bool Verify(Solution solution, ulong currentAvailable) {
        ArgumentNullException.ThrowIfNull(solution);
        if (!ReferenceEquals(solution.Owner, this) || solution.Available != (currentAvailable & TargetMask) ||
            !Satisfies(solution.Assignment, currentAvailable)) {
            return false;
        }

        var occupied = 0UL;
        var dual = 0L;
        for (var source = 0; source < m_allowed.Length; source++) {
            var target = solution.Assignment[source];
            var legal = m_allowed[source] & solution.Available;
            occupied |= 1UL << target;
            dual += solution.SourcePotential[source];
            for (; legal != 0; legal &= legal - 1) {
                var candidate = BitOperations.TrailingZeroCount(legal);
                if (solution.SourcePotential[source] + solution.TargetPotential[candidate] > m_costs[source, candidate]) {
                    return false;
                }
            }
        }
        for (var target = 0; target < m_targets; target++) {
            var label = solution.TargetPotential[target];
            if (label > 0 || ((occupied & (1UL << target)) == 0 && label != 0)) {
                return false;
            }
            dual += label;
        }

        return dual == solution.Cost;
    }

    internal string Encode(Solution solution) {
        Span<byte> bytes = stackalloc byte[9 + m_allowed.Length + (8 * (m_allowed.Length + m_targets))];
        bytes[0] = CheckpointFormat;
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[1..], solution.Available);
        var offset = 9;
        foreach (var target in solution.Assignment) { bytes[offset++] = (byte)target; }
        WriteLabels(bytes, ref offset, solution.SourcePotential);
        WriteLabels(bytes, ref offset, solution.TargetPotential);
        return Convert.ToBase64String(bytes);
    }

    internal Solution? Decode(string text) {
        // A firing reads back the checkpoint it or an earlier firing stored, so the last text decoded is usually the
        // one asked for. A solution is immutable, so the pair is shared by every world using this model.
        if (Volatile.Read(location: ref m_decoded) is { } last && string.Equals(last.Text, text, StringComparison.Ordinal)) {
            return last.Solution;
        }
        var decoded = DecodeText(text: text);
        if (decoded is not null) { Volatile.Write(location: ref m_decoded, value: new DecodedCheckpoint(Text: text, Solution: decoded)); }
        return decoded;
    }

    private Solution? DecodeText(string text) {
        Span<byte> bytes = stackalloc byte[9 + m_allowed.Length + (8 * (m_allowed.Length + m_targets))];
        if (!Convert.TryFromBase64String(text, bytes, out var n) || n != bytes.Length || bytes[0] != CheckpointFormat) { return null; }
        var available = BinaryPrimitives.ReadUInt64LittleEndian(bytes[1..]);
        var assignment = new int[m_allowed.Length];
        var offset = 9;
        for (var i = 0; i < assignment.Length; i++) { assignment[i] = bytes[offset++]; }
        if ((available & ~TargetMask) != 0 || !Satisfies(assignment, available)) { return null; }
        var u = new long[assignment.Length];
        var v = new long[m_targets];
        if (!TryReadLabels(bytes, ref offset, u) || !TryReadLabels(bytes, ref offset, v)) { return null; }
        var result = new Solution(this, available, assignment, u, v);
        return Verify(result, available) ? result : null;
    }

    private static void WriteLabels(Span<byte> bytes, ref int offset, ReadOnlySpan<long> labels) {
        foreach (var value in labels) {
            BinaryPrimitives.WriteInt64LittleEndian(bytes[offset..], value);
            offset += sizeof(long);
        }
    }

    private static bool TryReadLabels(ReadOnlySpan<byte> bytes, ref int offset, Span<long> labels) {
        for (var i = 0; i < labels.Length; i++) {
            var value = BinaryPrimitives.ReadInt64LittleEndian(bytes[offset..]);
            // Reject an out-of-range serialized label before it enters any
            // summed verification or reduced-cost arithmetic.
            if (value is < -MaxCheckpointLabel or > MaxCheckpointLabel) { return false; }
            labels[i] = value;
            offset += sizeof(long);
        }
        return true;
    }

    private ulong TargetMask => m_targets == 64 ? ulong.MaxValue : (1UL << m_targets) - 1;
    internal ulong NormalizeTargets(ulong targets) => targets & TargetMask;

    // Dijkstra over at most 128 vertices by a dense scan: settling the unsettled vertex of least (distance, ordinal)
    // takes one pass over the distances, cheaper at this size than a heap and its stale entries, and allocates nothing.
    private bool Augment(int start, ulong available, int[] assignment, Span<int> owners, long[] u, long[] v, ref Work work, int budget) {
        var sources = assignment.Length;
        Span<long> distance = stackalloc long[sources + m_targets];
        Span<int> parent = stackalloc int[m_targets];
        Span<bool> settled = stackalloc bool[distance.Length];
        distance.Fill(Infinity);
        distance[start] = 0;

        while (true) {
            var vertex = -1;
            var nearest = Infinity;
            for (var i = 0; i < distance.Length; i++) {
                if (!settled[i] && distance[i] < nearest) {
                    nearest = distance[i];
                    vertex = i;
                }
            }
            if (vertex < 0) { return false; }
            if (!Charge(ref work, budget, pops: 1)) { return false; }
            settled[vertex] = true;
            if (vertex < sources) {
                for (var legal = m_allowed[vertex] & available; legal != 0; legal &= legal - 1) {
                    var target = BitOperations.TrailingZeroCount(legal);
                    if (!Charge(ref work, budget, edges: 1)) { return false; }
                    if (assignment[vertex] == target) {
                        continue;
                    }
                    var next = sources + target;
                    var step = nearest + m_costs[vertex, target] - u[vertex] - v[target];
                    if (step < distance[next]) {
                        distance[next] = step;
                        parent[target] = vertex;
                    }
                }
                continue;
            }

            var column = vertex - sources;
            var owner = owners[column];
            if (owner >= 0) {
                if (!Charge(ref work, budget, edges: 1)) { return false; }
                // A matched reverse arc is tight, so it adds zero reduced cost.
                if (nearest < distance[owner]) {
                    distance[owner] = nearest;
                }
                continue;
            }

            if (!Charge(ref work, budget, potentials: distance.Length)) { return false; }
            var shortest = nearest;
            for (var i = 0; i < sources; i++) {
                u[i] += shortest - Math.Min(shortest, distance[i]);
            }
            for (var i = 0; i < m_targets; i++) {
                v[i] -= shortest - Math.Min(shortest, distance[sources + i]);
            }

            while (column >= 0) {
                var source = parent[column];
                var prior = assignment[source];
                assignment[source] = column;
                owners[column] = source;
                column = prior;
            }
            return true;
        }
    }

    private static bool Charge(ref Work work, int limit, int edges = 0, int pops = 0, int potentials = 0) {
        if (work.Total > limit - (edges + pops + potentials)) {
            work = work with { Exhausted = true };
            return false;
        }
        work = new Work(work.Edges + edges, work.Pops + pops, work.Potentials + potentials);
        return true;
    }
}
