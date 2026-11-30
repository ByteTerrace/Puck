using System.Numerics;

namespace Puck.State.Rules;

/// <summary>The result of a bounded finite-domain solve.</summary>
public enum FiniteConstraintResult : byte {
    /// <summary>A complete satisfying assignment was found.</summary>
    Solved,
    /// <summary>Propagation or exhaustive search proved that no assignment exists.</summary>
    Unsatisfiable,
    /// <summary>The work allowance ran out before either result was established.</summary>
    WorkLimit,
}

/// <summary>An allowed-pair relation. Each entry is a bit mask of right values supported by that left value.</summary>
/// <param name="Left">The left variable ordinal.</param>
/// <param name="Right">The right variable ordinal.</param>
/// <param name="Allowed">Up to 64 masks, indexed by left value. An omitted entry supports nothing.</param>
public readonly record struct FiniteConstraintRelation(int Left, int Right, ReadOnlyMemory<ulong> Allowed);

/// <summary>A finite-domain constraint plan compiled to directional support tables.</summary>
/// <remarks>Each variable has up to 64 ordinal values. The plan is immutable, holds no arena state,
/// and performs allocation-free solves. Branches use fewest remaining values, then variable ordinal,
/// then ascending value ordinal. The first satisfying assignment is returned, not an optimum.</remarks>
public sealed class FiniteConstraintPlan {
    /// <summary>The maximum variable count, bounding scratch storage and search depth.</summary>
    public const int MaxVariables = 64;
    /// <summary>The maximum binary relation count, bounding plan storage and compile work.</summary>
    public const int MaxRelations = 256;

    private readonly ulong[] m_domains;
    private readonly Arc[] m_arcs;
    private readonly int[][] m_dependents;

    // A node clears the queue flags, scans/copies its domains, and may seed one variable's dependents.
    // An arc scans up to 64 values, then may enqueue each dependent of the narrowed variable.
    internal int WorkUnitCost { get; }
    internal int FixedWork => (m_arcs.Length * 4) + (m_domains.Length * 8);

    private readonly record struct Arc(int From, int To, ulong[] Support);

    /// <summary>Compiles the given domains and relations, copying them into plan-owned storage.</summary>
    /// <param name="domains">One nonempty mask of admitted values per variable.</param>
    /// <param name="relations">Allowed-pair relations, all of which must hold.</param>
    public FiniteConstraintPlan(ReadOnlySpan<ulong> domains, ReadOnlySpan<FiniteConstraintRelation> relations) {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: domains.Length, other: MaxVariables);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value: relations.Length, other: MaxRelations);
        m_domains = domains.ToArray();
        m_arcs = new Arc[relations.Length * 2];

        foreach (var domain in domains) {
            if (domain == 0) {
                throw new ArgumentException(message: "A declared domain must admit at least one value.", paramName: nameof(domains));
            }
        }

        for (var i = 0; i < relations.Length; i++) {
            var relation = relations[i];
            var allowed = relation.Allowed.Span;

            if ((uint)relation.Left >= (uint)domains.Length || (uint)relation.Right >= (uint)domains.Length ||
                relation.Left == relation.Right || allowed.Length > 64) {
                throw new ArgumentException(message: $"Invalid endpoints or support table at relation {i}.", paramName: nameof(relations));
            }

            var forward = new ulong[64];
            var reverse = new ulong[64];

            for (var left = 0; left < allowed.Length; left++) {
                var bit = 1UL << left;

                if ((m_domains[relation.Left] & bit) == 0) {
                    continue;
                }

                var supported = allowed[left] & m_domains[relation.Right];
                forward[left] = supported;

                for (var remaining = supported; remaining != 0; remaining &= remaining - 1) {
                    reverse[BitOperations.TrailingZeroCount(value: remaining)] |= bit;
                }
            }

            m_arcs[2 * i] = new Arc(From: relation.Left, To: relation.Right, Support: forward);
            m_arcs[(2 * i) + 1] = new Arc(From: relation.Right, To: relation.Left, Support: reverse);
        }

        var dependents = new List<int>[domains.Length];

        for (var i = 0; i < m_arcs.Length; i++) {
            (dependents[m_arcs[i].To] ??= []).Add(i);
        }

        m_dependents = new int[domains.Length][];

        var maxDegree = 0;
        for (var i = 0; i < dependents.Length; i++) {
            m_dependents[i] = dependents[i]?.ToArray() ?? [];
            maxDegree = Math.Max(maxDegree, m_dependents[i].Length);
        }

        // A revision tests one support mask per value of its widest domain.
        var widest = 0;
        foreach (var domain in m_domains) { widest = Math.Max(widest, BitOperations.PopCount(value: domain)); }
        WorkUnitCost = (4 * maxDegree) + Math.Max((3 * m_domains.Length) + m_arcs.Length, 4 * widest) + 16;
    }

    /// <summary>Finds one complete assignment without modifying the result span unless it solves.</summary>
    /// <param name="restrictions">One additional mask per variable, intersected with its declared domain.</param>
    /// <param name="assignment">One destination slot per variable. Each receives a value ordinal on success.</param>
    /// <param name="workLimit">A deterministic allowance, not elapsed time. Each search node and each
    /// directed arc revision consume one unit; a revision checks at most 64 support masks.</param>
    /// <param name="workUsed">The number of units consumed.</param>
    /// <returns>Success, proof of impossibility, or exhaustion without proof.</returns>
    public FiniteConstraintResult Solve(ReadOnlySpan<ulong> restrictions, Span<int> assignment, int workLimit, out int workUsed) {
        ArgumentOutOfRangeException.ThrowIfNotEqual(value: assignment.Length, other: m_domains.Length);
        var found = 0L;
        return Run(restrictions: restrictions, assignment: assignment, workLimit: workLimit, counting: false, workUsed: out workUsed, found: ref found);
    }

    /// <summary>Counts every complete assignment by searching on past each one found, in the same work units as
    /// <see cref="Solve"/>; propagation removes no solution, so the count is exact when the search finishes.</summary>
    /// <param name="restrictions">One additional mask per variable, intersected with its declared domain.</param>
    /// <param name="workLimit">A deterministic allowance, apart from any solve's.</param>
    /// <param name="workUsed">The number of units consumed.</param>
    /// <param name="count">The assignments found: every one when the result is <see cref="FiniteConstraintResult.Solved"/>
    /// or <see cref="FiniteConstraintResult.Unsatisfiable"/> (none), a lower bound when it is
    /// <see cref="FiniteConstraintResult.WorkLimit"/>.</param>
    /// <returns><see cref="FiniteConstraintResult.Solved"/> when at least one exists and all were counted,
    /// <see cref="FiniteConstraintResult.Unsatisfiable"/> when none exists, or <see cref="FiniteConstraintResult.WorkLimit"/>
    /// when the allowance ran out first.</returns>
    public FiniteConstraintResult Count(ReadOnlySpan<ulong> restrictions, int workLimit, out int workUsed, out long count) {
        Span<int> assignment = stackalloc int[m_domains.Length];
        count = 0L;
        var result = Run(restrictions: restrictions, assignment: assignment, workLimit: workLimit, counting: true, workUsed: out workUsed, found: ref count);
        return (result == FiniteConstraintResult.WorkLimit) ? result
            : (count > 0) ? FiniteConstraintResult.Solved : FiniteConstraintResult.Unsatisfiable;
    }

    private FiniteConstraintResult Run(ReadOnlySpan<ulong> restrictions, Span<int> assignment, int workLimit, bool counting,
        out int workUsed, ref long found) {
        ArgumentOutOfRangeException.ThrowIfNotEqual(value: restrictions.Length, other: m_domains.Length);
        ArgumentOutOfRangeException.ThrowIfNegative(value: workLimit);

        var count = m_domains.Length;
        Span<ulong> scratch = stackalloc ulong[count * (count + 1)];
        Span<int> queue = stackalloc int[m_arcs.Length];
        Span<bool> queued = stackalloc bool[m_arcs.Length];

        for (var i = 0; i < count; i++) {
            scratch[i] = restrictions[i] & m_domains[i];
        }

        var remainingWork = workLimit;
        var result = Search(scratch: scratch, assignment: assignment, queue: queue, queued: queued,
            changedVariable: -1, remainingWork: ref remainingWork, counting: counting, found: ref found);
        workUsed = workLimit - remainingWork;

        return result;
    }

    /// <summary>Checks a proposed assignment without invoking propagation or search.</summary>
    /// <param name="restrictions">The same live restrictions a solve would use.</param>
    /// <param name="assignment">The proposed value ordinals in variable order.</param>
    /// <returns>Whether the assignment satisfies every domain and compatibility table.</returns>
    public bool Satisfies(ReadOnlySpan<ulong> restrictions, ReadOnlySpan<int> assignment) {
        if (restrictions.Length != m_domains.Length || assignment.Length != m_domains.Length) {
            return false;
        }

        for (var i = 0; i < m_domains.Length; i++) {
            if ((uint)assignment[i] >= 64 || ((restrictions[i] & m_domains[i] & (1UL << assignment[i])) == 0)) {
                return false;
            }
        }

        for (var i = 0; i < m_arcs.Length; i += 2) {
            var arc = m_arcs[i];
            if ((arc.Support[assignment[arc.From]] & (1UL << assignment[arc.To])) == 0) {
                return false;
            }
        }

        return true;
    }

    private FiniteConstraintResult Search(Span<ulong> scratch, Span<int> assignment, Span<int> queue, Span<bool> queued,
        int changedVariable, ref int remainingWork, bool counting, ref long found) {
        if (remainingWork == 0) {
            return FiniteConstraintResult.WorkLimit;
        }

        remainingWork--;
        var domains = scratch[..m_domains.Length];

        if (domains.Contains(0UL)) {
            return FiniteConstraintResult.Unsatisfiable;
        }

        // After a branch the parent was already consistent; only the new restriction seeds the agenda.
        queued.Clear();
        var head = 0;
        var tail = 0;
        var pending = 0;

        if (changedVariable < 0) {
            for (var i = 0; i < m_arcs.Length; i++) {
                Enqueue(arc: i, queue: queue, queued: queued, tail: ref tail, pending: ref pending);
            }
        } else {
            foreach (var arc in m_dependents[changedVariable]) {
                Enqueue(arc: arc, queue: queue, queued: queued, tail: ref tail, pending: ref pending);
            }
        }

        while (pending != 0) {
            if (remainingWork == 0) {
                return FiniteConstraintResult.WorkLimit;
            }

            remainingWork--;
            pending--;
            var index = queue[head];
            head = head + 1 == queue.Length ? 0 : head + 1;
            queued[index] = false;
            var arc = m_arcs[index];
            var from = domains[arc.From];
            var to = domains[arc.To];
            var kept = from;

            for (var candidates = from; candidates != 0; candidates &= candidates - 1) {
                var value = BitOperations.TrailingZeroCount(value: candidates);

                if ((arc.Support[value] & to) == 0) {
                    kept &= ~(1UL << value);
                }
            }

            if (kept == 0) {
                return FiniteConstraintResult.Unsatisfiable;
            }

            if (kept != from) {
                domains[arc.From] = kept;

                foreach (var dependent in m_dependents[arc.From]) {
                    Enqueue(arc: dependent, queue: queue, queued: queued, tail: ref tail, pending: ref pending);
                }
            }
        }

        var variable = -1;
        var fewest = 65;

        for (var i = 0; i < domains.Length; i++) {
            var count = BitOperations.PopCount(value: domains[i]);

            if (count > 1 && count < fewest) {
                variable = i;
                fewest = count;
            }
        }

        if (variable < 0) {
            // Arc-consistent singletons are one solution; a count records it and searches on.
            if (counting) {
                found++;
                return FiniteConstraintResult.Unsatisfiable;
            }
            for (var i = 0; i < domains.Length; i++) {
                assignment[i] = BitOperations.TrailingZeroCount(value: domains[i]);
            }

            return FiniteConstraintResult.Solved;
        }

        var child = scratch[domains.Length..];

        for (var candidates = domains[variable]; candidates != 0; candidates &= candidates - 1) {
            if (remainingWork == 0) {
                return FiniteConstraintResult.WorkLimit;
            }

            domains.CopyTo(destination: child);
            child[variable] = 1UL << BitOperations.TrailingZeroCount(value: candidates);

            switch (Search(scratch: child, assignment: assignment, queue: queue, queued: queued,
                changedVariable: variable, remainingWork: ref remainingWork, counting: counting, found: ref found)) {
                case FiniteConstraintResult.Solved:
                    return FiniteConstraintResult.Solved;
                case FiniteConstraintResult.WorkLimit:
                    return FiniteConstraintResult.WorkLimit;
            }
        }

        return FiniteConstraintResult.Unsatisfiable;
    }

    private static void Enqueue(int arc, Span<int> queue, Span<bool> queued, ref int tail, ref int pending) {
        if (!queued[arc]) {
            queue[tail] = arc;
            queued[arc] = true;
            tail = tail + 1 == queue.Length ? 0 : tail + 1;
            pending++;
        }
    }
}
