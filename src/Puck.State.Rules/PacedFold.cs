namespace Puck.State.Rules;

/// <summary>A write into a paced row whose source is a paced arg fold
/// (<c>row[key] = argmax(members, m -&gt; score, perTick: n) ?? fallback</c>): each firing weighs at most
/// <see cref="PerTick"/> members of the fold's row, and the answer lands in the destination cell on the firing the walk
/// completes. Until it lands the cell is unheld, so <c>isAbsent(row[key])</c> reads "not landed yet".</summary>
/// <remarks>
/// <para>The walk's state is the destination cell's own key in the paced row's generated field rows
/// (<see cref="StatePace"/>), so it rewinds with the firing's scope, hashes and checkpoints as arena state. The one door
/// that reads and writes it is the evaluator's paced firing.</para>
/// <para>Every firing first stamps <see cref="Inputs"/> as the binding reads them: the fold's row and every cell the
/// body reads, a cell under the binding's own key by its value and any wider read by its row's content digest
/// (<see cref="StateArena.LiveRowDigest"/>). A walk whose stamp differs from the one it began over restarts from the
/// first member, so a landed answer is the one-tick fold's over the inputs as they stood through the whole walk. At
/// rest, a held answer whose stamp matches stands and the firing does nothing; any other firing at rest unholds the
/// answer and begins a walk.</para>
/// <para>It is priced at what one firing runs: the stamp (one unit a cell, a whole row's capacity, the refold a moved
/// row costs), <see cref="PerTick"/> bodies, the fallback, and a door for each of the six cells it writes, never the
/// members' row's capacity in bodies.</para>
/// </remarks>
public sealed class PacedFoldEffect : RuleEffect, IStateAddressedEffect {
    private readonly int[] m_fieldRows;
    private readonly CellAccess[] m_inputs;

    /// <summary>Initializes a new instance of the <see cref="PacedFoldEffect"/> class.</summary>
    /// <param name="rowOrdinal">The paced row's catalog ordinal.</param>
    /// <param name="key">The destination cell key, or the invalid default when <paramref name="keyFrom"/> applies.</param>
    /// <param name="keyFrom">The live key indirection, or <see langword="null"/>.</param>
    /// <param name="fieldRows">The generated field rows' catalog ordinals, in <see cref="StatePace.Fields"/> order.</param>
    /// <param name="fold">The compiled arg fold: its row, operation and per-member body.</param>
    /// <param name="perTick">The most members one firing weighs, at least one.</param>
    /// <param name="fallback">The value that lands when no member scores, in the paced row's kind.</param>
    /// <param name="inputs">The reads a firing stamps, the fold's row first.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    /// <exception cref="ArgumentException"><paramref name="fieldRows"/> does not name one row a field, or
    /// <paramref name="perTick"/> is below one.</exception>
    public PacedFoldEffect(int rowOrdinal, CellKey key, CompiledCellRef? keyFrom, int[] fieldRows, CompiledFold fold, int perTick, in CompiledValueSource fallback, CellAccess[] inputs, string describe) : base(describe: describe) {
        ArgumentNullException.ThrowIfNull(argument: fieldRows);
        ArgumentNullException.ThrowIfNull(argument: fold);
        ArgumentNullException.ThrowIfNull(argument: inputs);

        if (fieldRows.Length != StatePace.Fields.Count) {
            throw new ArgumentException(message: $"A paced write names {StatePace.Fields.Count} field rows, not {fieldRows.Length}.", paramName: nameof(fieldRows));
        }
        if (perTick < 1) {
            throw new ArgumentException(message: "A paced fold weighs at least one member a firing.", paramName: nameof(perTick));
        }

        Fallback = fallback;
        Fold = fold;
        Key = key;
        KeyFrom = keyFrom;
        PerTick = perTick;
        RowOrdinal = rowOrdinal;
        m_fieldRows = fieldRows;
        m_inputs = inputs;
    }

    /// <summary>Gets the value that lands when the walk met no member with a score.</summary>
    public CompiledValueSource Fallback { get; }
    /// <summary>Gets the generated field rows' catalog ordinals, in <see cref="StatePace.Fields"/> order.</summary>
    public IReadOnlyList<int> FieldRows => m_fieldRows;
    /// <summary>Gets the compiled arg fold the walk weighs.</summary>
    public CompiledFold Fold { get; }
    /// <summary>Gets the reads a firing stamps, the fold's row first.</summary>
    public IReadOnlyList<CellAccess> Inputs => m_inputs;
    /// <inheritdoc/>
    public CellKey Key { get; }
    /// <inheritdoc/>
    public CompiledCellRef? KeyFrom { get; }
    /// <summary>Gets the most members one firing weighs.</summary>
    public int PerTick { get; }
    /// <inheritdoc/>
    public int RowOrdinal { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        into.AddRange(collection: m_inputs);
        Fallback.CollectReads(into: into);
        CompiledCellRef.CollectReference(into: into, reference: KeyFrom);
        // The walk reads its own state and whether the answer is held, at the destination's key.
        Collect(into: into, isSet: false);
    }
    /// <inheritdoc/>
    public override void CollectWrites(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        Collect(into: into, isSet: true);
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) {
        ArgumentNullException.ThrowIfNull(argument: context);

        var stamp = RuleWork.Zero;

        foreach (var input in m_inputs) {
            stamp += (Narrow(access: input) ? 1L : Math.Max(val1: 1L, val2: context.RowCapacity(rowOrdinal: input.RowOrdinal)));
        }

        return (((stamp + (Doors(context: context) * RuleWorkBudget.DoorUnits)) + Fallback.Cost(context: context)) +
            (PerTick * (1L + RuleWorkBudget.ExpressionCost(context: context, kind: Fold.MemberKind, tokens: Fold.Body))));
    }
    /// <inheritdoc/>
    public override long Doors(IRuleCostContext context) => (1L + m_fieldRows.Length);

    /// <summary>Returns whether a firing stamps an input by one cell's value rather than by its row's digest.</summary>
    /// <param name="access">One of <see cref="Inputs"/>.</param>
    /// <returns><see langword="true"/> when the input reads one cell: a literal key, or the binding's own key.</returns>
    public static bool Narrow(CellAccess access) => (access.Reach switch {
        CellReach.Each or CellReach.MemberKey or CellReach.MemberEach => true,
        CellReach.Key => access.Key.IsValid,
        _ => false,
    });

    // The destination cell and its walk's cell in each field row, at the destination's own key.
    private void Collect(List<CellAccess> into, bool isSet) {
        var reach = ((KeyFrom is { IsEach: true }) ? CellReach.Each : ((KeyFrom is { IsMember: true }) ? CellReach.MemberKey : CellReach.Key));
        var key = ((KeyFrom is null) ? Key : default);

        into.Add(item: new CellAccess(IsSet: isSet, Key: key, Reach: reach, RowOrdinal: RowOrdinal));
        foreach (var field in m_fieldRows) {
            into.Add(item: new CellAccess(IsSet: isSet, Key: key, Reach: reach, RowOrdinal: field));
        }
    }
}
