using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;

namespace Puck.State;

/// <summary>Selection of a single token from a zone.</summary>
[JsonConverter(typeof(StrictEnumConverter<ZoneSelector>))]
public enum ZoneSelector : byte {
    /// <summary>Select by stable token identity.</summary>
    Key,
    /// <summary>Select the first cell of an ordered zone.</summary>
    First,
    /// <summary>Select the last cell of an ordered zone.</summary>
    Last,
    /// <summary>Select by one draw from an explicitly named stream-draw state row.</summary>
    Random,
    /// <summary>Select the keyed token and every token after it in the zone — a cascade's tail, moved in order as one
    /// run ending at the last token of its ordered zone.</summary>
    Slice,
}
/// <summary>What <see cref="StateTransform.BoardCombine"/> writes into its board, cell by cell. A cell is a member of a
/// board when its value is not the board's declared <c>empty</c>.</summary>
[JsonConverter(typeof(StrictEnumConverter<BoardCombineOp>))]
public enum BoardCombineOp : byte {
    /// <summary>Every cell of <c>left</c>, value for value, including its empty value even when the target's differs.</summary>
    Copy,
    /// <summary>Every cell a member.</summary>
    Fill,
    /// <summary>No cell a member.</summary>
    Clear,
    /// <summary>Members of both <c>left</c> and <c>right</c>.</summary>
    And,
    /// <summary>Members of either.</summary>
    Or,
    /// <summary>Members of exactly one.</summary>
    Xor,
    /// <summary>Members of <c>left</c> that are not members of <c>right</c>.</summary>
    AndNot,
    /// <summary>Every cell that is not a member of <c>left</c>.</summary>
    Not,
    /// <summary>Each member of <c>left</c> moved one step along <c>direction</c>; a member with no neighbour that way
    /// drops — the same move <c>boardShift</c> makes on a 64-bit mask.</summary>
    Shift,
    /// <summary>Each member of <c>left</c> carried through the point-group <c>element</c> — the same move
    /// <c>boardImage</c> makes.</summary>
    Image,
    /// <summary>The members of <c>left</c> and every member of <c>right</c> a path of members of <c>right</c> joins to
    /// one, stepping in every direction of the topology: a flood fill from <c>left</c> through <c>right</c>, finished in
    /// the one firing.</summary>
    Reach,
}
/// <summary>The closed set of atomic state transforms. Each folds one candidate document and journals once.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
[JsonDerivedType(typeof(StateTransform.Transfer), "transfer")]
[JsonDerivedType(typeof(StateTransform.SetRay), "setRay")]
[JsonDerivedType(typeof(StateTransform.PushRay), "pushRay")]
[JsonDerivedType(typeof(StateTransform.Shuffle), "shuffle")]
[JsonDerivedType(typeof(StateTransform.Sort), "sort")]
[JsonDerivedType(typeof(StateTransform.SolveFinite), "solveFinite")]
[JsonDerivedType(typeof(StateTransform.WriteSet), "writeSet")]
[JsonDerivedType(typeof(StateTransform.BoardCombine), "boardCombine")]
[JsonDerivedType(typeof(StateTransform.BoardDistance), "boardDistance")]
[JsonDerivedType(typeof(StateTransform.BoardHops), "boardHops")]
[JsonDerivedType(typeof(StateTransform.Arrange), "arrange")]
[JsonDerivedType(typeof(StateTransform.CopyRow), "copyRow")]
[JsonDerivedType(typeof(StateTransform.Components), "components")]
[JsonDerivedType(typeof(StateTransform.ClearEnclosed), "clearEnclosed")]
[JsonDerivedType(typeof(StateTransform.Observe), "observe")]
[JsonDerivedType(typeof(StateTransform.Mix), "mix")]
[JsonDerivedType(typeof(StateTransform.Mean), "mean")]
[JsonDerivedType(typeof(StateTransform.Nearest), "nearest")]
[JsonDerivedType(typeof(StateTransform.Remember), "remember")]
[JsonDerivedType(typeof(StateTransform.VectorPoint), "point")]
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public abstract record StateTransform {
    /// <summary>Lists every state row or pool this operation addresses as its subject, by name, with how it touches
    /// each: every row it writes (a draw site whose cursor it advances included, and a <see cref="PushRay"/>'s pool)
    /// as <see cref="StateAccess.Write"/>, and every row it only reads (a <see cref="Sort"/>'s key rows, a source
    /// board, mask, rank, table, or vector operand) as <see cref="StateAccess.Read"/>. A row both read and written is
    /// listed once, as written. A host holding a per-row authority over the store checks each one before the
    /// operation composes: an edit grant and a declared phase guard or rule-written verdict over the rows it writes, an
    /// observe grant over the rows it reads.
    /// <para>This is an authority description, not a disclosure dependency list. Rows both read and written still
    /// influence their result; the rule compiler resolves those inputs, dynamic selectors and control flow for
    /// audience checks, and the arena checks current cell and containing-zone restrictions before applying them.</para>
    /// <para>Every arm states its own subjects, so no arm compiles without them: an operation addressing a row it
    /// did not list here would compose past every per-row check its host makes.</para></summary>
    /// <returns>The addressed names and their access, writes first, each in the operation's own order.</returns>
    public abstract IReadOnlyList<StateSubject> Subjects();

    /// <summary>Finds and publishes a satisfying assignment to integer state slots as one firing.</summary>
    /// <param name="Variables">Unknowns in deterministic tie-break order.</param>
    /// <param name="Relations">Binary compatibility tables, all required to hold.</param>
    /// <param name="Budget">Maximum work units for the selected solver.</param>
    /// <param name="Assignment">Optional weighted distinct-target model. It cannot be combined with binary relations.</param>
    /// <param name="Knapsack">Optional shared-capacity model. It cannot be combined with an assignment or binary relations.</param>
    /// <param name="Refusal">Optional integer slot that records a verdict instead of refusing the firing: 0 when the
    /// solver answered, 1 when it proved no legal answer exists (or a checked choice is illegal), 2 when its budget ran
    /// out first. A refusal that is not a verdict about the problem, such as an absent input, still refuses.</param>
    /// <param name="Count">Optional count of every answer a compatibility solve admits, under its own budget; not with
    /// an assignment or a knapsack.</param>
    public sealed record SolveFinite(
        IReadOnlyList<FiniteUnknown> Variables,
        IReadOnlyList<FiniteRelation> Relations,
        int Budget = 128,
        AssignmentModel? Assignment = null,
        KnapsackModel? Knapsack = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef? Refusal = null,
        FiniteCount? Count = null
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(
            writes: (ChecksOnly ? [] : Destinations()).Concat(
                second: Named(name: Assignment?.Checkpoint?.Spelling).Concat(second: Named(name: Assignment?.Work?.Spelling))
                    .Concat(second: Named(name: Assignment?.Optimum?.Spelling)).Concat(second: Named(name: Assignment?.Alternatives?.Spelling))
                    .Concat(second: Named(name: Knapsack?.Optimum?.Spelling))
                    .Concat(second: Named(name: Knapsack?.Ties?.Spelling)).Concat(second: Named(name: Refusal?.Spelling))
                    .Concat(second: Named(name: Count?.Into?.Spelling)).Concat(second: Named(name: Count?.Exact?.Spelling))),
            reads: (Variables ?? []).Where(predicate: static variable => (variable?.From is not null)).Select(selector: static variable => variable.From!.Spelling)
                .Concat(second: Named(name: Assignment?.OpenTargets?.Spelling))
                .Concat(second: Named(name: Assignment?.Variant?.Spelling))
                .Concat(second: Named(name: Knapsack?.Capacity?.Spelling))
                .Concat(second: Named(name: Knapsack?.Variant?.Spelling))
                .Concat(second: (ChecksOnly ? Destinations() : []))
        );

        private bool ChecksOnly => ((Assignment is { CheckOnly: true }) || (Knapsack is { CheckOnly: true }));

        private IEnumerable<string> Destinations() =>
            (Variables ?? []).Where(predicate: static variable => (variable?.Into is not null)).Select(selector: static variable => variable.Into.Spelling);
    }

    // Lists the written names, then each read name not already listed.
    private static StateSubject[] Addressing(IEnumerable<string> writes, IEnumerable<string>? reads = null) {
        var subjects = new List<StateSubject>();

        foreach (var name in writes) {
            if (!subjects.Exists(match: subject => string.Equals(
                a: subject.Name,
                b: name,
                comparisonType: StringComparison.Ordinal
            ))) {
                subjects.Add(item: new StateSubject(
                    Access: StateAccess.Write,
                    Name: name
                ));
            }
        }

        foreach (var name in (reads ?? [])) {
            if (!subjects.Exists(match: subject => string.Equals(
                a: subject.Name,
                b: name,
                comparisonType: StringComparison.Ordinal
            ))) {
                subjects.Add(item: new StateSubject(
                    Access: StateAccess.Read,
                    Name: name
                ));
            }
        }

        return [.. subjects];
    }
    // A row-name operand that may be absent or blank names no row.
    private static IEnumerable<string> Named(string? name) => (string.IsNullOrWhiteSpace(value: name)
        ? []
        : [name.Trim()]
    );
    private static IEnumerable<string> VectorSubject(string? spelling) =>
        ((VectorOperand.CellOf(spelling: spelling) is { } cell) ? [cell.Name.Spelling] : []);

    /// <summary>Refreshes a knowledge board from its declared source and visibility mask; authority only.</summary>
    public sealed record Observe([property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Row) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(writes: [Row.Spelling]);
    }
    /// <summary>Moves selected tokens, preserving identity. A random draw advances only when the whole transfer commits.</summary>
    /// <param name="From">The source zone — a zone name, or in an authored rule a live zone
    /// (<c>$zones[&lt;index&gt;]</c>, an entry of the rule's <see cref="Rule.Zones"/> table selected before each
    /// firing; an index selecting none refuses the transfer by name).</param>
    /// <param name="To">The destination zone, on the same terms as <paramref name="From"/>.</param>
    /// <param name="Selector">The source selector.</param>
    /// <param name="Key">The token key for key or slice selection. In an authored rule this may be a dynamic
    /// key, resolved from the active store before each transfer; direct mutations carry the resolved literal.</param>
    /// <param name="InsertFirst">Insert at the first position rather than the last.</param>
    /// <param name="Draw">A streamDraw site for random selection; absent for other selectors.</param>
    /// <param name="Count">How many tokens move in this one transfer, 1..<c>MaxTransferCount</c>,
    /// each selected afresh from what remains (a five-card deal is one mutation); a key selection moves exactly one,
    /// and a slice selection moves the keyed token's whole tail (its count is 1). Absent, one token moves. In an
    /// authored rule it may be a value the rule computes, read every firing and refused when the source holds
    /// fewer tokens.</param>
    public sealed record Transfer(
        [property: DocumentName(WorldNameKind.Zone, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef From,
        [property: DocumentName(WorldNameKind.Zone, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef To,
        ZoneSelector Selector = ZoneSelector.Key,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef? Key = null,
        bool InsertFirst = false,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef? Draw = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StateInteger? Count = null
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(writes: ((Draw is null)
            ? [From.Spelling, To.Spelling]
            : [From.Spelling, To.Spelling, Draw.Spelling]
        ));
    }
    /// <summary>Writes the longest run a <c>patterns</c> row accepts, walked from the origin outward: the same
    /// prefix semantics as the <c>$match</c> operand's <c>prefix</c> facet, landed back on the board instead of
    /// read as a fact. Refuses when the accepted prefix is empty, so an author closes a run with the required
    /// symbol (a bracket capture is <c>plus(through) . symbol(until)</c>) rather than an unbounded one running off
    /// the board.</summary>
    /// <param name="Row">The board row.</param>
    /// <param name="From">The origin key, excluded from the read word and the write.</param>
    /// <param name="Direction">A direction in the board's topology.</param>
    /// <param name="Pattern">A <c>patterns</c> row over the board's own raw values (kind Int).</param>
    /// <param name="Value">The replacement value written to every cell of the accepted prefix.</param>
    public sealed record SetRay(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Row,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef From,
        [property: DocumentText("a direction local to the row's topology")] CellName Direction,
        [property: DocumentName(WorldNameKind.Pattern, WorldNameRole.Names)] StateChannelRef Pattern,
        long Value
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(writes: [Row.Spelling]);
    }
    /// <summary>Moves one live origin token and the outward tokens selected by <paramref name="PushPattern"/> one topology
    /// cell. A token selected by <paramref name="StopPattern"/> blocks the whole move, including when it is also selected by
    /// <paramref name="PushPattern"/>. Other occupants remain in place. The mover is the first run symbol; pushed tokens
    /// follow in ascending pool-slot order within each cell, and the first cell without a pushed token contributes
    /// its passable occupants, or <paramref name="Empty"/> when physically empty, as the terminator. The whole word
    /// must match <paramref name="Pattern"/>, otherwise no token moves.</summary>
    /// <param name="Pool">The sole pool whose live instances participate.</param>
    /// <param name="Cell">The integer field holding each token's topology cell ordinal.</param>
    /// <param name="Value">The scalar field supplying each token's pattern symbol.</param>
    /// <param name="From">The selected pool's live <paramref name="Cell"/> field, which identifies the one mover;
    /// other tokens sharing its origin remain in place.</param>
    /// <param name="Topology">The lattice the cell ordinals address.</param>
    /// <param name="Direction">A direction in that topology.</param>
    /// <param name="Pattern">The pattern matched against the movable run followed by the passable or empty terminator.</param>
    /// <param name="PushPattern">The integer pattern selecting occupants that join the moving run.</param>
    /// <param name="StopPattern">The integer pattern selecting occupants that block the move.</param>
    /// <param name="Empty">The explicit symbol contributed by the first unoccupied cell.</param>
    public sealed record PushRay(
        [property: DocumentName(WorldNameKind.Pool, WorldNameRole.Names, WorldExportFacet.Action)] CellName Pool,
        [property: DocumentText("a field local to its pool record")] CellName Cell,
        [property: DocumentText("a field local to its pool record")] CellName Value,
        [property: DocumentText("a lexical instance field selected by the enclosing pool iteration")] StateChannelRef From,
        [property: DocumentName(WorldNameKind.Topology, WorldNameRole.Names)] CellName Topology,
        [property: DocumentText("a direction local to its topology")] CellName Direction,
        [property: DocumentName(WorldNameKind.Pattern, WorldNameRole.Names)] StateChannelRef Pattern,
        [property: DocumentName(WorldNameKind.Pattern, WorldNameRole.Names)] StateChannelRef PushPattern,
        [property: DocumentName(WorldNameKind.Pattern, WorldNameRole.Names)] StateChannelRef StopPattern,
        long Empty
    ) : StateTransform {
        /// <summary>Lists the pool whose instances the push moves: a pool shares the state namespace with the rows,
        /// which no pool may share a name with, and its cell field is the store the push writes.</summary>
        /// <returns>The pool's name, written.</returns>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(writes: [Pool.Value]);
    }
    /// <summary>Reorders a row's cells by value in place by one Fisher-Yates pass over the named redrawable integer
    /// <c>streamDraw</c> site: n cells make n - 1 unbiased bounded selections. The cursor counts every raw word,
    /// including rejections, so reopening it reproduces the permutation.</summary>
    /// <param name="Row">Any ordered zone or keyed row.</param>
    /// <param name="Draw">The integer streamDraw site supplying the samples.</param>
    public sealed record Shuffle(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Row,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef Draw
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(writes: [Row.Spelling, Draw.Spelling]);
    }
    /// <summary>Stably reorders a row by numeric keys in precedence order. Naming the target row as the sole key
    /// orders its own values; otherwise the target is an ordered zone and the keys are token attributes.</summary>
    /// <param name="Row">A keyed or ordered numeric row for own-value sorting, or an ordered zone for attributes.</param>
    /// <param name="By">One or more distinct numeric key rows, each carrying its own direction. Attribute rows
    /// must share the zone's token domain. A sole key naming the target reads its own stored values.</param>
    public sealed record Sort(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Row,
        IReadOnlyList<SortKey> By
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(
            reads: (By ?? []).Where(predicate: static key => (key is not null)).Select(selector: static key => key.Row.Spelling),
            writes: [Row.Spelling]
        );
    }
    /// <summary>Writes one value into every cell of a board whose bit is set in a cell-set mask read from a state
    /// cell: the way a set built from <c>$board:mask</c> and the and/or/xor/not/shift/image expression ops lands
    /// back on the board. The one board-writing form for every topology of at most 64 cells; a wider topology has no
    /// transform of its own and composes through per-cell rules instead.</summary>
    /// <param name="Row">The board row, over a topology of at most 64 cells.</param>
    /// <param name="Set">The integer row the cell-set mask is read from.</param>
    /// <param name="SetKey">The cell of that row, or null for its slot cell: a literal cell key, or any dynamic
    /// key spelling a write accepts (a binding token, a registered key family, an expression key, or a
    /// <c>$cell:&lt;row&gt;:&lt;key&gt;</c> indirection).</param>
    /// <param name="Value">The value written to every masked cell.</param>
    public sealed record WriteSet(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Row,
        [property: DocumentName(WorldNameKind.Positions, WorldNameRole.Names)] StateChannelRef Set,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef? SetKey = null,
        long Value = 0
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(
            reads: [Set.Spelling],
            writes: [Row.Spelling]
        );
    }
    /// <summary>Rewrites a board from one or two boards over the same topology in one journaled mutation: the set
    /// algebra <c>$board:mask</c> and the bit operators give a board of at most 64 cells, for a board of any size,
    /// computed on the boards' value planes a word at a time. A cell is a member when its value is not its board's
    /// <c>empty</c>; every member of the result is written as <see cref="Value"/> and every other cell as the board's
    /// <c>empty</c>, and a cell that already holds what it would be written is left as it stands.</summary>
    /// <param name="Row">The board written.</param>
    /// <param name="Operation">What is written.</param>
    /// <param name="Left">The first source board, over the same topology; absent for <see cref="BoardCombineOp.Fill"/>
    /// and <see cref="BoardCombineOp.Clear"/>.</param>
    /// <param name="Right">The second source board for the two-board operations, and the cells a
    /// <see cref="BoardCombineOp.Reach"/> passes through.</param>
    /// <param name="Direction">The direction a <see cref="BoardCombineOp.Shift"/> steps along.</param>
    /// <param name="Element">The point-group element an <see cref="BoardCombineOp.Image"/> carries through.</param>
    /// <param name="Value">The value written to every member; never the board's own <c>empty</c>.</param>
    public sealed record BoardCombine(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Row,
        BoardCombineOp Operation,
        [property: DocumentName(WorldNameKind.Positions, WorldNameRole.Names)] StateChannelRef? Left = null,
        [property: DocumentName(WorldNameKind.Positions, WorldNameRole.Names)] StateChannelRef? Right = null,
        [property: DocumentText("a direction or symmetry element local to its topology")] string? Direction = null,
        [property: DocumentText("a direction or symmetry element local to its topology")] string? Element = null,
        long Value = 1
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(
            reads: [.. Named(name: Left?.Spelling), .. Named(name: Right?.Spelling)],
            writes: [Row.Spelling]
        );
    }
    /// <summary>Writes into an integer board every cell's cheapest path cost to the nearest goal, in one journaled
    /// mutation: the whole-board answer the <c>pathCost</c> board query gives for one origin and one target, for a
    /// flow field, an influence map or a nearest-goal field every unit reads a cell at a time. A path steps to a
    /// neighbour along any direction of the topology and costs the sum of the <see cref="Cost"/> values of the cells
    /// it steps onto; a cell of negative cost is never stepped onto. A goal reads 0 whatever its own cost, an
    /// impassable cell that is no goal reads the cheapest step off it, and a cell from which no goal is reachable within
    /// the limit reads <see cref="Unreached"/>. Only cells whose value changes are written.</summary>
    /// <param name="Row">The integer board written. Its declared upper bound limits the distances it holds as
    /// <see cref="Limit"/> does, and it admits 0 and <see cref="Unreached"/>.</param>
    /// <param name="Cost">The integer board of entry costs, over the same topology.</param>
    /// <param name="Goals">The goals: the members of a board over the same topology (cells whose value differs from
    /// that board's empty value), or a declared cell set.</param>
    /// <param name="Limit">The greatest distance written, zero or more; absent for none beyond the row's upper
    /// bound.</param>
    /// <param name="Unreached">The value a cell with no goal within the limit reads: negative, or greater than the
    /// greatest distance written, so no distance reads as it.</param>
    public sealed record BoardDistance(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Row,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef Cost,
        [property: DocumentName(WorldNameKind.Positions, WorldNameRole.Names)] StateChannelRef Goals,
        long? Limit = null,
        long Unreached = -1
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(
            reads: [Cost.Spelling, Goals.Spelling],
            writes: [Row.Spelling]
        );
    }
    /// <summary>Writes into an integer board every cell's fewest hops from one source cell, in one firing: the field the
    /// <c>jumpDistance</c> board query answers for one destination, for every destination at once, as a halma or Chinese
    /// checkers move, or a chain of jumps, reaches them. A hop follows one direction twice, over a cell of
    /// <see cref="Board"/> that is occupied (its value differs from that board's empty value) onto an empty cell beyond
    /// it; a chain may change direction, and the source counts as vacated throughout. The source reads 0, every cell a
    /// chain reaches its fewest hops, and every other cell <see cref="Unreached"/>. Only cells whose value changes are
    /// written.</summary>
    /// <param name="Row">The integer board written. It admits 0 and <see cref="Unreached"/>, and its declared upper bound
    /// limits the hops it holds: a cell farther reads unreached.</param>
    /// <param name="Board">The board read for occupancy, over the same topology.</param>
    /// <param name="From">The source cell: a cell of the topology, or a dynamic key naming one.</param>
    /// <param name="Unreached">The value a cell no chain reaches reads: negative, or greater than the most hops the row
    /// holds, so no hop count reads as it.</param>
    public sealed record BoardHops(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Row,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef Board,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef From,
        long Unreached = -1
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(
            reads: [Board.Spelling],
            writes: [Row.Spelling]
        );
    }
    /// <summary>Writes every cell of a keyed numeric row into the cell of another under the same key, in one firing:
    /// a whole row's snapshot or restore (each piece's square kept before a move, a game set back to its start)
    /// without a binding per cell. Cells of <see cref="Row"/> whose key <see cref="From"/> does not hold keep their
    /// value.</summary>
    /// <param name="Row">The keyed row written.</param>
    /// <param name="From">The keyed row read, of the same kind.</param>
    public sealed record CopyRow(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Row,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef From
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(
            reads: [From.Spelling],
            writes: [Row.Spelling]
        );
    }
    /// <summary>Publishes the connected components of a graph its rows hold: under each member's key, the label of the
    /// component it belongs to, the least member id that component holds; and under each label, the component's sum of
    /// each of the members' amounts. The graph is the members and the links between them, a link joining its two ends
    /// while both are members (and, with <see cref="Active"/>, while its switch is on). The projection follows the rows
    /// it reads through their changes, so a firing's work is proportional to what moved since the last, and writes only
    /// cells whose value differs; what it publishes is a function of the rows alone.</summary>
    /// <param name="Members">The keyed row whose live keys are the members. A member's key spells its id, a positive
    /// integer; a cell under any other key is not a member.</param>
    /// <param name="From">The keyed Int row of each link's first end, a member id, under the link's own key.</param>
    /// <param name="To">The keyed Int row of each link's second end.</param>
    /// <param name="Labels">The keyed Int row each member's label is written into, under the member's key.</param>
    /// <param name="Sums">The amounts summed over each component.</param>
    /// <param name="Active">An optional keyed Int row by link key: a link joins its ends only while its cell there is
    /// positive. Without it, every link whose ends are both members joins them.</param>
    /// <param name="Changed">An optional keyed Int row the projection sets to 1 under every member whose label, held
    /// amounts or component totals it rewrote, and under every member that left; the rules that read it remove each
    /// key they handled. It needs room for the members: a mark that finds the row full is owed to a later firing.
    /// Every sum names a <see cref="ComponentSum.Held"/> row when it is given.</param>
    /// <param name="Revision">An optional Text slot, with <see cref="Changed"/>: it records the revision of the rules
    /// that sweep <see cref="Changed"/>, and when those rules change (a reload that edits them) every member is marked
    /// changed once, so the new rules see them all.</param>
    public sealed record Components(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef Members,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef From,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef To,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Labels,
        IReadOnlyList<ComponentSum>? Sums = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef? Active = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef? Changed = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef? Revision = null
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(
            writes: new[] { Labels.Spelling }
                .Concat(second: (Sums ?? []).Where(predicate: static sum => (sum is not null)).Select(selector: static sum => sum.Into.Spelling))
                .Concat(second: (Sums ?? []).Where(predicate: static sum => (sum?.Held is not null)).Select(selector: static sum => sum.Held!.Spelling))
                .Concat(second: Named(name: Changed?.Spelling)).Concat(second: Named(name: Revision?.Spelling)),
            reads: new[] { Members.Spelling, From.Spelling, To.Spelling }
                .Concat(second: Named(name: Active?.Spelling))
                .Concat(second: (Sums ?? []).Where(predicate: static sum => (sum is not null)).Select(selector: static sum => sum.Of.Spelling))
        );
    }
    /// <summary>Reorders an ordered zone of at most 20 tokens into the arrangement at a Lehmer rank read from an
    /// integer cell — the inverse of <c>$reduce:arrangementRank</c>: rank 0 is the token domain's own order, and a
    /// rank at or past k! refuses.</summary>
    /// <param name="Row">The ordered zone.</param>
    /// <param name="From">The integer row the rank is read from.</param>
    /// <param name="FromKey">The cell of that row, or null for its slot cell.</param>
    public sealed record Arrange(
        [property: DocumentName(WorldNameKind.Zone, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Row,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef From,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef? FromKey = null
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(
            reads: [From.Spelling],
            writes: [Row.Spelling]
        );
    }
    /// <summary>Clears every group of cells valued <see cref="Lower"/>..<see cref="Upper"/> beside the cell
    /// <see cref="From"/> names that has no liberty in the boundary range, writing the board's empty value over its members.
    /// The write-path twin of <c>$board:enclosedAt</c>, applied after the value lands.</summary>
    /// <param name="Row">The board.</param>
    /// <param name="From">The placed value's cell: a literal cell key, or any dynamic key spelling a write accepts.</param>
    /// <param name="Lower">The enclosed range's inclusive low end; the board's empty value lies outside it.</param>
    /// <param name="Upper">The enclosed range's inclusive high end.</param>
    /// <param name="BoundaryLower">The liberty range's inclusive low end. Defaults to the board's empty value.</param>
    /// <param name="BoundaryUpper">The liberty range's inclusive high end. Defaults to the board's empty value.</param>
    /// <remarks>Each bound may be a value the rule computes, read every firing, so one rule clears whichever side
    /// was captured; a firing whose enclosed range takes in the board's empty value is refused.</remarks>
    public sealed record ClearEnclosed(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names, WorldExportFacet.Action)] StateChannelRef Row,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef From,
        StateInteger Lower,
        StateInteger Upper,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StateInteger? BoundaryLower = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] StateInteger? BoundaryUpper = null
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(writes: [Row.Spelling]);
    }
    /// <summary>Writes the normalized sum of 1 to <see cref="StateCapacity.MaxMixTerms"/> weighted vector terms.</summary>
    /// <param name="Into">The target vector cell or slot.</param>
    /// <param name="Terms">The weighted vector terms.</param>
    public sealed record Mix([property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] string Into, IReadOnlyList<VectorTerm> Terms) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(
            reads: (Terms ?? []).Where(predicate: static term => (term is not null)).SelectMany(selector: static term => VectorSubject(spelling: term.From)),
            writes: VectorSubject(spelling: Into)
        );
    }
    /// <summary>Writes the normalized sum of every candidate cell of a table.</summary>
    /// <param name="From">The source vector table.</param>
    /// <param name="Into">The target vector cell or slot.</param>
    /// <param name="Where">Optional boolean filter row.</param>
    public sealed record Mean(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] string From,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] string Into,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef? Where = null
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(
            reads: [.. VectorSubject(spelling: From), .. Named(name: Where?.Spelling)],
            writes: VectorSubject(spelling: Into)
        );
    }
    /// <summary>Writes the closest cells of a table.</summary>
    /// <param name="From">The source vector table.</param>
    /// <param name="Query">The query vector cell, slot, or literal.</param>
    /// <param name="Into">The destination table or slot.</param>
    /// <param name="K">How many nearest results to recall.</param>
    /// <param name="Threshold">Optional threshold score.</param>
    /// <param name="Where">Optional boolean row filter.</param>
    /// <param name="Exclude">Optional key to exclude from candidates.</param>
    /// <param name="Farthest">Whether to rank lower scores first.</param>
    public sealed record Nearest(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] string From,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] string Query,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef Into,
        int K,
        [property: DocumentText("a numeric threshold")] string? Threshold = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef? Where = null,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef? Exclude = null,
        bool Farthest = false
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(
            reads: [.. VectorSubject(spelling: From), .. VectorSubject(spelling: Query), .. Named(name: Where?.Spelling)],
            writes: [Into.Spelling]
        );
    }
    /// <summary>Stores a vector unless the table already holds a near-duplicate.</summary>
    /// <param name="Into">The destination vector table.</param>
    /// <param name="Key">The key to write.</param>
    /// <param name="From">The source vector.</param>
    /// <param name="UnlessWithin">Cosine similarity threshold in [0, 1].</param>
    public sealed record Remember(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef Into,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Key)] StateChannelRef Key,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] string From,
        [property: DocumentText("a numeric threshold")] string UnlessWithin
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(
            reads: VectorSubject(spelling: From),
            writes: [Into.Spelling]
        );
    }
    /// <summary>Writes a position into a vector cell of a euclidean space: one expression per dimension, each
    /// evaluated in the space's units and quantized by its scale.</summary>
    /// <param name="Into">The target vector cell or slot, in a euclidean space.</param>
    /// <param name="From">One expression per dimension of the target's space, in order.</param>
    public sealed record VectorPoint(
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] string Into,
        [property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] IReadOnlyList<ExpressionProgram> From
    ) : StateTransform {
        /// <inheritdoc/>
        public override IReadOnlyList<StateSubject> Subjects() => Addressing(writes: VectorSubject(spelling: Into));
    }
}
/// <summary>How a <see cref="StateTransform"/> touches one of its subjects.</summary>
public enum StateAccess : byte {
    /// <summary>The operation reads the row and never writes it.</summary>
    Read,
    /// <summary>The operation writes the row.</summary>
    Write,
}
/// <summary>One state row or pool a <see cref="StateTransform"/> addresses, and how it touches it.</summary>
/// <param name="Name">The row's or pool's name, as the operation spells it.</param>
/// <param name="Access">Whether the operation writes the row or only reads it.</param>
public readonly record struct StateSubject(string Name, StateAccess Access);
/// <summary>One numeric key of a <see cref="StateTransform.Sort"/>, in its declared precedence order.</summary>
/// <param name="Row">The target itself for own-value sorting, or an attribute row over the zone's token domain.</param>
/// <param name="Descending">Whether the greatest value comes first under this key.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SortKey([property: DocumentName(WorldNameKind.State, WorldNameRole.Names)] StateChannelRef Row, bool Descending = false);
/// <summary>One term of a <see cref="StateTransform.Mix"/>: a vector operand with an integer weight.</summary>
/// <param name="From">The vector operand.</param>
/// <param name="Weight">The integer weight in [-1000, 1000] and non-zero.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record VectorTerm([property: DocumentName(WorldNameKind.State, WorldNameRole.Expression)] string From, int Weight);
