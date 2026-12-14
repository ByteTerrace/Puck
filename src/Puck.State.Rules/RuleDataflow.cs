namespace Puck.State.Rules;

/// <summary>The walks that fold a compiled shape into the cells it touches and its state-value observations. The
/// compiler uses them to form <see cref="RuleNeeds"/>; the evaluator uses the scheduling variant for local memo
/// schedules, which also follows identity-address dependencies.</summary>
public static class RuleDataflow {
    /// <summary>Appends every fact a compiled effect list carries, including the facts of the arms its branches and
    /// savepoints hold.</summary>
    /// <param name="effects">The compiled effects.</param>
    /// <param name="into">The needs being built.</param>
    /// <param name="includeSources">Whether to include everything a firing observes beyond the effect kinds: the
    /// declared sources read during preflight, a value source's operand and the key facts behind it, a destination's
    /// live key and a branch condition's key facts. Whether a firing lands (and so whether what it emits exists)
    /// depends on all of them, which a disclosure decision over the firing must see.</param>
    /// <param name="queued">Whether to include the arms a firing queues rather than fires
    /// (<see cref="EffectNeeds.Irreversible"/>), with their sources and nested arms. A queued arm observes nothing
    /// until its preflight, so a walk over what a firing that queued none observed leaves them out.</param>
    public static void CollectEffectFacts(IRuleEffect[] effects, RuleNeedsBuilder into, bool includeSources = false, bool queued = true) {
        ArgumentNullException.ThrowIfNull(argument: effects);
        ArgumentNullException.ThrowIfNull(argument: into);

        foreach (var effect in effects) {
            if (!queued && ((effect.Needs & EffectNeeds.Irreversible) != EffectNeeds.None)) {
                continue;
            }
            into.AddFact(fact: effect);
            if (effect is IfEffect branch) {
                if (includeSources) {
                    CollectGateSchedulingFacts(gate: branch.Condition, into: into);
                } else {
                    CollectGateFacts(
                        gate: branch.Condition,
                        into: into
                    );
                }
            }
            if (effect is VectorPointEffect point) {
                foreach (var component in point.Components) {
                    if (includeSources) {
                        CollectExpressionSchedulingFacts(component, into);
                    } else {
                        CollectExpressionFacts(component, into);
                    }
                }
            }
            if (includeSources) {
                foreach (var source in effect.Sources) {
                    CollectOperandFacts(operand: source.Operand, into: into, includeKeyDependencies: true);
                    CollectExpressionSchedulingFacts(source.Program, into);
                    CompiledCellRef.CollectFacts(source.KeyFrom, into);
                }
                if (effect is IValueSourcedEffect valued) {
                    CollectSourceFacts(source: valued.Source, into: into);
                }
                if (effect is IStateAddressedEffect addressed) {
                    CompiledCellRef.CollectFacts(reference: addressed.KeyFrom, into: into);
                }
            }
            var arms = effect.Arms;

            for (var armIndex = 0; (armIndex < arms.Count); armIndex++) {
                CollectEffectFacts(
                    effects: arms[armIndex],
                    into: into,
                    includeSources: includeSources,
                    queued: queued
                );
            }
        }
    }
    /// <summary>Appends everything one firing of a rule observes or writes while it queues no arm: its judgement
    /// (<see cref="CollectJudgement"/>), the locals deferred to the firing, every cell its effects read and every
    /// cell they write, and every fact they observe. A firing that queued an arm is never taken as settled, so the
    /// facts only a queued arm and its sources carry are left out; every other facet-bearing fact the compiler created
    /// for the rule is included wherever it sits (<see cref="RuleNeeds.FacetFacts"/>), and so is every read of the
    /// tick beyond the deadline comparisons' own (<see cref="RuleNeeds.TickReads"/>).</summary>
    /// <param name="rule">The compiled rule.</param>
    /// <param name="reads">The rows being collected: the reads and the writes.</param>
    /// <param name="facts">The needs being built, with every facet-bearing fact instance recorded.</param>
    /// <param name="deadline">The gate's deadline comparisons, or <see langword="null"/>.</param>
    public static void CollectFiring(CompiledRule rule, List<CellAccess> reads, RuleNeedsBuilder facts, RuleDeadline? deadline = null) {
        CollectJudgement(deadline: deadline, facts: facts, reads: reads, rule: rule);

        var locals = (rule.Locals ?? []);

        for (var ordinal = 0; (ordinal < locals.Length); ordinal++) {
            if (rule.IsDeferred(ordinal: ordinal)) {
                CollectExpression(into: reads, tokens: locals[ordinal].Expression);
                CollectExpressionSchedulingFacts(into: facts, tokens: locals[ordinal].Expression);
            }
        }
        rule.CollectFiringReads(into: reads);
        rule.CollectWrites(into: reads);
        CollectEffectFacts(effects: rule.Effects, includeSources: true, into: facts, queued: false);

        var needs = rule.Needs;
        var onlyQueued = (QueuedNeedsScratch ?? new RuleNeedsBuilder());
        QueuedNeedsScratch = null;

        try {
            CollectQueuedFacts(effects: rule.Effects, into: onlyQueued);
            foreach (var fact in needs.FacetFacts) {
                if (!Contains(facts: onlyQueued.FacetFacts, fact: fact)) {
                    facts.AddFact(fact: fact);
                }
            }
        } finally {
            onlyQueued.Clear();
            QueuedNeedsScratch = onlyQueued;
        }
        foreach (var row in needs.HostOwnedRows) {
            facts.AddHostOwnedRow(rowOrdinal: row);
        }
        if (needs.ReadsSearchPly) {
            facts.MarkReadsSearchPly();
        }
        if (needs.TickReads > (deadline?.TickReads ?? 0)) {
            facts.MarkReadsTick();
        }

        static bool Contains(IReadOnlyList<ICompiledFact> facts, ICompiledFact fact) {
            foreach (var held in facts) {
                if (ReferenceEquals(objA: held, objB: fact)) {
                    return true;
                }
            }

            return false;
        }
    }

    // The facts only a queued arm carries: the arm itself, what its declared sources read, and its nested arms.
    private static void CollectQueuedFacts(IRuleEffect[] effects, RuleNeedsBuilder into) {
        foreach (var effect in effects) {
            if ((effect.Needs & EffectNeeds.Irreversible) != EffectNeeds.None) {
                CollectEffectFacts(effects: [effect], includeSources: true, into: into);

                continue;
            }
            var arms = effect.Arms;

            for (var armIndex = 0; (armIndex < arms.Count); armIndex++) {
                CollectQueuedFacts(effects: arms[armIndex], into: into);
            }
        }
    }
    /// <summary>Returns every state cell a compiled expression reads, each once, in first-read order.</summary>
    /// <param name="tokens">The compiled postfix program, or <see langword="null"/>.</param>
    /// <returns>The distinct reads; empty when the program reads no cell.</returns>
    public static CellAccess[] DistinctReads(CompiledExpressionToken[]? tokens) {
        // Compiling a chain of locals repeatedly expands the earlier locals' rows.
        // Keep the work space, and only allocate the distinct prefix that escapes.
        var scratch = ReadScratch ?? new ReadSet();
        ReadScratch = null;
        try {
            var reads = scratch.Reads;
            CollectExpression(into: reads, tokens: tokens);
            var count = 0;
            for (var index = 0; index < reads.Count; index++) {
                var access = reads[index];
                if (scratch.Seen.Add(access)) { reads[count++] = access; }
            }
            return System.Runtime.InteropServices.CollectionsMarshal.AsSpan(reads)[..count].ToArray();
        } finally {
            scratch.Reads.Clear();
            scratch.Seen.Clear();
            ReadScratch = scratch;
        }
    }

    [ThreadStatic] private static ReadSet? ReadScratch;
    [ThreadStatic] private static RuleNeedsBuilder? QueuedNeedsScratch;
    [ThreadStatic] private static HashSet<CompiledExpressionToken[]>? BodyScratch;
    private sealed class ReadSet {
        internal readonly List<CellAccess> Reads = [];
        internal readonly HashSet<CellAccess> Seen = [];
    }
    /// <summary>Appends every state cell a compiled expression reads.</summary>
    /// <param name="tokens">The compiled postfix program, or <see langword="null"/>.</param>
    /// <param name="into">The read set being collected.</param>
    public static void CollectExpression(CompiledExpressionToken[]? tokens, List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        if (tokens is not { Length: > 0 }) { return; }
        var hasNested = false;

        foreach (var token in tokens) {
            if ((token.Fold is not null) || ((token.Operation != ExpressionOp.LetRead) && (token.Call is not null))) {
                hasNested = true;
                break;
            }
        }
        if (!hasNested) {
            foreach (var token in tokens) {
                CollectOperand(into: into, operand: token.Operand);
            }
            return;
        }
        // An operand can start an independent walk. Lend the set to just this
        // walk and its nested bodies, returning it empty even after a refusal.
        var visited = BodyScratch ?? [];
        BodyScratch = null;
        try {
            WalkExpression(tokens, into, null, false, visited);
        } finally {
            visited.Clear();
            BodyScratch = visited;
        }
    }
    /// <summary>Appends the facts a compiled expression observes as values.</summary>
    /// <param name="tokens">The compiled postfix program, or <see langword="null"/>.</param>
    /// <param name="into">The needs being built.</param>
    public static void CollectExpressionFacts(CompiledExpressionToken[]? tokens, RuleNeedsBuilder into) {
        CollectExpressionFacts(
            includeKeyDependencies: false,
            into: into,
            tokens: tokens
        );
    }
    /// <summary>Appends an expression's value observations and key indirections for a local memo schedule.</summary>
    /// <param name="tokens">The compiled postfix program, or <see langword="null"/>.</param>
    /// <param name="into">The needs being built.</param>
    /// <remarks>Key-fact facets describe how a host resolves a key, not what a state-backed expression observes.
    /// They therefore stay out of compile-time rule admission and movement-pass safety checks, while this evaluator-
    /// only walk still makes a local volatile when its lookup key depends on the clock or a host fact.</remarks>
    public static void CollectExpressionSchedulingFacts(CompiledExpressionToken[]? tokens, RuleNeedsBuilder into) {
        CollectExpressionFacts(
            includeKeyDependencies: true,
            into: into,
            tokens: tokens
        );
    }
    /// <summary>Appends everything one judgement of a rule observes — the locals evaluated before the gate (every one
    /// <see cref="CompiledRule.Deferred"/> leaves undeferred), its live-row selection and its gate, never its effects
    /// or the locals deferred to them, which run only once the verdict is in — as the rows it reads and the facts it
    /// observes: what a read schedule is built from.</summary>
    /// <param name="rule">The compiled rule.</param>
    /// <param name="reads">The read set being collected.</param>
    /// <param name="facts">The needs being built, with every facet-bearing fact instance recorded.</param>
    /// <param name="deadline">The gate's deadline comparisons, whose tick sides are the schedule's wake rather than
    /// reads, or <see langword="null"/>.</param>
    public static void CollectJudgement(CompiledRule rule, List<CellAccess> reads, RuleNeedsBuilder facts, RuleDeadline? deadline = null) {
        ArgumentNullException.ThrowIfNull(argument: rule);
        ArgumentNullException.ThrowIfNull(argument: reads);
        ArgumentNullException.ThrowIfNull(argument: facts);

        for (var index = 0; (index < rule.Gate.Length); index++) {
            var token = rule.Gate[index];
            var tickOnLeft = false;
            var deadlineHere = ((deadline is not null) && deadline.Holds(tickOnLeft: out tickOnLeft, token: index));

            if (deadlineHere && tickOnLeft) {
                deadline!.CollectTickSide(facts: facts, reads: reads, token: index);
            } else {
                token.LeftSource.CollectReads(into: reads);
                CollectSourceFacts(into: facts, source: token.LeftSource);
            }
            if (deadlineHere && !tickOnLeft) {
                deadline!.CollectTickSide(facts: facts, reads: reads, token: index);
            } else {
                token.RightSource.CollectReads(into: reads);
                CollectSourceFacts(into: facts, source: token.RightSource);
            }
        }
        var locals = (rule.Locals ?? []);

        for (var ordinal = 0; (ordinal < locals.Length); ordinal++) {
            if (rule.IsDeferred(ordinal: ordinal)) {
                continue;
            }
            CollectExpression(into: reads, tokens: locals[ordinal].Expression);
            CollectExpressionSchedulingFacts(into: facts, tokens: locals[ordinal].Expression);
        }
        foreach (var live in (rule.Zones?.References ?? [])) {
            live.CollectReads(into: reads);
            live.CollectFacts(into: facts);
        }
    }
    /// <summary>Appends what one value source observes, its key indirections included: the walk a schedule is built
    /// from.</summary>
    /// <param name="source">The compiled value source.</param>
    /// <param name="into">The needs being built.</param>
    public static void CollectSourceFacts(in CompiledValueSource source, RuleNeedsBuilder into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        CollectOperandFacts(includeKeyDependencies: true, into: into, operand: source.Operand);
        CollectExpressionSchedulingFacts(into: into, tokens: source.Expression);
    }

    private static void CollectExpressionFacts(CompiledExpressionToken[]? tokens, RuleNeedsBuilder into, bool includeKeyDependencies) {
        ArgumentNullException.ThrowIfNull(argument: into);

        WalkExpression(tokens: tokens, reads: null, facts: into, includeKeyDependencies: includeKeyDependencies);
    }

    /// <summary>Appends every state cell reading an operand touches: what the operand's own read names, and every address
    /// it declares (<see cref="IRuleOperand.Addresses"/>), which whoever reads the operand resolves first, for every
    /// binding, before the operand runs (<see cref="RuleOperandReads"/>). The addresses are taken here, unscoped, whatever
    /// the operand names, so no operand can leave one out or narrow it to the bindings of one member.</summary>
    /// <param name="operand">The operand, or <see langword="null"/>.</param>
    /// <param name="into">The read set being collected.</param>
    public static void CollectOperand(IRuleOperand? operand, List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: into);

        if (operand is null) {
            return;
        }

        operand.CollectReads(into: into);
        foreach (var address in operand.Addresses) {
            CompiledCellRef.CollectReference(into: into, reference: address.Reference);
        }
    }
    /// <summary>Appends every row the compiled rule names that a binding of it asks the arena for while it decides
    /// whether it fires, when, and what it writes: its reads (<see cref="CompiledRule.CollectReads"/>) and every row its
    /// effects write. An arena under a fence serves a row for writing on the terms it serves it for reading
    /// (<see cref="ArenaFence"/>), since a write door answers from what the row holds (an add's overflow, a mint past
    /// capacity, a remove of an absent cell) and a committed write moves the row's version for whoever follows it. An
    /// access only bindings of a family index the rule's sweep never binds would make is never made, and is left out.</summary>
    /// <param name="rule">The compiled rule, every branch included.</param>
    /// <param name="into">The accesses being collected.</param>
    public static void CollectDecisions(CompiledRule rule, List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: rule);
        ArgumentNullException.ThrowIfNull(argument: into);

        var accesses = new List<CellAccess>();

        rule.CollectReads(into: accesses);
        rule.CollectWrites(into: accesses);
        foreach (var access in accesses) {
            if (rule.Binds(member: access.Member)) {
                into.Add(item: access);
            }
        }
    }

    // Scheduling must see every body a firing can reach, including either arm of a choice.
    private static void WalkExpression(CompiledExpressionToken[]? tokens, List<CellAccess>? reads, RuleNeedsBuilder? facts,
        bool includeKeyDependencies, HashSet<CompiledExpressionToken[]>? visited = null) {
        foreach (var token in (tokens ?? [])) {
            if (reads is not null) {
                CollectOperand(into: reads, operand: token.Operand);
            }
            if (facts is not null) {
                CollectOperandFacts(includeKeyDependencies: includeKeyDependencies, into: facts, operand: token.Operand);
            }
            if (token.Fold is { } fold) {
                // A fold reads its whole row, including cells a rule adds after boot.
                reads?.Add(item: new CellAccess(Key: default, RowOrdinal: fold.RowOrdinal));
                Body(fold.Body);
            }
            if (token.Operation != ExpressionOp.LetRead && token.Call is { } call) {
                Body(call.Body);
                if (call.Alternative is { } alternative) {
                    Body(alternative);
                }
                if (call is CompiledLet let) {
                    foreach (var slot in let.Slots) {
                        Body(slot.Initializer);
                    }
                }
            }
        }

        void Body(CompiledProgram program) {
            var body = program.Tokens;
            // A fact walk is a union across the entire builder. A read walk
            // preserves occurrence order and only coalesces shared bodies.
            if (facts is null ? visited!.Add(body) : facts.TryEnter(body, includeKeyDependencies)) {
                WalkExpression(body, reads, facts, includeKeyDependencies, visited);
            }
        }
    }
    // One operand's observations: its own fact, the tick and the search ply (library operands whose compile-time
    // markers ICompiledFact does not carry), and every program it evaluates inside itself — a local's source, a
    // pattern's token expression, a history read's age — so a schedule built from this walk is volatile wherever its
    // operand reads are.
    private static void CollectOperandFacts(IRuleOperand? operand, RuleNeedsBuilder into, bool includeKeyDependencies) {
        into.AddFact(fact: operand);
        switch (operand) {
            case TickOperand:
                into.MarkReadsTick();
                break;
            case SearchPlyOperand:
                into.MarkReadsSearchPly();
                break;
            case LocalOperand { Source: { } source }:
                if (into.TryEnter(program: source, keyDependencies: includeKeyDependencies)) {
                    CollectExpressionFacts(includeKeyDependencies: includeKeyDependencies, into: into, tokens: source.Expression);
                }
                break;
            case PatternOperand { TokenExpression: { } tokens }:
                CollectExpressionFacts(includeKeyDependencies: includeKeyDependencies, into: into, tokens: tokens);
                break;
            case HistoryOperand { AgeFrom: { Program: { } age } }:
                CollectExpressionFacts(includeKeyDependencies: includeKeyDependencies, into: into, tokens: age);
                break;
            case OddsOperand { TargetFrom: { Program: { } target } }:
                CollectExpressionFacts(includeKeyDependencies: includeKeyDependencies, into: into, tokens: target);
                break;
            case BagOddsOperand { TargetFrom: { Program: { } target } }:
                CollectExpressionFacts(includeKeyDependencies: includeKeyDependencies, into: into, tokens: target);
                break;
            case MemberOperand chosen:
                foreach (var member in chosen.Members) {
                    CollectOperandFacts(includeKeyDependencies: includeKeyDependencies, into: into, operand: member);
                }
                break;
        }
        if (includeKeyDependencies && (operand is IStateAddressedOperand { KeyFrom: { } keyFrom })) {
            CompiledCellRef.CollectFacts(
                into: into,
                reference: keyFrom
            );
        }
    }

    /// <summary>Appends every state cell a compiled gate reads.</summary>
    /// <param name="gate">The compiled postfix gate.</param>
    /// <param name="into">The read set being collected.</param>
    public static void CollectGate(GateToken[] gate, List<CellAccess> into) {
        ArgumentNullException.ThrowIfNull(argument: gate);
        ArgumentNullException.ThrowIfNull(argument: into);

        foreach (var token in gate) {
            token.LeftSource.CollectReads(into: into);
            token.RightSource.CollectReads(into: into);
        }
    }
    /// <summary>Appends every fact a compiled gate carries.</summary>
    /// <param name="gate">The compiled postfix gate.</param>
    /// <param name="into">The needs being built.</param>
    public static void CollectGateFacts(GateToken[] gate, RuleNeedsBuilder into) {
        ArgumentNullException.ThrowIfNull(argument: gate);
        ArgumentNullException.ThrowIfNull(argument: into);

        foreach (var token in gate) {
            token.LeftSource.CollectFacts(into: into);
            token.RightSource.CollectFacts(into: into);
        }
    }
    /// <summary>Appends everything a compiled gate observes, its key indirections included: the walk a schedule or a
    /// disclosure decision is built from, where <see cref="CollectGateFacts"/> serves compile-time admission.</summary>
    /// <param name="gate">The compiled postfix gate.</param>
    /// <param name="into">The needs being built.</param>
    public static void CollectGateSchedulingFacts(GateToken[] gate, RuleNeedsBuilder into) {
        ArgumentNullException.ThrowIfNull(argument: gate);
        ArgumentNullException.ThrowIfNull(argument: into);

        foreach (var token in gate) {
            CollectSourceFacts(source: token.LeftSource, into: into);
            CollectSourceFacts(source: token.RightSource, into: into);
        }
    }
    /// <summary>Returns every state cell one evaluation of a rule reads.</summary>
    /// <param name="rule">The compiled rule.</param>
    /// <returns>The read set.</returns>
    public static List<CellAccess> Reads(CompiledRule rule) {
        ArgumentNullException.ThrowIfNull(argument: rule);

        var reads = new List<CellAccess>();

        rule.CollectReads(into: reads);

        return reads;
    }
    /// <summary>Returns every state cell one firing of a rule writes.</summary>
    /// <param name="rule">The compiled rule.</param>
    /// <returns>The write set.</returns>
    public static List<CellAccess> Writes(CompiledRule rule) {
        ArgumentNullException.ThrowIfNull(argument: rule);

        var writes = new List<CellAccess>();

        rule.CollectWrites(into: writes);

        return writes;
    }
    /// <summary>Returns the rows a rule evaluation and optional expression depend on, including rule writes whose
    /// scratch values later rules may read, in ordinal order.</summary>
    /// <param name="rules">The rules evaluated in one frame.</param>
    /// <param name="score">An expression evaluated after the rules, or null.</param>
    /// <param name="member">The one family index the frame binds a sweep over a row family to
    /// (<see cref="RuleEvaluator.MemberScope"/>), so another member's row, which only another binding reaches, is no
    /// dependency; <see langword="null"/> for every member.</param>
    public static int[] KeyRows(CompiledRule[] rules, CompiledExpressionToken[]? score, int? member = null) {
        ArgumentNullException.ThrowIfNull(argument: rules);

        var accesses = new List<CellAccess>();
        var rows = new SortedSet<int>();

        foreach (var rule in rules) {
            accesses.Clear();
            rule.CollectReads(into: accesses);
            rule.CollectWrites(into: accesses);

            foreach (var access in accesses) {
                if ((access.RowOrdinal >= 0) && InScope(access: access, member: member)) {
                    _ = rows.Add(item: access.RowOrdinal);
                }
            }
        }

        accesses.Clear();

        RuleDataflow.CollectExpression(
            into: accesses,
            tokens: score
        );

        foreach (var access in accesses) {
            if (access.RowOrdinal >= 0) {
                _ = rows.Add(item: access.RowOrdinal);
            }
        }

        return [.. rows];
    }
    /// <summary>Returns whether an access reaches a frame that binds sweeps over a row family to one member: any access
    /// but one only another member's bindings make (<see cref="CellAccess.ReachedBy"/>).</summary>
    /// <param name="access">The access.</param>
    /// <param name="member">The family index the frame binds, or <see langword="null"/> for every member.</param>
    /// <returns><see langword="true"/> when the access is the frame's.</returns>
    public static bool InScope(CellAccess access, int? member) => ((member is not { } scope) || access.ReachedBy(member: scope));
}
