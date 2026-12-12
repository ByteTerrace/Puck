namespace Puck.State.Rules;

public sealed partial class RuleEvaluator {
    // The fence every evaluation of the group pass in flight runs under, or null outside a group whose members decide
    // for an audience. While it is set no member installs a fence of its own: the group's admits no more than any
    // member's does.
    private ArenaFence? m_groupFence;

    // The fence one evaluation of a rule runs under, or null when none is installed for it: a rule declaring no
    // audience, or a member of a group whose fence already stands. A binding of a family audience runs under its own
    // member's readers' fence; work every binding rests on, and every binding under a firing ceiling, which couples
    // them, runs under the fence every binding's readers pass.
    private ArenaFence? FenceOf(CompiledRule rule, long member) => (((m_groupFence is not null) || (rule.Audience is not { } audience))
        ? null
        : (((rule.MaxFirings > 0) || (member < 0)) ? audience.Every : audience.FenceFor(member: member)));
    // The family index the binding in flight is of, which names the readers it decides for.
    private long BoundMember(CompiledRule rule) => ((rule.ForEachFamily is null) ? -1L : (RuleReads.BoundOwnIndex(reader: m_host) ?? -1L));
    // Installs a fence on the arena the host serves and answers what it replaced, which LeaveFence puts back.
    private ArenaFence? EnterFence(ArenaFence fence) => m_host.Arena.ExchangeFence(fence: fence);
    // Ends a door's work under a fence: puts back what EnterFence replaced, when the door entered one of its own rather
    // than ran under the group's, on the arena the host serves now, and answers whether the arena refused a row
    // meanwhile. An exception carries a refusal to its door; the latch carries one a handler swallowed.
    private bool LeaveFence(bool entered, ArenaFence? outer) {
        var arena = m_host.Arena;
        var faulted = arena.TakeFenceFault();

        if (entered) {
            _ = arena.ExchangeFence(fence: outer);
        }

        return faulted;
    }
    // Lifts whatever fence is installed for work that is not the rule's own and feeds nothing back into what it
    // decides: the host's books at a firing's commit or rewind (its publication, its facts' versions, a document it
    // installs), and the due list's, which follow every rule's rows. A schedule decides only whether a binding is
    // judged again, and judging a binding again whose inputs stand reproduces its verdict, so what it reads reaches no
    // decision. Restore installs the fence on the arena the host serves then, so a commit that replaced the arena
    // leaves the retired one unfenced and the live one fenced.
    private ArenaFence? LiftFence() {
        var arena = m_host.Arena;

        return ((arena.Fence is null) ? null : arena.ExchangeFence(fence: null));
    }
    private void RestoreFence(ArenaFence? lifted) {
        if (lifted is not null) {
            _ = m_host.Arena.ExchangeFence(fence: lifted);
        }
    }
    // Drains the arena's and the host's moved feeds into a due list, lifted (LiftFence).
    private void DrainLifted(RuleDueList list) {
        var lifted = LiftFence();

        try {
            list.Drain();
        } finally {
            RestoreFence(lifted: lifted);
        }
    }

    // What an evaluation the arena refused a row to answers: nothing was decided, so the binding's latch entry keeps
    // the verdict it last held, no verdict stands for a schedule, and the next tick judges again. The refusal is
    // counted against the rule, naming the row.
    private RuleOutcome Withheld(CompiledRule rule, StateFenceException? refusal, RuleLatch latch, RuleLatch.RuleState state, LatchKey binding) {
        var scheduling = state.Binding(binding: binding).Schedule;

        scheduling.Owner = null;
        latch.Touch(schedule: scheduling);
        NoteWithheld(refusal: refusal, rule: rule);

        return RuleOutcome.Faulted;
    }
    // Ends a visit the arena refused a row to outside any binding: the sweep binds nothing further this tick.
    private void NoteWithheldVisit(CompiledRule rule, StateFenceException? refusal) {
        m_host.BoundEachKey = default;
        m_host.BoundMemberKey = default;
        NoteWithheld(refusal: refusal, rule: rule);
    }
    private void NoteWithheld(CompiledRule rule, StateFenceException? refusal) {
        m_traceEntry = null;
        m_rerun = true;
        m_anyRerun = true;
        ReportRefusal(
            detail: (refusal?.Message ?? $"a row is withheld from the readers of '{rule.Audience?.Name}', whom the rule decides for"),
            effect: "audience",
            refusal: RuleEffectRefusal.WithheldFromAudience,
            ruleName: rule.Name,
            tick: m_host.Tick
        );
    }
}
