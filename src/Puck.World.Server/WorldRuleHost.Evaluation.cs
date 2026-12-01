using RuleNeeds = Puck.State.RuleNeeds;

namespace Puck.World.Server;

public sealed partial class WorldRuleHost {
    // Every (left carrier, right carrier) pair within range, or every left carrier inside the region, fires the
    // interaction once with left/right bound — the chemistry is evaluated over all carriers, never one argmax pair.
    private RuleOutcome EvaluateInteraction(CompiledWorldFactsRule rule, CompiledInteraction interaction, RuleLatch latch, RuleLatch.RuleState bindings, ulong stepTicks, out bool applied) {
        var aggregate = RuleOutcome.Idle;
        var moved = false;
        var lefts = m_carrierScratchLeft;

        applied = false;

        void Pair(int left, int right) {
            aggregate = RuleEvaluator.Aggregate(
                left: aggregate,
                right: FireInteractionPair(applied: out var fired, bindings: bindings, interaction: interaction, latch: latch, left: left, right: right, rule: rule, stepTicks: stepTicks)
            );
            moved |= fired;
        }

        InteractionCarriers(
            trackPositions: interaction.CoOccurrence == WorldInteractionCoOccurrence.Distance,
            into: lefts,
            name: interaction.Left,
            pool: interaction.LeftPool,
            carrier: interaction.LeftCarrier,
            snapshots: ref m_poolCarrierLeft,
            bodies: ref m_poolCarrierLeftBody
        );
        latch.BeginSweep();

        if (interaction.CoOccurrence == WorldInteractionCoOccurrence.Region) {
            foreach (var left in lefts) {
                var leftBody = ((interaction.LeftPool is null) ? left : m_poolCarrierLeftBody[left]);

                if (!Host.Events.IsOccupant(
                    body: leftBody,
                    placementId: interaction.Right
                )) {
                    continue;
                }

                Pair(left: left, right: -1);
            }
        } else {
            var rights = m_carrierScratchRight;

            InteractionCarriers(
                trackPositions: true,
                into: rights,
                name: interaction.Right,
                pool: interaction.RightPool,
                carrier: interaction.RightCarrier,
                snapshots: ref m_poolCarrierRight,
                bodies: ref m_poolCarrierRightBody
            );

            var budget = interaction.Neighbours;

            foreach (var left in lefts) {
                var kept = 0;
                var leftBody = ((interaction.LeftPool is null) ? left : m_poolCarrierLeftBody[left]);

                foreach (var right in rights) {
                    var rightBody = ((interaction.RightPool is null) ? right : m_poolCarrierRightBody[right]);

                    // A carrier an earlier pair's effect despawned mid-sweep reads no offset, never a distance; the
                    // range is the exact sphere test, and the rounded square only ranks what it admits.
                    if (
                        (rightBody == leftBody) ||
                        !TryReadBodyOffset(
                        bodyA: leftBody,
                        bodyB: rightBody,
                        offset: out var offset
                    ) ||
                        !offset.IsWithin(radius: interaction.Range)
                    ) {
                        continue;
                    }

                    var distanceSquared = offset.LengthSquared;

                    if (budget > 0) {
                        // Keep the nearest `budget` rights, ascending by distance then index; the sweep evaluates them
                        // after the scan so the kept set is the same whatever order the carriers were listed in.
                        var slot = kept;

                        while (
                            (slot > 0) &&
                            ((m_neighbourDistance[(slot - 1)] > distanceSquared) || ((m_neighbourDistance[(slot - 1)] == distanceSquared) && (m_neighbourIndex[(slot - 1)] > right)))
                        ) {
                            if (slot < budget) {
                                m_neighbourDistance[slot] = m_neighbourDistance[(slot - 1)];
                                m_neighbourIndex[slot] = m_neighbourIndex[(slot - 1)];
                            }
                            slot--;
                        }
                        if (slot < budget) {
                            m_neighbourDistance[slot] = distanceSquared;
                            m_neighbourIndex[slot] = right;
                            kept = Math.Min(
                                val1: (kept + 1),
                                val2: budget
                            );
                        }

                        continue;
                    }

                    Pair(left: left, right: right);
                }

                for (var index = 0; (index < kept); index++) {
                    var right = m_neighbourIndex[index];

                    Pair(left: left, right: right);
                }
            }
        }

        m_boundLeft = -1;
        m_boundRight = -1;
        latch.EndSweep(journal: Host.Arena.Journal, state: bindings);
        applied = moved;

        return aggregate;
    }

    // Resolves a document row once through the catalog's name -> handle dictionary (StateCatalog.TryResolve) and the
    // handle's own LaneOrdinal as a direct row-array index, instead of WorldDefinitionRows.FindStateRow's linear scan
    // over every declared row. Shared by every tick-path reader that starts from a row name (Carriers/CarrierKeys
    // below, WorldServer.BoardEnforcement.cs) — the handle is handed back too, so a caller that walks the row's own
    // cells afterward reads each one through it rather than resolving the row by name again per cell.
    internal bool TryResolveDocumentRow(string name, out StateHandle handle, out StateRow? row) {
        var catalog = Host.Arena.Catalog;

        if (
            catalog.TryResolve(
            handle: out handle,
            lane: StateLane.Document,
            name: name
        ) &&
            (((uint)catalog.Descriptors[handle.Ordinal].LaneOrdinal) < ((uint)Host.Arena.Rows.Count))
        ) {
            row = Host.Arena.Rows[handle.Ordinal];

            return true;
        }

        row = null;

        return false;
    }

    // The catalog ordinal of a document row (the row a carrier sweep iterates, a board binding reads), or -1.
    internal int DocumentRowOrdinal(string name) => (Host.Arena.Catalog.TryResolve(
        handle: out var handle,
        lane: StateLane.Document,
        name: name
    )
        ? handle.Ordinal
        : -1
    );
    // The integer keys a keyed row holds at this moment, ascending — the iteration set of a decision rule.
    private void CarrierKeys(int rowOrdinal, List<int> into) => CollectIndexKeys(into: into, liveNonzero: false, rowOrdinal: rowOrdinal);
    // The active bodies whose cell in a keyed tag row reads nonzero, ascending, into the caller's scratch list.
    private void Carriers(int rowOrdinal, List<int> into) => CollectIndexKeys(into: into, liveNonzero: true, rowOrdinal: rowOrdinal);
    // The participant indices a keyed row's keys spell, ascending; with liveNonzero, only those naming an active body
    // whose cell reads a nonzero number.
    private void CollectIndexKeys(int rowOrdinal, List<int> into, bool liveNonzero) {
        into.Clear();

        if (rowOrdinal < 0) {
            return;
        }

        var cursor = 0;

        if (liveNonzero) {
            var time = Time;

            while (Host.Arena.TryNextLiveNumber(cursor: ref cursor, key: out var key, rowOrdinal: rowOrdinal, time: in time, value: out var value)) {
                if (TryTaggedBody(key: key, value: value, index: out var index, body: out _)) { into.Add(item: index); }
            }
        } else {
            while (Host.Arena.TryNextCell(cursor: ref cursor, key: out var key, rowOrdinal: rowOrdinal)) {
                if (Host.Arena.Keys.TryCandidateIndex(index: out var index, key: key)) { into.Add(item: index); }
            }
        }

        into.Sort();
    }
    // Whether a keyed row's held cell, walked with its live value, names an active body (its key spells the
    // participant index) and reads a nonzero number: the one reading of a tag row that a forEach over it and a nearest
    // search share.
    private bool TryTaggedBody(CellKey key, long value, out int index, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out WorldBody? body) {
        body = null;
        return Host.Arena.Keys.TryCandidateIndex(index: out index, key: key) && (value != 0L) && ((body = Host.Body(index: index)) is not null);
    }

    // Evaluates every compiled rule's gate and fires its effects in document order, then every compiled
    // interaction's on the same terms. That ordering is the same-tick effect tiebreak: a rule can set up a fact an
    // interaction's gate reads this tick, and two interactions cascade in their own declared order.
    //
    // The arena stays authoritative; one journal-driven delivery follows a tick that moved anything.
    internal void EvaluateWorldRules(ulong tick, ulong stepTicks) {
        BeginCueReads();
        m_decisionWork = default;
        AdvanceHost(
            engineTick: Host.CompletedEngineTicks,
            tick: tick
        );
        SyncIdentityFactLanes();
        FreezeDecisionPerception(rules: m_rules);
        m_ruleGateHeld.CountTick();
        RefreshFacts();
        BeginTickAllowance();
        m_evaluatingWorldRules = true;
        // The allowance meters the tick's own pass alone: an evaluation outside it (a console firing) is never carried.
        m_evaluator.Allowance = m_allowance;

        bool applied;
        try {
            applied = m_evaluator.EvaluateDue(
                latch: m_ruleGateHeld,
                rules: m_ungroupedRules,
                stepTicks: stepTicks
            );

            if (m_groups.Length != 0) {
                applied |= m_evaluator.EvaluateGroups(
                    groups: m_groups,
                    latch: m_ruleGateHeld,
                    rules: m_rules,
                    state: m_groupState,
                    stepTicks: stepTicks
                );
            }

            if (m_interactions.Length != 0) {
                applied |= m_evaluator.EvaluateDue(
                    latch: m_interactionGateHeld,
                    rules: m_interactions,
                    stepTicks: stepTicks
                );
            }
        } finally {
            m_evaluator.Allowance = null;
            m_evaluatingWorldRules = false;
        }
        FlushIdentityFacts();

        // Publishing what the pass committed is delivery's work, measured as such, not the rules'.
        using (Puck.Hosting.HostFrameWork.Measure(part: Puck.Hosting.HostFrameWorkPart.TickDelivery)) {
            applied |= Host.PublishArena();
            if (applied) {
                Host.Document.DeliverPending();
            }
        }
    }

    // Every rule, every group trigger, and every decision the server installs is admitted against this host once,
    // at compile time. Nothing on the tick path asks again.
    /// <summary>Admits every compiled rule against this host, throwing when one names a need the host cannot
    /// answer.</summary>
    /// <param name="rules">The compiled rules.</param>
    /// <param name="subject">The noun a refusal names them by.</param>
    /// <exception cref="InvalidOperationException">A rule cannot run on this host.</exception>
    private void AdmitRules(CompiledRule[] rules, string subject) {
        foreach (var rule in rules) {
            if (!RuleNeeds.Admit(
                needs: rule.Needs,
                reader: this,
                refusal: out var refusal
            )) {
                throw new InvalidOperationException(message: $"{subject} '{rule.Name}' cannot run on this host: {refusal}");
            }
        }
    }
    // A group's own needs are its trigger's: the gate that decides whether the group runs at all reads through this
    // host exactly as a rule's gate does, so it is admitted here beside them.
    /// <summary>Admits every compiled group's trigger against this host.</summary>
    /// <param name="groups">The compiled groups.</param>
    /// <exception cref="InvalidOperationException">A group cannot run on this host.</exception>
    private void AdmitGroups(CompiledRuleGroup[] groups) {
        foreach (var group in groups) {
            if (!RuleNeeds.Admit(
                needs: group.Needs,
                reader: this,
                refusal: out var refusal
            )) {
                throw new InvalidOperationException(message: $"group '{group.Name}' cannot run on this host: {refusal}");
            }
        }
    }
}
