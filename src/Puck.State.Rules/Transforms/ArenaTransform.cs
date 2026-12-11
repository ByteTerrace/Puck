namespace Puck.State.Rules;

/// <summary>One key of an <see cref="ArenaTransform.SortZone"/>: a numeric attribute row over the zone's token
/// domain, addressed by catalog ordinal.</summary>
/// <param name="RowOrdinal">The attribute row's catalog ordinal.</param>
/// <param name="Descending">Whether the greatest value comes first under this key.</param>
public readonly record struct ArenaSortKey(int RowOrdinal, bool Descending);
/// <summary>One weighted term of an <see cref="ArenaTransform.Mix"/>.</summary>
/// <param name="Source">The term's vector source.</param>
/// <param name="Weight">The term's weight, in [-1000, 1000] and never zero.</param>
public readonly record struct ArenaMixTerm(VectorSource Source, int Weight);
/// <summary>One amount of an <see cref="ArenaTransform.Components"/>, its rows resolved.</summary>
/// <param name="Of">The members' amounts row.</param>
/// <param name="Into">The components' totals row.</param>
/// <param name="Held">The members' held amounts row, or -1.</param>
public readonly record struct ArenaComponentSum(int Of, int Into, int Held);
/// <summary>A <see cref="StateTransform"/> with every row, cell key, board cell, topology direction, pattern, and
/// admitted value already resolved against a catalog: the form the transform kernels apply and the only form that
/// reaches a <see cref="StateArena"/>.</summary>
/// <remarks>Resolution happens once, through
/// <see cref="RuleCompiler.TryResolveTransform(StateTransform, RuleCompileContext, out ArenaTransform?, out string)"/>,
/// so no row or key name is read on the firing path, except the sources of a declared cell set, which
/// <see cref="CellSetLowering"/> resolves against the arena's catalog each time it lowers the set. The parts a rule
/// resolves fresh every firing — a dynamic key and a live zone end — travel beside the transform in an
/// <see cref="ArenaTransformBinding"/> rather than in a rebuilt record.</remarks>
[Union]
public abstract record ArenaTransform {
    private protected ArenaTransform() { }

    // Resolved selector and declared-set dependencies survive live binding substitution.
    internal IReadOnlyList<int> DisclosureReads { get; set; } = [];
    // The dependencies only one binding of a sweep reads: a family member the binding's own key selects
    // (CellReach.Member), checked at a firing whose key spells its member index and priced once per binding.
    internal IReadOnlyList<CellAccess> DisclosureMemberReads { get; set; } = [];

    /// <summary>A compiled finite-domain solve with resolved input and output state slots.</summary>
    /// <param name="Plan">The immutable binary-constraint plan.</param>
    /// <param name="Inputs">An input row ordinal per unknown; -1 uses its full declared domain.</param>
    /// <param name="Outputs">The destination row ordinals in declaration order.</param>
    /// <param name="Slot">The arena's scalar slot key.</param>
    /// <param name="Budget">The maximum solver work units for this firing.</param>
    /// <param name="Refusal">The row recording the solve's verdict, or -1 to refuse the firing instead.</param>
    /// <param name="Count">The row receiving the count of every answer, or -1 to count nothing.</param>
    /// <param name="CountBudget">The work units the count may spend, apart from <paramref name="Budget"/>.</param>
    /// <param name="CountExact">The row receiving 1 when the count is exact and 0 when it is a lower bound, or -1.</param>
    public sealed record SolveFinite(FiniteConstraintPlan Plan, IReadOnlyList<int> Inputs, IReadOnlyList<int> Outputs, CellKey Slot, int Budget,
        int Refusal = -1, int Count = -1, int CountBudget = 0, int CountExact = -1) : ArenaTransform;
    /// <summary>A compiled minimum-cost assignment with resolved state addresses; <c>Optimum</c>, <c>WorkRow</c>,
    /// <c>Checkpoint</c>, <c>Variant</c> and <c>Alternatives</c> are -1 when unnamed.</summary>
    public sealed record SolveAssignment(WeightedAssignment Model, int OpenTargets, int Checkpoint, int WorkRow,
        IReadOnlyList<int> Sources, CellKey Slot, int Budget, bool CheckOnly, int Optimum = -1, int Refusal = -1,
        int Variant = -1, int Alternatives = -1) : ArenaTransform;

    /// <summary>A compiled multiple-choice knapsack with resolved state addresses.</summary>
    internal sealed record SolveKnapsack(ChoiceKnapsack Model, int Capacity, IReadOnlyList<int> Groups,
        CellKey Slot, int Budget, bool CheckOnly, int Optimum = -1, int Refusal = -1, int Ties = -1, int Variant = -1) : ArenaTransform;

    /// <summary>Reorders an ordered zone into the arrangement at a Lehmer rank read from an integer cell.</summary>
    /// <param name="RowOrdinal">The ordered zone's catalog ordinal.</param>
    /// <param name="DomainRowOrdinal">The zone's token-domain row's catalog ordinal.</param>
    /// <param name="FromRowOrdinal">The integer row the rank is read from.</param>
    /// <param name="FromKey">The cell of that row.</param>
    public sealed record Arrange(int RowOrdinal, int DomainRowOrdinal, int FromRowOrdinal, CellKey FromKey) : ArenaTransform;
    /// <summary>Rewrites a board from one or two sources over the same topology, cell by cell. A source is a board
    /// row or a declared cell set.</summary>
    /// <param name="RowOrdinal">The board written, or <c>-1</c> when a live end supplies it.</param>
    /// <param name="Operation">What is written.</param>
    /// <param name="LeftRowOrdinal">The first source board's catalog ordinal, or <c>-1</c> when there is none or a live end
    /// supplies it.</param>
    /// <param name="RightRowOrdinal">The second source board's catalog ordinal, or <c>-1</c>.</param>
    /// <param name="Direction">The validated direction ordinal for a shift, or <c>-1</c>.</param>
    /// <param name="Element">The validated point-group element for an image, or <c>-1</c>.</param>
    /// <param name="Value">The admitted value written to every member.</param>
    /// <param name="LeftSet">The first source when it is a declared cell set, read in place of
    /// <paramref name="LeftRowOrdinal"/>; <see langword="null"/> otherwise.</param>
    /// <param name="RightSet">The second source when it is a declared cell set, read in place of
    /// <paramref name="RightRowOrdinal"/>; <see langword="null"/> otherwise.</param>
    public sealed record BoardCombine(int RowOrdinal, BoardCombineOp Operation, int LeftRowOrdinal, int RightRowOrdinal, int Direction, int Element, long Value,
        CellSetRow? LeftSet = null, CellSetRow? RightSet = null) : ArenaTransform;
    /// <summary>Writes into an integer board every cell's cheapest path cost to the nearest goal
    /// (<see cref="StateTransform.BoardDistance"/>).</summary>
    /// <param name="RowOrdinal">The integer board written, or <c>-1</c> when a live end supplies it.</param>
    /// <param name="CostRowOrdinal">The integer board of entry costs.</param>
    /// <param name="GoalsRowOrdinal">The board whose members are the goals, or <c>-1</c> when
    /// <paramref name="GoalsSet"/> names them or a live end supplies it.</param>
    /// <param name="Limit">The authored greatest distance, or <see cref="long.MaxValue"/> for none; the written row's
    /// declared upper bound limits it further.</param>
    /// <param name="Unreached">The value a cell with no goal within the limit reads.</param>
    /// <param name="GoalsSet">The goals when they are a declared cell set; <see langword="null"/> otherwise.</param>
    public sealed record BoardDistance(int RowOrdinal, int CostRowOrdinal, int GoalsRowOrdinal, long Limit, long Unreached, CellSetRow? GoalsSet = null) : ArenaTransform;
    /// <summary>Writes into an integer board every cell's fewest hops from one source cell
    /// (<see cref="StateTransform.BoardHops"/>).</summary>
    /// <param name="RowOrdinal">The integer board written, or <c>-1</c> when a live end supplies it.</param>
    /// <param name="BoardRowOrdinal">The board read for occupancy, or <c>-1</c> when a live end supplies it.</param>
    /// <param name="From">The source cell's interned key when it is literal; the default when a dynamic key supplies it.</param>
    /// <param name="Origin">The literal source cell's ordinal, or <c>-1</c> when a dynamic key supplies it.</param>
    /// <param name="Unreached">The value a cell no chain reaches reads.</param>
    public sealed record BoardHops(int RowOrdinal, int BoardRowOrdinal, CellKey From, int Origin, long Unreached) : ArenaTransform;
    /// <summary>Clears every enclosed group beside one board cell, writing the board's empty value over its
    /// members.</summary>
    /// <param name="RowOrdinal">The board's catalog ordinal, or <c>-1</c> when a live end supplies it.</param>
    /// <param name="From">The placed value's cell key; a dynamic key arrives in the binding instead.</param>
    /// <param name="Origin">The placed value's topology cell ordinal, or <c>-1</c> when a dynamic key supplies
    /// it.</param>
    /// <param name="Lower">The enclosed range's inclusive low end.</param>
    /// <param name="Upper">The enclosed range's inclusive high end.</param>
    /// <param name="BoundaryLower">The inclusive low end of the liberty range.</param>
    /// <param name="BoundaryUpper">The inclusive high end of the liberty range.</param>
    /// <param name="BoundsComputed">Whether the rule computes some bound, which a firing's binding then supplies
    /// (<see cref="TransformIntegers"/>); the transform is priced for the costliest range.</param>
    public sealed record ClearEnclosed(int RowOrdinal, CellKey From, int Origin, long Lower, long Upper, long BoundaryLower, long BoundaryUpper, bool BoundsComputed = false) : ArenaTransform;
    /// <summary>Writes the normalized mean of a vector table's admitted rows.</summary>
    /// <param name="IntoRowOrdinal">The destination row's catalog ordinal.</param>
    /// <param name="IntoKey">The destination cell key.</param>
    /// <param name="FromRowOrdinal">The source table's catalog ordinal.</param>
    /// <param name="WhereRowOrdinal">The keyed Bool filter row's catalog ordinal, or <c>-1</c>.</param>
    public sealed record Mean(int IntoRowOrdinal, CellKey IntoKey, int FromRowOrdinal, int WhereRowOrdinal) : ArenaTransform;
    /// <summary>Writes one vector into a cell with its components unchanged.</summary>
    /// <param name="IntoRowOrdinal">The destination row's catalog ordinal.</param>
    /// <param name="IntoKey">The destination cell key.</param>
    /// <param name="From">The vector to write.</param>
    public sealed record Copy(int IntoRowOrdinal, CellKey IntoKey, VectorSource From) : ArenaTransform;
    /// <summary>Writes the normalized sum of one to eight weighted vector terms.</summary>
    /// <param name="IntoRowOrdinal">The destination row's catalog ordinal.</param>
    /// <param name="IntoKey">The destination cell key.</param>
    /// <param name="Terms">The weighted terms, in authored order.</param>
    public sealed record Mix(int IntoRowOrdinal, CellKey IntoKey, IReadOnlyList<ArenaMixTerm> Terms) : ArenaTransform;
    /// <summary>Ranks a vector table against a query and writes the closest keys, scores, or values.</summary>
    /// <param name="IntoRowOrdinal">The destination row's catalog ordinal.</param>
    /// <param name="FromRowOrdinal">The source table's catalog ordinal.</param>
    /// <param name="Query">The query vector.</param>
    /// <param name="K">How many results the ranking writes.</param>
    /// <param name="Threshold">The inclusive score cutoff, or <see langword="null"/>.</param>
    /// <param name="WhereRowOrdinal">The keyed Bool filter row's catalog ordinal, or <c>-1</c>.</param>
    /// <param name="Exclude">The key excluded from the candidates, or the invalid default.</param>
    /// <param name="Farthest">Whether the ranking takes the farthest rather than the nearest.</param>
    public sealed record Nearest(int IntoRowOrdinal, int FromRowOrdinal, VectorSource Query, int K, long? Threshold, int WhereRowOrdinal, CellKey Exclude, bool Farthest) : ArenaTransform;
    /// <summary>Refreshes a knowledge row from its declared source, positions, and visibility mask.</summary>
    /// <param name="RowOrdinal">The knowledge row's catalog ordinal.</param>
    /// <param name="SourceRowOrdinal">The token property row, or the board used by a direct projection.</param>
    /// <param name="MaskRowOrdinal">The board whose non-zero cells are visible.</param>
    /// <param name="PositionsRowOrdinal">The token-keyed row mapping each token to its current board cell, or -1
    /// for a direct board projection.</param>
    public sealed record Observe(int RowOrdinal, int SourceRowOrdinal, int MaskRowOrdinal, int PositionsRowOrdinal) : ArenaTransform;
    /// <summary>Moves one bound live pool token and the matching selectively pushable outward run one topology cell.</summary>
    public sealed record PushRay(int PoolOrdinal, int CellFieldOrdinal, int ValueFieldOrdinal, int OriginBindingSlot, CompiledTopology Topology, int Direction, CompiledPattern Pattern, CompiledPattern PushPattern, CompiledPattern StopPattern, long Empty) : ArenaTransform;
    /// <summary>Stores a vector into a table unless a near duplicate is already there.</summary>
    /// <param name="IntoRowOrdinal">The destination table's catalog ordinal.</param>
    /// <param name="Key">The key the stored vector takes.</param>
    /// <param name="From">The source vector.</param>
    /// <param name="UnlessWithinQ16">The near-duplicate threshold in Q48.16: a cosine in [0, 1] in a cosine space, or a
    /// distance of at least zero in a euclidean space's units.</param>
    public sealed record Remember(int IntoRowOrdinal, CellName Key, VectorSource From, long UnlessWithinQ16) : ArenaTransform;
    /// <summary>Writes a position into a vector cell of a euclidean space.</summary>
    /// <param name="IntoRowOrdinal">The destination row's catalog ordinal.</param>
    /// <param name="IntoKey">The destination cell key.</param>
    /// <param name="RawComponents">The position's raw Q48.16 values in the space's units, one per dimension; the arena
    /// quantizes them by the space's scale.</param>
    public sealed record Point(int IntoRowOrdinal, CellKey IntoKey, long[] RawComponents) : ArenaTransform;
    /// <summary>Writes one value over the longest run a pattern accepts, walked outward from an origin.</summary>
    /// <param name="RowOrdinal">The board row's catalog ordinal.</param>
    /// <param name="Origin">The origin's topology cell ordinal, excluded from the read word and the write, or
    /// <c>-1</c> when a dynamic key supplies it.</param>
    /// <param name="Direction">The direction ordinal the ray steps in.</param>
    /// <param name="Pattern">The compiled pattern over the board's own raw values.</param>
    /// <param name="Value">The admitted value written to every cell of the accepted prefix.</param>
    public sealed record SetRay(int RowOrdinal, int Origin, int Direction, CompiledPattern Pattern, long Value) : ArenaTransform;
    /// <summary>Reorders a keyed row or zone by one Fisher-Yates pass over a stream-draw site.</summary>
    /// <param name="RowOrdinal">The reordered row's catalog ordinal.</param>
    /// <param name="DrawRowOrdinal">The integer stream-draw site supplying the samples.</param>
    public sealed record Shuffle(int RowOrdinal, int DrawRowOrdinal) : ArenaTransform;
    /// <summary>Reorders a keyed or ordered numeric row by its own cell values, stably.</summary>
    /// <param name="RowOrdinal">The keyed or ordered numeric row's catalog ordinal.</param>
    /// <param name="Descending">Whether the greatest value comes first.</param>
    public sealed record SortKeyed(int RowOrdinal, bool Descending) : ArenaTransform;
    /// <summary>Writes every cell of a keyed numeric row into the same key of another row of its kind.</summary>
    /// <param name="RowOrdinal">The written row's catalog ordinal, or <c>-1</c> when a live end supplies it.</param>
    /// <param name="FromRowOrdinal">The read row's catalog ordinal, or <c>-1</c> when a live end supplies it.</param>
    public sealed record CopyRow(int RowOrdinal, int FromRowOrdinal) : ArenaTransform;
    /// <summary>Publishes a graph's connected components (<see cref="StateTransform.Components"/>) with its rows
    /// resolved; an optional row's ordinal is -1.</summary>
    /// <param name="Members">The members row.</param>
    /// <param name="From">The links' first ends.</param>
    /// <param name="To">The links' second ends.</param>
    /// <param name="Active">The links' switches, or -1.</param>
    /// <param name="Labels">The labels row.</param>
    /// <param name="Sums">The summed amounts.</param>
    /// <param name="Changed">The changed row, or -1.</param>
    /// <param name="Revision">The revision slot, or -1.</param>
    /// <param name="RevisionText">The revision of the rules that sweep the changed row, recorded in the revision slot.</param>
    /// <param name="Slot">The arena's slot key, the revision slot's cell.</param>
    /// <param name="MemberCapacity">The most members the members row holds.</param>
    /// <param name="LinkCapacity">The most links the link rows hold.</param>
    public sealed record Components(int Members, int From, int To, int Active, int Labels, IReadOnlyList<ArenaComponentSum> Sums,
        int Changed, int Revision, string RevisionText, CellKey Slot, int MemberCapacity, int LinkCapacity) : ArenaTransform {
        /// <summary>Gets what names one projection across recompiles: every row it reads and writes, and the
        /// capacities its tables are sized by. A reload that leaves these alone keeps the projection it built.</summary>
        public string Identity { get; } = ($"{Members},{From},{To},{Active},{Labels},{Changed},{Revision},{MemberCapacity},{LinkCapacity}|" +
            string.Join(separator: '|', values: Sums.Select(selector: static sum => $"{sum.Of},{sum.Into},{sum.Held}")));
    }
    /// <summary>Reorders an ordered zone by attribute rows over its token domain, stably.</summary>
    /// <param name="RowOrdinal">The ordered zone's catalog ordinal.</param>
    /// <param name="By">The attribute keys, in precedence order.</param>
    public sealed record SortZone(int RowOrdinal, IReadOnlyList<ArenaSortKey> By) : ArenaTransform;
    /// <summary>Moves selected tokens between ordered zones, preserving identity.</summary>
    /// <param name="FromRowOrdinal">The source zone's catalog ordinal, or <c>-1</c> when a live end supplies
    /// it.</param>
    /// <param name="ToRowOrdinal">The destination zone's catalog ordinal, or <c>-1</c> when a live end supplies
    /// it.</param>
    /// <param name="Selector">The source selector.</param>
    /// <param name="Key">The token key for key or slice selection; a dynamic key arrives in the binding
    /// instead.</param>
    /// <param name="InsertFirst">Whether the tokens enter the destination at its head.</param>
    /// <param name="DrawRowOrdinal">The stream-draw site for random selection, or <c>-1</c>.</param>
    /// <param name="Count">How many tokens move, each selected afresh from what remains.</param>
    /// <param name="CountComputed">Whether the rule computes the count, which a firing's binding then supplies
    /// (<see cref="TransformIntegers"/>); the transfer is priced for its source's whole capacity.</param>
    public sealed record Transfer(int FromRowOrdinal, int ToRowOrdinal, ZoneSelector Selector, CellKey Key, bool InsertFirst, int DrawRowOrdinal, int Count, bool CountComputed = false) : ArenaTransform;
    /// <summary>Writes one value into every board cell of a cell set: the bits of a mask read from a cell, or the
    /// members of a declared cell set.</summary>
    /// <param name="RowOrdinal">The board row's catalog ordinal; over a topology of at most 64 cells when the set is a
    /// mask.</param>
    /// <param name="SetRowOrdinal">The integer row the mask is read from, or <c>-1</c> for a declared set.</param>
    /// <param name="SetKey">The cell of that row; a dynamic key arrives in the binding instead.</param>
    /// <param name="Value">The admitted value written to every member.</param>
    /// <param name="Set">The declared cell set read in place of a mask, or <see langword="null"/>.</param>
    public sealed record WriteSet(int RowOrdinal, int SetRowOrdinal, CellKey SetKey, long Value, CellSetRow? Set = null) : ArenaTransform;
}
/// <summary>The parts of an <see cref="ArenaTransform"/> a rule firing resolves fresh: the one dynamic key a
/// transform may carry, the two live zone ends a transfer may carry, and the live pool mover a pushRay
/// carries.</summary>
/// <remarks>A binding is a value, so a firing substitutes without rebuilding the transform. Each row travels as
/// its ordinal plus one, so the default carrier is <see cref="None"/> and substitutes nothing rather than
/// addressing row zero.</remarks>
public readonly record struct ArenaTransformBinding {
    private readonly int m_from;
    private readonly int m_to;

    /// <summary>Initializes a binding.</summary>
    /// <param name="bindsKey">Whether <paramref name="key"/> replaces the transform's own key.</param>
    /// <param name="key">The resolved key; the invalid default names no cell and refuses.</param>
    /// <param name="fromRowOrdinal">The resolved source row, or <c>-1</c> to keep the transform's own.</param>
    /// <param name="toRowOrdinal">The resolved destination row, or <c>-1</c> to keep the transform's own.</param>
    /// <param name="bindsInstance">Whether <paramref name="instance"/> supplies a live pool mover.</param>
    /// <param name="instance">The live pool mover.</param>
    /// <param name="each">The integer the firing's <c>$each</c> key spells, or <see langword="null"/> when the firing binds
    /// none or its key spells no integer.</param>
    /// <param name="integers">The whole numbers the firing computed for the transform's arguments.</param>
    public ArenaTransformBinding(bool bindsKey = false, CellKey key = default, int fromRowOrdinal = -1, int toRowOrdinal = -1, bool bindsInstance = false, StateInstanceHandle instance = default, long? each = null, TransformIntegers integers = default) {
        BindsKey = bindsKey;
        BindsInstance = bindsInstance;
        Each = each;
        Instance = instance;
        Integers = integers;
        Key = key;
        m_from = Math.Max(
            val1: 0,
            val2: (fromRowOrdinal + 1)
        );
        m_to = Math.Max(
            val1: 0,
            val2: (toRowOrdinal + 1)
        );
    }

    /// <summary>Gets the binding that substitutes nothing.</summary>
    public static ArenaTransformBinding None => default;
    /// <summary>Gets a value indicating whether <see cref="Key"/> replaces the transform's own key.</summary>
    public bool BindsKey { get; }
    /// <summary>Gets a value indicating whether <see cref="Instance"/> supplies a live pool mover.</summary>
    public bool BindsInstance { get; }
    /// <summary>Gets the integer the firing's <c>$each</c> key spells, which decides the reads only that binding makes
    /// (a family member its key selects); <see langword="null"/> when unknown, which checks every binding's.</summary>
    public long? Each { get; }
    /// <summary>Gets the live pool mover.</summary>
    public StateInstanceHandle Instance { get; }
    /// <summary>Gets the whole numbers the firing computed for the transform's arguments.</summary>
    public TransformIntegers Integers { get; }
    /// <summary>Gets the resolved source row's catalog ordinal, or <c>-1</c>.</summary>
    public int FromRowOrdinal => (m_from - 1);
    /// <summary>Gets the resolved key; the invalid default names no cell.</summary>
    public CellKey Key { get; }
    /// <summary>Gets the resolved destination row's catalog ordinal, or <c>-1</c>.</summary>
    public int ToRowOrdinal => (m_to - 1);

    /// <summary>Returns the key this binding substitutes, or the transform's own.</summary>
    /// <param name="own">The transform's own key.</param>
    /// <returns>The key to address with.</returns>
    public CellKey KeyOr(CellKey own) => (BindsKey
        ? Key
        : own
    );
    /// <summary>Returns the source row this binding substitutes, or the transform's own.</summary>
    /// <param name="own">The transform's own source row ordinal.</param>
    /// <returns>The row ordinal to read.</returns>
    public int FromOr(int own) => ((m_from > 0)
        ? (m_from - 1)
        : own
    );
    /// <summary>Returns the destination row this binding substitutes, or the transform's own.</summary>
    /// <param name="own">The transform's own destination row ordinal.</param>
    /// <returns>The row ordinal to write.</returns>
    public int ToOr(int own) => ((m_to > 0)
        ? (m_to - 1)
        : own
    );
}
/// <summary>The whole numbers a firing computed for a transform's arguments, by each argument's place among the
/// ones its transform reads (a transfer's count is place 0; a <c>clearEnclosed</c>'s bounds are places 0 to 3, low and
/// high end, then the boundary's); a place the firing did not compute keeps the transform's own value.</summary>
/// <remarks>A value, so a firing substitutes its arguments without rebuilding the transform.</remarks>
public readonly record struct TransformIntegers {
    /// <summary>The most arguments one transform computes.</summary>
    public const int MaxPlaces = 4;

    private readonly byte m_computed;
    private readonly long m_first;
    private readonly long m_second;
    private readonly long m_third;
    private readonly long m_fourth;

    private TransformIntegers(byte computed, long first, long second, long third, long fourth) {
        m_computed = computed;
        m_first = first;
        m_second = second;
        m_third = third;
        m_fourth = fourth;
    }

    /// <summary>Returns these integers with the one at <paramref name="place"/> computed as <paramref name="value"/>.</summary>
    /// <param name="place">The argument's place, 0 to <see cref="MaxPlaces"/> - 1.</param>
    /// <param name="value">The computed value.</param>
    /// <returns>The integers.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="place"/> is outside 0 to <see cref="MaxPlaces"/> - 1.</exception>
    public TransformIntegers With(int place, long value) => place switch {
        0 => new(computed: (byte)(m_computed | 1), first: value, second: m_second, third: m_third, fourth: m_fourth),
        1 => new(computed: (byte)(m_computed | 2), first: m_first, second: value, third: m_third, fourth: m_fourth),
        2 => new(computed: (byte)(m_computed | 4), first: m_first, second: m_second, third: value, fourth: m_fourth),
        3 => new(computed: (byte)(m_computed | 8), first: m_first, second: m_second, third: m_third, fourth: value),
        _ => throw new ArgumentOutOfRangeException(paramName: nameof(place), actualValue: place, message: $"a transform computes at most {MaxPlaces} arguments"),
    };
    /// <summary>Returns the value computed at <paramref name="place"/>, or the transform's own.</summary>
    /// <param name="place">The argument's place.</param>
    /// <param name="own">The transform's own value.</param>
    /// <returns>The value to use.</returns>
    public long Or(int place, long own) => (((m_computed >> place) & 1) == 0)
        ? own
        : place switch {
            0 => m_first,
            1 => m_second,
            2 => m_third,
            _ => m_fourth,
        };
}
/// <summary>A transform argument its rule computes: the argument's place (<see cref="TransformIntegers"/>) and the
/// address a firing reads it through as a whole number.</summary>
/// <param name="Place">The argument's place.</param>
/// <param name="Reference">The address the value resolves through.</param>
public readonly record struct TransformIntegerRef(int Place, CompiledCellRef Reference);
