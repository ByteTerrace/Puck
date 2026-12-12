using System.Text.Json.Serialization;
using Puck.Abstractions.Documents;

namespace Puck.State.Rules;

/// <summary>How a rule group runs its members.</summary>
[JsonConverter(typeof(StrictEnumConverter<RuleGroupShape>))]
public enum RuleGroupShape : byte {
    /// <summary>One pass per tick over every member, repeated until a pass leaves no row of the group's write set
    /// changed or the pass ceiling is reached.</summary>
    Fixpoint,

    /// <summary>A cursor over ordered steps: a step advances when its own effects commit.</summary>
    Staged,
}
/// <summary>What a staged group does with a step whose effects refuse.</summary>
[JsonConverter(typeof(StrictEnumConverter<RuleGroupStepPolicy>))]
public enum RuleGroupStepPolicy : byte {
    /// <summary>The cursor stays on the step and retries it next tick.</summary>
    Stall,

    /// <summary>The cursor advances past the step's own refusal.</summary>
    Skip,
}
/// <summary>One step of a staged group: the rule it runs and what a refusal does to the cursor.</summary>
/// <param name="Rule">The member rule's name.</param>
/// <param name="OnRefusal">What a refusal does to the cursor.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RuleGroupStep(
    [property: DocumentName(WorldNameKind.Rule, WorldNameRole.Names)] CellName Rule,
    RuleGroupStepPolicy OnRefusal = RuleGroupStepPolicy.Stall
);
/// <summary>One authored rule group: the members it claims, its shape, its pass ceiling, and the gate that arms
/// it.</summary>
/// <param name="Name">The group's stable name — unique within the section, and never a rule's name.</param>
/// <param name="Shape">Fixpoint or staged.</param>
/// <param name="Steps">The members, in authored order; for a staged group this is the step sequence, and the last
/// step is terminal.</param>
/// <param name="Passes">The pass ceiling a fixpoint group breaches into a counted refusal, or
/// <see langword="null"/> for <see cref="RuleGroupCapacity.DefaultPasses"/>.</param>
/// <param name="Trigger">The gate that arms the group, or <see langword="null"/> for always.</param>
/// <param name="Undo">The retained turn rows and depth, or <see langword="null"/> when the group has no undo history.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RuleGroupDeclaration(
    [property: DocumentName(WorldNameKind.RuleGroup, WorldNameRole.Declares)] CellName Name,
    RuleGroupShape Shape,
    IReadOnlyList<RuleGroupStep> Steps,
    int? Passes = null,
    ActionPredicate? Trigger = null,
    RuleGroupUndo? Undo = null
);
/// <summary>The rows and retained turn depth an undo-enabled group owns.</summary>
public sealed record RuleGroupUndo(
    [property: DocumentName(WorldNameKind.Any, WorldNameRole.Names, WorldExportFacet.Action)] IReadOnlyList<CellName> Rows,
    int Depth
);
/// <summary>Hard bounds for rule groups. A fixpoint group runs one pass a tick, so a tick's work is its members',
/// which the work sheet prices as the rules they are; its passes count ticks.</summary>
public static class RuleGroupCapacity {
    /// <summary>The pass ceiling a fixpoint group takes when it authors none.</summary>
    public const int DefaultPasses = 8;
    /// <summary>The most members one group may claim: one index and one policy each in the compiled group.</summary>
    public const int MaxMembers = 256;
}
/// <summary>One compiled rule group: which compiled rules it claims, how it runs them, the rows a pass must leave
/// unchanged to close, its pass ceiling, and the gate that arms it.</summary>
/// <param name="Name">The group's stable name.</param>
/// <param name="Shape">Fixpoint or staged.</param>
/// <param name="Members">The indices into the compiled rule array, in authored order.</param>
/// <param name="Policies">Per member, what a refusal does to a staged cursor; parallel to
/// <paramref name="Members"/>.</param>
/// <param name="WriteRows">The catalog ordinals of every row the members write, ascending and deduplicated. A
/// fixpoint pass closes when no row version in this set moved during the pass.</param>
/// <param name="WriteSet">The same rows as a set over every catalog ordinal, built once here so a pass tests each
/// position it wrote against the write set in constant time.</param>
/// <param name="Passes">The pass ceiling, whose breach is a counted refusal naming the group.</param>
/// <param name="Trigger">The compiled gate that arms the group; empty means always.</param>
/// <param name="TerminalStep">The index into <paramref name="Members"/> of the staged group's last step, or
/// <c>-1</c> for a fixpoint group.</param>
/// <param name="Describe">The group's read-back spelling.</param>
/// <param name="Needs">What the trigger's operands need of a host: its facets, a tick read, and any host-owned
/// row, computed exactly as a rule's are.</param>
/// <param name="Locals">The locals the trigger's expression keys minted, in evaluation order. The trigger's
/// local keys address these slots, so whoever evaluates the trigger evaluates these first.</param>
/// <param name="Undo">The resolved retained turn plan, or <see langword="null"/>.</param>
public sealed record CompiledRuleGroup(string Name, RuleGroupShape Shape, int[] Members, RuleGroupStepPolicy[] Policies, int[] WriteRows, CellSet WriteSet, int Passes, CompiledGate Trigger, int TerminalStep, string Describe, RuleNeeds Needs, CompiledRuleLocal[] Locals, ArenaUndoPlan? Undo = null) {
    /// <summary>Gets the fence the group's every evaluation runs under (<see cref="ArenaFence"/>), or
    /// <see langword="null"/> when no member decides for an audience: the join of every such member's
    /// (<see cref="RuleAudience.Every"/>), since the trigger arms every member, a staged cursor reaches a step only once
    /// the steps before it commit, and a fixpoint pass repeats while any member's writes move.</summary>
    public ArenaFence? Fence { get; init; }
}
public static partial class RuleCompiler {
    /// <summary>Compiles every declared rule group against an already-compiled rule array, checking that each
    /// claims a unique, unreserved name, names only declared rules, and claims no rule another group claims.</summary>
    /// <param name="groups">The authored groups.</param>
    /// <param name="rules">The compiled rules, in the order <see cref="CompileAll"/> produced them.</param>
    /// <param name="context">The compile context.</param>
    /// <returns>The compiled groups, in document order.</returns>
    /// <exception cref="RuleException">A group's declaration is malformed.</exception>
    public static CompiledRuleGroup[] CompileGroups(IReadOnlyList<RuleGroupDeclaration>? groups, IReadOnlyList<CompiledRule> rules, RuleCompileContext context) {
        ArgumentNullException.ThrowIfNull(argument: context);
        ArgumentNullException.ThrowIfNull(argument: rules);

        if (groups is not { Count: > 0 }) {
            foreach (var rule in rules) {
                if (RuleEffects.ContainsRewind(effects: rule.EffectArms())) {
                    throw new RuleException(detail: "rewindGroup names no declared undo-enabled group", refusal: RuleRefusal.RuleGroupMalformed, ruleName: rule.Name);
                }
            }
            return [];
        }

        var byRule = new Dictionary<string, int>(comparer: StringComparer.Ordinal);
        var claimed = new Dictionary<string, string>(comparer: StringComparer.Ordinal);
        var compiled = new CompiledRuleGroup[groups.Count];
        var seen = new HashSet<string>(
            capacity: groups.Count,
            comparer: StringComparer.Ordinal
        );

        for (var index = 0; (index < rules.Count); index++) {
            byRule[rules[index].Name] = index;
        }

        for (var index = 0; (index < groups.Count); index++) {
            var group = groups[index];
            var name = (group?.Name.Value ?? string.Empty);

            RequireName(
                name: name,
                seen: seen,
                subject: "group"
            );
            if (byRule.ContainsKey(key: name)) {
                throw new RuleException(
                    detail: "carries a rule's name — a group and a rule never share one",
                    refusal: RuleRefusal.RuleGroupMalformed,
                    ruleName: name,
                    subject: "group"
                );
            }

            compiled[index] = CompileGroup(
                byRule: byRule,
                claimed: claimed,
                context: context,
                group: group!,
                rules: rules
            );
        }

        var undoNames = compiled.Where(predicate: group => (group.Undo is not null)).Select(selector: group => group.Name).ToHashSet(comparer: StringComparer.Ordinal);

        foreach (var rule in rules) {
            var rewinds = RuleEffects.Rewinds(effects: rule.EffectArms()).ToArray();

            if (rewinds.Length == 0) {
                continue;
            }
            if ((rule.Effects.Length != 1) || (rule.Effects[0] is not RewindGroupEffect) || (rewinds.Length != 1)) {
                throw new RuleException(detail: "rewindGroup must be the standalone rule's sole top-level effect", refusal: RuleRefusal.RuleGroupMalformed, ruleName: rule.Name);
            }
            if (claimed.ContainsKey(key: rule.Name)) {
                throw new RuleException(detail: "rewindGroup belongs to a standalone rule outside every group", refusal: RuleRefusal.RuleGroupMalformed, ruleName: rule.Name);
            }
            if (!undoNames.Contains(item: rewinds[0].Group)) {
                throw new RuleException(detail: $"rewindGroup names '{rewinds[0].Group}', which is not an undo-enabled group", refusal: RuleRefusal.RuleGroupMalformed, ruleName: rule.Name);
            }
            // A rewind restores the group's rows from the turns it kept, so they are the rows it writes, and a rule
            // deciding for an audience is judged over them once they are known.
            rewinds[0].Rows = compiled.Single(predicate: group => (group.Name == rewinds[0].Group)).Undo!.Rows;
            rule.Audience?.Require(context: context, rule: rule);
        }

        var plans = compiled.Where(predicate: group => (group.Undo is not null)).Select(selector: group => group.Undo!).ToArray();

        if (plans.Length > 0) {
            try {
                var layout = ArenaLayout.Build(context.Catalog, context.Section);

                if (StateArena.EstimateUndoBytes(catalog: context.Catalog, layout: layout, plans: plans) > ArenaCapacity.MaxJournalBytes) {
                    throw new InvalidOperationException(message: $"undo groups exceed the {ArenaCapacity.MaxJournalBytes}-byte journal ceiling at their declared depths");
                }
                foreach (var rule in rules) {
                    foreach (var rewind in RuleEffects.Rewinds(effects: rule.EffectArms())) {
                        var plan = plans.Single(predicate: plan => (plan.Name == rewind.Group));

                        rewind.Work = RuleWork.Known(units: StateArena.EstimateRewindWork(catalog: context.Catalog, layout: layout, plan: plan, plans: plans, room: context));
                    }
                }
            } catch (Exception exception) when ((exception is InvalidOperationException or OverflowException or ArgumentException)) {
                throw new RuleException(detail: exception.Message, refusal: RuleRefusal.RuleGroupMalformed, ruleName: plans[0].Name);
            }
        }
        return compiled;
    }
    private static CompiledRuleGroup CompileGroup(RuleGroupDeclaration group, IReadOnlyList<CompiledRule> rules, IReadOnlyDictionary<string, int> byRule, Dictionary<string, string> claimed, RuleCompileContext context) {
        var name = group.Name.Value;

        RuleException Malformed(string detail) => new(
            detail: detail,
            refusal: RuleRefusal.RuleGroupMalformed,
            ruleName: name,
            subject: "group"
        );

        if (group.Steps is not { Count: > 0 } steps) {
            throw Malformed(detail: "declares no members — list at least one rule, or drop the group");
        }
        if (steps.Count > RuleGroupCapacity.MaxMembers) {
            throw Malformed(detail: $"claims {steps.Count} members, exceeding the {RuleGroupCapacity.MaxMembers}-member ceiling");
        }

        var passes = (group.Passes ?? RuleGroupCapacity.DefaultPasses);

        if (group.Shape == RuleGroupShape.Fixpoint) {
            if (passes < 1) {
                throw Malformed(detail: $"declares a pass ceiling of {passes}, which must be at least 1");
            }
        } else if (group.Passes is not null) {
            throw Malformed(detail: "is staged and declares a pass ceiling — a staged group advances one step at a time and counts no passes");
        }

        var members = new int[steps.Count];
        var policies = new RuleGroupStepPolicy[steps.Count];
        var writeRows = new SortedSet<int>();

        for (var index = 0; (index < steps.Count); index++) {
            var step = (steps[index] ?? throw Malformed(detail: $"member {index} is null"));
            var memberName = step.Rule.Value;

            if (!byRule.TryGetValue(
                key: memberName,
                value: out var ordinal
            )) {
                throw Malformed(detail: $"names '{memberName}', which the section declares no rule for");
            }
            if (claimed.TryGetValue(
                key: memberName,
                value: out var owner
            )) {
                throw Malformed(detail: $"claims '{memberName}', which group '{owner}' already claims — a rule belongs to at most one group");
            }
            if (
                (group.Shape == RuleGroupShape.Fixpoint) &&
                (step.OnRefusal != RuleGroupStepPolicy.Stall)
            ) {
                throw Malformed(detail: $"is a fixpoint group and declares a step policy on '{memberName}' — a step policy governs a staged cursor");
            }

            claimed[memberName] = name;
            members[index] = ordinal;
            policies[index] = step.OnRefusal;

            var writes = new List<CellAccess>();

            rules[ordinal].CollectWrites(into: writes);
            foreach (var write in writes) {
                if (write.RowOrdinal >= 0) {
                    _ = writeRows.Add(item: write.RowOrdinal);
                }
            }
        }

        context.ClearScope();

        ArenaUndoPlan? undo = null;

        if (group.Undo is { } declaration) {
            if ((declaration.Depth < 1) || (declaration.Rows is not { Count: > 0 })) {
                throw Malformed(detail: "declares undo without a positive depth and at least one row");
            }
            var undoRows = new SortedSet<int>();
            var undoPools = new HashSet<int>();

            foreach (var rowName in declaration.Rows) {
                if (context.Catalog.TryGetPool(name: rowName, pool: out var namedPool)) {
                    _ = undoPools.Add(item: namedPool.Ordinal);
                } else {
                    if (context.FindRow(name: rowName.Value) is null) {
                        throw Malformed(detail: $"undo names row '{rowName}', which is not an authored row or pool");
                    }
                    _ = undoRows.Add(item: ResolveRowOrdinal(context: context, name: rowName.Value));
                }
            }

            var grew = true;

            while (grew) {
                grew = false;
                foreach (var pool in context.Catalog.Pools) {
                    if (pool.IsPair && (undoPools.Contains(item: pool.LeftPoolOrdinal) || undoPools.Contains(item: pool.RightPoolOrdinal))) {
                        grew |= undoPools.Add(item: pool.Ordinal);
                    }
                }
            }
            foreach (var poolOrdinal in undoPools) {
                var pool = context.Catalog.Pools[poolOrdinal];

                _ = undoRows.Add(item: pool.DomainRowOrdinal);
                _ = undoRows.Add(item: pool.GenerationRowOrdinal);
                foreach (var field in pool.Fields) {
                    _ = undoRows.Add(item: field.RowOrdinal);
                }
            }
            foreach (var member in members) {
                var arms = rules[member].EffectArms();
                ValidateUndoEffects(arms, context, name);
                if (RuleEffects.ContainsRewind(effects: arms)) {
                    throw Malformed(detail: $"contains rewindGroup in member '{rules[member].Name}' — rewind is fired by a standalone authorizing rule");
                }
            }
            undo = new ArenaUndoPlan(name, [.. undoRows], declaration.Depth);
            foreach (var ordinal in undo.Rows) {
                var descriptor = context.Catalog.Descriptors[ordinal];

                if (descriptor.HostOwned || (descriptor.Lane != StateLane.Document)) {
                    throw Malformed(detail: $"undo cannot own host row '{descriptor.Name}'");
                }
            }
        }

        var trigger = CompileGate(
            context: context,
            predicate: group.Trigger,
            ruleName: name
        );

        // The trigger compiles in its own scope, so what that scope gathered is the group's: the locals its
        // expression keys minted, which the trigger's local keys address, and what its operands need of a host.
        var locals = AllLocals(
            context: context,
            declared: []
        );
        var needs = context.Needs.Build();

        context.ClearScope();
        var fence = RequireMembersWithinAudience(context: context, locals: locals, members: members, name: name, rules: rules, trigger: trigger, undo: undo);

        return new CompiledRuleGroup(
            Locals: locals,
            Describe: name,
            Members: members,
            Name: name,
            Needs: needs,
            Passes: passes,
            Policies: policies,
            Shape: group.Shape,
            TerminalStep: ((group.Shape == RuleGroupShape.Staged)
                ? (members.Length - 1)
                : -1),
            Trigger: trigger,
            WriteRows: [.. writeRows],
            WriteSet: WriteSetOf(rows: writeRows, width: context.Catalog.Descriptors.Count),
            Undo: undo
        ) { Fence = fence };
    }
    // A group decides when its members run: its trigger arms them, a staged cursor reaches a step only once the steps
    // before it commit, a fixpoint pass repeats while any member's writes move, and an undo turn is kept by what its rows
    // held. So a member deciding for an audience (CompiledRule.Audience) rests on the trigger, its locals, the undo rows
    // and every member's accesses (RuleDataflow.CollectDecisions), each binding on all of them: the whole group runs
    // under the join of its members' fences, which is returned, and what the compiled forms already show reaching past
    // it is refused here.
    private static ArenaFence? RequireMembersWithinAudience(int[] members, IReadOnlyList<CompiledRule> rules, CompiledGate trigger, CompiledRuleLocal[] locals, ArenaUndoPlan? undo, string name, RuleCompileContext context) {
        var fences = new List<ArenaFence>();

        foreach (var member in members) {
            if (rules[member].Audience is { } audience) {
                fences.Add(item: audience.Every);
            }
        }
        if (fences.Count == 0) {
            return null;
        }

        var reads = new List<CellAccess>();

        RuleDataflow.CollectGate(gate: trigger, into: reads);
        foreach (var local in locals) { reads.AddRange(collection: local.Reads); }
        foreach (var member in members) { RuleDataflow.CollectDecisions(into: reads, rule: rules[member]); }
        foreach (var row in (undo?.Rows ?? [])) { reads.Add(item: new CellAccess(Key: default, RowOrdinal: row)); }
        foreach (var member in members) {
            rules[member].Audience?.Require(
                context: context,
                coupled: true,
                reads: reads,
                ruleName: rules[member].Name,
                through: $"; group '{name}' runs it, so it rests on what arms the group and on every member's reads and writes"
            );
        }

        return ArenaFence.Join(fences: fences, name: $"group '{name}'");
    }
    private static CellSet WriteSetOf(IEnumerable<int> rows, int width) {
        var set = CellSet.Empty(length: width);

        foreach (var row in rows) {
            set = set.Add(index: row);
        }

        return set;
    }
    private static void ValidateUndoEffects(IEnumerable<IRuleEffect> effects, RuleCompileContext context, string group) {
        foreach (var effect in effects) {
            if (((effect.Needs & EffectNeeds.Irreversible) != 0) || (effect.RequiredFacet is not null)) {
                throw new RuleException(detail: $"undo group '{group}' contains irreversible or host-owned effect '{effect.Describe}'", refusal: RuleRefusal.RuleGroupMalformed, ruleName: group);
            }
            var writes = new List<CellAccess>();

            effect.CollectWrites(into: writes);
            foreach (var write in writes) {
                if ((write.RowOrdinal < 0) || context.Catalog.Descriptors[write.RowOrdinal].HostOwned || (context.Catalog.Descriptors[write.RowOrdinal].Lane != StateLane.Document)) {
                    throw new RuleException(detail: $"undo group '{group}' contains a host-owned write in '{effect.Describe}'", refusal: RuleRefusal.RuleGroupMalformed, ruleName: group);
                }
            }
            foreach (var arm in effect.Arms) { ValidateUndoEffects(context: context, effects: arm, group: group); }
        }
    }
}
