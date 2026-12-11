using System.Runtime.InteropServices;

namespace Puck.State.Rules;

/// <summary>Reusable storage for a host's current rule bindings. A compiled local's ordinal addresses one slot, and a
/// slot still pending (<see cref="Pend"/>) is computed by its binder on its first read.</summary>
public sealed class RuleLocalScratch {
    private readonly List<long> m_values = [];
    private ulong m_pending;
    private ILocalBinder? m_binder;

    /// <summary>Gets the backing slots, valid until the next reservation.</summary>
    public Span<long> Values => CollectionsMarshal.AsSpan(m_values);

    /// <summary>Grows the backing slots to admit every local in the rule, for reuse by later evaluations.</summary>
    /// <param name="count">The number of local ordinals in the compiled rule.</param>
    public void Reserve(int count) {
        if (count > m_values.Count) { CollectionsMarshal.SetCount(m_values, count); }
    }
    /// <summary>Marks the slots <paramref name="pending"/> names as computed by <paramref name="binder"/> on their first
    /// read, until <see cref="Settle"/>.</summary>
    /// <param name="pending">The ordinals not yet computed, one bit each.</param>
    /// <param name="binder">The evaluation that computes them.</param>
    /// <returns><see langword="true"/>.</returns>
    public bool Pend(ulong pending, ILocalBinder binder) {
        m_pending = pending;
        m_binder = binder;

        return true;
    }
    /// <summary>Ends what <see cref="Pend"/> began.</summary>
    /// <returns>The ordinals still not computed, one bit each.</returns>
    public ulong Settle() {
        var left = m_pending;

        m_pending = 0UL;
        m_binder = null;

        return left;
    }
    /// <summary>Returns the value in one slot, computing it first while it is pending.</summary>
    /// <param name="ordinal">The local's slot.</param>
    /// <returns>The slot's raw value.</returns>
    public long Value(int ordinal) {
        // The bit clears before the binder runs, so a local whose expression reads itself reads its slot as it stands.
        if ((m_pending != 0UL) && (((uint)ordinal) < 64U) && ((m_pending & (1UL << ordinal)) != 0UL)) {
            m_pending &= ~(1UL << ordinal);
            m_binder!.Bind(ordinal: ordinal);
        }

        return CollectionsMarshal.AsSpan(m_values)[ordinal];
    }
}
