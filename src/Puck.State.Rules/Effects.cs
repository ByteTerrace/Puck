namespace Puck.State.Rules;

/// <summary>Restores the newest retained turn of a named undo group.</summary>
public sealed class RewindGroupEffect(string group) : RuleEffect(describe: $"rewindGroup {group}") {
    /// <summary>Gets the stable target group name.</summary>
    public string Group { get; } = group;

    // Bound by group compilation, before the compiled document is published, to the work of restoring the group's
    // widest retained turn (StateArena.EstimateRewindWork). A rewind compiled without its groups has no number, so
    // no sheet can price it by any other path.
    internal RuleWork Work { get; set; } = RuleWork.Unmodeled(reason: "rewindGroup is priced by its undo group's compilation");

    /// <inheritdoc/>
    public override EffectNeeds Needs => EffectNeeds.ReadsTick;

    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => Work;
}
/// <summary>A state cell write — <c>setState</c>/<c>addState</c>, a literal, a live copy, an expression, or (for a
/// kind=Text row) a text literal.</summary>
public sealed class WriteEffect : RuleEffect, IStateWriteEffect, IValueSourcedEffect {
    /// <summary>Initializes the effect.</summary>
    /// <param name="rowOrdinal">The destination row's catalog ordinal.</param>
    /// <param name="key">The destination cell key, or the invalid default when <paramref name="keyFrom"/> applies.</param>
    /// <param name="keyFrom">The live key indirection, or <see langword="null"/>.</param>
    /// <param name="write">Set or add.</param>
    /// <param name="source">The compiled value source.</param>
    /// <param name="text">The text literal for a kind=Text row, or <see langword="null"/>.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    /// <param name="rowFrom">The live row selection, or <see langword="null"/> when the row is named.</param>
    /// <param name="textEdit">Whether the write is an add to a kind=Text row, which edits the text's end by the source's
    /// whole number (<see cref="TextEdit"/>) and, unlike a numeric add, does not commute with another write.</param>
    public WriteEffect(int rowOrdinal, CellKey key, CompiledCellRef? keyFrom, StateWriteKind write, in CompiledValueSource source, string? text, string describe, LiveRow? rowFrom = null, bool textEdit = false) : base(describe: describe) {
        IsTextEdit = textEdit;
        Key = key;
        KeyFrom = keyFrom;
        RowFrom = rowFrom;
        RowOrdinal = rowOrdinal;
        Source = source;
        Text = text;
        Write = write;
    }

    /// <inheritdoc/>
    public CellKey Key { get; }
    /// <inheritdoc/>
    public CompiledCellRef? KeyFrom { get; }
    /// <inheritdoc/>
    public LiveRow? RowFrom { get; }
    /// <inheritdoc/>
    public int RowOrdinal { get; }
    /// <inheritdoc/>
    public CompiledValueSource Source { get; }
    /// <summary>Gets whether the write edits a kind=Text cell's end by the source's whole number.</summary>
    public bool IsTextEdit { get; }
    /// <summary>Gets the text literal for a kind=Text row, or <see langword="null"/> for a numeric write.</summary>
    public string? Text { get; }
    /// <inheritdoc/>
    public StateWriteKind Write { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        Source.CollectReads(into: into);
        CompiledCellRef.CollectReference(
            into: into,
            reference: KeyFrom
        );
        RowFrom?.CollectIndexReads(into: into);
    }
    /// <inheritdoc/>
    public override void CollectWrites(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        // A text edit lands on the text as it stands, so two in one tick do not commute: it is ordered as a set is.
        var isSet = ((Write == StateWriteKind.Set) || IsTextEdit);

        if (RowFrom is { } live) {
            live.CollectRows(
                into: into,
                isSet: isSet
            );

            return;
        }

        CollectWriteAccess(
            effect: this,
            into: into,
            isSet: isSet
        );
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => (RuleWorkBudget.DoorUnits + Source.Cost(context: context));
    /// <inheritdoc/>
    public override long Doors(IRuleCostContext context) => 1L;
}
/// <summary>Fires a generator row into its draw site.</summary>
public sealed class GenerateEffect : RuleEffect, IStateAddressedEffect {
    /// <summary>Initializes the effect.</summary>
    /// <param name="rowOrdinal">The draw site row's catalog ordinal.</param>
    /// <param name="key">The row's slot cell key.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    /// <param name="work">The work one firing costs: the effect's door and its source's emission
    /// (<see cref="TransformWork.Emission"/>).</param>
    public GenerateEffect(int rowOrdinal, CellKey key, string describe, long work) : base(describe: describe) {
        Key = key;
        RowOrdinal = rowOrdinal;
        Work = work;
    }

    /// <summary>Gets the work one firing costs: the effect's door and its source's emission.</summary>
    public long Work { get; }

    /// <inheritdoc/>
    public CellKey Key { get; }
    /// <inheritdoc/>
    public CompiledCellRef? KeyFrom => null;
    /// <inheritdoc/>
    public int RowOrdinal { get; }

    /// <inheritdoc/>
    public override void CollectWrites(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        into.Add(item: new CellAccess(
            IsSet: true,
            Key: default,
            RowOrdinal: RowOrdinal
        ));
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => Work;
    /// <inheritdoc/>
    public override long Doors(IRuleCostContext context) => 1L;
}
/// <summary>Removes an addressed state cell.</summary>
public sealed class RemoveStateCellEffect : RuleEffect, IStateAddressedEffect {
    /// <summary>Initializes the effect.</summary>
    /// <param name="rowOrdinal">The destination row's catalog ordinal.</param>
    /// <param name="key">The destination cell key, or the invalid default.</param>
    /// <param name="keyFrom">The live key indirection, or <see langword="null"/>.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    /// <param name="rowFrom">The live row selection (a family member or a zone table's row chosen per firing), or
    /// <see langword="null"/> when <paramref name="rowOrdinal"/> names the row.</param>
    public RemoveStateCellEffect(int rowOrdinal, CellKey key, CompiledCellRef? keyFrom, string describe, LiveRow? rowFrom = null) : base(describe: describe) {
        Key = key;
        KeyFrom = keyFrom;
        RowFrom = rowFrom;
        RowOrdinal = rowOrdinal;
    }

    /// <inheritdoc/>
    public CellKey Key { get; }
    /// <inheritdoc/>
    public CompiledCellRef? KeyFrom { get; }
    /// <inheritdoc/>
    public LiveRow? RowFrom { get; }
    /// <inheritdoc/>
    public int RowOrdinal { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        CompiledCellRef.CollectReference(
            into: into,
            reference: KeyFrom
        );
        RowFrom?.CollectIndexReads(into: into);
    }
    /// <inheritdoc/>
    public override void CollectWrites(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        if (RowFrom is { } live) {
            live.CollectRows(
                into: into,
                isSet: true
            );

            return;
        }

        CollectWriteAccess(effect: this, into: into);
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => RuleWorkBudget.DoorUnits;
    /// <inheritdoc/>
    public override long Doors(IRuleCostContext context) => 1L;
}
/// <summary>Writes an absolute simulation due tick into an integer state cell.</summary>
public sealed class ScheduleStateEffect : RuleEffect, IStateWriteEffect {
    /// <summary>Initializes the effect.</summary>
    /// <param name="rowOrdinal">The destination row's catalog ordinal.</param>
    /// <param name="key">The destination cell key, or the invalid default.</param>
    /// <param name="keyFrom">The live key indirection, or <see langword="null"/>.</param>
    /// <param name="delayTicks">The authored delay, in simulation ticks, added to the firing tick at runtime.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public ScheduleStateEffect(int rowOrdinal, CellKey key, CompiledCellRef? keyFrom, long delayTicks, string describe) : base(describe: describe) {
        DelayTicks = delayTicks;
        Key = key;
        KeyFrom = keyFrom;
        RowOrdinal = rowOrdinal;
    }

    /// <summary>Gets the authored delay, in simulation ticks, added to the firing tick at runtime.</summary>
    public long DelayTicks { get; }
    /// <inheritdoc/>
    public CellKey Key { get; }
    /// <inheritdoc/>
    public CompiledCellRef? KeyFrom { get; }
    /// <summary>Gets what firing needs: the due tick is the firing tick plus the delay.</summary>
    public override EffectNeeds Needs => EffectNeeds.ReadsTick;
    /// <inheritdoc/>
    public int RowOrdinal { get; }
    /// <summary>Always <see cref="StateWriteKind.Set"/> — a schedule overwrites the due tick.</summary>
    public StateWriteKind Write => StateWriteKind.Set;

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) => CompiledCellRef.CollectReference(
        into: into,
        reference: KeyFrom
    );
    /// <inheritdoc/>
    public override void CollectWrites(List<CellAccess> into) =>
        CollectWriteAccess(effect: this, into: into);
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => RuleWorkBudget.DoorUnits;
    /// <inheritdoc/>
    public override long Doors(IRuleCostContext context) => 1L;
}
/// <summary>A savepoint inside the firing's scope: when a step refuses, the savepoint rewinds so earlier siblings
/// survive, <see cref="OnFailure"/> runs in the firing's own scope, and later siblings continue.</summary>
public sealed class TransactionEffect : RuleEffect {
    private readonly IRuleEffect[][] m_arms;

    /// <summary>Initializes the effect.</summary>
    /// <param name="effects">The savepoint's own steps.</param>
    /// <param name="onFailure">The refusal branch, which runs in the firing's scope.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public TransactionEffect(IRuleEffect[] effects, IRuleEffect[] onFailure, string describe) : base(describe: describe) {
        ArgumentNullException.ThrowIfNull(argument: effects);
        ArgumentNullException.ThrowIfNull(argument: onFailure);

        Effects = effects;
        OnFailure = onFailure;
        m_arms = [effects, onFailure];
    }

    /// <inheritdoc/>
    public override IReadOnlyList<IRuleEffect[]> Arms => m_arms;
    /// <summary>Gets the savepoint's own steps.</summary>
    public IRuleEffect[] Effects { get; }
    /// <summary>Gets the refusal branch.</summary>
    public IRuleEffect[] OnFailure { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        RuleEffects.CollectReads(effects: Effects, into: into);
        RuleEffects.CollectReads(effects: OnFailure, into: into);
    }
    /// <inheritdoc/>
    public override void CollectWrites(List<CellAccess> into) {
        RuleEffects.CollectWrites(effects: Effects, into: into);
        RuleEffects.CollectWrites(effects: OnFailure, into: into);
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) {
        var main = RuleWorkBudget.EffectsCost(
            context: context,
            effects: Effects
        );
        var failure = RuleWorkBudget.EffectsCost(
            context: context,
            effects: OnFailure
        );

        // A savepoint fires its steps once, in its own scope: a success commits them where they stand, and a refusal
        // rewinds the steps before it and fires the failure branch once in the firing's scope.
        return ((1L + main) + failure);
    }
    /// <inheritdoc/>
    public override long Doors(IRuleCostContext context) => Puck.Maths.BinaryIntegerFunctions.AddSaturating(
        left: RuleWorkBudget.EffectsDoors(context: context, effects: Effects),
        right: RuleWorkBudget.EffectsDoors(context: context, effects: OnFailure)
    );
}
/// <summary>Pushes one evaluated value into a history row's ring.</summary>
public sealed class PushStateEffect : RuleEffect, IValueSourcedEffect {
    /// <summary>Initializes the effect.</summary>
    /// <param name="rowOrdinal">The history row's catalog ordinal.</param>
    /// <param name="source">The compiled value source.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public PushStateEffect(int rowOrdinal, in CompiledValueSource source, string describe) : base(describe: describe) {
        RowOrdinal = rowOrdinal;
        Source = source;
    }

    /// <summary>Gets the history row's catalog ordinal.</summary>
    public int RowOrdinal { get; }
    /// <inheritdoc/>
    public CompiledValueSource Source { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) => Source.CollectReads(into: into);
    /// <inheritdoc/>
    public override void CollectWrites(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        into.Add(item: new CellAccess(
            IsSet: true,
            Key: default,
            RowOrdinal: RowOrdinal
        ));
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => (1_024L + Source.Cost(context: context));
}
/// <summary>Branches on a compiled gate: fires <see cref="Then"/> or <see cref="Else"/>, never both. Both branches
/// contribute to the read and write sets, since either may run.</summary>
public sealed class IfEffect : RuleEffect {
    private readonly IRuleEffect[][] m_arms;

    /// <summary>Initializes the effect.</summary>
    /// <param name="condition">The compiled gate.</param>
    /// <param name="then">The branch fired when <paramref name="condition"/> holds.</param>
    /// <param name="elseEffects">The branch fired when it does not; empty for none.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    public IfEffect(CompiledGate condition, IRuleEffect[] then, IRuleEffect[] elseEffects, string describe) : base(describe: describe) {
        ArgumentNullException.ThrowIfNull(argument: condition);
        ArgumentNullException.ThrowIfNull(argument: elseEffects);
        ArgumentNullException.ThrowIfNull(argument: then);

        Condition = condition;
        Else = elseEffects;
        Then = then;
        m_arms = [then, elseEffects];
    }

    /// <inheritdoc/>
    public override IReadOnlyList<IRuleEffect[]> Arms => m_arms;
    /// <summary>Gets the compiled gate.</summary>
    public CompiledGate Condition { get; }
    /// <summary>Gets the branch fired when <see cref="Condition"/> does not hold; empty for none.</summary>
    public IRuleEffect[] Else { get; }
    /// <summary>Gets the branch fired when <see cref="Condition"/> holds.</summary>
    public IRuleEffect[] Then { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        RuleDataflow.CollectGate(
            gate: Condition,
            into: into
        );
        RuleEffects.CollectReads(effects: Then, into: into);
        RuleEffects.CollectReads(effects: Else, into: into);
    }
    /// <inheritdoc/>
    public override void CollectWrites(List<CellAccess> into) {
        RuleEffects.CollectWrites(effects: Then, into: into);
        RuleEffects.CollectWrites(effects: Else, into: into);
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => ((1L + RuleWorkBudget.GateCost(
        context: context,
        tokens: Condition
    )) + RuleWork.Max(
        left: RuleWorkBudget.EffectsCost(
            context: context,
            effects: Then
        ),
        right: RuleWorkBudget.EffectsCost(
            context: context,
            effects: Else
        )
    ));
    /// <inheritdoc/>
    public override long Doors(IRuleCostContext context) {
        // The doors of the branch the cost takes; on a tie the fewer, so no unit of the dearer branch is priced as a door
        // it is not.
        var order = RuleWork.Compare(left: RuleWorkBudget.EffectsCost(context: context, effects: Then), right: RuleWorkBudget.EffectsCost(context: context, effects: Else));
        var then = RuleWorkBudget.EffectsDoors(context: context, effects: Then);
        var otherwise = RuleWorkBudget.EffectsDoors(context: context, effects: Else);

        return ((order > 0) ? then : ((order < 0) ? otherwise : Math.Min(val1: then, val2: otherwise)));
    }
}
/// <summary>An atomic discrete state transform. The authored declaration carries the transform's own parameters;
/// every row it addresses is resolved here to a catalog ordinal.</summary>
public sealed class TransformStateEffect : RuleEffect {
    private readonly int[] m_reads;
    private readonly int[] m_writes;

    /// <summary>Initializes the effect.</summary>
    /// <param name="transform">The authored transform.</param>
    /// <param name="arena">The resolved transform, addressed by ordinal and interned key.</param>
    /// <param name="describe">The authored spelling, for the rules read-back.</param>
    /// <param name="reads">The catalog ordinals of the rows firing reads.</param>
    /// <param name="writes">The catalog ordinals of the rows firing writes.</param>
    /// <param name="cost">The conservative work units one firing costs.</param>
    /// <param name="keyRef">The live key indirection the transform's one dynamic key resolves through.</param>
    /// <param name="fromRow">The live row a transfer's source resolves through.</param>
    /// <param name="toRow">The live row a transfer's destination resolves through.</param>
    /// <param name="integers">The arguments the rule computes, each read every firing; empty when every argument is a
    /// literal.</param>
    public TransformStateEffect(StateTransform transform, ArenaTransform arena, string describe, int[] reads, int[] writes, RuleWork cost, CompiledCellRef? keyRef = null, LiveRow? fromRow = null, LiveRow? toRow = null, TransformIntegerRef[]? integers = null) : base(describe: describe) {
        ArgumentNullException.ThrowIfNull(argument: arena);
        ArgumentNullException.ThrowIfNull(argument: reads);
        ArgumentNullException.ThrowIfNull(argument: transform);
        ArgumentNullException.ThrowIfNull(argument: writes);

        Arena = arena;
        FromRow = fromRow;
        Integers = (integers ?? []);
        KeyRef = keyRef;
        m_kernelCost = cost;
        ToRow = toRow;
        Transform = transform;
        m_reads = reads;
        m_writes = writes;
    }

    /// <summary>Gets the resolved transform the arena applies.</summary>
    public ArenaTransform Arena { get; }
    /// <summary>Gets the live row a transfer's source resolves through, or <see langword="null"/>.</summary>
    public LiveRow? FromRow { get; }
    /// <summary>Gets the arguments the rule computes, each read as a whole number every firing.</summary>
    public TransformIntegerRef[] Integers { get; }
    /// <summary>Gets the live key indirection the transform's one dynamic key resolves through, or
    /// <see langword="null"/>.</summary>
    public CompiledCellRef? KeyRef { get; }
    /// <summary>Gets the conservative work units one firing costs.</summary>
    public RuleWork Price => m_kernelCost + DisclosureCost;
    private readonly RuleWork m_kernelCost;
    internal RuleWork DisclosureCost { get; set; } = RuleWork.Zero;
    /// <summary>Gets the live row a transfer's destination resolves through, or <see langword="null"/>.</summary>
    public LiveRow? ToRow { get; }
    /// <summary>Gets the authored transform.</summary>
    public StateTransform Transform { get; }

    /// <inheritdoc/>
    public override void CollectReads(List<CellAccess> into) {
        CollectOwnReads(into: into);
        FromRow?.CollectReads(into: into);
        ToRow?.CollectReads(into: into);
    }
    /// <summary>Appends every read a firing makes besides the rows its live ends select: the transform's own rows and
    /// the cells its dynamic key and each live end's index resolve through. A firing checks the row each live end
    /// selects itself, so these are what its audience check reads beside them.</summary>
    /// <param name="into">The read set being collected.</param>
    public void CollectFixedReads(List<CellAccess> into) {
        CollectOwnReads(into: into);
        FromRow?.CollectIndexReads(into: into);
        ToRow?.CollectIndexReads(into: into);
    }
    private void CollectOwnReads(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        foreach (var ordinal in m_reads) {
            into.Add(item: new CellAccess(
                Key: default,
                RowOrdinal: ordinal
            ));
        }

        CompiledCellRef.CollectReference(
            into: into,
            reference: KeyRef
        );
        foreach (var integer in Integers) {
            CompiledCellRef.CollectReference(into: into, reference: integer.Reference);
        }
    }
    /// <inheritdoc/>
    public override void CollectWrites(List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        // A live end writes whichever entry its index selects: every entry, conservatively. A source end is written only
        // where the kernel moves or reorders it (a transfer's source, a shuffled or sorted zone, as
        // ArenaTransforms.CollectAccesses walks them); a copy's source, a combine's left board, a distance field's goals
        // and a hop field's board are read alone.
        if ((FromRow is { } fromRow) && (Arena is ArenaTransform.Transfer or ArenaTransform.Shuffle or ArenaTransform.SortZone)) {
            fromRow.CollectRows(into: into, isSet: true);
        }
        if (ToRow is { } toRow) {
            toRow.CollectRows(into: into, isSet: true);
        }
        foreach (var ordinal in m_writes) {
            into.Add(item: new CellAccess(
                IsSet: true,
                Key: default,
                RowOrdinal: ordinal
            ));
        }
    }
    /// <inheritdoc/>
    public override RuleWork Cost(IRuleCostContext context) => Price;
    /// <inheritdoc/>
    public override long Doors(IRuleCostContext context) => 1L;
}
