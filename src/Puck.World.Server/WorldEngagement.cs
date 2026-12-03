using Puck.Commands;
using System.Numerics;
using Puck.Abstractions.Machines;
using Puck.Maths;
using Puck.World.Protocol;
using Puck.Abstractions.Collections;

namespace Puck.World.Server;

/// <summary>One diegetic screen's merged engagement pad this tick — the OR-merged controller image every application
/// currently standing on <see cref="ScreenIndex"/> translates to (the multiplayer-cabinet shape:
/// <see cref="WorldEngagement.FoldTick"/> is the writer). Sparse: a screen nobody applies to carries no entry at
/// all rather than an explicit neutral one, so the common (nobody-engaged) tick costs nothing to encode.
/// Server-internal: <see cref="IWorldMachineHost.Advance"/> reads <see cref="WorldEngagement.BuildPadSnapshot"/>
/// directly, in-process, so this never crosses the loopback.</summary>
/// <param name="ScreenIndex">The engine screen-surface index.</param>
/// <param name="Pad">The merged controller image the tick's machine step ends with.</param>
/// <param name="Timeline">The merged image over the tick, from its start through each press, release and axis sample
/// at the instant it was captured, ending at <paramref name="Pad"/>; <see langword="null"/> when the image holds for
/// the whole tick. Valid until the next fold, as the lane itself is.</param>
/// <param name="Port">The machine input port this image drives, from the screen route's
/// <see cref="WorldScreenRoute.Ports"/> as the applications on it were seated (<see cref="ControlApplication.Port"/>),
/// or <see langword="null"/> for a route naming no ports, whose image drives the machine's sole port.</param>
public readonly record struct ScreenPadSnapshot(int ScreenIndex, MachinePadState Pad, MachinePadTimeline? Timeline = null, string? Port = null);
/// <summary>
/// The control-application fold — where a participant's resolved intent goes, distinct from the
/// <see cref="IntentSource"/> axis (what fills it). A principal holds a SET of
/// <see cref="ControlApplication"/>s (<see cref="IWorldGrantsView.Applications"/>), and that set is the whole of
/// engagement: the own-body member is the avatar driving itself, a screen member is a channel-masked tap onto a
/// booted machine's pad through a kit's <see cref="WorldKit.Pad"/> map, and a body member is possession. Capturing
/// is the own-body member's ABSENCE; mirroring is both members present. Screen members publish on
/// <see cref="BuildPadSnapshot"/> for <see cref="IWorldMachineHost.Advance"/> to read, in-process, inside
/// <see cref="WorldServer.Step"/>; body members become co-drive contributions queued for the target's next tick,
/// through the exact same Drive-gated contribution path an addon or a co-driving seat already uses
/// (<see cref="WorldTick.StageContribution"/>) — no second write path.
/// </summary>
/// <remarks>
/// The write half (<see cref="Compose"/>/<see cref="Dissolve"/>) is server-side authority reached only through
/// <see cref="WorldServer.ApplyCommand"/>'s <see cref="WorldCommand.ComposeControl"/>/
/// <see cref="WorldCommand.DissolveControl"/> arms — the same ordered domain, tape, and eventual socket door every
/// other authority command travels through, so a future remote client inherits routing for free with no
/// special-case loopback shortcut. The set owner identity (<c>TargetPrincipal</c> on both command kinds) is
/// resolved by the caller (a local seat's own claimed identity via <c>Puck.World.Client.PlayerRoster.PrincipalOf</c>,
/// or a population entry's Peer identity) rather than by this class, because that resolution needs the local
/// roster's claim state — client-only bookkeeping this class has no business holding. The read half's
/// entity→principal resolution needs no such indirection: a body/entity index is a
/// <see cref="Principal.Index"/> directly for both <see cref="PrincipalKind.Seat"/> (0..3,
/// <see cref="WorldPopulation.LocalSeatCount"/>-bounded) and <see cref="PrincipalKind.Peer"/> (indices 4 through
/// the population capacity minus one) principals,
/// so <see cref="PlayersOn"/>/<see cref="FoldTick"/>/<see cref="DissolveScreen"/> resolve bodies with plain index
/// arithmetic and never consult a roster.
/// <para><b>The capture latch is derived, never stored beside the set.</b> <see cref="WorldBody.SetEngaged"/> is a
/// projection of one predicate — "the set omits the own-body application" — written by <see cref="SyncLatch"/>
/// alone, from every write path and re-asserted for every visited body at the top of <see cref="FoldTick"/>. There
/// is one storage and one derivation, so a latch and an application set cannot disagree and no repair exists to
/// perform.</para>
/// <para><b>Replay visibility.</b> A body member's per-tick channel passthrough is synthesized directly into
/// <see cref="WorldServer"/>'s own intent queue (never through <c>LoopbackTransport</c>'s <c>IntentTap</c>), so it
/// is structurally excluded from the replay tape's recorded intent list — exactly like a mounted addon's driving.
/// It is re-derived at replay time by re-running this same fold against the source seat's own recorded submission
/// (which is captured, ordinarily) and the recorded set state (the <see cref="WorldCommand.ComposeControl"/> command
/// itself, and any Grant/Revoke touching an applied target, all travel as ordinary tape entries). Replay's
/// state-system verdict includes the population pose digest, so a possessed body's motion and a captured source's
/// stillness are covered automatically; the separate pose trace keeps that divergence inspectable.</para>
/// <para>Single-threaded, like the grant table it views: <see cref="WorldServer.ApplyCommand"/> mutates it on the
/// command-apply window and <see cref="FoldTick"/> reads it during <see cref="WorldServer.Step"/>, both on the
/// launcher's window-pump thread, so no lock guards this state.</para>
/// </remarks>
public sealed partial class WorldEngagement {
    private WorldInputCatalog? m_padCatalog;

    private readonly Func<WorldDefinition> m_definition;
    private readonly IWorldGrantsView m_grants;
    private readonly WorldPopulation m_population;

    // Screen policies retain logical names. Pad tables are compiled for the source owner's active mapping and
    // cached per kit/mapping until the catalog changes. A screen's entry is
    // its authored reach mask and pad-kit name (what Compose stamps and FoldTick reads) and its light gun's mapping
    // (what FoldTick aims through); a kit's is its compiled pad map (channel ordinal -> pad element, or null when
    // unmapped). A screen without an authored map forwards no pad input.
    private readonly Dictionary<int, (WorldScreen Row, ScreenPolicy Policy)> m_screenPolicies = new();
    private readonly Dictionary<(string Name, WorldChannelTable Channels), (WorldKit Row, WorldPadElement?[] Pad)> m_kitPads = new();
    // The live definition's screen and kit rows by index and name (IndexRows), for the section objects they were read from.
    private readonly Dictionary<int, WorldScreen> m_screenRows = new();
    private readonly Dictionary<string, WorldKit> m_kitRows = new(comparer: StringComparer.Ordinal);

    private WorldKitsSection? m_indexedKits;
    private IReadOnlyList<WorldScreen>? m_indexedScreens;

    // Reused scratch for the per-frame PlayersOn/DissolveScreen collect+prune, so the hot path allocates nothing
    // after warmup.
    private readonly List<Principal> m_holderScratch = new();
    private readonly List<Principal> m_staleScratch = new();
    // Reused scratch for a Compose/Dissolve set rebuild — the write path is human-cadence, but reusing it keeps the
    // allocation profile of this class uniform.
    private readonly List<ControlApplication> m_composeScratch = new();
    // This tick's merged pad accumulator per screen and seated port (FoldTick's write, BuildPadSnapshot's read) — a
    // reused Dictionary cleared and refilled every FoldTick call, since screen indices are document-authored and not a
    // compact 0..N space a fixed-size array could index directly. The port is null for a route naming no ports.
    private readonly Dictionary<(int Screen, string? Port), MachinePadState> m_screenPads = new();
    // This tick's pad timelines per screen and seated port, for the images that changed inside the tick, and the
    // timelines not in use, kept so a tick with a press allocates nothing once warm. One application's own timeline is
    // built in m_applicationTimeline before it merges into its seat's.
    private readonly Dictionary<(int Screen, string? Port), MachinePadTimeline> m_screenTimelines = new();
    private readonly Stack<MachinePadTimeline> m_spareTimelines = new();
    private readonly MachinePadTimeline m_applicationTimeline = new();
    // The step's timed events on the channels an application reaches, newest first, as FoldTick walks them back.
    private readonly List<(ulong OffsetTicks, int Ordinal, FixedQ4816 Before)> m_stepEdges = [];
    // The reused, capacity-only-grows backing array BuildPadSnapshot slices into, sized against however many screens
    // are EVER simultaneously applied to rather than a document-declared screen count (there is no such cap).
    private ScreenPadSnapshot[] m_padEntries = Array.Empty<ScreenPadSnapshot>();
    // This tick's body-target contributions — cleared and refilled every FoldTick call, drained by
    // WorldServer.Step right after FoldTick returns (queued for the NEXT tick's intent drain through the ordinary
    // co-drive/StageContribution path; see the class remarks on replay visibility for why this is never taped here).
    private readonly List<BodyRouteContribution> m_bodyContributions = new();
    // This tick's possessed bodies (FoldTick's write, WorldPopulation.SyncPossession's read), reused scratch.
    private readonly List<int> m_possessed = [];

    // Zeroes every ordinal the mask does not reach — the application's reach, applied once before an intent reaches
    // ITS TARGET (never applied to the source body's own integration, which always sees the full unmasked intent).
    private static PlayerIntent ApplyMask(PlayerIntent intent, ChannelReachMask mask) {
        var masked = intent;

        for (var ordinal = 0; (ordinal < ChannelLimits.MaxChannels); ordinal++) {
            if (!mask.Contains(ordinal: ordinal)) {
                masked = masked.WithChannel(
                    ordinal: ordinal,
                    value: default
                );
            }
        }

        return masked;
    }
    // Resolve a 0-based entity index to its live body, or null when the index holds none.
    private WorldBody? Body(int index) => ((((uint)index) < ((uint)m_population.Capacity))
        ? m_population.EntryBody(index: index)
        : null
    );
    // The closed WorldPadElement-to-MachineButtons mapping for every non-axis element — a compile-time-exhaustive
    // switch (a new WorldPadElement button member needs an arm here before it can ever be pressed).
    private static MachineButtons ButtonBit(WorldPadElement element) => element switch {
        WorldPadElement.South => MachineButtons.South,
        WorldPadElement.East => MachineButtons.East,
        WorldPadElement.West => MachineButtons.West,
        WorldPadElement.North => MachineButtons.North,
        WorldPadElement.DpadUp => MachineButtons.DpadUp,
        WorldPadElement.DpadDown => MachineButtons.DpadDown,
        WorldPadElement.DpadLeft => MachineButtons.DpadLeft,
        WorldPadElement.DpadRight => MachineButtons.DpadRight,
        WorldPadElement.LeftShoulder => MachineButtons.LeftShoulder,
        WorldPadElement.RightShoulder => MachineButtons.RightShoulder,
        WorldPadElement.Start => MachineButtons.Start,
        WorldPadElement.Back => MachineButtons.Back,
        _ => MachineButtons.None,
    };
    // A kit's authored channel-name-keyed pad map resolved to an ordinal-indexed table. An unresolvable name —
    // validator-refused already — is simply skipped rather than throwing here, since this constructor has no error
    // channel.
    private static WorldPadElement?[] CompilePad(IReadOnlyDictionary<string, WorldPadElement> pad, WorldChannelTable channels) {
        var table = new WorldPadElement?[ChannelLimits.MaxChannels];

        foreach (var (name, element) in pad) {
            if (channels.TryGetOrdinal(
                name: name,
                ordinal: out var ordinal
            )) {
                table[ordinal] = element;
            }
        }

        return table;
    }
    // Whether the set still contains the participant's own-body application — the one predicate the capture latch
    // is derived from.
    private static bool HoldsOwnBody(IReadOnlyList<ControlApplication> applications, int bodyIndex) {
        var own = GrantSubject.Body(index: bodyIndex);

        for (var index = 0; (index < applications.Count); index++) {
            if (applications[index].Target == own) {
                return true;
            }
        }

        return false;
    }
    // Whether a principal's Index is its own body — only a seat's and a peer's is. An application set is written for a
    // body's participant, so any other identity (a session's ordinal, the console, an addon) owns no set here.
    private static bool OwnsABody(Principal principal) => (principal.Kind is PrincipalKind.Seat or PrincipalKind.Peer);
    // Clear the composed application set of every principal collected as stale this pass (its body no longer live).
    // Runs over the scratch copy, so it never mutates a live enumeration.
    private void PruneStale() {
        foreach (var principal in m_staleScratch) {
            _ = m_grants.ClearApplications(principal: principal);
        }

        m_staleScratch.Clear();
    }
    // The identity a body's control set is kept under. A peer's carries its slot's generation, which a seat reaching the
    // authority through a route (PlayerCommandModule.RouteControl) cannot know, so the authority names it by the slot; a
    // local seat's is the one the caller named.
    private Principal OwnerOf(int entityIndex, Principal named) => ((entityIndex >= m_population.LocalSeatCount) && (Body(index: entityIndex) is not null)
        ? m_population.OccupantPrincipal(index: entityIndex)
        : named);
    // The shared check-then-mutate decision Dissolve applies and PeekDissolve reports. Every dissolved target is
    // Control-checked against the actor — the identical pair composing it required — before anything is written.
    private ControlOutcome ResolveDissolve(int entityIndex, Principal actingPrincipal, Principal targetPrincipal, bool apply) {
        targetPrincipal = OwnerOf(entityIndex: entityIndex, named: targetPrincipal);

        if (
            !OwnsABody(principal: targetPrincipal) ||
            (Body(index: entityIndex) is null)
        ) {
            return ControlOutcome.NotApplied;
        }

        var applications = m_grants.Applications(principal: targetPrincipal);
        var own = GrantSubject.Body(index: targetPrincipal.Index);
        var composed = false;

        for (var index = 0; (index < applications.Count); index++) {
            if (applications[index].Target == own) {
                continue;
            }

            composed = true;

            if (!CheckEngage(
                actingPrincipal: actingPrincipal,
                target: applications[index].Target
            ).IsAllowed) {
                return ControlOutcome.Denied;
            }
        }

        if (!composed) {
            return ControlOutcome.NotApplied;
        }

        if (!m_grants.TryValidateApplications(targetPrincipal,
            [ControlApplication.OwnBody(bodyIndex: targetPrincipal.Index)], out _)) {
            return ControlOutcome.Denied;
        }

        if (apply) {
            // Read before the set clears: the body the participant rode, which its own body is set down beside in the
            // same step that ends the ride, so no tick holds a rider that rides nothing.
            var mount = MountOf(index: targetPrincipal.Index);

            _ = m_grants.ClearApplications(principal: targetPrincipal);
            SyncLatch(
                applications: m_grants.Applications(principal: targetPrincipal),
                principal: targetPrincipal
            );
            if (mount >= 0) {
                m_population.LeaveMount(
                    mount: mount,
                    rider: targetPrincipal.Index
                );
            }
        }

        return ControlOutcome.Dissolved;
    }
    internal ControlOutcome ReleaseTarget(int entityIndex, Principal actor, Principal principal, GrantSubject target) {
        if (!OwnsABody(principal) || Body(index: entityIndex) is null || target == GrantSubject.Body(principal.Index)) {
            return ControlOutcome.NotApplied;
        }

        var mount = MountOf(index: principal.Index);
        if (!BuildReleaseApplications(principal, target)) { return ControlOutcome.NotApplied; }
        if (!CheckEngage(target, actor).IsAllowed ||
            !m_grants.TryValidateApplications(principal, m_composeScratch, out _)) {
            return ControlOutcome.Denied;
        }

        m_grants.SetApplications(principal, m_composeScratch);
        SyncLatch(principal, m_grants.Applications(principal));
        if (mount >= 0 && mount == target.Value && target.Kind == GrantSubjectKind.Body) {
            m_population.LeaveMount(mount: mount, rider: principal.Index);
        }

        return ControlOutcome.Dissolved;
    }
    private bool BuildReleaseApplications(Principal principal, GrantSubject target) {
        var found = false;
        m_composeScratch.Clear();
        foreach (var application in m_grants.Applications(principal)) {
            if (application.Target == target) { found = true; }
            else { m_composeScratch.Add(application); }
        }
        if (m_composeScratch.Count == 0) { m_composeScratch.Add(ControlApplication.OwnBody(principal.Index)); }
        return found;
    }

    // Includes a composition made earlier this tick, before ResolveMounts next derives its mount latch.
    internal bool HasMountDriver(GrantSubject target) {
        m_grants.CollectApplicationHolders(into: m_holderScratch, target: target);
        foreach (var principal in m_holderScratch) {
            if (MountOf(index: principal.Index) == target.Value) { return true; }
        }
        return false;
    }
    // Canonicalize in the deterministic fixed-point domain before narrowing to the presentation-facing pad float.
    // A channel's authored shape does not constrain which pad element an application may target, and raw
    // programmatic intents can exceed either normalized domain, so the destination element owns the final bound.
    private static float StickValue(FixedQ4816 raw) => ((float)((double)FixedQ4816.Clamp(
        value: raw,
        minimum: -FixedQ4816.One,
        maximum: FixedQ4816.One
    )));
    // The single latch derivation — the ONLY writer of WorldBody.SetEngaged. Idempotent (SetEngaged short-circuits
    // an unchanged value), so calling it from every write path and again per tick costs nothing and leaves no
    // window in which the latch and the set disagree.
    private void SyncLatch(Principal principal, IReadOnlyList<ControlApplication> applications) {
        if (Body(index: principal.Index) is not { } body) {
            return;
        }

        body.SetEngaged(engaged: !HoldsOwnBody(
            applications: applications,
            bodyIndex: principal.Index
        ));
    }
    private static float TriggerValue(FixedQ4816 raw) => ((float)((double)FixedQ4816.Clamp(
        value: raw,
        minimum: FixedQ4816.Zero,
        maximum: FixedQ4816.One
    )));

    /// <summary>Asserts this fold carries no state a checkpoint would need to capture — every application set lives
    /// in the grant table (already captured there), the per-kit pad tables and per-screen policy are boot-compiled
    /// (re-derived identically from the definition), and the pad snapshot/body-contribution buffers are per-tick
    /// scratch fully overwritten by the next <see cref="FoldTick"/> before anything reads them — so this asserts the
    /// one buffer (<see cref="m_bodyContributions"/>) that is supposed to be empty at a master boundary rather than
    /// silently assuming it.</summary>
    /// <exception cref="InvalidOperationException"><see cref="m_bodyContributions"/> is non-empty.</exception>
    public void AssertCheckpointQuiescent() {
        if (m_bodyContributions.Count != 0) {
            throw new InvalidOperationException(message: "a checkpoint requires the engagement fold's body-contribution buffer to be empty — capture only between a completed Step and the next StepInstances.");
        }
    }
    /// <summary>Returns this tick's per-screen merged pad lane, sliced from a reused backing array — read directly by
    /// <see cref="IWorldMachineHost.Advance"/> from inside <see cref="WorldServer.Step"/>, in-process. Must be read
    /// (or copied) before the next <see cref="FoldTick"/> call, exactly like <c>WorldServer.BuildSnapshot</c>'s own
    /// reused entity array.</summary>
    /// <returns>This tick's engaged-pad entries.</returns>
    public ReadOnlyMemory<ScreenPadSnapshot> BuildPadSnapshot() {
        if (m_padEntries.Length < m_screenPads.Count) {
            m_padEntries = new ScreenPadSnapshot[Math.Max(
                val1: m_screenPads.Count,
                val2: Math.Max(
                    val1: (m_padEntries.Length * 2),
                    val2: 4
                )
            )];
        }

        var count = 0;

        foreach (var pair in m_screenPads) {
            m_padEntries[count++] = new ScreenPadSnapshot(
                ScreenIndex: pair.Key.Screen,
                Pad: pair.Value,
                Timeline: m_screenTimelines.GetValueOrDefault(key: pair.Key),
                Port: pair.Key.Port
            );
        }

        return m_padEntries.AsMemory(
            length: count,
            start: 0
        );
    }
    /// <summary>Determines whether <paramref name="actingPrincipal"/> — the submitter, never the target entity's own principal —
    /// holds <see cref="WorldCapability.Control"/> over <paramref name="target"/> (the default permissive Control/all
    /// satisfies it for a seat/console actor). A read-only check a caller may run before side effects (e.g. the
    /// client's auto-insert-boot precheck ahead of <see cref="WorldCommand.ComposeControl"/>'s submission);
    /// <see cref="Compose"/> re-runs the identical check server-side itself, so this is never the only gate a
    /// mutation passes through.</summary>
    /// <param name="target">The application target subject (a screen or a body) to check.</param>
    /// <param name="actingPrincipal">The principal asking to compose or dissolve.</param>
    public GrantVerdict CheckEngage(GrantSubject target, Principal actingPrincipal) =>
        m_grants.Allows(
            capability: WorldCapability.Control,
            principal: actingPrincipal,
            subject: target
        );
    /// <summary>Composes a <see cref="ControlApplication"/> onto <paramref name="targetPrincipal"/>'s set: checks
    /// <paramref name="actingPrincipal"/> holds <see cref="WorldCapability.Control"/> over <paramref name="target"/>
    /// before any mutation, then writes the new set — the target application plus the participant's own-body
    /// application when <paramref name="exclusive"/> is <see langword="false"/> (mirroring), or the target
    /// application alone when it is <see langword="true"/> (capturing, which idles the avatar). Re-composing onto a
    /// target already applied replaces that member rather than stacking a duplicate. The application's kit and reach
    /// are resolved here, from document data (a screen's authored <see cref="WorldScreenRoute.Kit"/>/
    /// <see cref="WorldScreenRoute.Channels"/>, or passthrough over every ordinal for a body target — a body carries
    /// no route row to author them from). Screen policy (engageable, proximity, and machine presence) remains the
    /// caller's concern; <see cref="WorldServer.ApplyCommand"/> and its context-button probe share the authoritative
    /// server-side policy check. Denied when the actor lacks Control, or when the entity index holds no live body —
    /// either way nothing is mutated, and so is a target identity that owns no body (a session, the console, an
    /// addon), whose index names none.</summary>
    /// <param name="entityIndex">The 0-based entity index whose intent the composed application carries.</param>
    /// <param name="target">The application target subject — a screen or a body.</param>
    /// <param name="exclusive">Whether composing drops the own-body application (capture) or retains it (mirror).</param>
    /// <param name="actingPrincipal">The principal asking to compose — checked instead of the target's own principal
    /// so one seat cannot force another onto (or off) a target merely because the target happens to still hold the
    /// seeded permissive default.</param>
    /// <param name="targetPrincipal">The identity whose set is composed — the entity's own resolved identity.</param>
    /// <returns>Whether the application was permitted and recorded.</returns>
    public bool Compose(int entityIndex, GrantSubject target, bool exclusive, Principal actingPrincipal, Principal targetPrincipal) =>
        ComposeReplacing(entityIndex, target, exclusive, actingPrincipal, targetPrincipal, replace: null);

    internal bool ComposeReplacing(int entityIndex, GrantSubject target, bool exclusive, Principal actingPrincipal, Principal targetPrincipal, GrantSubject? replace) {
        targetPrincipal = OwnerOf(entityIndex: entityIndex, named: targetPrincipal);

        if (replace is { } previous && previous != target && !CheckEngage(previous, actingPrincipal).IsAllowed) {
            return false;
        }

        if (!CheckEngage(
            actingPrincipal: actingPrincipal,
            target: target
        ).IsAllowed) {
            return false;
        }

        if (
            !OwnsABody(principal: targetPrincipal) ||
            (Body(index: entityIndex) is null)
        ) {
            return false;
        }

        var own = GrantSubject.Body(index: targetPrincipal.Index);
        // A screen application keeps the port it already holds there, else takes the screen's first free port.
        string? seatedPort = null;

        m_composeScratch.Clear();

        // Everything already applied except this target (replaced below) and, under capture, the own body.
        foreach (var existing in m_grants.Applications(principal: targetPrincipal)) {
            if (existing.Target == target) {
                seatedPort = existing.Port;

                continue;
            }
            if (existing.Target == replace || (exclusive && existing.Target == own)) {
                continue;
            }

            m_composeScratch.Add(item: existing);
        }

        if (
            !exclusive &&
            (target != own) &&
            !HoldsOwnBody(
            applications: m_composeScratch,
            bodyIndex: targetPrincipal.Index
        )
        ) {
            m_composeScratch.Add(item: ControlApplication.OwnBody(bodyIndex: targetPrincipal.Index));
        }

        // A screen application records the screen's policy as it stands at compose, for the echoes and the set's
        // identity; FoldTick reads the live policy again, so a later edit of the screen still reaches the fold.
        var policy = ((target.Kind == GrantSubjectKind.Screen)
            ? PolicyOf(screenIndex: target.Value)
            : null);

        if (policy is { Ports: { Count: > 0 } ports }) {
            if ((seatedPort is null) || !StringLists.Holds(items: ports, value: seatedPort)) {
                _ = TryFreeSeat(
                    except: targetPrincipal,
                    port: out seatedPort,
                    screenIndex: target.Value
                );
            }
        } else if (target.Kind == GrantSubjectKind.Placement) {
            // A tabletop with chairs seats one occupant in each: this application takes the free chair nearest the body,
            // or is refused when every chair is held.
            if (WorldTabletopFrame.SideOfPort(port: seatedPort) < 0) {
                if (!TryFreeChair(bodyIndex: entityIndex, placementId: (target.Id ?? string.Empty), side: out var side)) {
                    return false;
                }

                seatedPort = ((side >= 0) ? WorldTabletopFrame.PortOf(side: side) : null);
            }
        } else {
            seatedPort = null;
        }

        m_composeScratch.Add(item: new ControlApplication(
            Kit: policy?.Kit,
            Port: seatedPort,
            Reach: policy?.Reach,
            Target: target
        ));

        if (!m_grants.TryValidateApplications(applications: m_composeScratch, principal: targetPrincipal, reason: out _)) {
            return false;
        }

        m_grants.SetApplications(
            applications: m_composeScratch,
            principal: targetPrincipal
        );
        SyncLatch(
            applications: m_grants.Applications(principal: targetPrincipal),
            principal: targetPrincipal
        );

        return true;
    }
    /// <summary>Composes or dissolves the live body's application set on behalf of an authorized driver.
    /// Resolves the body's admitted identity here; callers never manufacture a peer principal.</summary>
    /// <param name="bodyIndex">The driven body.</param>
    /// <param name="screenIndex">A screen, or -1 to dissolve.</param>
    /// <param name="actor">The authenticated driver; requires Drive/body and Control over affected targets.</param>
    /// <returns>Whether the application changed or was already dissolved.</returns>
    public bool EngageDrivenBody(int bodyIndex, int screenIndex, Principal actor) {
        if ((Body(index: bodyIndex) is null) || !m_grants.Allows(actor, WorldCapability.Drive, GrantSubject.Body(index: bodyIndex)).IsAllowed) {
            return false;
        }
        var principal = m_population.OccupantPrincipal(index: bodyIndex);

        if (screenIndex < 0) {
            return (Dissolve(actingPrincipal: actor, entityIndex: bodyIndex, targetPrincipal: principal) != ControlOutcome.Denied);
        }
        return Compose(bodyIndex, GrantSubject.Screen(index: screenIndex), true, actor, principal);
    }
    /// <summary>Dissolves every non-own-body application in <paramref name="targetPrincipal"/>'s set, restoring the
    /// own-body default — the mutating half of <see cref="PeekDissolve"/>'s decision. Requires
    /// <paramref name="actingPrincipal"/> to hold <see cref="WorldCapability.Control"/> over each dissolved target;
    /// a set already at its default is a friendly no-op.</summary>
    /// <param name="entityIndex">The 0-based entity index to dissolve.</param>
    /// <param name="actingPrincipal">The principal asking to dissolve.</param>
    /// <param name="targetPrincipal">The identity whose set is dissolved.</param>
    /// <returns>The outcome (see <see cref="ControlOutcome"/>).</returns>
    public ControlOutcome Dissolve(int entityIndex, Principal actingPrincipal, Principal targetPrincipal) =>
        ResolveDissolve(
            actingPrincipal: actingPrincipal,
            apply: true,
            entityIndex: entityIndex,
            targetPrincipal: targetPrincipal
        );
    /// <summary>Dissolves every application standing on <paramref name="screenIndex"/> — the administrative teardown
    /// a screen removal runs before its slot is disposed. No actor check: whatever authorized the removal (a
    /// Mutate-over-Screens grant) already exercised the authority this cleanup is a consequence of. Each holder's
    /// own-body application is restored when nothing else survives, so the avatar resumes driving itself. Iterates a
    /// scratch copy of the holders, so it never mutates a live enumeration.</summary>
    /// <param name="screenIndex">The engine screen-surface index being removed.</param>
    public void DissolveScreen(int screenIndex) {
        var target = GrantSubject.Screen(index: screenIndex);

        m_grants.CollectApplicationHolders(
            into: m_holderScratch,
            target: target
        );

        foreach (var principal in m_holderScratch) {
            _ = BuildReleaseApplications(principal, target);
            m_grants.SetApplications(
                applications: m_composeScratch,
                principal: principal
            );
            SyncLatch(
                applications: m_grants.Applications(principal: principal),
                principal: principal
            );
        }

        m_holderScratch.Clear();
    }
    /// <summary>Returns whether body <paramref name="bodyIndex"/>'s participant holds a control application onto
    /// <paramref name="target"/>, captured or mirrored — the read a rule's <c>$engaged:</c> channel answers.</summary>
    /// <param name="bodyIndex">The 0-based body index.</param>
    /// <param name="target">The application target.</param>
    /// <returns><see langword="true"/> when the body is live and its participant's set names the target.</returns>
    public bool Applies(int bodyIndex, GrantSubject target) {
        if (Body(index: bodyIndex) is null) {
            return false;
        }

        var applications = m_grants.Applications(principal: m_population.OccupantPrincipal(index: bodyIndex));

        for (var slot = 0; (slot < applications.Count); slot++) {
            if (applications[slot].Target == target) {
                return true;
            }
        }

        return false;
    }
    /// <summary>Whether body <paramref name="bodyIndex"/>'s participant is captured on a device: its set omits its own
    /// body, names no other body, and names a screen the live document declares or a tabletop placement. A device's
    /// controls are the seat's own, never camera- or world-relative, so the client composes the movement pair raw for
    /// such a seat (<c>WorldClient.ComposeMoveFrame</c>) and the screen's pad or the board's rules read the stick and
    /// keys as pressed. A mirrored set still walks its avatar, a possession drives a body and a portal face (a screen
    /// with no row of its own) forwards to a body beyond its glass, so each of those keeps its camera-relative
    /// movement.</summary>
    /// <param name="bodyIndex">The 0-based body index the seat's submission drives.</param>
    /// <returns><see langword="true"/> when that body's participant drives a device this tick.</returns>
    public bool DrivesDevice(int bodyIndex) {
        if (Body(index: bodyIndex) is null) {
            return false;
        }

        var applications = m_grants.Applications(principal: m_population.OccupantPrincipal(index: bodyIndex));
        var device = false;

        IndexRows();

        for (var slot = 0; (slot < applications.Count); slot++) {
            var target = applications[slot].Target;

            switch (target.Kind) {
                case GrantSubjectKind.Body:
                    return false;
                case GrantSubjectKind.Screen:
                    device |= m_screenRows.ContainsKey(key: target.Value);
                    break;
                case GrantSubjectKind.Placement:
                    device = true;
                    break;
            }
        }

        return device;
    }
    /// <summary>Folds every applied body's channel-masked intent onto its targets for this tick — a screen member
    /// merges into <see cref="m_screenPads"/> (the multiplayer-cabinet OR-merge,
    /// <see cref="MachinePadState.Merge"/>), its light gun aimed where the body's pointer ray maps on a
    /// <see cref="SourceDestination.Simulation"/> screen (<see cref="Aim"/>); a body member queues a co-drive contribution into
    /// <see cref="BodyContributions"/> for <see cref="WorldServer.Step"/> to enqueue onto the target's next tick,
    /// through the ordinary Drive-gated contribution path. ONE loop over the whole population covers both, and
    /// re-asserts each visited body's capture latch from the same set it folds (see the class remarks) — the
    /// own-body member is visited like any other and simply has nowhere to route, because the avatar's own
    /// integration IS its delivery. Run once per <see cref="WorldServer.Step"/>, before the tick's
    /// <see cref="Protocol.WorldSnapshot"/> is built, so <see cref="BuildPadSnapshot"/> reflects this tick's
    /// applied intents. A tick that replays recorded input stages no portal forward: the destinations beyond a portal
    /// are not replaying with this world. A screen member whose body's input owner admitted timed events this step also
    /// gets the pad's image over the tick (<see cref="ScreenPadSnapshot.Timeline"/>), so a press reaches the machine at
    /// the instant inside the tick it was captured.</summary>
    /// <param name="replaysInput">Whether this tick's input was fed from a replay tape (<see cref="WorldServer.ReplaysInput"/>).</param>
    /// <param name="input">The authority's input owners, whose step events time a pad's changes inside the tick, or
    /// <see langword="null"/> to hold each pad's folded image for the whole tick.</param>
    public void FoldTick(bool replaysInput, WorldInputRuntime? input = null) {
        foreach (var timeline in m_screenTimelines.Values) {
            m_spareTimelines.Push(item: timeline);
        }

        m_screenTimelines.Clear();
        m_screenPads.Clear();
        m_bodyContributions.Clear();
        m_portalForwards.Clear();
        m_possessed.Clear();

        for (var index = 0; (index < m_population.Capacity); index++) {
            if (m_population.EntryBody(index: index) is not { } body) {
                continue;
            }

            var principal = m_population.OccupantPrincipal(index: index);
            var applications = WithoutDepartedBodies(
                applications: m_grants.Applications(principal: principal),
                index: index,
                principal: principal
            );

            body.SetEngaged(engaged: !HoldsOwnBody(
                applications: applications,
                bodyIndex: index
            ));

            for (var slot = 0; (slot < applications.Count); slot++) {
                var application = applications[slot];

                // The own-body member routes nowhere: the avatar's own integration in WorldBody.Advance is what
                // delivers it, which is exactly what the latch above just enabled.
                if (
                    (application.Target.Kind == GrantSubjectKind.Body) &&
                    (application.Target.Value == index)
                ) {
                    continue;
                }

                if (application.Target.Kind == GrantSubjectKind.Screen) {
                    // The screen's live policy, never the one stamped at compose, so an edit of the screen or its kit
                    // reaches the next fold. A screen the document no longer declares routes nowhere.
                    // A screen with no row of its own may be a portal face, which routes the body's input through its
                    // glass to the session the face observes (StagePortalForward).
                    if (PolicyOf(screenIndex: application.Target.Value) is not { } policy) {
                        if (!replaysInput) {
                            StagePortalForward(
                                intent: body.EngagedIntent,
                                channels: body.Channels,
                                principal: principal,
                                screenIndex: application.Target.Value
                            );
                        }

                        continue;
                    }

                    var reach = (policy.Reach?.Project(table: body.Channels) ?? ChannelReachMask.All);
                    var masked = ApplyMask(
                        intent: body.EngagedIntent,
                        mask: reach
                    );
                    var pointer = AimThrough(
                        mapping: policy.Aim,
                        ray: masked.SourceRay
                    );
                    var pad = (Translate(
                        intent: masked,
                        channels: body.Channels,
                        kit: policy.Kit
                    ) with {
                        Pointer = pointer,
                    });
                    var timed = FoldStepEdges(
                        body: index,
                        channels: body.Channels,
                        end: masked,
                        input: input,
                        kit: policy.Kit,
                        pointer: pointer,
                        reach: reach
                    );
                    var screen = (Screen: application.Target.Value, Port: SeatPort(ports: policy.Ports, held: application.Port));

                    if (m_screenPads.TryGetValue(
                        key: screen,
                        value: out var existing
                    )) {
                        if (
                            timed ||
                            m_screenTimelines.ContainsKey(key: screen)
                        ) {
                            // The screen's image over the tick is the instant-by-instant merge of every application's.
                            if (!m_screenTimelines.TryGetValue(
                                key: screen,
                                value: out var merged
                            )) {
                                merged = RentTimeline(start: in existing);
                                m_screenTimelines[screen] = merged;
                            }
                            if (timed) {
                                merged.Merge(
                                    changes: m_applicationTimeline.Changes,
                                    start: m_applicationTimeline.Start
                                );
                            } else {
                                merged.Merge(
                                    changes: default,
                                    start: in pad
                                );
                            }
                        }

                        m_screenPads[screen] = MachinePadState.Merge(
                            first: in existing,
                            second: in pad
                        );
                    } else {
                        if (timed) {
                            var first = RentTimeline(start: m_applicationTimeline.Start);

                            foreach (ref readonly var change in m_applicationTimeline.Changes) {
                                first.Add(
                                    offsetTicks: change.OffsetTicks,
                                    pad: change.Pad
                                );
                            }

                            m_screenTimelines[screen] = first;
                        }

                        m_screenPads[screen] = pad;
                    }
                } else if (application.Target.Kind == GrantSubjectKind.Body) {
                    // A route the participant may drive possesses its target: the target's producer stands down.
                    if (m_grants.Allows(principal: principal, capability: WorldCapability.Drive, subject: application.Target).IsAllowed) {
                        m_possessed.Add(item: application.Target.Value);
                    }
                    m_bodyContributions.Add(item: new BodyRouteContribution(
                        SourceBody: index,
                        TargetBody: application.Target.Value,
                        Principal: principal,
                        Intent: ApplyMask(
                            intent: body.EngagedIntent,
                            mask: (application.Reach?.Project(table: body.Channels) ?? ChannelReachMask.All)
                        )
                    ));
                }
            }
        }
        m_population.SyncPossession(possessed: m_possessed);
    }
    // A set that names a body no longer live here (it crossed to another authority, or was retired) drops that
    // member: the index may come to hold another body, which the participant never chose to drive. A set left with
    // nothing is the own-body default again.
    private IReadOnlyList<ControlApplication> WithoutDepartedBodies(Principal principal, int index, IReadOnlyList<ControlApplication> applications) {
        var departed = false;

        for (var slot = 0; (slot < applications.Count); slot++) {
            departed |= Departed(application: applications[slot], index: index);
        }
        if (!departed) {
            return applications;
        }

        m_composeScratch.Clear();
        for (var slot = 0; (slot < applications.Count); slot++) {
            if (!Departed(application: applications[slot], index: index)) {
                m_composeScratch.Add(item: applications[slot]);
            }
        }
        if ((m_composeScratch.Count == 0) || !m_grants.TryValidateApplications(applications: m_composeScratch, principal: principal, reason: out _)) {
            _ = m_grants.ClearApplications(principal: principal);
        } else {
            m_grants.SetApplications(
                applications: m_composeScratch,
                principal: principal
            );
        }

        return m_grants.Applications(principal: principal);

        bool Departed(ControlApplication application, int index) => (
            (application.Target.Kind == GrantSubjectKind.Body) &&
            (application.Target.Value != index) &&
            !((((uint)application.Target.Value) < ((uint)m_population.Capacity)) && m_population.IsActive(index: application.Target.Value) && (m_population.EntryBody(index: application.Target.Value) is not null))
        );
    }
    // A timeline held for one tick, from the spares.
    private MachinePadTimeline RentTimeline(in MachinePadState start) {
        var timeline = (m_spareTimelines.TryPop(result: out var spare)
            ? spare
            : new MachinePadTimeline()
        );

        timeline.Reset(start: in start);

        return timeline;
    }
    // Builds, in m_applicationTimeline, one application's pad image over the tick from the timed events its body's
    // input owner admitted this step: the image the tick ends with is the folded one, and each press, release and axis
    // sample on a channel the application reaches is walked back from it, so the pad holds the earlier level until the
    // instant the event was captured. A press therefore reaches the machine on the native frame it happened in. Only
    // on-time events of the owner's current epoch count: a late event was captured in an earlier tick and holds from
    // this one's start, and an epoch's barrier releases everything before it. A release counts only when it closes a
    // hold the owner admitted, so the pad never holds a press the owner did not. An axis holds its first sample of the
    // step from the start, since the level before it is not in the step. Returns false, leaving the timeline unused,
    // when no event moves the image inside the tick.
    private bool FoldStepEdges(WorldInputRuntime? input, int body, in PlayerIntent end, ChannelReachMask reach, string? kit, WorldChannelTable channels, MachinePointer pointer) {
        if (
            (input is null) ||
            !input.TryGetBodyOwner(
                body: body,
                principal: out var principal
            ) ||
            !input.TryGet(
                input: out var owner,
                principal: principal
            ) ||
            (owner is null)
        ) {
            return false;
        }

        var interval = input.Interval;

        m_stepEdges.Clear();

        for (var index = (owner.Count - 1); (index >= 0); index--) {
            var record = owner.Record(index: index);

            if (record.Admission.Tick != interval.Tick) {
                break;
            }
            if (
                (record.Epoch != owner.Epoch) ||
                (record.Capture.Tick != interval.Tick) ||
                (record.Event.Kind is not (WorldInputEventKind.Press or WorldInputEventKind.Release or WorldInputEventKind.AxisSample))
            ) {
                continue;
            }

            var ordinal = owner.Mapping.Address(logicalId: record.Event.Channel);
            var offset = ((ulong)((((UInt128)((ulong)Math.Max(val1: 0L, val2: record.Event.Offset.Value))) * FixedTickConversion.TicksPerSecond) >> FixedQ4816.FractionBitCount));

            if (
                (ordinal < 0) ||
                !reach.Contains(ordinal: ordinal) ||
                (offset == 0UL) ||
                ((record.Event.Kind == WorldInputEventKind.Release) && (record.HoldPress == 0UL))
            ) {
                continue;
            }

            m_stepEdges.Add(item: (
                OffsetTicks: offset,
                Ordinal: ordinal,
                Before: record.Event.Kind switch {
                    WorldInputEventKind.Press => FixedQ4816.Zero,
                    WorldInputEventKind.Release => FixedQ4816.One,
                    _ => channels.Quantize(
                        ordinal: ordinal,
                        value: FixedQ4816.FromRawBits(value: PreviousSample(
                            before: index,
                            channel: record.Event.Channel,
                            own: record.Event.RawValue,
                            owner: owner,
                            tick: interval.Tick
                        ))
                    ),
                }
            ));
        }

        if (m_stepEdges.Count == 0) {
            return false;
        }

        // Walk back from the tick's end to its start, then forward again adding each change.
        var intent = end;

        foreach (var edge in m_stepEdges) {
            intent = intent.WithChannel(
                ordinal: edge.Ordinal,
                value: edge.Before
            );
        }

        m_applicationTimeline.Reset(start: (Translate(
            intent: intent,
            channels: channels,
            kit: kit
        ) with {
            Pointer = pointer,
        }));

        for (var index = (m_stepEdges.Count - 1); (index >= 0); index--) {
            var edge = m_stepEdges[index];
            var after = ((index == 0)
                ? end[edge.Ordinal]
                : AfterEdge(edges: m_stepEdges, index: index, end: in end)
            );

            intent = intent.WithChannel(
                ordinal: edge.Ordinal,
                value: after
            );
            m_applicationTimeline.Add(
                offsetTicks: edge.OffsetTicks,
                pad: (Translate(
                    intent: intent,
                    channels: channels,
                    kit: kit
                ) with {
                    Pointer = pointer,
                })
            );
        }

        return (m_applicationTimeline.Changes.Length != 0);
    }
    // The level a channel holds after the edge at `index` (the list is newest first): the level the channel's next
    // later edge walks back to, or the tick's folded level when the edge is the channel's last.
    private static FixedQ4816 AfterEdge(List<(ulong OffsetTicks, int Ordinal, FixedQ4816 Before)> edges, int index, in PlayerIntent end) {
        for (var later = (index - 1); (later >= 0); later--) {
            if (edges[later].Ordinal == edges[index].Ordinal) {
                return edges[later].Before;
            }
        }

        return end[edges[index].Ordinal];
    }
    // The raw level an axis held before a sample: the channel's previous sample in the same step, or the sample's own
    // when it is the step's first on that channel, which then holds from the tick's start.
    private static long PreviousSample(WorldInputOwner owner, int before, ushort channel, ulong tick, long own) {
        for (var index = (before - 1); (index >= 0); index--) {
            var record = owner.Record(index: index);

            if (record.Admission.Tick != tick) {
                break;
            }
            if (
                (record.Epoch == owner.Epoch) &&
                (record.Event.Channel == channel) &&
                (record.Event.Kind == WorldInputEventKind.AxisSample)
            ) {
                return record.Event.RawValue;
            }
        }

        return own;
    }
    /// <summary>Returns where a pointer ray aims a screen's light gun, mapped in fixed point from the live document's
    /// screen row alone through <see cref="WorldScreenMappings.Normalized"/>, the mapping the <c>$pointer:</c> rule read
    /// runs: the hit's source-normalized fractions while the ray lands on the source, and <see cref="MachinePointer.Off"/>
    /// for no ray, a miss, the bezel, a screen the document does not declare, or a screen whose route input is not
    /// <see cref="SourceDestination.Simulation"/>.</summary>
    /// <param name="screenIndex">The engine screen index.</param>
    /// <param name="ray">The applied body's pointer ray this tick, or <see langword="null"/> for none.</param>
    /// <returns>The light gun's aim.</returns>
    public MachinePointer Aim(int screenIndex, SourceRay? ray) => AimThrough(
        mapping: PolicyOf(screenIndex: screenIndex)?.Aim,
        ray: ray
    );

    // Maps a pointer ray through a screen's light-gun mapping (ScreenPolicy.Aim); off for no mapping, no ray, or a hit
    // off the source.
    private static MachinePointer AimThrough(SourceMapping? mapping, SourceRay? ray) {
        if (
            (mapping is not { } normalized) ||
            (ray is not { } pointer)
        ) {
            return MachinePointer.Off;
        }

        var hit = normalized.MapRay(ray: pointer);

        return (hit.IsOnSource
            ? new MachinePointer(
                x: checked((ushort)hit.Coordinate.X.Value),
                y: checked((ushort)hit.Coordinate.Y.Value)
            )
            : MachinePointer.Off
        );
    }

    /// <summary>Returns the read-only twin of <see cref="Dissolve"/>: computes the identical outcome without
    /// mutating anything. The client submits <see cref="WorldCommand.DissolveControl"/> for the actual
    /// (server-authoritative) mutation regardless of what this reports — the command's own apply re-derives the same
    /// decision from the same state, since nothing can intervene between a local peek and its
    /// immediately-following submit over loopback — but the client needs this ahead of time to format its console
    /// echo and decide whether to drop its own client-side held device state.</summary>
    /// <param name="entityIndex">The 0-based entity index.</param>
    /// <param name="actingPrincipal">The principal asking to dissolve.</param>
    /// <param name="targetPrincipal">The identity whose set would be dissolved.</param>
    /// <returns>The outcome dissolving would produce.</returns>
    public ControlOutcome PeekDissolve(int entityIndex, Principal actingPrincipal, Principal targetPrincipal) =>
        ResolveDissolve(
            actingPrincipal: actingPrincipal,
            apply: false,
            entityIndex: entityIndex,
            targetPrincipal: targetPrincipal
        );
    /// <summary>Returns this tick's merged pad for one port of <paramref name="screenIndex"/>, the image
    /// <see cref="FoldTick"/> hands the screen's machine on that port — the <c>screen.state</c> read-back of what the
    /// machine receives.</summary>
    /// <param name="screenIndex">The engine screen index.</param>
    /// <param name="port">The seated port, one of <see cref="SeatPorts"/>, or <see langword="null"/> for a route naming
    /// no ports.</param>
    /// <returns>The merged pad, or <see langword="null"/> when no application reaches that port this tick.</returns>
    public MachinePadState? PadOn(int screenIndex, string? port = null) => (m_screenPads.TryGetValue(
        key: (screenIndex, port),
        value: out var pad
    )
        ? pad
        : null
    );
    /// <summary>Returns where this tick's merged pads aim <paramref name="screenIndex"/>'s light gun — the
    /// <c>screen.state</c> read-back of <see cref="FoldTick"/>'s aim: the first seated port's aim that lands on the
    /// source, in the route's port order.</summary>
    /// <param name="screenIndex">The engine screen index.</param>
    /// <returns>The aim, or <see cref="MachinePointer.Off"/> when no application on the screen aims at its source this
    /// tick.</returns>
    public MachinePointer PointerOn(int screenIndex) {
        if (SeatPorts(screenIndex: screenIndex) is { Count: > 0 } ports) {
            foreach (var port in ports) {
                if ((PadOn(port: port, screenIndex: screenIndex) is { } seated) && seated.Pointer.OnScreen) {
                    return seated.Pointer;
                }
            }
            return MachinePointer.Off;
        }
        return ((PadOn(screenIndex: screenIndex) is { } pad)
            ? pad.Pointer
            : MachinePointer.Off
        );
    }
    /// <summary>Returns the machine input ports <paramref name="screenIndex"/>'s live route seats players on, in seat
    /// order (<see cref="WorldScreenRoute.Ports"/>).</summary>
    /// <param name="screenIndex">The engine screen index.</param>
    /// <returns>The ports, or <see langword="null"/> for a route naming none or a screen the document does not
    /// declare.</returns>
    public IReadOnlyList<string>? SeatPorts(int screenIndex) => PolicyOf(screenIndex: screenIndex)?.Ports;
    /// <summary>Returns every entity currently applied to <paramref name="screenIndex"/>, reported as 1-based display
    /// numbers (1..128, matching the <c>player.*</c> verb convention — a Seat/Peer principal's
    /// <see cref="Principal.Index"/> plus one) alongside whether the application captures it (its avatar idle,
    /// the classic engage) or mirrors it (its avatar still driving) and the port it is seated on, in ascending display
    /// order. Prunes any set that no longer resolves to a live body.</summary>
    /// <param name="screenIndex">The engine screen index.</param>
    /// <returns>The applied entities' display indices, capture policy and seated port (<see langword="null"/> for a
    /// route naming no ports).</returns>
    public IReadOnlyList<(int Display, bool Capture, string? Port)> PlayersOn(int screenIndex) {
        var players = new List<(int Display, bool Capture, string? Port)>();
        var target = GrantSubject.Screen(index: screenIndex);
        var ports = SeatPorts(screenIndex: screenIndex);

        m_grants.CollectApplicationHolders(
            into: m_holderScratch,
            target: target
        );
        m_staleScratch.Clear();

        foreach (var principal in m_holderScratch) {
            if (Body(index: principal.Index) is not null) {
                var applications = m_grants.Applications(principal: principal);

                players.Add(item: ((principal.Index + 1), !HoldsOwnBody(
                    applications: applications,
                    bodyIndex: principal.Index
                ), SeatPort(held: HeldPort(applications: applications, target: target), ports: ports)));
            } else {
                m_staleScratch.Add(item: principal);
            }
        }

        m_holderScratch.Clear();
        PruneStale();
        players.Sort(comparison: static (a, b) => a.Display.CompareTo(value: b.Display));
        return players;
    }
    /// <summary>Determines whether <paramref name="screenIndex"/> has a seat free for one more engager, and which port
    /// it takes: the first of the route's <see cref="WorldScreenRoute.Ports"/> no live occupant other than
    /// <paramref name="except"/> is seated on, or, for a route naming no ports, the machine's sole port while no other
    /// live occupant holds the screen. The context button offers only a screen with a free seat; an engage by name
    /// onto a full screen shares the first port.</summary>
    /// <param name="screenIndex">The engine screen index.</param>
    /// <param name="except">The principal asking, whose own application on the screen (if any) holds no seat against
    /// it.</param>
    /// <param name="port">The free port, or the route's first port when none is free; <see langword="null"/> for a
    /// route naming no ports.</param>
    /// <returns><see langword="true"/> when a seat is free.</returns>
    public bool TryFreeSeat(int screenIndex, Principal except, out string? port) {
        var target = GrantSubject.Screen(index: screenIndex);
        var ports = SeatPorts(screenIndex: screenIndex);

        m_grants.CollectApplicationHolders(
            into: m_holderScratch,
            target: target
        );

        try {
            if (ports is not { Count: > 0 }) {
                port = null;

                foreach (var holder in m_holderScratch) {
                    if ((holder != except) && (Body(index: holder.Index) is not null)) {
                        return false;
                    }
                }
                return true;
            }

            foreach (var candidate in ports) {
                var held = false;

                foreach (var holder in m_holderScratch) {
                    if (
                        (holder != except) &&
                        (Body(index: holder.Index) is not null) &&
                        string.Equals(
                            a: SeatPort(held: HeldPort(applications: m_grants.Applications(principal: holder), target: target), ports: ports),
                            b: candidate,
                            comparisonType: StringComparison.Ordinal
                        )
                    ) {
                        held = true;

                        break;
                    }
                }
                if (!held) {
                    port = candidate;

                    return true;
                }
            }

            port = ports[0];

            return false;
        } finally {
            m_holderScratch.Clear();
        }
    }
    // The port an application set holds on a screen target, or null when it holds none there.
    private static string? HeldPort(IReadOnlyList<ControlApplication> applications, GrantSubject target) {
        for (var index = 0; (index < applications.Count); index++) {
            if (applications[index].Target == target) {
                return applications[index].Port;
            }
        }
        return null;
    }
    // The port an application seated on `held` drives under the route's live ports: its own while the route still names
    // it, else the route's first port (a live edit renamed or dropped it), or null for a route naming no ports.
    private static string? SeatPort(IReadOnlyList<string>? ports, string? held) {
        if (ports is not { Count: > 0 }) {
            return null;
        }
        return (((held is not null) && StringLists.Holds(items: ports, value: held))
            ? held
            : ports[0]
        );
    }

    /// <summary>Translates a resolved <see cref="PlayerIntent"/> to a neutral standard-controller image through
    /// <paramref name="kit"/>'s compiled <see cref="WorldKit.Pad"/>. An absent or empty map forwards no input. Analog channels are
    /// canonicalized for their destination element: stick axes to -1..1 and triggers to 0..1. Digital elements
    /// compare the RAW fixed-point value against <see cref="WorldChannelTable.DefaultBinaryThreshold"/>, never a
    /// float round-trip.</summary>
    /// <param name="intent">The resolved (and reach-masked) intent to translate.</param>
    /// <param name="kit">The application's kit name, or <see langword="null"/> for a neutral pad.</param>
    /// <param name="channels">The source owner's current input mapping.</param>
    /// <returns>The controller image the intent presses.</returns>
    public MachinePadState Translate(PlayerIntent intent, string? kit, WorldChannelTable channels) {
        var table = PadOf(channels: channels, kit: kit);
        var buttons = MachineButtons.None;
        var leftStick = Vector2.Zero;
        var rightStick = Vector2.Zero;
        var leftTrigger = 0f;
        var rightTrigger = 0f;

        for (var ordinal = 0; (ordinal < table.Length); ordinal++) {
            if (table[ordinal] is not { } element) {
                continue;
            }

            var raw = intent[ordinal];

            switch (element) {
                case WorldPadElement.LeftStickX: leftStick.X = StickValue(raw: raw); break;
                case WorldPadElement.LeftStickY: leftStick.Y = StickValue(raw: raw); break;
                case WorldPadElement.RightStickX: rightStick.X = StickValue(raw: raw); break;
                case WorldPadElement.RightStickY: rightStick.Y = StickValue(raw: raw); break;
                case WorldPadElement.LeftTrigger: leftTrigger = TriggerValue(raw: raw); break;
                case WorldPadElement.RightTrigger: rightTrigger = TriggerValue(raw: raw); break;
                default:
                    if (raw >= WorldChannelTable.DefaultBinaryThreshold) {
                        buttons |= ButtonBit(element: element);
                    }

                    break;
            }
        }

        return new MachinePadState(
            Buttons: buttons,
            LeftStick: leftStick,
            RightStick: rightStick,
            LeftTrigger: leftTrigger,
            RightTrigger: rightTrigger
        );
    }

    /// <summary>Initializes the application fold over the population (up to bodies 0..4095) and the one grant table the
    /// sets live in.</summary>
    /// <param name="population">The entity table, whose live channel table each policy compiles against.</param>
    /// <param name="grants">The capability table's view (application set reads/writes plus the Control-over-target check).</param>
    /// <param name="definition">Reads the live world definition: each screen's application policy (channel reach, pad
    /// kit) and each kit's pad map whenever a fold or a compose needs them, compiled again only after a live edit
    /// replaces the row or the channel table.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    public WorldEngagement(WorldPopulation population, IWorldGrantsView grants, Func<WorldDefinition> definition) {
        ArgumentNullException.ThrowIfNull(argument: population);
        ArgumentNullException.ThrowIfNull(argument: grants);
        ArgumentNullException.ThrowIfNull(argument: definition);

        m_population = population;
        m_grants = grants;
        m_definition = definition;
    }

    /// <summary>Returns an application as the fold delivers it now: a screen member carries its screen's live policy
    /// (the reach and pad kit the document's row authors today, and the port its seat drives under the row's ports, which
    /// <see cref="FoldTick"/> reads), not the policy it recorded at compose; any other member, or a screen the document
    /// no longer declares, is returned as held.</summary>
    /// <param name="application">A member of an application set.</param>
    /// <returns>The member with the policy the fold applies.</returns>
    public ControlApplication Live(ControlApplication application) =>
        (((application.Target.Kind == GrantSubjectKind.Screen) && (PolicyOf(screenIndex: application.Target.Value) is { } policy))
            ? (application with {
                Kit = policy.Kit,
                Port = SeatPort(held: application.Port, ports: policy.Ports),
                Reach = policy.Reach,
            })
            : application);

    // Indexes the live definition's screen and kit rows by index and name, each again only when its own section object
    // has changed: only a screen or kit mutation (or a reload) replaces those, while every other install, a state
    // publication included, carries them over, so a steady tick indexes nothing. The first row of an index or name wins,
    // as a scan would find it. A screen or kit the new section no longer declares leaves the policy cache, so live
    // edits that rename or remove rows never grow it (removing while enumerating a Dictionary's keys is allowed).
    private void IndexRows() {
        var definition = m_definition();

        if (!ReferenceEquals(
            objA: definition.ScreensRaw,
            objB: m_indexedScreens
        )) {
            m_indexedScreens = definition.ScreensRaw;
            m_screenRows.Clear();

            var screens = definition.ScreenFrames;

            for (var index = 0; (index < screens.Count); index++) {
                _ = m_screenRows.TryAdd(
                    key: screens[index].Index,
                    value: screens[index]
                );
            }
            foreach (var screenIndex in m_screenPolicies.Keys) {
                if (!m_screenRows.ContainsKey(key: screenIndex)) {
                    _ = m_screenPolicies.Remove(key: screenIndex);
                }
            }
        }
        if (!ReferenceEquals(
            objA: definition.KitsRaw,
            objB: m_indexedKits
        )) {
            m_indexedKits = definition.KitsRaw;
            m_kitRows.Clear();

            var kits = definition.Kits;

            for (var index = 0; (index < kits.Count); index++) {
                _ = m_kitRows.TryAdd(
                    key: kits[index].Name,
                    value: kits[index]
                );
            }
            foreach (var kitName in m_kitPads.Keys) {
                if (!m_kitRows.ContainsKey(key: kitName.Name)) {
                    _ = m_kitPads.Remove(key: kitName);
                }
            }
        }
    }
    /// <summary>Returns the name the live definition's screen at an index carries (<see cref="WorldScreen.Name"/>), the
    /// stable subject a grant names it by, read from the per-definition screen index without allocating.</summary>
    /// <param name="screenIndex">The engine screen index.</param>
    /// <returns>The name, or <see langword="null"/> when no screen stands at the index or it carries none.</returns>
    public string? ScreenName(int screenIndex) {
        IndexRows();

        return (m_screenRows.TryGetValue(key: screenIndex, value: out var screen) ? screen.Name : null);
    }
    // A screen's application policy from the live definition's row for that index, compiled once per row object; null
    // when the definition declares no screen at that index. Allocates nothing once the row's entry is compiled.
    private ScreenPolicy? PolicyOf(int screenIndex) {
        IndexRows();

        if (!m_screenRows.TryGetValue(
            key: screenIndex,
            value: out var screen
        )) {
            return null;
        }

        if (
            m_screenPolicies.TryGetValue(
                key: screenIndex,
                value: out var cached
            ) &&
            ReferenceEquals(
                objA: cached.Row,
                objB: screen
            )
        ) {
            return cached.Policy;
        }

        var mapping = ((screen.Route.Input == SourceDestination.Simulation)
            ? WorldScreenMappings.Normalized(screen: screen)
            : null
        );
        var policy = new ScreenPolicy(
            Aim: ((mapping?.TryValidate(refusal: out _) ?? false)
                ? mapping
                : null
            ),
            Kit: screen.Route.Kit,
            Ports: screen.Route.Ports,
            Reach: ((screen.Route.Channels is { Count: > 0 } names) ? new WorldChannelSelection(names) : null)
        );

        m_screenPolicies[screenIndex] = (screen, policy);

        return policy;
    }
    // A kit's authored pad map, compiled once per live row and channel table.
    private WorldPadElement?[] PadOf(string? kit, WorldChannelTable channels) {
        if (!ReferenceEquals(objA: m_padCatalog, objB: m_population.InputCatalog)) {
            m_padCatalog = m_population.InputCatalog;
            m_kitPads.Clear();
        }
        if (kit is not { Length: > 0 } name) {
            return [];
        }

        IndexRows();

        if (
            !m_kitRows.TryGetValue(
                key: name,
                value: out var row
            ) ||
            (row.PadRaw is not { Count: > 0 })
        ) {
            return [];
        }

        if (
            m_kitPads.TryGetValue(
                key: (name, channels),
                value: out var cached
            ) &&
            ReferenceEquals(
                objA: cached.Row,
                objB: row
            )
        ) {
            return cached.Pad;
        }

        var pad = CompilePad(
            channels: channels,
            pad: row.Pad
        );

        m_kitPads[(name, channels)] = (row, pad);

        return pad;
    }

    /// <summary>Gets this tick's body-target contributions — <see cref="WorldServer.Step"/> drains this right after
    /// <see cref="FoldTick"/> and queues its derived fold for the next tick's
    /// drain, landing in <see cref="WorldTick.StageContribution"/> under the same Drive-over-body check every
    /// co-driving seat or addon contribution passes through — possession is Drive-over-body plus this application,
    /// never a second authority path.</summary>
    public IReadOnlyList<BodyRouteContribution> BodyContributions => m_bodyContributions;

    /// <summary>Releases derived scratch after the tick has queued every target fold.</summary>
    internal void CompleteBodyRouting() => m_bodyContributions.Clear();
}
/// <summary>One body-target application's per-tick contribution — <see cref="WorldEngagement.FoldTick"/>'s output for
/// a possession/co-drive member, drained by <see cref="WorldServer.Step"/> right after
/// <see cref="WorldEngagement.FoldTick"/> and queued as derived input for the target's next tick.</summary>
/// <param name="SourceBody">The body whose already composed input is routed.</param>
/// <param name="TargetBody">The 0-based entity index the contribution targets.</param>
/// <param name="Principal">The applying principal — the contribution's acting identity (still checked for Drive over
/// <paramref name="TargetBody"/> at delivery; an application alone never grants Drive).</param>
/// <param name="Intent">The reach-masked intent to contribute.</param>
public readonly record struct BodyRouteContribution(int SourceBody, int TargetBody, Principal Principal, PlayerIntent Intent);

/// <summary>A screen's engagement policy as its row authors it: the pad kit its applications translate through, the
/// channels they reach, and the mapping its light gun aims through.</summary>
/// <param name="Aim">The row's source-normalized mapping (<see cref="WorldScreenMappings.Normalized"/>), the one the
/// <c>$pointer:</c> rule read maps through, or <see langword="null"/> for a screen whose route input is not
/// <see cref="SourceDestination.Simulation"/> or that maps no ray.</param>
/// <param name="Kit">The route's <see cref="WorldScreenRoute.Kit"/>, or <see langword="null"/> for the engine default.</param>
/// <param name="Reach">The logical names from the route's <see cref="WorldScreenRoute.Channels"/>, or null for all.</param>
/// <param name="Ports">The route's <see cref="WorldScreenRoute.Ports"/>, the ports its seats drive in seat order, or null for none.</param>
internal readonly record struct ScreenPolicy(SourceMapping? Aim, string? Kit, WorldChannelSelection? Reach, IReadOnlyList<string>? Ports);
