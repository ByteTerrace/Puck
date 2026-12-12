using System.Globalization;

namespace Puck.State.Rules;

public sealed partial class RuleEvaluator {
    private readonly List<ulong> m_groupVersions = [];

    private CompiledRuleGroup[]? m_configuredUndoGroups;

    /// <summary>Evaluates every compiled group of a section, in document order, against the progress held beside the
    /// latch. A group's members are evaluated only through their group; a caller that also evaluates the whole rule
    /// array would run them twice.</summary>
    /// <param name="rules">The section's compiled rules, in the order the compiler produced them.</param>
    /// <param name="groups">The section's compiled groups.</param>
    /// <param name="state">The group progress, which hashes and checkpoints beside the latch.</param>
    /// <param name="latch">The family's edge latch.</param>
    /// <param name="stepTicks">How many engine ticks the simulation step spans.</param>
    /// <returns><see langword="true"/> when any member's firing moved the arena.</returns>
    [Replaces(root: typeof(StateArena))]
    public bool EvaluateGroups(CompiledRule[] rules, CompiledRuleGroup[] groups, RuleGroupState state, RuleLatch latch, ulong stepTicks) {
        ArgumentNullException.ThrowIfNull(argument: groups);
        ArgumentNullException.ThrowIfNull(argument: latch);
        ArgumentNullException.ThrowIfNull(argument: rules);
        ArgumentNullException.ThrowIfNull(argument: state);

        var applied = false;

        m_host.RefreshFacts();
        if ((m_host is IArenaUndoHost undoHost) && !ReferenceEquals(objA: m_configuredUndoGroups, objB: groups)) {
            List<ArenaUndoPlan>? plans = null;

            foreach (var group in groups) {
                if (group.Undo is not null) {
                    (plans ??= []).Add(item: group.Undo);
                }
            }
            undoHost.ConfigureUndo(plans: ((plans is null) ? Array.Empty<ArenaUndoPlan>() : plans));
            m_configuredUndoGroups = groups;
        }

        foreach (var group in groups) {
            // A tick past its allowance starts no group: its trigger and its pass wait, its progress kept, for a later
            // tick. A pass already started runs to its end (Carries).
            if (Allowance is { Exhausted: true }) {
                break;
            }
            applied |= EvaluateGroup(group: group, latch: latch, rules: rules, state: state, stepTicks: stepTicks);
        }

        return applied;
    }
    // The one door a group's tick enters. A group any of whose members decides for an audience runs whole under the
    // join of those members' fences (CompiledRuleGroup.Fence): its trigger and locals, its undo turn's books, every
    // member's visit, and a fixpoint pass's question of whether its write set moved. A refusal outside a member's
    // visit decides nothing for the tick: the group keeps its progress, and the refusal is counted against it.
    [Replaces(root: typeof(StateArena))]
    private bool EvaluateGroup(CompiledRuleGroup group, CompiledRule[] rules, RuleGroupState state, RuleLatch latch, ulong stepTicks) {
        if (group.Fence is not { } fence) {
            return RunGroup(group: group, latch: latch, rules: rules, state: state, stepTicks: stepTicks);
        }

        var pass = (Group: group, Rules: rules, State: state, Latch: latch, StepTicks: stepTicks, Fence: fence);
        var applied = UnderFence(
            fence: fence,
            refusal: out var refusal,
            state: ref pass,
            unanswered: false,
            withheld: out var withheld,
            // While the pass runs no member installs a fence of its own (m_groupFence), whatever ends it.
            work: static (RuleEvaluator evaluator, ref (CompiledRuleGroup Group, CompiledRule[] Rules, RuleGroupState State, RuleLatch Latch, ulong StepTicks, ArenaFence Fence) held) => {
                var previous = evaluator.m_groupFence;

                evaluator.m_groupFence = held.Fence;
                try {
                    return evaluator.RunGroup(group: held.Group, latch: held.Latch, rules: held.Rules, state: held.State, stepTicks: held.StepTicks);
                } finally {
                    evaluator.m_groupFence = previous;
                }
            }
        );

        if (withheld) {
            ReportRefusal(
                detail: (refusal?.Message ?? $"a row is withheld from the readers of {fence.Name}"),
                effect: $"group '{group.Name}'",
                refusal: RuleEffectRefusal.WithheldFromAudience,
                ruleName: group.Name,
                tick: m_host.Tick
            );
        }

        return applied;
    }
    [Replaces(root: typeof(StateArena))]
    private bool RunGroup(CompiledRuleGroup group, CompiledRule[] rules, RuleGroupState state, RuleLatch latch, ulong stepTicks) {
        if ((m_host is IArenaUndoHost suppressingUndo) && suppressingUndo.UndoGroupSuppressed(group: group.Name, tick: m_host.Tick)) {
            return false;
        }
        var armed = Armed(group: group);

        // A trigger that faulted decided nothing: the group neither runs nor re-arms this tick, and keeps its
        // progress for the tick its trigger decides again.
        switch (armed) {
            case Verdict.Faulted:
                return false;
            // A trigger that reads false re-arms the group: a breached fixpoint group runs again only after its
            // trigger has gone false and holds once more.
            case Verdict.Closed:
                if ((group.Undo is not null) && (m_host is IArenaUndoHost inactiveUndo) && inactiveUndo.UndoTurnPending(group: group.Name)) {
                    inactiveUndo.CancelUndoTurn(group: group.Name);
                }
                state.Set(
                    name: group.Name,
                    progress: default
                );

                return false;
            case Verdict.Open:
                break;
            default:
                throw new System.Diagnostics.UnreachableException();
        }

        BeginUndoIfNeeded(group: group);
        var attributed = ((group.Undo is not null) && (m_host is IArenaUndoHost));

        if (attributed) {
            ((IArenaUndoHost)m_host).BeginUndoPass(group: group.Name);
        }
        m_groupPasses++;
        try {
            return ((group.Shape == RuleGroupShape.Fixpoint)
                ? RunFixpoint(group: group, latch: latch, rules: rules, state: state, stepTicks: stepTicks)
                : RunStaged(group: group, latch: latch, rules: rules, state: state, stepTicks: stepTicks)
            );
        } finally {
            m_groupPasses--;
            if (attributed) {
                ((IArenaUndoHost)m_host).EndUndoPass(group: group.Name);
            }
        }
    }

    // What the group's trigger decided: its bindings first, then its gate. A binding that read an absence closes it.
    private Verdict Armed(CompiledRuleGroup group) {
        if (group.Trigger.Length == 0) {
            return Verdict.Open;
        }

        switch (EvaluateTriggerLocals(
            declared: group.Locals,
            owner: group.Name,
            tick: m_host.Tick
        )) {
            case BindingsResult.Faulted:
                return Verdict.Faulted;
            case BindingsResult.Absent:
                return Verdict.Closed;
            default:
                return Decide(
                    gate: group.Trigger,
                    ruleName: group.Name
                );
        }
    }
    // One pass per tick over every member, in authored order. The pass closes the group when no row of its write
    // set differs from what it held when the pass began. Each member commits on its own, so RowVersion only answers
    // one commit at a time; the arena's change window answers the whole pass, so a row one member clears and a later
    // one rebuilds to the same bytes is not progress, and neither is a member that wrote and then rewound.
    private bool RunFixpoint(CompiledRuleGroup group, CompiledRule[] rules, RuleGroupState state, RuleLatch latch, ulong stepTicks) {
        var progress = state.Progress(name: group.Name);

        if (progress.Breached) {
            return false;
        }
        m_groupVersions.Clear();
        foreach (var row in group.WriteRows) {
            m_groupVersions.Add(item: (m_host.TryRowVersion(
                rowOrdinal: row,
                version: out var version
            )
                ? version
                : 0UL
            ));
        }

        var applied = false;
        var faulted = false;
        var states = latch.States(rules: rules);

        m_host.Arena.BeginChangeWindow();
        try {
            foreach (var member in group.Members) {
                var outcome = EvaluateRule(
                    applied: out var moved,
                    bindings: states[member],
                    latch: latch,
                    rule: rules[member],
                    stepTicks: stepTicks
                );

                applied |= moved;
                faulted |= (outcome == RuleOutcome.Faulted);
            }
        } catch {
            _ = EndPassWindow(group: group, replaced: out _);

            throw;
        }

        var windowChanged = EndPassWindow(group: group, replaced: out var replaced);

        // A member that faulted decided nothing, so the pass counts no progress and leaves the pass count where it was.
        if (faulted) {
            state.Set(
                name: group.Name,
                progress: progress
            );

            return applied;
        }

        var versionMoved = false;

        for (var index = 0; (index < group.WriteRows.Length); index++) {
            var version = (m_host.TryRowVersion(
                rowOrdinal: group.WriteRows[index],
                version: out var current
            )
                ? current
                : 0UL
            );

            versionMoved |= (version != m_groupVersions[index]);
        }

        var changed = (replaced || (windowChanged && versionMoved));

        if (!changed) {
            CommitUndoIfPending(group: group);
            state.Set(
                name: group.Name,
                progress: default
            );

            return applied;
        }

        var passes = (progress.Step + 1);

        if (passes >= group.Passes) {
            CommitUndoIfPending(group: group);
            ReportRefusal(
                detail: $"ran its whole ceiling of {group.Passes.ToString(provider: CultureInfo.InvariantCulture)} pass(es) without a pass leaving its write set unchanged",
                effect: $"group '{group.Name}'",
                refusal: RuleEffectRefusal.GroupPassCeiling,
                ruleName: group.Name,
                tick: m_host.Tick
            );
            // A breach latches only where a trigger can lift it. A group with no trigger is always armed, so
            // latching would end it for the rest of the run; instead the breach is reported and the group starts a
            // fresh set of passes next tick, which is what a cascade that did not settle in one tick needs.
            state.Set(
                name: group.Name,
                progress: new RuleGroupProgress(
                    Breached: (group.Trigger.Length > 0),
                    Running: false,
                    Step: 0
                )
            );

            return applied;
        }

        state.Set(
            name: group.Name,
            progress: new RuleGroupProgress(
                Breached: false,
                Running: true,
                Step: passes
            )
        );

        return applied;
    }
    // Closes the pass's change window on the arena the host serves now. A member whose firing installed a new arena
    // left the window open on the retired one, and the live arena opened none: a replaced store is a changed write
    // set, so the pass counts as progress (its row versions began again too, so they cannot say otherwise).
    private bool EndPassWindow(CompiledRuleGroup group, out bool replaced) {
        var live = m_host.Arena;

        replaced = !live.ChangeWindowOpen;

        return (replaced || live.EndChangeWindow(rows: group.WriteSet));
    }
    // One step per tick. The cursor advances when the step's own firing commits, stalls when it refuses or its gate
    // is closed, and skips past a refusal when the step declares it.
    private bool RunStaged(CompiledRuleGroup group, CompiledRule[] rules, RuleGroupState state, RuleLatch latch, ulong stepTicks) {
        var progress = state.Progress(name: group.Name);

        if (!progress.Running) {
            progress = new RuleGroupProgress(
                Breached: false,
                Running: true,
                Step: 0
            );
        }

        var step = progress.Step;

        if (((uint)step) >= ((uint)group.Members.Length)) {
            state.Set(
                name: group.Name,
                progress: default
            );

            return false;
        }

        var outcome = EvaluateRule(
            applied: out var applied,
            bindings: latch.States(rules: rules)[group.Members[step]],
            latch: latch,
            rule: rules[group.Members[step]],
            stepTicks: stepTicks
        );
        var advance = ((outcome == RuleOutcome.Fired) || ((outcome == RuleOutcome.Refused) && (group.Policies[step] == RuleGroupStepPolicy.Skip)));

        if (!advance) {
            state.Set(
                name: group.Name,
                progress: progress
            );

            return applied;
        }

        var next = (step + 1);

        state.Set(
            name: group.Name,
            progress: ((next > group.TerminalStep)
                ? default
                : new RuleGroupProgress(
                    Breached: false,
                    Running: true,
                    Step: next
                ))
        );

        if (next > group.TerminalStep) {
            CommitUndoIfPending(group: group);
        }

        return applied;
    }
    private void BeginUndoIfNeeded(CompiledRuleGroup group) {
        if ((group.Undo is not null) && (m_host is IArenaUndoHost undo) && !undo.UndoTurnPending(group: group.Name)) {
            undo.BeginUndoTurn(group: group.Name);
        }
    }
    private void CommitUndoIfPending(CompiledRuleGroup group) {
        if ((group.Undo is not null) && (m_host is IArenaUndoHost undo) && undo.UndoTurnPending(group: group.Name)) {
            undo.CommitUndoTurn(group: group.Name);
        }
    }
    // A group's trigger carries its own bindings, which its binding keys address. They are evaluated fresh every
    // tick: a trigger runs once per tick, so memoizing it would cost more than it saves.
    private BindingsResult EvaluateTriggerLocals(CompiledRuleLocal[] declared, string owner, ulong tick) {
        m_host.ReserveLocals(declared.Length);
        for (var ordinal = 0; (ordinal < declared.Length); ordinal++) {
            var local = EvaluateLocal(
                bound: declared[ordinal],
                ordinal: ordinal,
                ruleName: owner,
                tick: tick,
                value: out _
            );

            if (local != BindingsResult.Bound) {
                return local;
            }
        }

        return BindingsResult.Bound;
    }
}
