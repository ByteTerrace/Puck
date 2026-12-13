using System.Collections.Concurrent;

namespace Puck.Commands;

/// <summary>
/// A stateful <see cref="IInputBindings"/> that resolves each signal against the page its slot's active group and
/// held modifier chord select, and fires the group's command-meaning chord rows as synthesized edges
/// (<see cref="IChordEdgeSource"/>). It sits exactly where a flat table sits today — inside the
/// <see cref="InputRouter"/>'s deterministic pre-snapshot fold — so recorded <see cref="CommandSnapshot"/>s
/// already contain chord-resolved commands and replay never re-resolves a binding.
/// </summary>
/// <remarks>
/// <para>The settled per-signal order when a signal drives a declared modifier: (1) the tracker advances (the
/// held order updates); (2) the active page re-resolves — the deepest page row whose chord is a press-order
/// prefix of the held order (a page flip happens here); (3) chord-command transitions synthesize edges — first
/// the releases of broken armed rows, then the presses of rows the new held order completes exactly; (4) the
/// active page's row activators see the signal, whether or not a command chord just claimed it (a
/// <see cref="BindingActivatorMode.Tapped"/> sequence must observe wrong input to abandon itself); (5) the
/// signal's own source lookup resolves against the post-flip page. So a page under a deeper command chord
/// (<c>[lt]</c> page beneath a <c>[lt, rt]</c> command) flips first and fires second, and the pass-through stays
/// coherent: sources keep answering through the deepest page row while the command chord is held.</para>
/// <para>Two latches make transitions safe:</para>
/// <list type="bullet">
/// <item><description>A source press latches the binding list it resolved, and the matching release resolves to
/// that same list across page flips and across active-group switches that keep the binding; a context change drops
/// only latches and armed chord rows whose bindings the new group no longer carries, while keeping the chord tracker
/// intact.</description></item>
/// <item><description>A completed command chord stays armed until any member releases, or until a group switch moves
/// into a context that no longer binds that chord — its release edge always fires against the row that
/// pressed.</description></item>
/// </list>
/// All state mutates on the router's single snapshot thread; only the two published references cross threads — the
/// <see cref="BindingPageView"/> the render-side UI reads via <see cref="ViewFor"/>, and the
/// <see cref="BindingWheelView"/> the radial presenter reads via <see cref="WheelFor"/>. Both readers are
/// non-mutating and answer from the currently-loaded profile alone, so neither can create slot state or observe a
/// row index left over from a profile that has since been replaced.
/// </remarks>
public sealed class PagedInputBindings : IInputBindings, IChordEdgeSource, IInputBindingsReloadSource {
    // Requested group names by slot — kept OUTSIDE the slot states so a Reload (which drops every state) re-applies
    // each slot's mode to the new profile instead of silently falling back to the default group.
    private readonly ConcurrentDictionary<int, string> m_requestedGroups = new();
    private readonly ConcurrentDictionary<int, SlotState> m_slots = new();
    // A Tapped row activator's deferred release (see DrainScheduledEdges) — populated during THIS tick's signal
    // processing, drained on the NEXT tick's call, before it folds its own due signals. The list is retained across
    // drains; the next scheduled edge clears the already-consumed contents before appending a fresh batch.
    private readonly List<(int Slot, BindingChordEdge Edge)> m_scheduledEdges = [];

    private volatile CompiledBindingProfile m_profile;

    /// <summary>The complete source contract of the current compiled profile, independent of the active page.</summary>
    public IReadOnlyList<BindingSourceContract> Sources => m_profile.Sources;

    private bool m_scheduledEdgesPending;

    event Action<int>? IInputBindingsReloadSource.ContextChanged {
        add => ContextChanged += value;
        remove => ContextChanged -= value;
    }
    event Action<int?> IInputBindingsReloadSource.Reloading {
        add => Reloading += value;
        remove => Reloading -= value;
    }

    private event Action<int>? ContextChanged;
    private event Action<int?>? Reloading;

    private sealed class SlotState {
        // One RowActivatorTracker per compiled activator entry (CompiledActivatorEntry.ActivatorIndex), lazily
        // instantiated on first use. Sized once at slot creation — see CompiledBindingProfile.ActivatorCount.
        public required RowActivatorTracker?[] ActivatorTrackers { get; init; }
        public required bool[] ArmedRows { get; init; }
        // The sources whose press COMPLETED a command chord they are a member of, and which that chord therefore
        // owns: the page's own binding for that source does not also resolve, and neither does its release. A
        // source whose RELEASE merely left some other row satisfied is never listed here — that row does not
        // contain it, so its authored release still resolves. Cleared as each source releases — where a release is
        // an explicit Completed/Canceled edge OR an inactive sample, because a continuous producer has only the
        // latter to report one with (see Resolve).
        public required HashSet<string> ChordConsumed { get; init; }
        public required Dictionary<string, IReadOnlyList<CommandBinding>> Latches { get; init; }
        public required CompiledBindingProfile Profile { get; init; }
        public required BindingChordTracker Tracker { get; init; }

        public int GroupIndex;
        public int PageRowIndex;
        public int PendingEdgeCount;
        public BindingChordEdge[] PendingEdges;
        public volatile BindingPageView View;
        // Published beside View, for the same reason and under the same rule: the radial presenter reads it off the
        // render thread, so the active page's wheel is a volatile snapshot rather than a re-derivation from the
        // (thread-confined) page row index.
        public volatile BindingWheelView? Wheel;

        public SlotState() {
            PendingEdges = new BindingChordEdge[4];
            View = null!;
        }
    }

    /// <summary>Initializes a new instance of the <see cref="PagedInputBindings"/> class.</summary>
    /// <param name="profile">The compiled profile to resolve against.</param>
    /// <exception cref="ArgumentNullException"><paramref name="profile"/> is <see langword="null"/>.</exception>
    public PagedInputBindings(CompiledBindingProfile profile) {
        ArgumentNullException.ThrowIfNull(profile);

        m_profile = profile;
    }

    private static void AppendEdge(SlotState state, in BindingChordEdge edge) {
        if (state.PendingEdgeCount == state.PendingEdges.Length) {
            Array.Resize(
                array: ref state.PendingEdges,
                newSize: (state.PendingEdges.Length * 2)
            );
        }

        state.PendingEdges[state.PendingEdgeCount++] = edge;
    }
    private void AppendScheduledEdge(int slot, in BindingChordEdge edge) {
        if (!m_scheduledEdgesPending) {
            m_scheduledEdges.Clear();
            m_scheduledEdgesPending = true;
        }

        m_scheduledEdges.Add(item: (slot, edge));
    }
    // Evaluates the ACTIVE page's row activators against one signal, synthesizing chord-style edges (drained the
    // same way a group-level command chord's are — see DrainChordEdges) on a Held gate open/close. A Tapped
    // completion is a PULSE: the press edge fires NOW, but the release is SCHEDULED for the next tick
    // (DrainScheduledEdges) rather than firing in the same batch — a same-tick press+release pair is invisible to
    // a downstream reader (a channel's held state, sampled once between ticks) that never observes the moment in
    // between, which would make a completed tap either never fire or — worse, if the release's Dispatch ever went
    // true without the deferral — never actually clear (see BindingProfile's DispatchRelease remarks).
    private void ApplyRowActivators(int slot, SlotState state, in InputSignal signal) {
        var activators = state.Profile.ActivatorsOf(rowIndex: state.PageRowIndex);

        if (activators.Count == 0) {
            return;
        }

        for (var activatorIndex = 0; (activatorIndex < activators.Count); activatorIndex++) {
            var activatorEntry = activators[activatorIndex];
            var tracker = (state.ActivatorTrackers[activatorEntry.ActivatorIndex] ??= new RowActivatorTracker(activator: activatorEntry.Activator));
            var transition = tracker.Apply(signal: in signal);

            switch (transition) {
                case RowActivatorTransition.Opened:
                    AppendEdge(
                        state: state,
                        edge: new BindingChordEdge(
                            Command: activatorEntry.Edge.Command,
                            Source: activatorEntry.Edge.Source,
                            Dispatch: true,
                            DispatchRelease: activatorEntry.Edge.DispatchRelease,
                            Mode: activatorEntry.Edge.Mode,
                            Phase: CommandPhase.Started,
                            Value: activatorEntry.Edge.PressValue,
                            Text: activatorEntry.Edge.Text
                        )
                    );
                    break;
                case RowActivatorTransition.Closed:
                    if (activatorEntry.Edge.Mode == BindingEntryMode.Toggle) {
                        break;
                    }
                    AppendEdge(
                        state: state,
                        edge: new BindingChordEdge(
                            Command: activatorEntry.Edge.Command,
                            Source: activatorEntry.Edge.Source,
                            Dispatch: activatorEntry.Edge.DispatchRelease,
                            Mode: activatorEntry.Edge.Mode,
                            Phase: CommandPhase.Completed,
                            Value: activatorEntry.Edge.ReleaseValue
                        )
                    );
                    break;
                case RowActivatorTransition.Completed:
                    if (activatorEntry.Edge.Mode == BindingEntryMode.Toggle) {
                        AppendEdge(
                            state: state,
                            edge: new BindingChordEdge(
                                Command: activatorEntry.Edge.Command,
                                Source: activatorEntry.Edge.Source,
                                Dispatch: true,
                                DispatchRelease: activatorEntry.Edge.DispatchRelease,
                                Mode: BindingEntryMode.Toggle,
                                Phase: CommandPhase.Started,
                                Value: activatorEntry.Edge.PressValue,
                                Text: activatorEntry.Edge.Text
                            )
                        );
                        break;
                    }
                    AppendEdge(
                        state: state,
                        edge: new BindingChordEdge(
                        Command: activatorEntry.Edge.Command,
                        Source: activatorEntry.Edge.Source,
                        Dispatch: true,
                        Phase: CommandPhase.Started,
                        Value: activatorEntry.Edge.PressValue,
                        Text: activatorEntry.Edge.Text,
                        // MOMENTARY: its own release is already scheduled one tick below — marking THIS edge held
                        // too would make the tick the scheduled release lands on ALSO carry a stale, non-dispatching
                        // re-assertion of the press (harmless to a dispatch-gated reader, but not the clean single-
                        // entry pulse a tap is supposed to produce).
                        Momentary: true,
                        DispatchRelease: activatorEntry.Edge.DispatchRelease
                    )
                    );
                    AppendScheduledEdge(
                        slot: slot,
                        edge: new BindingChordEdge(
                            Command: activatorEntry.Edge.Command,
                            Source: activatorEntry.Edge.Source,
                            Dispatch: activatorEntry.Edge.DispatchRelease,
                            // MOMENTARY, on the release too: it discharges the obligation the press above created
                            // and nothing more. A chord row may name this same destination, and that hold's own
                            // release is a different physical control's to deliver.
                            Momentary: true,
                            Phase: CommandPhase.Completed,
                            Value: activatorEntry.Edge.ReleaseValue
                        )
                    );
                    break;
                case RowActivatorTransition.None:
                default:
                    break;
            }
        }
    }
    private static void Publish(SlotState state) {
        state.View = state.Profile.ViewOf(rowIndex: state.PageRowIndex);
        state.Wheel = state.Profile.WheelOfRow(rowIndex: state.PageRowIndex);
    }
    // Prunes armed command chords and press latches whose bindings the slot's new active group no longer carries.
    // Still-bound holds keep their latches and armed rows intact so their later releases resolve cleanly; unbound
    // ones are cancelled by InputRouter on ContextChanged and dropped here so their later physical releases cannot
    // emit duplicate completions or fire stale bindings.
    private static void PruneForActiveGroup(SlotState state) {
        var profile = state.Profile;
        var groupIndex = state.GroupIndex;

        for (var rowIndex = 0; (rowIndex < state.ArmedRows.Length); rowIndex++) {
            if (!state.ArmedRows[rowIndex]) {
                continue;
            }

            var command = profile.RowAt(rowIndex: rowIndex).Command!;

            if (!profile.GroupBinds(groupIndex: groupIndex, source: command.Source, command: command.Command)) {
                state.ArmedRows[rowIndex] = false;
            }
        }

        if (state.Latches.Count == 0) {
            return;
        }

        List<string>? removedLatches = null;
        List<(string Source, IReadOnlyList<CommandBinding> Surviving)>? updatedLatches = null;

        foreach (var (source, bindings) in state.Latches) {
            var retainedCount = 0;

            for (var index = 0; (index < bindings.Count); index++) {
                var binding = bindings[index];
                var ownerSource = ((binding.Mode == BindingEntryMode.Toggle)
                    ? BindingSourceIdentity.ForCommand(command: binding.Command, mode: BindingEntryMode.Toggle)
                    : source);

                if (profile.GroupBinds(groupIndex: groupIndex, source: ownerSource, command: binding.Command)) {
                    retainedCount++;
                }
            }

            if (retainedCount == bindings.Count) {
                continue;
            }

            if (retainedCount == 0) {
                (removedLatches ??= []).Add(item: source);

                continue;
            }

            var surviving = new CommandBinding[retainedCount];
            var write = 0;

            for (var index = 0; (index < bindings.Count); index++) {
                var binding = bindings[index];
                var ownerSource = ((binding.Mode == BindingEntryMode.Toggle)
                    ? BindingSourceIdentity.ForCommand(command: binding.Command, mode: BindingEntryMode.Toggle)
                    : source);

                if (profile.GroupBinds(groupIndex: groupIndex, source: ownerSource, command: binding.Command)) {
                    surviving[write++] = binding;
                }
            }

            (updatedLatches ??= []).Add(item: (source, surviving));
        }

        if (removedLatches is not null) {
            for (var index = 0; (index < removedLatches.Count); index++) {
                _ = state.Latches.Remove(key: removedLatches[index]);
            }
        }

        if (updatedLatches is not null) {
            for (var index = 0; (index < updatedLatches.Count); index++) {
                var (source, surviving) = updatedLatches[index];

                state.Latches[source] = surviving;
            }
        }
    }
    // Abandons a page's in-flight activator progress when it stops being the active page (see SyncChordState,
    // SetActiveGroup, Reset) — a partial Held/Tapped sequence must not silently complete after the player has
    // moved to a different page.
    private static void ResetActivatorTrackers(SlotState state, int pageRowIndex) {
        var activators = state.Profile.ActivatorsOf(rowIndex: pageRowIndex);

        // Indexed, like ApplyRowActivators: a page flip runs this on the snapshot thread and an IReadOnlyList
        // foreach would box an enumerator every time.
        for (var activatorIndex = 0; (activatorIndex < activators.Count); activatorIndex++) {
            state.ActivatorTrackers[activators[activatorIndex].ActivatorIndex]?.Reset();
        }
    }
    // Releases one slot's chord, latches, armed rows, activator progress, and undrained edges, and republishes its
    // group's resting page — everything Reset(int) and ResetAll do to a slot, minus the scheduled-edge bookkeeping
    // each of them owns differently.
    private static void ResetState(SlotState state) {
        state.ChordConsumed.Clear();
        state.Latches.Clear();
        state.Tracker.Reset();
        Array.Clear(array: state.ArmedRows);

        foreach (var tracker in state.ActivatorTrackers) {
            tracker?.Reset();
        }

        state.PendingEdgeCount = 0;
        state.PageRowIndex = state.Profile.RestingRowOf(groupIndex: state.GroupIndex);
        Publish(state: state);
    }
    // Re-resolves and publishes the page selected by the slot's current group and held order. A page flip abandons
    // the outgoing row activators' partial progress before the new view becomes visible.
    private static void ResolveAndPublishPage(SlotState state) {
        var previousPageRowIndex = state.PageRowIndex;

        state.PageRowIndex = state.Profile.PageRowOf(
            groupIndex: state.GroupIndex,
            heldOrder: state.Tracker.HeldOrder
        );

        if (previousPageRowIndex != state.PageRowIndex) {
            ResetActivatorTrackers(
                pageRowIndex: previousPageRowIndex,
                state: state
            );
        }

        Publish(state: state);
    }
    private int ResolveGroupIndex(CompiledBindingProfile profile, int slot) {
        return ((m_requestedGroups.TryGetValue(
            key: slot,
            value: out var requested
        ) && profile.TryGetGroup(
            group: requested,
            groupIndex: out var groupIndex
        ))
            ? groupIndex
            : profile.DefaultGroupIndex
        );
    }
    private SlotState StateFor(int slot) {
        var profile = m_profile;

        if (
            m_slots.TryGetValue(
            key: slot,
            value: out var state
        ) &&
            ReferenceEquals(
            objA: state.Profile,
            objB: profile
        )
        ) {
            return state;
        }

        var groupIndex = ResolveGroupIndex(
            profile: profile,
            slot: slot
        );
        var created = new SlotState {
            ActivatorTrackers = new RowActivatorTracker?[profile.ActivatorCount],
            ArmedRows = new bool[profile.RowCount],
            GroupIndex = groupIndex,
            Latches = new Dictionary<string, IReadOnlyList<CommandBinding>>(comparer: StringComparer.OrdinalIgnoreCase),
            ChordConsumed = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase),
            PageRowIndex = profile.RestingRowOf(groupIndex: groupIndex),
            Profile = profile,
            Tracker = new BindingChordTracker(profile: profile),
        };

        Publish(state: created);
        m_slots[slot] = created;

        return created;
    }
    // Recompute a slot's chord-derived state after a tracker change: the deepest-page resolution, the published
    // view, and the command-row transition edges (releases of broken armed rows first, then fresh completions).
    // Returns whether a row that fired on this signal counts signalModifierIndex among its members — only then does
    // the chord own the signal, so the source's own page binding does not also resolve (the most specific match
    // wins: a chord's command runs, and the page's own binding for that source does not).
    //
    // Membership is the whole test, and it is exact: CompiledBindingProfile.Completes only demands that the down set
    // equal the row's members, so a modifier RELEASE can leave a SHORTER row exactly satisfied ([left, right] breaks,
    // [right] completes). That row's press edge is real and still fires — but it does not contain the released
    // source, so the release must go on to resolve the source's own authored binding instead of being swallowed as
    // "consumed by a chord". A row that DOES contain the signal's modifier can only complete while that modifier is
    // down, so membership implies the signal was a rising edge.
    //
    // pressesWithheld (see IInputBindings.Resolve) splits the two halves: the BREAK edges of already-armed rows are
    // what such a signal is forwarded to deliver, while a row the same signal completes is neither armed nor
    // started. Arming one anyway would leave this resolver believing a row fired that the router discarded — the row
    // could not fire again until a member released, and that release would emit a completion for a command with no
    // matching start.
    private static bool SyncChordState(SlotState state, bool isDigitalReassertion, bool pressesWithheld, int signalModifierIndex) {
        var fired = false;
        var held = state.Tracker.HeldOrder;
        var profile = state.Profile;

        for (var rowIndex = 0; (rowIndex < state.ArmedRows.Length); rowIndex++) {
            if (!state.ArmedRows[rowIndex]) {
                continue;
            }

            var row = profile.RowAt(rowIndex: rowIndex);

            if (!CompiledBindingProfile.Matches(
                heldOrder: held,
                row: row
            )) {
                state.ArmedRows[rowIndex] = false;
                if (row.Command!.Mode == BindingEntryMode.Toggle) {
                    continue;
                }
                AppendEdge(
                    state: state,
                    edge: new BindingChordEdge(
                        Command: row.Command!.Command,
                        Source: row.Command.Source,
                        Dispatch: row.Command.DispatchRelease,
                        Phase: CommandPhase.Completed,
                        Value: row.Command.ReleaseValue
                    )
                );
            }
        }

        if (pressesWithheld) {
            ResolveAndPublishPage(state: state);

            return false;
        }

        foreach (var rowIndex in profile.CommandRowsOf(groupIndex: state.GroupIndex)) {
            if (state.ArmedRows[rowIndex]) {
                continue;
            }

            var row = profile.RowAt(rowIndex: rowIndex);

            // A command row fires on COMPLETION: the down set is exactly its members with the sequence satisfied (a
            // press only ever appends to the held order, so completion is that exact moment).
            if (CompiledBindingProfile.Completes(
                heldOrder: held,
                row: row
            )) {
                var command = row.Command!;

                if (
                    isDigitalReassertion &&
                    !command.Reassertable
                ) {
                    continue;
                }

                fired = (fired || (
                    !command.PassThrough &&
                    (
                        row.Held.AsSpan().Contains(value: signalModifierIndex) ||
                        row.Chord.AsSpan().Contains(value: signalModifierIndex)
                    )
                ));
                state.ArmedRows[rowIndex] = true;
                AppendEdge(
                    state: state,
                    edge: new BindingChordEdge(
                        Command: command.Command,
                        Source: command.Source,
                        Dispatch: true,
                        DispatchRelease: command.DispatchRelease,
                        Mode: command.Mode,
                        Phase: (isDigitalReassertion
                    ? CommandPhase.Active
                    : CommandPhase.Started),
                        Value: command.PressValue,
                        Text: command.Text
                    )
                );
            }
        }

        ResolveAndPublishPage(state: state);

        return fired;
    }

    /// <inheritdoc/>
    public bool Binds(int slot, string source, string command) {
        var profile = m_profile;
        var hasState = (
            m_slots.TryGetValue(key: slot, value: out var state) &&
            ReferenceEquals(objA: state.Profile, objB: profile)
        );
        var groupIndex = (hasState
            ? state!.GroupIndex
            : ResolveGroupIndex(profile: profile, slot: slot)
        );

        if (profile.GroupBinds(groupIndex: groupIndex, source: source, command: command)) {
            return true;
        }

        // A Held row activator's tracker is page-row-scoped and resets when the active page changes. It stays live
        // only while that exact page row remains active and its tracker is still open.
        if (hasState) {
            var activators = profile.ActivatorsOf(rowIndex: state!.PageRowIndex);

            for (var index = 0; (index < activators.Count); index++) {
                var entry = activators[index];

                if (
                    (entry.Edge.Mode == BindingEntryMode.Hold) &&
                    (state.ActivatorTrackers[entry.ActivatorIndex]?.IsHeldOpen ?? false) &&
                    string.Equals(a: entry.Edge.Source, b: source, comparisonType: StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(a: entry.Edge.Command, b: command, comparisonType: StringComparison.OrdinalIgnoreCase)
                ) {
                    return true;
                }
            }
        }

        return false;
    }
    /// <inheritdoc/>
    public ReadOnlySpan<BindingChordEdge> DrainChordEdges(int slot) {
        if (
            !m_slots.TryGetValue(
            key: slot,
            value: out var state
        ) ||
            (state.PendingEdgeCount == 0)
        ) {
            return [];
        }

        var count = state.PendingEdgeCount;

        state.PendingEdgeCount = 0;

        return state.PendingEdges.AsSpan(
            length: count,
            start: 0
        );
    }
    /// <inheritdoc/>
    public IReadOnlyList<(int Slot, BindingChordEdge Edge)> DrainScheduledEdges() {
        if (!m_scheduledEdgesPending) {
            return [];
        }

        m_scheduledEdgesPending = false;

        return m_scheduledEdges;
    }
    /// <summary>Returns a value indicating whether the currently-loaded compiled profile declares <paramref name="group"/> — the probe a caller
    /// uses to validate a requested group without applying it (a context-derived override may currently shadow the
    /// request, so "apply and observe" cannot answer this).</summary>
    /// <param name="group">The group name to look up.</param>
    /// <returns><see langword="true"/> when the profile declares the group.</returns>
    public bool HasGroup(string group) {
        return m_profile.TryGetGroup(
            group: group,
            groupIndex: out _
        );
    }
    /// <inheritdoc/>
    /// <remarks>Non-mutating and profile-checked, exactly like <see cref="ViewFor"/> and <see cref="WheelFor"/>: an
    /// answer that created slot state would defeat the very gate it feeds — the router asks precisely so an idle
    /// continuous sample never reaches the authored page.</remarks>
    public bool HoldsSource(int slot, string source) {
        if (
            !m_slots.TryGetValue(
            key: slot,
            value: out var state
        ) ||
            !ReferenceEquals(
            objA: state.Profile,
            objB: m_profile
        )
        ) {
            return false;
        }

        if (
            state.Latches.ContainsKey(key: source) ||
            state.ChordConsumed.Contains(item: source) ||
            state.Tracker.IsDown(source: source)
        ) {
            return true;
        }

        // Only the ACTIVE page's activators can produce an edge for this signal (see ApplyRowActivators), so only
        // their gates can be left open by a release that never arrives.
        var activators = state.Profile.ActivatorsOf(rowIndex: state.PageRowIndex);

        for (var activatorIndex = 0; (activatorIndex < activators.Count); activatorIndex++) {
            if (state.ActivatorTrackers[activators[activatorIndex].ActivatorIndex]?.HoldsSource(source: source) ?? false) {
                return true;
            }
        }

        return false;
    }
    /// <summary>Atomically swaps in a recompiled profile (an editor save), releasing every slot's chord and latches.
    /// Each slot's requested active group carries over — re-resolved against the new profile, falling back to its
    /// default group when the new profile no longer declares the name.</summary>
    /// <param name="profile">The compiled profile to resolve against from now on.</param>
    /// <exception cref="ArgumentNullException"><paramref name="profile"/> is <see langword="null"/>.</exception>
    public void Reload(CompiledBindingProfile profile) {
        ArgumentNullException.ThrowIfNull(profile);

        Reloading?.Invoke(obj: null);
        m_scheduledEdges.Clear();
        m_scheduledEdgesPending = false;
        m_profile = profile;
        m_slots.Clear();
    }
    /// <summary>Releases a slot's chord, press latches, and armed command chords — wired to focus loss (via
    /// <see cref="ResetAll"/>). Deliberately not wired to a single device's disconnect: <c>InputRouter</c>'s
    /// per-device release touches no binding state, because resetting a whole slot's chord tracker on one
    /// device's disconnect could wipe a different still-connected device's legitimately-held modifier on the same
    /// slot. Silent by design: the router's own held cancellation delivers the release edges.</summary>
    /// <param name="slot">The logical player slot.</param>
    public void Reset(int slot) {
        // Compacted in place rather than through List.RemoveAll: a map transition runs this on the snapshot thread
        // and the predicate would capture `slot` into a fresh closure on every call, empty list or not.
        if (m_scheduledEdges.Count != 0) {
            var kept = 0;

            for (var index = 0; (index < m_scheduledEdges.Count); index++) {
                if (m_scheduledEdges[index].Slot != slot) {
                    m_scheduledEdges[kept++] = m_scheduledEdges[index];
                }
            }

            m_scheduledEdges.RemoveRange(
                count: (m_scheduledEdges.Count - kept),
                index: kept
            );
        }

        if (m_scheduledEdges.Count == 0) {
            m_scheduledEdgesPending = false;
        }

        if (m_slots.TryGetValue(
            key: slot,
            value: out var state
        )) {
            ResetState(state: state);
        }
    }
    /// <summary>Releases every slot this instance currently tracks — the all-slots twin of <see cref="Reset(int)"/>,
    /// wired to OS window focus loss (see <see cref="IInputBindings.ResetAll"/>).</summary>
    public void ResetAll() {
        m_scheduledEdges.Clear();
        m_scheduledEdgesPending = false;

        // Over the pair enumerator, not Keys: ConcurrentDictionary.Keys materializes a snapshot list, and the
        // scheduled edges are already gone above so the per-slot purge Reset(int) does would be dead work.
        foreach (var pair in m_slots) {
            ResetState(state: pair.Value);
        }
    }
    /// <inheritdoc/>
    public IReadOnlyList<CommandBinding>? Resolve(int slot, string source) {
        // The stateless view: the active page's table, with no tracker advance and no latch. Legacy callers
        // that only know a source id get the same answer a fresh press would.
        var state = StateFor(slot: slot);

        return (state.Profile.TableOf(rowIndex: state.PageRowIndex).TryGetValue(
            key: source,
            value: out var bindings
        )
            ? bindings
            : null
        );
    }
    /// <inheritdoc/>
    public IReadOnlyList<CommandBinding>? Resolve(int slot, in InputSignal signal, bool pressesWithheld) {
        var state = StateFor(slot: slot);
        var isDigitalReassertion = ((signal.Phase == CommandPhase.Active) && (signal.Value.Kind == CommandValueKind.Digital));
        var consumed = false;

        if (state.Tracker.Apply(signal: signal)) {
            consumed = SyncChordState(
                isDigitalReassertion: isDigitalReassertion,
                pressesWithheld: pressesWithheld,
                signalModifierIndex: (state.Profile.TryGetModifier(
                    source: signal.Source,
                    modifierIndex: out var modifierIndex
                )
                ? modifierIndex
                : -1),
                state: state
            );
        }

        // The active page's ROW ACTIVATORS, evaluated regardless of whether this signal matches this page's
        // per-source table below AND regardless of whether a command chord just claimed it — an activator's trigger
        // is its own ordered sequence, not necessarily the signal that happens to be resolving right now (a Tapped
        // tracker in particular must see every signal to detect wrong input; see RowActivatorTracker), so returning
        // early on a chord completion would let a chord press slip past a half-finished tap unnoticed.
        // Activators are gestures, not held-state destinations. Reassertions may rebuild modifier/page state but
        // never advance or complete a Held/Tapped sequence without a real physical edge.
        //
        // Not gated on pressesWithheld, and it needs no gate: a signal arrives in that state only because it is a
        // RELEASE (the router forwards nothing else — see IInputBindings.Resolve), and a release can only CLOSE a
        // Held gate (opening demands every member down) and cannot advance a Tapped sequence at all (taps are
        // rising edges — see RowActivatorTracker.Apply). The only edge reachable here is the one a withheld
        // signal is forwarded to deliver.
        if (!isDigitalReassertion) {
            ApplyRowActivators(
                signal: in signal,
                slot: slot,
                state: state
            );
        }

        if (consumed) {
            // This press completed a command chord it is a member of: the chord owns it. Remember the source so its
            // RELEASE is owned too — a page binding that never took the press must not be handed the release.
            _ = state.ChordConsumed.Add(item: signal.Source);

            return null;
        }

        // What counts as a RELEASE here is exactly what counts as one for BindingChordTracker.Apply above and for
        // InputRouter.ApplySignal: an explicit Completed/Canceled edge, OR an inactive sample. The second half is
        // not a nicety — a CONTINUOUS producer has no release edge to send and reports its return to rest as an
        // Active-phase inactive sample, so reading only the phase leaves an analog chord member in ChordConsumed
        // for the life of the slot state: HoldsSource answers "held" forever (defeating the router's focus-exempt
        // idle gate) and the source's own page binding resolves to null forever, group flips included.
        if (
            (signal.Phase is CommandPhase.Completed or CommandPhase.Canceled) ||
            !signal.Value.IsActive
        ) {
            if (state.ChordConsumed.Remove(item: signal.Source)) {
                return null;
            }

            // A release resolves to whatever its press resolved to (see remarks), then the latch clears.
            if (state.Latches.Remove(
                key: signal.Source,
                value: out var latched
            )) {
                return latched;
            }
        }

        var resolved = ((state.Profile.TableOf(rowIndex: state.PageRowIndex).TryGetValue(
            key: signal.Source,
            value: out var bindings
        ))
            ? bindings
            : null
        );

        // A held source whose press the chord consumed keeps being consumed while it is down (a digital control
        // re-dispatches its hold every tick).
        if (state.ChordConsumed.Contains(item: signal.Source)) {
            return null;
        }

        if (
            ((signal.Phase == CommandPhase.Started) || isDigitalReassertion) &&
            (resolved is not null) &&
            !state.Latches.ContainsKey(key: signal.Source)
        ) {
            // The first real press owns the release mapping. After a reload/reset, the first reassertion establishes
            // the current mapping's release ownership; later repeats/page flips cannot overwrite either latch.
            state.Latches[signal.Source] = resolved;
        }

        return resolved;
    }
    /// <summary>Gets a group's resting page id in the currently-loaded compiled profile, or <see langword="null"/>
    /// when the profile declares no such group.</summary>
    /// <param name="group">The group name to look up.</param>
    public string? RestingPageIdOf(string group) => m_profile.RestingPageIdOf(group: group);
    /// <summary>Sets a slot's active group — the runtime context switch. The active page re-resolves in the new
    /// group against the same held modifiers, while latches and armed command chords survive for every binding the new
    /// group still carries and are pruned for bindings it no longer carries; <see cref="IInputBindingsReloadSource.ContextChanged"/>
    /// notifies the router to keep still-bound holds and cancel only unbound ones. The request is remembered per slot,
    /// so a later <see cref="Reload"/> re-applies it to the new profile.</summary>
    /// <param name="slot">The logical player slot.</param>
    /// <param name="group">The group name to activate, or <see langword="null"/> for the profile's default group.</param>
    /// <returns><see langword="false"/> when the profile declares no such group (the slot keeps its current group).</returns>
    public bool SetActiveGroup(int slot, string? group) {
        var profile = m_profile;
        var groupIndex = profile.DefaultGroupIndex;

        if (
            (group is not null) &&
            !profile.TryGetGroup(
            group: group,
            groupIndex: out groupIndex
        )
        ) {
            return false;
        }

        var hadState = (
            m_slots.TryGetValue(key: slot, value: out var existing) &&
            ReferenceEquals(objA: existing.Profile, objB: profile)
        );
        var previousGroupIndex = (hadState
            ? existing!.GroupIndex
            : ResolveGroupIndex(profile: profile, slot: slot)
        );

        if (group is null) {
            _ = m_requestedGroups.TryRemove(
                key: slot,
                value: out _
            );
        } else {
            m_requestedGroups[slot] = group;
        }

        var state = StateFor(slot: slot);

        if (state.GroupIndex != groupIndex) {
            state.GroupIndex = groupIndex;
            ResolveAndPublishPage(state: state);
            PruneForActiveGroup(state: state);
        }

        if (previousGroupIndex != groupIndex) {
            ContextChanged?.Invoke(obj: slot);
        }

        return true;
    }
    /// <summary>Attempts to resolve a page's view by id in the currently-loaded compiled profile, independent of
    /// which page is currently active.</summary>
    /// <param name="pageId">The page id to look up.</param>
    /// <param name="view">The page's view, when found.</param>
    public bool TryGetPageView(string pageId, out BindingPageView view) => m_profile.TryGetPageView(
        pageId: pageId,
        view: out view
    );
    /// <summary>Gets a slot's active group: the group its context selects, or the profile's default group. The active
    /// page can belong to the default group even while another group is active (a page the active group leaves to the
    /// player), so this, not the page view's group, is what names the seat's group.</summary>
    /// <param name="slot">The logical player slot.</param>
    /// <returns>The active group's name.</returns>
    public string ActiveGroupOf(int slot) {
        var profile = m_profile;

        return profile.Groups[((m_slots.TryGetValue(
            key: slot,
            value: out var state
        ) && ReferenceEquals(
            objA: state.Profile,
            objB: profile
        ))
            ? state.GroupIndex
            : ResolveGroupIndex(
                profile: profile,
                slot: slot
            ))];
    }
    /// <inheritdoc/>
    public object ContextToken(int slot) => ViewFor(slot: slot);
    /// <summary>Gets the immutable view of the page a slot's active group and held chord currently select.</summary>
    /// <param name="slot">The logical player slot.</param>
    /// <returns>The active page's precomputed view.</returns>
    public BindingPageView ViewFor(int slot) {
        var profile = m_profile;

        return ((m_slots.TryGetValue(
            key: slot,
            value: out var state
        ) && ReferenceEquals(
            objA: state.Profile,
            objB: profile
        ))
            ? state.View
            : profile.ViewOf(rowIndex: profile.RestingRowOf(groupIndex: ResolveGroupIndex(
                profile: profile,
                slot: slot
            )))
        );
    }
    /// <summary>Gets the wheel the slot's active page presents, or <see langword="null"/> when the active page is
    /// no wheel's hold page — the radial presenter's one open/closed read (a slot holds a wheel open exactly while
    /// its held chord keeps the hold page selected, so this needs no state of its own).</summary>
    /// <param name="slot">The logical player slot.</param>
    /// <returns>The active wheel view, or <see langword="null"/>.</returns>
    /// <remarks>Shaped exactly like <see cref="ViewFor"/>, and for the same reason: the radial presenter calls this
    /// off the snapshot thread, so it reads the volatile wheel published beside the page view and never creates or
    /// mutates slot state — a stale-profile slot answers from the new profile's resting page instead.</remarks>
    public BindingWheelView? WheelFor(int slot) {
        var profile = m_profile;

        return ((m_slots.TryGetValue(
            key: slot,
            value: out var state
        ) && ReferenceEquals(
            objA: state.Profile,
            objB: profile
        ))
            ? state.Wheel
            : profile.WheelOfRow(rowIndex: profile.RestingRowOf(groupIndex: ResolveGroupIndex(
                profile: profile,
                slot: slot
            )))
        );
    }
}
