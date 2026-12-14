using System.Numerics;
using Puck.Maths;
using Puck.Physics.Motion;
using Puck.Physics.Navigation;
using Puck.World.Protocol;

namespace Puck.World.Server;

public sealed partial class WorldPopulation {
    /// <summary>Gets the number of active non-seat bodies currently asleep — the <c>world.status</c> read-back's own
    /// population-level echo of <see cref="WorldBody.Asleep"/>.</summary>
    public int SleepingCount {
        get {
            var count = 0;

            for (var index = LocalSeatCount; (index < Capacity); index++) {
                if (m_entries[index] is { Active: true, Body.Asleep: true }) {
                    count++;
                }
            }

            return count;
        }
    }

    private static void ClearDesignations(Entry entry) {
        Array.Fill(
            array: entry.Designations,
            value: WorldTargetDesignation.None
        );
        entry.Note();
        entry.NavigationState.Clear(status: NavigationStatus.NoTarget);
        entry.DesignationRefusal = string.Empty;
    }
    private int CountActiveCensus() {
        var count = 0;

        for (var index = LocalSeatCount; (index < Capacity); index++) {
            if (
                m_entries[index].Active &&
                (m_entries[index].Admission.PlacementId is null) &&
                !m_entries[index].Admission.RemoteHuman &&
                !m_entries[index].Admission.AuthorityTransferred
            ) {
                count++;
            }
        }

        return count;
    }
    private static WorldPlacement? FindInhabited(WorldDefinition definition, string placementId) {
        foreach (var placement in definition.Placements) {
            if (
                (placement.Inhabit is not null) &&
                string.Equals(
                a: placement.Id,
                b: placementId,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                return placement;
            }
        }

        return null;
    }
    private WorldTargetDesignation[] NewDesignations() {
        var values = new WorldTargetDesignation[m_targets.Count];

        Array.Fill(
            array: values,
            value: WorldTargetDesignation.None
        );
        return values;
    }

    /// <summary>The count of active entries this tick — a read-only aggregate over <see cref="IsActive"/>, computed
    /// on demand (never cached) since a world rule's <c>"$population"</c> reserved channel reads it at most once per
    /// tick. Each <c>WorldServer</c> — the boot instance's and every spawned <c>Puck.World.WorldInstance</c>'s alike —
    /// owns its own <see cref="WorldPopulation"/>, so this is already per-instance scoped under multi-world: reading it
    /// off one instance's population never observes another's occupancy. <c>WorldInstanceHost</c>'s reap-on-empty rule
    /// reads exactly this.</summary>
    /// <returns>The active-entry count.</returns>
    public int ActiveCount() {
        var count = 0;

        for (var index = 0; (index < m_entries.Length); index++) {
            if (m_entries[index].Active) {
                count++;
            }
        }

        return count;
    }
    /// <summary>Returns whether every active rigid body rests on its own support. A carried rigid body is never
    /// quiescent: its carrier still controls its pose. Vacuously true when no rigid body is active.</summary>
    public bool RigidBodiesQuiescent() => RigidBodiesQuiescent(bodies: null);
    /// <summary>Reads the resting census of only the selected body ordinals, or all slots when null.</summary>
    public bool RigidBodiesQuiescent(IReadOnlyList<int>? bodies) {
        for (var slot = 0; (slot < (bodies?.Count ?? m_entries.Length)); slot++) {
            var index = ((bodies is null) ? slot : bodies[slot]);

            if (!RigidBodyQuiescent(index: index)) {
                return false;
            }
        }

        return true;
    }
    /// <summary>Returns whether every active rigid inhabitant in an authored placement roster rests on its own
    /// support. Resolves each compiled placement ordinal directly, without scanning the population per stone.</summary>
    /// <param name="placementOrdinals">The placement roster, compiled from a keyed row's authored keys.</param>
    public bool RigidPlacementsQuiescent(IReadOnlyList<int> placementOrdinals) {
        ArgumentNullException.ThrowIfNull(argument: placementOrdinals);

        for (var position = 0; (position < placementOrdinals.Count); position++) {
            var index = BodyForPlacementOrdinal(ordinal: placementOrdinals[position]);

            if ((index >= 0) && !RigidBodyQuiescent(index: index)) {
                return false;
            }
        }

        return true;
    }

    private bool RigidBodyQuiescent(int index) =>
        ((m_entries[index] is not { Active: true, Body: { IsRigid: true } body }) ||
        (body.Resting && (body.CarriedBy is null)));

    /// <summary>Counts the active entities per kit row for console diagnostics (one slot per definition row).</summary>
    public int[] ActiveKitCounts() {
        var counts = new int[m_kits.Length];

        for (var index = 0; (index < Capacity); index++) {
            if (m_entries[index].Active) {
                counts[KitIndex(index: index)]++;
            }
        }

        return counts;
    }
    /// <summary>Counts the active entities per look row for the <c>world.looks</c> census (one slot per look row,
    /// mirroring <see cref="ActiveKitCounts"/>).</summary>
    public int[] ActiveLookCounts() {
        var counts = new int[m_lookRows.Count];

        for (var index = 0; (index < Capacity); index++) {
            if (m_entries[index].Active) {
                counts[LookIndex(index: index)]++;
            }
        }

        return counts;
    }
    /// <summary>The entry's body color (the avatar's material albedo). A seat's is its assigned profile color; the
    /// client folds the pending-gray desaturation in on its side.</summary>
    /// <param name="index">The population index (0-based).</param>
    public Vector3 BodyColor(int index) => m_entries[index].BodyColor;
    /// <summary>The dynamic-body contact mode authored by the kit currently governing an entity.</summary>
    public WorldBodyContactMode BodyContact(int index) =>
        ((((uint)index) < Capacity)
            ? m_kits[ResolveKitIndex(index: index)].BodyContact
            : WorldBodyContactMode.Overlap
        );
    /// <summary>The push compliance (<see cref="WorldKit.PushCompliance"/>) authored by the kit currently governing an
    /// entity: how readily it gives way to another solid locomotion body. Zero for an index outside the
    /// population.</summary>
    public FixedQ4816 PushCompliance(int index) =>
        ((((uint)index) < Capacity)
            ? m_kits[ResolveKitIndex(index: index)].PushCompliance
            : FixedQ4816.Zero
        );
    /// <summary>Reads a live seat's own <see cref="Entry.Designations"/> register — a defensive copy, safe to hold
    /// past the register's own future mutation. The one moment an abort-preparing caller can read it, mirroring
    /// <see cref="WorldBody.CaptureTransferState"/>'s own "read live, right now, never cached" contract: call this
    /// before <see cref="TryDetachSeatForTransfer"/>, which clears the live register unconditionally regardless of
    /// whether the transfer that follows ever aborts (see that method's own remarks) — pass the result to
    /// <see cref="RestoreDetachedSeat"/> on an abort so the seat's designations survive the round trip.</summary>
    /// <param name="slot">The seat index (0-based).</param>
    /// <returns>A defensive copy of the slot's current designation register, or an empty array for an out-of-range
    /// slot.</returns>
    public WorldTargetDesignation[] CaptureDesignations(int slot) => ((((uint)slot) < m_entries.Length)
        ? [.. m_entries[slot].Designations]
        : []
    );
    /// <summary>The entity-owned procedural appearance rig. Unlike a look row, this follows the occupant when
    /// authority transfer assigns it a different population slot.</summary>
    /// <summary>The occupant's accumulated arrival turn (<see cref="WorldFrameIsometry.AccumulateTurn"/>), which follows
    /// it through every authority transfer.</summary>
    public FixedQ4816 TravelTurn(int index) => m_entries[index].Admission.TravelTurn;
    /// <summary>Clears designation outputs after the world authority has applied them.</summary>
    public void ClearDesignationOutputs() => m_outputs.Designations.Clear();
    /// <summary>Clears staged generator invocations after the world authority has enqueued them.</summary>
    public void ClearGeneratorInvocationOutputs() => m_outputs.Generators.Clear();
    /// <summary>Collects every currently-inhabited body slot bound to <paramref name="placementId"/> into
    /// <paramref name="into"/> (cleared first) — the despawn-ownership guard's read: which live bodies a
    /// <c>removePlacement</c> rule effect targeting this placement would strip their Inhabit binding from. Rule
    /// cadence only (at most once per firing rule per tick), never the per-tick pose path.</summary>
    /// <param name="placementId">The placement id to match.</param>
    /// <param name="into">The reusable destination list.</param>
    public void CollectInhabitants(string placementId, List<int> into) {
        into.Clear();

        for (var index = LocalSeatCount; (index < Capacity); index++) {
            if (string.Equals(
                a: m_entries[index].Admission.PlacementId,
                b: placementId,
                comparisonType: StringComparison.Ordinal
            )) {
                into.Add(item: index);
            }
        }
    }
    /// <summary>Describes every target register and the most recent designation refusal for one body.</summary>
    public string DescribeTargets(int bodyIndex) {
        var entry = m_entries[bodyIndex];
        var rows = new string[m_targets.Count];

        for (var index = 0; (index < rows.Length); index++) {
            var register = m_targetRows[index];
            var target = entry.Designations[index];
            var status = (target.HasBody
                ? $"body:{target.Index}{(IsActive(index: target.Index)
                    ? string.Empty
                    : "(inactive)")}"
                : (target.IsPoint
                    ? string.Create(
                        provider: System.Globalization.CultureInfo.InvariantCulture,
                        handler: $"at:{VectorText.Compact(decimals: 3, value: target.Point)}"
                    )
                    : "none"
            ));
            var effectiveRange = EffectiveTargetValue(
                body: entry.Body,
                stateName: register.RangeState,
                authoredMaximum: register.MaximumRange
            );
            var effectiveAngle = EffectiveTargetValue(
                body: entry.Body,
                stateName: register.HalfAngleState,
                authoredMaximum: register.MaximumHalfAngleDegrees
            );

            rows[index] = string.Create(
                provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $"{register.Name}={status} envelope:range={effectiveRange:0.###}/{register.MaximumRange:0.###},halfAngle={effectiveAngle:0.###}/{register.MaximumHalfAngleDegrees:0.###},rangeState={(register.RangeState ?? "none")},halfAngleState={(register.HalfAngleState ?? "none")},los={register.RequiresLineOfSight.ToString().ToLowerInvariant()}"
            );
        }

        var refusal = ((entry.DesignationRefusal.Length == 0)
            ? "none"
            : entry.DesignationRefusal
        );

        var navigation = entry.NavigationState;
        var navigationStatus = navigation.Status.ToString().ToLowerInvariant();
        var navigationName = ((((uint)navigation.DomainIndex) < ((uint)m_navigation.Count))
            ? m_navigation[navigation.DomainIndex].Name
            : "none"
        );

        return $"[body.targets: body:{bodyIndex} {((rows.Length == 0)
            ? "registers=none"
            : string.Join(
                separator: "; ",
                values: rows
            ))} navigation={navigationStatus},domain={navigationName},waypoint={navigation.Waypoint}/{navigation.PathLength},expanded={navigation.ExpandedLast} lastRefusal={refusal}]";
    }
    /// <summary>Describes the authored navigation domains and their compiled occupancy/cost envelopes.</summary>
    public string DescribeNavigation() {
        if (m_navigation.Count == 0) {
            return "[world.navigation: none]";
        }
        var rows = new string[m_navigation.Count];

        for (var index = 0; (index < rows.Length); index++) {
            var domain = m_navigation[index];
            var tuning = domain.Tuning;
            var frame = string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $" origin={VectorText.Compact(decimals: 3, parenthesised: true, value: tuning.Origin)} yaw={double.RadiansToDegrees(radians: ((double)tuning.YawRadians)):0.###}"
            );
            var shared = (tuning.Shared ? ",shared=fields" : ",shared=none");
            var network = ((tuning.Network is { } named) ? $" network={named}" : string.Empty);

            var work = domain.BakeWork;

            rows[index] = $"{domain.Name}:{tuning.Kind.ToString().ToLowerInvariant()} {tuning.Width}x{tuning.Depth}x{tuning.Layers} clear={domain.WalkableCellCount}/{domain.CellCount} edges={work.Edges} bake=grounds:{work.Grounds},occupancies:{work.Occupancies},edgeProofs:{work.EdgeProofs},allocated:{work.AllocatedBytes} connectivity={tuning.Connectivity.ToString().ToLowerInvariant()} search<={tuning.MaxExpandedNodes} path<={tuning.MaxPathNodes} medium={(tuning.Medium ?? "none")}{shared}{network}{frame}";
        }
        var total = m_navigation.BakeWork;

        return $"[world.navigation: retained={m_navigation.RetainedDomainCount},rebuilt={m_navigation.RebuiltDomainCount},rebaked={m_navigation.RebakedDomainCount} cells={m_navigation.CellCount} edges={total.Edges} bake=grounds:{total.Grounds},occupancies:{total.Occupancies},edgeProofs:{total.EdgeProofs},allocated:{total.AllocatedBytes} workspaceBytes={m_navigation.WorkspaceBytes} routeWorkspaceBytes={m_navigation.RouteWorkspaceBytes} junctions={m_navigation.JunctionCount} goalFields={m_navigation.ResidentGoalFields},bytes:{m_navigation.GoalFieldBytes},evictions:{m_navigation.GoalFieldEvictions},lastTick=builds:{m_navigation.GoalFieldBuildsLast},requests:{m_navigation.GoalFieldRequestsLast},waits:{m_navigation.GoalFieldWaitsLast},cells:{m_navigation.GoalFieldCellsLast},steps:{m_navigation.GoalFieldStepsLast}; {string.Join(
            separator: "; ",
            values: rows
        )}]";
    }

    /// <summary>Gets the number of navigation domains retained by the most recent population compile.</summary>
    public int NavigationRetainedDomainCount => m_navigation.RetainedDomainCount;
    /// <summary>Gets the number of navigation domains rebuilt by the most recent population compile.</summary>
    public int NavigationRebuiltDomainCount => m_navigation.RebuiltDomainCount;
    /// <summary>Gets the number of navigation domains whose occupancy and edges have been baked. A domain bakes when a
    /// route, a read-back or a following body first needs it, or ahead of that on the thread pool
    /// (<see cref="BeginNavigationBakes"/>); reading this never bakes or waits.</summary>
    public int NavigationBakedDomainCount => m_navigation.BakedDomainCount;
    /// <summary>Gets whether every navigation domain's bake has finished, so no navigation read waits for one. Reading
    /// it never bakes or waits.</summary>
    public bool NavigationBaked => m_navigation.IsBaked;
    /// <summary>Starts every unbaked navigation domain's bake on the thread pool, off the authority's tick.</summary>
    public void BeginNavigationBakes() => m_navigation.BeginBakes();
    /// <summary>Gets the number of compiled navigation domains.</summary>
    public int NavigationDomainCount => m_navigation.Count;
    /// <summary>Gets the compiled navigation cell total.</summary>
    public long NavigationCellCount => m_navigation.CellCount;
    /// <summary>Gets the fixed domain-search workspace allocated at compile time.</summary>
    public long NavigationWorkspaceBytes => m_navigation.WorkspaceBytes;
    /// <summary>Gets the sum of declared search caps across domains: an independent domain's per-search expansion
    /// budget, and a shared domain's cell count, which one goal field's derivation settles at most.</summary>
    public long NavigationDeclaredSearchWork => Enumerable.Range(
        0,
        m_navigation.Count
    ).Sum(selector: index => (m_navigation[index].Tuning.Shared ? m_navigation[index].CellCount : ((long)m_navigation[index].Tuning.MaxExpandedNodes)));

    /// <summary>Gets this tick's goal-field work (fields derived, the cells they settled, the steps followers read) and
    /// the fields resident.</summary>
    public (int Builds, long Cells, long Steps, int Resident) NavigationGoalFieldWork =>
        (m_navigation.GoalFieldBuildsLast, m_navigation.GoalFieldCellsLast, m_navigation.GoalFieldStepsLast, m_navigation.ResidentGoalFields);
    /// <summary>Gets active navigated producers, this tick's expansion total (independent searches and goal-field
    /// derivations), and the most work they could consume together if every follower replanned, or every shared
    /// follower's goal were new, on the same tick.</summary>
    public (int Followers, long LastExpanded, long WorstExpanded) NavigationWork() {
        var followers = 0;
        var expanded = m_navigation.GoalFieldCellsLast;
        var worst = 0L;

        for (var index = 0; (index < Capacity); index++) {
            var entry = m_entries[index];

            if (
                !entry.Active ||
                (entry.Body?.Source.ProducerName is not { } name)
            ) {
                continue;
            }
            var kitIndex = ResolveKitIndex(index: index);

            if (
                m_kits[kitIndex].Producers.TryGetValue(
                key: name,
                value: out var producer
            ) &&
                (producer.Target?.Source is BodyTargetSource.Navigated)
            ) {
                followers++;
                expanded += entry.NavigationState.ExpandedLast;
                var domainIndex = producer.Target.Value.NavigationDomainIndex;

                if (((uint)domainIndex) < ((uint)m_navigation.Count)) {
                    worst += (m_navigation[domainIndex].Tuning.Shared ? m_navigation.CellCount : m_navigation[domainIndex].Tuning.MaxExpandedNodes);
                }
            }
        }
        return (followers, expanded, worst);
    }
    /// <summary>Reads one rule-facing navigation facet for a body.</summary>
    public long NavigationFact(int index, string facet) {
        if (
            (((uint)index) >= ((uint)Capacity)) ||
            !m_entries[index].Active
        ) {
            return 0L;
        }
        var state = m_entries[index].NavigationState;
        // A goal-field follower holds no route: it has a way while its field gives it a step, and one waypoint left.
        var follower = ((state.DomainIndex >= 0) && m_navigation[state.DomainIndex].Tuning.Shared);

        return facet switch {
            "hasPath" => ((follower ? (state.Status is NavigationStatus.Active or NavigationStatus.Arrived) : (state.PathLength != 0))
            ? 1L
            : 0L),
            "active" => ((state.Status == NavigationStatus.Active)
            ? 1L
            : 0L),
            "arrived" => ((state.Status == NavigationStatus.Arrived)
            ? 1L
            : 0L),
            "unreachable" => ((state.Status is NavigationStatus.Unreachable or NavigationStatus.SearchLimit or NavigationStatus.PathLimit or NavigationStatus.OutsideDomain)
            ? 1L
            : 0L),
            "remaining" => (follower
                ? ((state.Status == NavigationStatus.Active) ? 1L : 0L)
                : Math.Max(val1: 0, val2: (state.PathLength - state.Waypoint))),
            _ => 0L,
        };
    }

    /// <summary>Appends route state that can affect rule reads and subsequent producer motion. Goal fields are not
    /// state: a field is a function of its goal and the baked domains, whichever fields are resident.</summary>
    // One slot's share of the navigation hash (AppendNavigationStateHash).
    private void AppendNavigationSlot(ref ProbeHash hash, int index) {
        {
            var entry = m_entries[index];

            hash.Add(value: ((byte)(entry.Active
                ? 1
                : 0)));
            if (!entry.Active) {
                return;
            }
            var state = entry.NavigationState;

            hash.Add(value: entry.Producer.ActiveProducerNavigationDomainIndex);
            hash.Add(value: ((byte)state.Status));
            hash.Add(value: state.DomainIndex);
            hash.Add(value: state.GoalCell);
            hash.Add(value: state.Waypoint);
            hash.Add(value: state.PathLength);
            for (var pathIndex = 0; (pathIndex < state.PathLength); pathIndex++) {
                hash.Add(value: state.Path[pathIndex]);
            }
        }
    }

    /// <summary>Re-resolves a proposed body subject against one designation envelope.</summary>
    public bool DesignationWithinEnvelope(int sourceIndex, int targetIndex, WorldTargetRegister register, float rangeValue, float halfAngleDegrees, out string reason) {
        var target = m_entries[targetIndex].Body!;

        return DesignationWithinEnvelope(
            candidate: target.FixedPosition,
            candidateLabel: $"body:{targetIndex}",
            candidateOrientation: target.FixedOrientation,
            halfAngleDegrees: halfAngleDegrees,
            rangeValue: rangeValue,
            reason: out reason,
            register: register,
            sourceIndex: sourceIndex
        );
    }
    /// <summary>Re-resolves a proposed world-space point against one designation envelope.</summary>
    public bool DesignationWithinEnvelope(int sourceIndex, in FixedVector3 point, WorldTargetRegister register, float rangeValue, float halfAngleDegrees, out string reason) =>
        DesignationWithinEnvelope(
            candidate: point,
            candidateLabel: string.Create(
                provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $"at:{VectorText.Compact(decimals: 3, value: point)}"
            ),
            candidateOrientation: FixedQuaternion.Identity,
            halfAngleDegrees: halfAngleDegrees,
            rangeValue: rangeValue,
            reason: out reason,
            register: register,
            sourceIndex: sourceIndex
        );

    private bool DesignationWithinEnvelope(int sourceIndex, in FixedVector3 candidate, string candidateLabel, in FixedQuaternion candidateOrientation, WorldTargetRegister register, float rangeValue, float halfAngleDegrees, out string reason) {
        var source = m_entries[sourceIndex].Body!;
        var origin = source.FixedPosition;
        var forward = source.FixedOrientation.Rotate(vector: LocalForward);
        var range = FixedQ4816.FromDouble(value: rangeValue);
        var minimumDot = FixedQ4816.Cos(angle: FixedQ4816.FromDegrees(degrees: halfAngleDegrees));

        if (!BodyTargetConeSense.Contains(
            candidate: in candidate,
            distanceSquared: out var distanceSquared,
            forward: in forward,
            minimumDot: minimumDot,
            origin: in origin,
            range: range
        )) {
            // The distance formats through double: FixedQ4816's own TryFormat admits only exact-expansion formats
            // and refuses '0.###'.
            var distance = ((double)FixedQ4816.Sqrt(value: distanceSquared));

            reason = string.Create(
                provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $"{candidateLabel} is outside range/cone (distance={distance:0.###}, range={rangeValue:0.###}, halfAngle={halfAngleDegrees:0.###})"
            );
            return false;
        }
        if (
            register.RequiresLineOfSight &&
            !HasLineOfSight(
            from: origin,
            fromOrientation: source.FixedOrientation,
            to: candidate,
            toOrientation: candidateOrientation
        )
        ) {
            reason = $"solid geometry blocks line of sight to {candidateLabel}";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>Reads a visited-world effective slot and composes it with a register maximum by taking the tighter value.</summary>
    public static float EffectiveTargetValue(WorldBody? body, string? stateName, float authoredMaximum) {
        if (
            (body is null) ||
            string.IsNullOrWhiteSpace(value: stateName) ||
            !body.TryReadDurableCounter(
            name: stateName,
            value: out var requested
        )
        ) {
            return authoredMaximum;
        }
        return Math.Clamp(
            max: authoredMaximum,
            min: 0f,
            value: ((float)((double)requested))
        );
    }
    /// <summary>Resolves an active occupant's original mobility incarnation without minting or changing state.</summary>
    /// <param name="index">The current population slot.</param>
    /// <param name="authority">The local authority identity used for a not-yet-minted local incarnation.</param>
    /// <returns>The stable original address, or null when the slot is inactive or outside capacity.</returns>
    /// <exception cref="ArgumentException">The authority is empty or whitespace.</exception>
    public WorldEntityAddress? ResolveIncarnation(int index, string authority) {
        ArgumentException.ThrowIfNullOrWhiteSpace(authority);
        if (((uint)index) >= ((uint)Capacity)) { return null; }
        var entry = m_entries[index];

        if (
            !entry.Active ||
            (entry.Body is null)
        ) { return null; }
        return (((entry.Mobility is { } mobility) && (entry.MobilityGeneration == entry.Admission.Generation))
            ? mobility.Incarnation
            : new WorldEntityAddress(
                Authority: authority,
                Generation: entry.Admission.Generation,
                Index: index,
                Titled: entry.Titled
            )
        );
    }
    /// <summary>Reads the stable mobility identity one active occupant offers a destination, stamped with the slot it
    /// holds here, without minting or changing state: the stored identity while it belongs to the occupant's
    /// generation, else the local incarnation <see cref="EnsureMobility"/> would mint, which is a function of the
    /// authority, the index and the generation alone. A reservation reads the credential here; only a departure's
    /// detach mints it, so the credential a reservation names is the one the detach stores.</summary>
    /// <param name="index">The current population slot.</param>
    /// <param name="authority">The local authority identity a not-yet-minted local incarnation is addressed under.</param>
    /// <returns>The credential, stamped with the slot it holds here.</returns>
    /// <exception cref="ArgumentException"><paramref name="authority"/> is empty or whitespace.</exception>
    /// <exception cref="InvalidOperationException">The slot holds no active body.</exception>
    public WorldMobilityIdentity ReadMobility(int index, string authority) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: authority);

        return Mobility(
            authority: authority,
            entry: m_entries[index],
            index: index
        );
    }
    /// <summary>Reads or mints the stable mobility identity for one active occupant and returns it stamped with the
    /// slot it holds here, which is what this authority offers a destination. A new local incarnation is derived
    /// from the complete authority/index/generation address; a transferred incarnation retains its origin. The
    /// stored identity keeps the stamp it arrived with, so the occupant still names where it came from while an
    /// onward offer is pending. The minted credential is authoritative state, so only a recorded step mints it: a
    /// departure's detach, which a replay's re-drive also runs.</summary>
    /// <param name="index">The current population slot.</param>
    /// <param name="authority">The local authority identity a new local incarnation is addressed under.</param>
    /// <returns>The credential, stamped with the slot it holds here; equal to what <see cref="ReadMobility"/> read
    /// before the mint.</returns>
    /// <exception cref="ArgumentException"><paramref name="authority"/> is empty or whitespace.</exception>
    /// <exception cref="InvalidOperationException">The slot holds no active body.</exception>
    public WorldMobilityIdentity EnsureMobility(int index, string authority) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: authority);
        var entry = m_entries[index];
        var mobility = Mobility(
            authority: authority,
            entry: entry,
            index: index
        );

        if (
            (entry.Mobility is null) ||
            (entry.MobilityGeneration != entry.Admission.Generation)
        ) {
            entry.Mobility = mobility;
            entry.MobilityGeneration = entry.Admission.Generation;
        }

        return mobility;
    }

    // The credential an active occupant holds or would be minted, stamped with the slot it holds here.
    private static WorldMobilityIdentity Mobility(Entry entry, int index, string authority) {
        if (
            !entry.Active ||
            (entry.Body is null)
        ) {
            throw new InvalidOperationException(message: $"body:{index} is not active");
        }

        var here = new WorldEntityAddress(
            Authority: authority,
            Index: index,
            Generation: entry.Admission.Generation
        );

        return (((entry.Mobility is { } held) && (entry.MobilityGeneration == entry.Admission.Generation))
            ? (held with { DepartedFrom = here })
            : new WorldMobilityIdentity(
                DepartedFrom: here,
                Epoch: 0UL,
                Incarnation: (here with { Titled = entry.Titled })
            ));
    }

    /// <summary>Reads an active occupant's committed mobility identity without minting or changing state.</summary>
    /// <param name="index">The current population slot.</param>
    /// <returns>The identity, or <see langword="null"/> when the slot is inactive, outside capacity, or its occupant
    /// has never been given one.</returns>
    public WorldMobilityIdentity? CurrentMobility(int index) {
        if (((uint)index) >= ((uint)Capacity)) { return null; }
        var entry = m_entries[index];

        return ((entry.Active && (entry.Body is not null) && (entry.MobilityGeneration == entry.Admission.Generation))
            ? entry.Mobility
            : null
        );
    }
    /// <summary>Reads the slot an arrived occupant held under the authority it last left, without minting or
    /// changing state.</summary>
    /// <param name="index">The current population slot.</param>
    /// <param name="departedFrom">The address on success.</param>
    /// <returns><see langword="true"/> when the slot holds an occupant that arrived by a committed handoff.</returns>
    public bool TryDepartedFrom(int index, out WorldEntityAddress departedFrom) {
        departedFrom = default;

        if (((uint)index) >= ((uint)Capacity)) { return false; }

        var entry = m_entries[index];

        if (
            !entry.Active ||
            (entry.Body is null) ||
            (entry.Mobility is not { } mobility) ||
            (entry.MobilityGeneration != entry.Admission.Generation) ||
            (mobility.Epoch == 0UL)
        ) {
            return false;
        }

        departedFrom = mobility.DepartedFrom;

        return true;
    }
    /// <summary>Returns the <see cref="WorldBody"/> an entry owns while active, or <see langword="null"/> for an inactive
    /// entry. The <c>player.*</c> command wire resolves an index <c>1..128</c> to the entry's own body and produces
    /// intents on it (a warp/run/face/stop command), never a pose stream.</summary>
    /// <param name="index">The population index (0-based, <c>0..</c><see cref="Capacity"/>).</param>
    public WorldBody? EntryBody(int index) => m_entries[index].Body;
    /// <summary>The entry's activation generation. Combined with authority and slot, this prevents stale entity
    /// addresses from aliasing a later occupant.</summary>
    public int Generation(int index) => m_entries[index].Admission.Generation;
    /// <summary>The placement id an inhabited peer slot holds — the frame source / anchor back-reference.</summary>
    /// <param name="index">The population index (0-based).</param>
    /// <returns>The held placement id, or <see langword="null"/> for a plain census peer or an empty slot.</returns>
    public string? InhabitantPlacementId(int index) => m_entries[index].Admission.PlacementId;
    /// <summary>Returns a value indicating whether the entry at <paramref name="index"/> is active (drawn this frame).</summary>
    /// <param name="index">The population index (0-based, <c>0..</c><see cref="Capacity"/>).</param>
    /// <returns><see langword="true"/> when the entry is active.</returns>
    public bool IsActive(int index) => m_entries[index].Active;
    /// <summary>The deterministic kit row index a population slot runs: the row its own selector cell picks
    /// (<see cref="WorldRowAssignment.Select"/>), else <c>defaultSeatKit</c> for a local seat or remote human, else the
    /// row the kit assignment's sequence gives it.</summary>
    /// <param name="index">The population index (0-based).</param>
    /// <returns>The slot's resolved kit row index.</returns>
    public byte KitIndex(int index) => ResolveKitIndex(index: index);
    /// <summary>The declared motion tuning of the kit assigned to a stable population slot — the runtime
    /// <c>body.motion</c> door's read of the same fact <see cref="WorldDefinitionValidator.TryValidateProgramCoherence"/>
    /// checks at boot, so a document-legal kit cannot runtime-switch into a program its tuning cannot back.</summary>
    /// <param name="index">The population index (0-based).</param>
    /// <returns>The slot's assigned kit's motion tuning.</returns>
    public WorldMotion KitMotion(int index) => m_kitRows[ResolveKitIndex(index: index)].Motion;
    /// <summary>The most recent timed <c>body.press</c> outcome for a body, or a zeroed/<see cref="PressHoldCapKind.None"/>
    /// outcome when none has been made (or the last attempt was refused — see <see cref="PressRefusal"/>).</summary>
    /// <param name="bodyIndex">The 0-based entity index.</param>
    public PressOutcome LastPressOutcome(int bodyIndex) => ((((uint)bodyIndex) < ((uint)m_entries.Length))
        ? m_entries[bodyIndex].PressOutcome
        : default
    );
    /// <summary>The most recent <c>body.stop</c> outcome for a body, or a zeroed outcome when none has been made
    /// (or the last attempt was refused — see <see cref="StopRefusal"/>).</summary>
    /// <param name="bodyIndex">The 0-based entity index.</param>
    public StopOutcome LastStopOutcome(int bodyIndex) => ((((uint)bodyIndex) < ((uint)m_entries.Length))
        ? m_entries[bodyIndex].StopOutcome
        : default
    );
    /// <summary>The resolved look row index for a stable population slot — carried out on the snapshot for the client's
    /// renderer (presentation-only): the row its own selector cell picks (<see cref="WorldRowAssignment.Select"/>), else
    /// the row its inhabit facet or the look assignment's sequence gives it.</summary>
    /// <param name="index">The 0-based population index.</param>
    /// <returns>The slot's look row index.</returns>
    public ushort LookIndex(int index) => ((m_entries[index].SelectedLook >= 0)
        ? (ushort)m_entries[index].SelectedLook
        : m_entries[index].LookIndex
    );
    /// <summary>Reads the attachment cases a body's look composes it with, carried out on the snapshot beside
    /// <see cref="LookIndex"/>: one case index per choice of the look, -1 for none, as its registers picked them when its
    /// selections last resynced (<see cref="SyncBodyCells"/>).</summary>
    /// <param name="index">The 0-based population index.</param>
    /// <returns>The cases, an array the population replaces whenever a case moves and never writes in place; empty for a
    /// look with no choices or an inactive slot.</returns>
    public ReadOnlyMemory<short> Wears(int index) => m_entries[index].Wears;
    /// <summary>Reads the name of the look row a body wears: the row <see cref="LookIndex"/> resolves.</summary>
    /// <param name="index">The 0-based population index.</param>
    /// <returns>The look's name.</returns>
    public string LookName(int index) => m_lookRows[LookIndex(index: index)].Name.Value;
    /// <summary>The most recent <c>body.motion</c> switch refusal for a body, or <see cref="string.Empty"/> when its
    /// last attempt succeeded (or none has been made).</summary>
    /// <param name="bodyIndex">The 0-based entity index.</param>
    public string MotionRefusal(int bodyIndex) => ((((uint)bodyIndex) < ((uint)m_entries.Length))
        ? m_entries[bodyIndex].MotionRefusal
        : string.Empty
    );
    /// <summary>Records the latest designation refusal for a live source body's read-back.</summary>
    public void NoteDesignationRefusal(int bodyIndex, string reason) {
        if (((uint)bodyIndex) < ((uint)m_entries.Length)) {
            m_entries[bodyIndex].DesignationRefusal = reason;
        }
    }
    /// <summary>Records the outcome of the latest <c>body.motion</c> switch attempt for a body — an empty
    /// <paramref name="reason"/> on success, the named refusal otherwise. <c>body.motion</c>'s handler reads this
    /// back through <see cref="MotionRefusal(int)"/> immediately after its synchronous submit (<c>WorldServer.Submit</c>
    /// drains inline) so its immediate echo reports the true outcome instead of assuming success.</summary>
    /// <param name="bodyIndex">The 0-based entity index.</param>
    /// <param name="reason">The refusal reason, or <see cref="string.Empty"/> on success.</param>
    public void NoteMotionRefusal(int bodyIndex, string reason) {
        if (((uint)bodyIndex) < ((uint)m_entries.Length)) {
            m_entries[bodyIndex].MotionRefusal = reason;
        }
    }
    /// <summary>Records the outcome of a successful timed <c>body.press</c> — the effective hold (post
    /// grant-ceiling and engine-backstop clamping) and which cap, if any, decided it — the same synchronous-submit
    /// read-back shape as <see cref="NoteMotionRefusal"/>, so the handler can name a silent truncation instead of
    /// echoing the requested duration as if it were honored. Always clears any refusal note the body's press slot
    /// carried.</summary>
    /// <param name="bodyIndex">The 0-based entity index.</param>
    /// <param name="outcome">The outcome <see cref="WorldBody.PressChannel(int, FixedQ4816, float, FixedQ4816)"/> returned.</param>
    public void NotePressOutcome(int bodyIndex, PressOutcome outcome) {
        if (((uint)bodyIndex) < ((uint)m_entries.Length)) {
            m_entries[bodyIndex].PressRefusal = string.Empty;
            m_entries[bodyIndex].PressOutcome = outcome;
        }
    }
    /// <summary>Records a refused <c>body.press</c> attempt (timed or untimed alike — they share one refusal
    /// slot) for a body — <see cref="WorldServer.ApplyCommand"/> calls this from every early return a
    /// <see cref="WorldCommand.PressChannel"/> can take, so the slot is written on every single outcome the command
    /// can have. Also resets the timed-path's outcome to a neutral default, so a handler that reads it without
    /// checking the refusal first still sees nothing rather than a fabricated affirmative.</summary>
    /// <param name="bodyIndex">The 0-based entity index.</param>
    /// <param name="reason">The refusal reason.</param>
    public void NotePressRefusal(int bodyIndex, string reason) {
        if (((uint)bodyIndex) < ((uint)m_entries.Length)) {
            m_entries[bodyIndex].PressRefusal = reason;
            m_entries[bodyIndex].PressOutcome = default;
        }
    }
    /// <summary>Records a successful untimed <c>body.press</c> (the host-step tap, which carries no numeric
    /// outcome of its own) — clears any refusal note the body's press slot carried, the same way
    /// <see cref="NotePressOutcome"/> does for the timed path, so the one shared refusal slot both press paths read
    /// back through is always fresh regardless of which one last ran.</summary>
    /// <param name="bodyIndex">The 0-based entity index.</param>
    public void NotePressSuccess(int bodyIndex) {
        if (((uint)bodyIndex) < ((uint)m_entries.Length)) {
            m_entries[bodyIndex].PressRefusal = string.Empty;
        }
    }
    /// <summary>Records the outcome of a successful <c>body.stop</c> for a body — the same synchronous-submit
    /// read-back shape as <see cref="NoteMotionRefusal"/>, so <c>body.stop</c>'s handler can quote the true
    /// released/cleared counts instead of a fixed template string. Always clears any refusal note the body's stop
    /// slot carried, so a denial from an earlier attempt can never bleed into a fresh success's echo.</summary>
    /// <param name="bodyIndex">The 0-based entity index.</param>
    /// <param name="outcome">The counts <see cref="WorldBody.Stop"/> computed.</param>
    public void NoteStopOutcome(int bodyIndex, StopOutcome outcome) {
        if (((uint)bodyIndex) < ((uint)m_entries.Length)) {
            m_entries[bodyIndex].StopRefusal = string.Empty;
            m_entries[bodyIndex].StopOutcome = outcome;
        }
    }
    /// <summary>Records a refused <c>body.stop</c> attempt for a body — <see cref="WorldServer.ApplyCommand"/>
    /// calls this from every early return a <see cref="WorldCommand.Stop"/> can take (the grant-table denial, the
    /// missing/inactive body) before it ever reaches <see cref="NoteStopOutcome"/>, so the slot is written on every
    /// single outcome a Stop command can have — never left holding a stale success from some earlier, unrelated
    /// attempt. Also resets the outcome counts to zero, so a handler that reads them without checking the refusal
    /// first still sees nothing rather than a fabricated affirmative.</summary>
    /// <param name="bodyIndex">The 0-based entity index.</param>
    /// <param name="reason">The refusal reason.</param>
    public void NoteStopRefusal(int bodyIndex, string reason) {
        if (((uint)bodyIndex) < ((uint)m_entries.Length)) {
            m_entries[bodyIndex].StopRefusal = reason;
            m_entries[bodyIndex].StopOutcome = default;
        }
    }
    /// <summary>The most recent <c>body.press</c> refusal for a body, or <see cref="string.Empty"/> when its last
    /// attempt succeeded (or none has been made). <c>body.press</c>'s handler checks this before
    /// <see cref="LastPressOutcome"/> — a non-empty refusal means no press was applied.</summary>
    /// <param name="bodyIndex">The 0-based entity index.</param>
    public string PressRefusal(int bodyIndex) => ((((uint)bodyIndex) < ((uint)m_entries.Length))
        ? m_entries[bodyIndex].PressRefusal
        : string.Empty
    );

    // The shared body-construction pattern ActivateInhabitant/ActivateSimulated/RestoreDetachedSeat each already
    // run for their own kit index — factored out here so a restore reconstructs an arbitrary slot's body under
    // ITS OWN captured kit, not just the local-seat kit RestoreDetachedSeat assumes.
    private WorldBody BuildBodyForKit(byte kitIndex, WorldIdentity? profile, int index) {
        var kit = m_kits[kitIndex];
        var body = new WorldBody(
            tuning: kit.Tuning,
            program: kit.BodyMotionProgram,
            programs: m_bodyMotionPrograms,
            actions: kit.Actions,
            actionThresholds: kit.ActionThresholds,
            actionShapes: kit.ActionShapes,
            channels: kit.Channels,
            roleMask: kit.RoleMask,
            roleOrdinals: kit.RoleOrdinals,
            actionState: kit.ActionState,
            collider: kit.Collider,
            rigid: kit.Rigid,
            carry: kit.Carry,
            tether: kit.Tether,
            maxSmoothError: m_fixedMotion.MaxSmoothError,
            holds: kit.Holds,
            inertialMass: kit.InertialMass
        ) {
            Profile = profile,
        };

        // Every body reaches its named action state through the arena slot lanes at its own entity index. The
        // ordinal is admitted and born by the entry's own occupancy flag, so a body's registers answer only once
        // its slot is marked active.
        body.BindActionStateLane(
            lane: m_actionStateLane,
            ordinal: index
        );

        return body;
    }

    /// <summary>Gets the arena slot lanes every body's named action state is stored in.</summary>
    public WorldActionStateLane ActionStateLane => m_actionStateLane;

    /// <summary>Binds the arena the slot lanes live in, and the one an attached row's carrier cell is read from
    /// (<see cref="TryCellBody"/>), and reconciles the lanes' roster with the live entity table.</summary>
    /// <param name="arena">The server's columnar store.</param>
    /// <param name="definition">The installed world document, whose <c>state.body</c> and <c>state.identity</c>
    /// declarations are the register file.</param>
    /// <exception cref="ArgumentNullException"><paramref name="arena"/> or <paramref name="definition"/> is
    /// <see langword="null"/>.</exception>
    public void BindActionStateLane(StateArena arena, WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        m_bodyCellDefinition = null;
        m_cellArena = arena;

        m_actionStateLane.Bind(
            arena: arena,
            definitions: FixedWorldKit.CompileActionStateFile(
                bodyState: definition.BodyState,
                identityState: definition.IdentityState
            )
        );

        // A fresh arena joins nobody, so the roster is reconciled against the table rather than assumed: an active
        // slot re-joins (and is re-born), and every other ordinal is left released.
        for (var index = 0; (index < Capacity); index++) {
            if (m_entries[index].Active) {
                m_actionStateLane.Join(ordinal: index);
            } else {
                m_actionStateLane.Leave(ordinal: index);
            }
        }
    }
    /// <summary>Re-births every active body's named action state for a fresh simulation, as a whole-document rebuild
    /// starts one: a <c>state.body</c> slot returns to its authored initial value, and a <c>state.identity</c> slot
    /// keeps the value the body's identity holds when <paramref name="previous"/> declared it under the same name and
    /// kind, and is born at its initial value otherwise or on a body with no identity.</summary>
    /// <param name="previous">The register file installed before the rebuild.</param>
    /// <param name="keepsParticipant">Whether this is a live reload retaining existing participant registers.</param>
    /// <exception cref="ArgumentNullException"><paramref name="previous"/> is <see langword="null"/>.</exception>
    public void RebirthActionState(IReadOnlyList<CompiledActionStateSlot> previous, bool keepsParticipant = false) {
        ArgumentNullException.ThrowIfNull(argument: previous);

        for (var index = 0; (index < Capacity); index++) {
            if (m_entries[index].Active) {
                m_actionStateLane.Rebirth(
                    keepsIdentity: (m_entries[index].Body?.Profile is not null),
                    keepsParticipant: keepsParticipant,
                    ordinal: index,
                    previous: previous
                );
            }
        }
    }
    /// <summary>Sets the exact rendered material color retained by an authority-transferred body.</summary>
    public void SetBodyColor(int slot, Vector3 color) {
        if (((uint)slot) < ((uint)Capacity)) {
            m_entries[slot].BodyColor = color;
        }
    }
    /// <summary>Restores a transferred occupant's accumulated arrival turn.</summary>
    public void SetTravelTurn(int slot, FixedQ4816 travelTurn) {
        if (((uint)slot) < Capacity) {
            m_entries[slot].Admission = (m_entries[slot].Admission with { TravelTurn = travelTurn });
        }
    }
    /// <summary>Writes one already-validated target into a body's named register. Wakes the target body — its own
    /// producer reads this register to steer, and a sleeping body's producer never runs to notice the change. A
    /// change to the register the body's navigated producer routes toward clears its route, so every <c>$nav</c>
    /// fact reads as unrouted (<c>arrived</c> zero included) until the producer next reads the new goal: a rule that
    /// moves the goal never sees the old goal's arrival again in the same tick.</summary>
    public void SetDesignation(int bodyIndex, int registerIndex, WorldTargetDesignation target) {
        var entry = m_entries[bodyIndex];

        if (
            (entry.Designations[registerIndex] != target) &&
            (entry.Producer.ActiveProducerNavigationDomainIndex >= 0) &&
            string.Equals(a: entry.ProducerLookupName, b: entry.Producer.ActiveProducerName, comparisonType: StringComparison.Ordinal) &&
            (entry.ProducerLookup?.Target is { Source: BodyTargetSource.Navigated } navigated) &&
            (navigated.RegisterIndex == registerIndex)
        ) {
            entry.NavigationState.Clear();
        }
        entry.Designations[registerIndex] = target;
        entry.Note();
        entry.DesignationRefusal = string.Empty;
        entry.Body?.WakeUp();
    }
    /// <summary>Installs the committed mobility epoch on an already-admitted destination occupant.</summary>
    public void SetMobility(int index, in WorldMobilityIdentity mobility) {
        var entry = m_entries[index];

        if (
            !entry.Active ||
            (entry.Body is null)
        ) {
            throw new InvalidOperationException(message: $"body:{index} is not active");
        }
        entry.Mobility = mobility;
        entry.MobilityGeneration = entry.Admission.Generation;
    }
    /// <summary>Reseats a seat's body on a profile — the <c>player.identity</c>/confirm server half. The body reads its
    /// speeds live off the profile; the entry color follows for the snapshot.</summary>
    /// <param name="slot">The seat index (0-based).</param>
    /// <param name="profile">The profile to seat on.</param>
    public void SetSeatProfile(int slot, WorldIdentity profile) {
        var entry = m_entries[slot];

        if (entry.Body is not { } body) {
            return;
        }

        if (!string.Equals(
            a: body.Profile?.Id,
            b: profile.Id,
            comparisonType: StringComparison.Ordinal
        )) {
            body.ResetDurableState();
        }
        // An avatar-guarded selector reads the claim, so a reseat that changes it selects the body's rows again at the
        // next resync (SyncBodyCells), which a moved revision runs whole.
        if (!string.Equals(a: body.Profile?.Avatar, b: profile.Avatar, comparisonType: StringComparison.Ordinal)) {
            m_revision++;
        }
        body.Profile = profile;
        entry.BodyColor = profile.Color;
    }
    /// <summary>Sets the avatar a body's seated identity claims, and selects the body's rows again at the next resync
    /// (<see cref="SyncBodyCells"/>), since an avatar-guarded selector reads the claim.</summary>
    /// <param name="bodyIndex">The 0-based entity index.</param>
    /// <param name="key">The claimed module's content key, or <see langword="null"/> for none.</param>
    /// <returns>The identity whose claim was set, or <see langword="null"/> when the body is inactive or seats no
    /// identity.</returns>
    public WorldIdentity? SetAvatarClaim(int bodyIndex, string? key) {
        if ((((uint)bodyIndex) >= ((uint)m_entries.Length)) || (m_entries[bodyIndex].Body?.Profile is not { } profile)) {
            return null;
        }
        if (!string.Equals(a: profile.Avatar, b: key, comparisonType: StringComparison.Ordinal)) {
            profile.SetAvatar(key: key);
            m_revision++;
        }

        return profile;
    }
    /// <summary>The most recent <c>body.stop</c> refusal for a body, or <see cref="string.Empty"/> when its last
    /// attempt succeeded (or none has been made). <c>body.stop</c>'s handler checks this before
    /// <see cref="LastStopOutcome"/> — a non-empty refusal means the counts were never applied.</summary>
    /// <param name="bodyIndex">The 0-based entity index.</param>
    public string StopRefusal(int bodyIndex) => ((((uint)bodyIndex) < ((uint)m_entries.Length))
        ? m_entries[bodyIndex].StopRefusal
        : string.Empty
    );
}
