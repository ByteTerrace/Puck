using System.Runtime.InteropServices;

namespace Puck.State.Rules;

/// <summary>Reusable storage for a host's current rule bindings. A compiled local's ordinal addresses one slot.</summary>
public sealed class RuleLocalScratch {
    private readonly List<long> m_values = [];

    /// <summary>Gets the backing slots, valid until the next reservation.</summary>
    public Span<long> Values => CollectionsMarshal.AsSpan(m_values);

    /// <summary>Grows the backing slots to admit every local in the rule, for reuse by later evaluations.</summary>
    /// <param name="count">The number of local ordinals in the compiled rule.</param>
    public void Reserve(int count) {
        if (count > m_values.Count) { CollectionsMarshal.SetCount(m_values, count); }
    }
}
