namespace Puck.State;

/// <summary>The reserved <c>compareState</c> channels a world rule may compare against instead
/// of a declared a state row — time, population, region occupancy, a screen-machine's live memory,
/// row aggregates/extrema, spatial and navigation facts for named bodies, a body's own reconnect-park state, and a
/// local seat's own channel value, all folded into the same string channel <c>State</c> already carries, never a
/// second predicate language or scheduler subsystem.
/// </summary>
/// <remarks>Every one of them carries the reserved name prefix that no authored row name may
/// spell, so a reserved channel can never be shadowed by (or mistaken for) a real row — the validator refuses such a
/// row before a rule could ever resolve ambiguously.</remarks>
public static class RuleFacts {
    /// <summary>The prefix of a rule-scoped local value: <c>$local:&lt;name&gt;</c> reads the value the enclosing
    /// rule's same-named local computed for this evaluation.</summary>
    public const string LocalPrefix = "$local:";
    /// <summary>The prefix a cell KEY may carry in place of a literal: <c>$cell:&lt;row&gt;:&lt;key&gt;</c> resolves, at
    /// every read and every firing, to the integer value of that cell spelled as a key — so an effect or operand
    /// addresses "the cell named by another cell" (the target a body's <c>target</c> cell currently names). Admitted
    /// on a <c>compareState</c> <c>key</c>/<c>comparandKey</c> and on a world-scope effect's <c>key</c>/<c>fromKey</c>;
    /// a body-reference token spells the same indirection as <c>cell:&lt;row&gt;:&lt;key&gt;</c>.</summary>
    public const string CellKeyPrefix = "$cell:";
    /// <summary>The prefix of a key computed by an expression — <c>row[from + 1]</c> in the infix spelling — which
    /// compiles to an implicit rule local evaluated before the gate and read back as the cell key; the text after
    /// the prefix is the expression's canonical infix spelling.</summary>
    public const string ExpressionKeyPrefix = "$expr:";
    /// <summary>The key a fold's body spells by writing the fold's binder in brackets (<c>x[i]</c> inside
    /// <c>argmin(indices, i -&gt; …)</c>): the member the fold is visiting, read as an integer key, so one fold over a
    /// row of indices reads every table keyed alike. Admitted only inside the body of a fold over an Int row.</summary>
    public const string FoldMemberKey = "$fold";
    /// <summary>The <see cref="Rule.ForEach"/> spelling that iterates the rule's own zone table rather than a row:
    /// each non-empty index in turn, bound to <c>$each</c>, so <c>$zones[$each]</c> visits every zone.</summary>
    public const string ForEachZones = "$zones";
    /// <summary>The <see cref="Rule.ForEach"/> spelling that iterates every live body rather than a row: each body
    /// the host holds active at the top of the sweep, in ascending body-index order, bound to <c>$each</c> and to the
    /// <c>each</c> participant reference. The host answers the list through <see cref="ILiveBodies"/>, which a rule
    /// iterating it needs, and the sweep is priced at the document's body capacity.</summary>
    public const string ForEachBodies = "$bodies";
    /// <summary>The prefix; <c>$history:&lt;row&gt;:&lt;age&gt;</c> reads the value pushed <c>age</c> pushes ago into a
    /// history row (0 is the latest), or the ring's empty value past what it holds. The age is everything after the
    /// second colon: a whole number in 0..capacity-1, bounded when the rule compiles, or an int expression evaluated
    /// per read, whose result outside that range reads the empty value rather than refusing.</summary>
    public const string HistoryPrefix = "$history:";
    /// <summary>The prefix a row position may carry in place of a literal row name: <c>$zones[&lt;index&gt;]</c>
    /// selects, before each read or firing, the entry of the enclosing rule's <see cref="Rule.Zones"/> table the
    /// index names. The index is an infix cell key — <c>game[from]</c>, <c>$each</c>, <c>$local:&lt;name&gt;</c>, or
    /// any expression — never a literal number, which would only name a row the long way. Admitted wherever a row is
    /// named: a <c>compareState</c> <c>state</c>/<c>comparandState</c>, a <c>$reduce:</c> or <c>$match:</c> row, a
    /// <c>$zone:</c> endpoint's zone, a transfer's <c>from</c>/<c>to</c>, and an expression's row. An index outside
    /// the table or at an empty entry selects no zone, and the rule's evaluation is not for it: the gate reads closed
    /// before any conjunct is consulted, and the rule trace names what each spelling selected.</summary>
    public const string LiveZonePrefix = "$zones[";
    /// <summary>The prefix; <c>$match:&lt;pattern&gt;:&lt;row&gt;[:&lt;direction&gt;]</c> runs a <c>patterns</c> row
    /// over a word: a board ray from the operand key's origin (exclusive) in the direction (or every direction under
    /// <c>any</c>), an ordered zone's attribute values in pile order, a history ring in push order, or a keyed row's
    /// own cells. Reads acceptance 1 or 0, or under a facet the longest accepted prefix, accepting directions, or
    /// the start/length of a selected non-empty occurrence.</summary>
    public const string MatchPrefix = "$match:";
    /// <summary>The prefix; <c>$odds:&lt;query&gt;:&lt;generator&gt;:&lt;draws&gt;[:&lt;target&gt;]</c> reads an exact
    /// discrete distribution property computed through <see cref="Puck.Maths.GeneratingFunction"/> over a declared
    /// numeric generator (<c>uniformRange</c> or <c>weightedNumeric</c>). Queries without a target: <c>total</c>
    /// (Int), <c>expected</c> (Fixed Q48.16, single-rounded), <c>expectedInt</c> (Int, ties to even). Queries with a
    /// target integer expression: <c>count</c>, <c>atLeast</c>, <c>atMost</c> (Int), and <c>prob</c>,
    /// <c>probAtLeast</c>, <c>probAtMost</c> (Fixed Q48.16, single-rounded).</summary>
    public const string OddsPrefix = "$odds:";
    /// <summary>The prefix; <c>$bagOdds:&lt;query&gt;:&lt;row&gt;:&lt;draws&gt;[:&lt;target&gt;]</c> reads an exact
    /// without-replacement draw distribution computed through <see cref="Puck.Maths.GeneratingFunction.FromBagDraw(ReadOnlySpan{long}, int, Puck.Maths.NumberTheoreticTransformPlan?, long)"/>
    /// over a live keyed integer row's current elements. Supports the same queries as <see cref="OddsPrefix"/>.</summary>
    public const string BagOddsPrefix = "$bagOdds:";
    /// <summary>The prefix; <c>$fingerprint:&lt;row&gt;[:&lt;seed&gt;]</c> computes the exact Schwartz–Zippel
    /// multiset fingerprint (<see cref="Puck.Maths.MultisetFingerprint"/>) of a live keyed integer row's current
    /// elements over <see cref="Puck.Maths.MultisetFingerprint.DefaultField"/> at the seeded evaluation point.</summary>
    public const string FingerprintPrefix = "$fingerprint:";
    /// <summary>The prefix; <c>$reduce:&lt;op&gt;:&lt;row&gt;</c> aggregates every cell a keyed (or slot) row
    /// declares — <c>max</c>/<c>min</c>/<c>sum</c> read the row's own <c>CellKind</c>, <c>count</c> is always
    /// integer (the number of cells present, regardless of what they hold), and <c>arrangementRank</c> is an ordered
    /// zone's order as one integer (the Lehmer rank relative to its token domain's order, k ≤ 20). <c>position</c> is
    /// the one op that reads a key: the operand's key names a cell, and the answer is its zero-based position among
    /// the row's cells in their order (-1 when the row does not hold it). The reserved-channel exemption from
    /// the compiler's ordinary (row, key) pair rule: a reduction addresses the whole row rather
    /// than one cell, so it is the one place a keyed row is read with no key at all — admitted deliberately, not a
    /// hole in the pair rule (the compiler's reduce branch). The optional suffix
    /// <c>:where:&lt;filterRow&gt;</c> restricts the aggregate to matching keys whose numeric filter cell is nonzero.
    /// <c>:between:&lt;lower&gt;:&lt;upper&gt;</c> restricts it to live values within inclusive bounds, lowered as
    /// numeric literals in the source row's kind. Both suffixes may appear once, in either order; arrangementRank
    /// admits neither filter.</summary>
    public const string ReducePrefix = "$reduce:";
    /// <summary>The prefix; <c>$symmetry:&lt;function&gt;[:&lt;argument&gt;]:&lt;row&gt;</c> reads a cell holding a
    /// symmetry-lattice node (0..239, <c>Puck.Maths.SymmetryLattice</c>) through one of the lattice's own maps — the
    /// row is named last and the operand's <c>key</c> addresses the cell exactly as an ordinary row read does, so a
    /// per-body node table reads through <c>$each</c> or a <c>$cell:</c> indirection unchanged. Functions:
    /// <c>ring</c> (the node's ring, 0..7), <c>antipode</c>, <c>canonicalRay</c> (the smaller node of the antipodal
    /// pair), <c>cycle:&lt;steps&gt;</c> (the node carried that many positions around its ring, negative walks back),
    /// <c>reflect:&lt;other&gt;</c> (the node reflected through the other node's hyperplane), <c>orthogonal:&lt;other&gt;</c>
    /// (1 when the two nodes' rays are orthogonal, else 0), <c>innerProduct:&lt;other&gt;</c> (the two roots' exact
    /// pairing, -2..2 — 1 names one of the 56 neighbours at sixty degrees), and <c>projectionX</c>/<c>projectionY</c>
    /// (the node's point on the plane of eight rings, a fixed value). <c>&lt;other&gt;</c> is a node literal or
    /// <c>cell:&lt;row&gt;[.&lt;key&gt;]</c>, a second cell read live. A source cell holding no node (outside 0..239)
    /// reads <c>-1</c> for the node-valued functions, <c>0</c> for <c>orthogonal</c>, <c>innerProduct</c> and the projections — the
    /// ordinary "absent reads as the neutral value" convention. A <c>fixed</c> source cell's node is the whole part of
    /// its value, the same reading a cycle lattice output takes. With
    /// a cycle lattice's <c>Node</c> output driving a row and this channel reading it, a rule can gate
    /// on the ring a walk has reached, reflect one player's arrangement onto another's, or test two placements for
    /// orthogonality — the lattice's whole symmetry group, reached through <c>compareState</c>/<c>fromState</c>.</summary>
    public const string SymmetryPrefix = "$symmetry:";
    /// <summary>The prefix of a static table read: <c>$table:&lt;name&gt;:&lt;key&gt;</c>, where the key is an
    /// integer literal, a <c>$cell:&lt;row&gt;:&lt;key&gt;</c> indirection, or the bound <c>$each</c> key.</summary>
    public const string TablePrefix = "$table:";
    /// <summary>Compares the server's own completed-tick counter — <c>compareState("$tick", greaterOrEqual, 600)</c>
    /// is "at 2.5 seconds", with no clock read anywhere.</summary>
    public const string Tick = "$tick";
    /// <summary>The hypothetical search ply; zero during live rule evaluation.</summary>
    public const string SearchPly = "$search:ply";
    /// <summary>The dynamic key prefix; <c>$zone:&lt;row&gt;:first|last</c> returns the endpoint member's
    /// original string key from an ordered zone in the active store. An empty zone resolves to the empty key,
    /// which reads absent and cannot address a write. The zone may be a live <c>$zones[&lt;index&gt;]</c>.</summary>
    public const string ZoneKeyPrefix = "$zone:";
}
