namespace Puck.State;

/// <summary>How a sweep's binding set depends on one arena row.</summary>
public enum SetReach : byte {
    /// <summary>The row's members and their order, which are the keys a sweep binds. A held cell changing its value
    /// changes no binding.</summary>
    Members = 0,

    /// <summary>The row's values as well as its members: a set that holds only the keys whose cell reads a chosen way,
    /// such as a carrier tag that is on or an instance field that names a body. Any committed change to the row can
    /// change the set.</summary>
    Values = 1,
}
/// <summary>One arena row a sweep's binding set depends on.</summary>
/// <param name="Row">The row's catalog ordinal.</param>
/// <param name="Reach">Which changes to the row can change the set.</param>
public readonly record struct SetRow(int Row, SetReach Reach);
/// <summary>What decides which bindings a sweep holds: every arena row and host fact whose change can add a binding to
/// the sweep or take one from it, each at the granularity it declares. It is the one declaration a due list follows to
/// know that a sweep it leaves unvisited still binds what an in-place sweep would bind, so whoever chooses a sweep's
/// bindings (the evaluator for a keyed row, a row family or the live bodies; a host iteration; a host that evaluates
/// a rule kind itself) names here everything that choice reads. A set no declaration can cover is
/// <see cref="Unversioned"/>, and its sweep runs every tick.</summary>
/// <remarks>A dependency is declared through <see cref="Builder"/>, whose every member states a granularity, so no
/// row or fact enters a set without saying which of its changes matter.</remarks>
public sealed class SweepSet {
    private SweepSet(SetRow[] rows, FactRead[] facts, bool versioned) {
        Facts = facts;
        Rows = rows;
        Versioned = versioned;
    }

    /// <summary>Gets the set of a rule evaluated once: one binding, which nothing adds to or takes from.</summary>
    public static SweepSet None { get; } = new(facts: [], rows: [], versioned: true);
    /// <summary>Gets the set no version names: a sweep over it binds whatever it finds, every tick.</summary>
    public static SweepSet Unversioned { get; } = new(facts: [], rows: [], versioned: false);

    /// <summary>Gets the host facts the set depends on, in declaration order. Each names one scope of a source (a
    /// region's occupancy, one carrier row's positions) or a source as a whole (<see cref="FactRead.Whole"/>), and any
    /// reported move of what it names can change the set.</summary>
    public FactRead[] Facts { get; }
    /// <summary>Gets the arena rows the set depends on, in declaration order.</summary>
    public SetRow[] Rows { get; }
    /// <summary>Gets a value indicating whether <see cref="Rows"/> and <see cref="Facts"/> name every change to the
    /// set. When <see langword="false"/> the sweep runs every tick.</summary>
    public bool Versioned { get; }

    /// <summary>Collects the dependencies of one sweep's binding set.</summary>
    public sealed class Builder {
        private readonly List<FactRead> m_facts = [];
        private readonly List<SetRow> m_rows = [];

        /// <summary>Declares that the set depends on one scope of a host source, or on the source as a whole: any
        /// move the host reports for it can change the set.</summary>
        /// <param name="fact">The source and the scope, a host scope number or <see cref="FactRead.Whole"/>.</param>
        /// <exception cref="ArgumentException"><paramref name="fact"/> is scoped to <see cref="FactRead.EachBody"/>:
        /// a set is chosen before any binding is bound.</exception>
        public void Fact(FactRead fact) {
            if (fact.Body == FactRead.EachBody) {
                throw new ArgumentException(message: "A sweep's binding set is chosen before any binding is bound, so no fact it depends on is read for the body bound to $each.", paramName: nameof(fact));
            }
            if (!m_facts.Contains(item: fact)) {
                m_facts.Add(item: fact);
            }
        }
        /// <summary>Declares that the set depends on a row's members and their order alone
        /// (<see cref="SetReach.Members"/>).</summary>
        /// <param name="rowOrdinal">The row's catalog ordinal.</param>
        public void Members(int rowOrdinal) => Row(reach: SetReach.Members, rowOrdinal: rowOrdinal);
        /// <summary>Declares that the set depends on a row's values as well as its members
        /// (<see cref="SetReach.Values"/>).</summary>
        /// <param name="rowOrdinal">The row's catalog ordinal.</param>
        public void Values(int rowOrdinal) => Row(reach: SetReach.Values, rowOrdinal: rowOrdinal);
        /// <summary>Returns the declared set, versioned by what was declared.</summary>
        /// <returns>The set.</returns>
        public SweepSet Build() => new(facts: [.. m_facts], rows: [.. m_rows], versioned: true);

        // A row declared both ways depends on its values.
        private void Row(int rowOrdinal, SetReach reach) {
            for (var index = 0; (index < m_rows.Count); index++) {
                if (m_rows[index].Row == rowOrdinal) {
                    if (reach > m_rows[index].Reach) {
                        m_rows[index] = new SetRow(Reach: reach, Row: rowOrdinal);
                    }

                    return;
                }
            }
            m_rows.Add(item: new SetRow(Reach: reach, Row: rowOrdinal));
        }
    }
}
