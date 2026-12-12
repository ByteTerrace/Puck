using Puck.Maths;
using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>The admitted owner leaf. Arrays are captured at checkpoint boundaries, never on steady input ticks.</summary>
[WireRecord]
public sealed partial record WorldInputOwnerCheckpoint([WireSent] uint Revision, [WireSent] ulong Epoch, [WireSent] ushort Mapping, [WireSent] PlayerIntent Image,
    [WireSent] FixedQ4816 Calibration, [WireSent] WorldInputSwitch LastSwitch, [WireSent] ulong RefusedBatches, [WireSent] uint Sequence, [WireSent] ulong EventId,
    [WireSent] WorldInputInterval LastCapture, [WireSent] FixedQ4816 LastOffset, [WireSent] ulong Step, [WireSent] int StepEvents,
    [WireSent(Cap = WorldInputCatalog.MaximumSources)] WorldInputSourceState[] Sources,
    [WireSent(Cap = ChannelLimits.MaxChannels)] WorldInputHold[] Holds,
    [WireSent(Cap = WorldInputHistory.MaxRetainedEvents)] WorldInputRecord[] History,
    [WireSent(Cap = WorldInputCatalog.MaximumLogicalChannels)] bool[] Crossings,
    [WireSent(Cap = WorldInputOwner.MaxClaims)] WorldInputClaim[] Claims,
    [WireSent(Cap = WorldInputHistory.MaxEventCapacity)] WorldInputSwitch[] Switches,
    [WireSent] WorldInputScriptStream Script = default,
    [WireSent(Cap = WorldInputCatalog.MaximumLogicalChannels)] WorldInputScriptPress[]? Presses = null);
/// <summary>One of an owner's own presses in flight (<see cref="WorldInputOwner.Press"/>).</summary>
/// <param name="Channel">The logical channel the press holds.</param>
/// <param name="Level">The raw Q48.16 level it holds.</param>
/// <param name="Ticks">The engine ticks of admissions it has left; never zero.</param>
[WireRecord]
public readonly partial record struct WorldInputScriptPress([WireSent] ushort Channel, [WireSent] long Level, [WireSent] ulong Ticks);
/// <summary>An owner's script stream beside its profile: the image its presses fold to, the order its events were
/// admitted in, and the highest activation it has admitted. Its sources travel with the owner's registry and its
/// presses beside it.</summary>
/// <param name="Image">The script stream's accepted image.</param>
/// <param name="Sequence">The last admitted script event sequence.</param>
/// <param name="LastCapture">The interval the last script event was captured in.</param>
/// <param name="LastOffset">The last script event's offset within <paramref name="LastCapture"/>.</param>
/// <param name="Activation">The highest activation the script stream has admitted, or zero for none.</param>
[WireRecord]
public readonly partial record struct WorldInputScriptStream([WireSent] PlayerIntent Image, [WireSent] uint Sequence, [WireSent] WorldInputInterval LastCapture,
    [WireSent] FixedQ4816 LastOffset, [WireSent] ulong Activation);
public sealed partial class WorldInputOwner {
    /// <summary>Captures future-decision state in canonical source and history order.</summary>
    public WorldInputOwnerCheckpoint Capture() {
        var history = new WorldInputRecord[m_count];

        for (var index = 0; (index < history.Length); index++) { history[index] = Record(index: index); }
        var switches = new WorldInputSwitch[m_switchCount];

        for (var index = 0; (index < switches.Length); index++) { switches[index] = SwitchRecord(index: index); }
        var claims = new List<WorldInputClaim>();

        for (var group = 0; (group < m_claimed.Length); group++) {
            foreach (var record in history) {
                if (m_claimed[group][((int)(record.Id % ((ulong)m_historyCapacity)))] == record.Id) { claims.Add(item: new(group, record.Id)); }
            }
        }
        return new(Revision, Epoch, Mapping.Id, Image, Calibration, LastSwitch, RefusedBatches, m_profile.Sequence, m_eventId,
            m_profile.LastCapture, m_profile.LastOffset, m_step, m_stepEvents, ((WorldInputSourceState[])m_sources.Clone()),
            m_holds.Where(predicate: static hold => (hold.Press != 0)).OrderBy(keySelector: static hold => hold.Channel).ToArray(), history, ((bool[])m_crossingHeld.Clone()), claims.ToArray(), switches,
            new(m_script.Image, m_script.Sequence, m_script.LastCapture, m_script.LastOffset, m_scriptActivation), CapturePresses());
    }
    // The presses in flight, in channel order.
    private WorldInputScriptPress[] CapturePresses() {
        var presses = new List<WorldInputScriptPress>();

        for (var slot = 0; (slot < m_pressTicks.Length); slot++) {
            if (m_pressTicks[slot] != 0) { presses.Add(item: new(m_sources[(m_profileCount + slot)].Source.Channel, m_pressLevels[slot], m_pressTicks[slot])); }
        }
        return presses.ToArray();
    }
    /// <summary>Gets how many restores this owner has taken in this process. A restore can bring back event identities
    /// that later admissions reuse, so a reader that recognises the owner's state by its identities pairs them with
    /// this count; it is never checkpointed or hashed.</summary>
    public ulong Restores { get; private set; }

    /// <summary>Restores an admitted image, without attaching devices or synthesizing edges.</summary>
    public void Restore(WorldInputOwnerCheckpoint checkpoint) {
        ArgumentNullException.ThrowIfNull(checkpoint);
        if ((checkpoint.Revision != Revision) || (checkpoint.Epoch == 0) || (checkpoint.Mapping >= m_catalog.Mappings.Length) ||
            (checkpoint.History.Length > m_historyCapacity) || (checkpoint.Switches.Length > m_switchCapacity) || (checkpoint.Sources.Length != m_sources.Length) || (checkpoint.Crossings.Length != m_crossings.Length) ||
            (checkpoint.Holds.Length > ChannelLimits.MaxChannels) || (checkpoint.Calibration < -m_calibrationLimit) ||
            (checkpoint.Calibration > m_calibrationLimit) || (checkpoint.StepEvents < 0) || (checkpoint.StepEvents > m_policy.MaximumEventsPerStep) ||
            (!HasScripts && (checkpoint.Script != default))) {
            throw new ArgumentException(message: "input checkpoint violates admitted owner bounds", paramName: nameof(checkpoint));
        }
        var mapping = m_catalog.Mappings[checkpoint.Mapping];

        for (var index = 0; (index < m_sources.Length); index++) {
            if (checkpoint.Sources[index].Source != m_sources[index].Source) { throw new ArgumentException(message: "input checkpoint source registry differs", paramName: nameof(checkpoint)); }
        }
        Restores++;
        TouchRetained();
        Array.Clear(array: HoldScratch);
        foreach (var hold in checkpoint.Holds) {
            if ((hold.Channel >= m_catalog.Channels.Length) || (mapping.Address(logicalId: hold.Channel) < 0) || (hold.Press == 0) ||
                (hold.Origin.Id != hold.Press) || (hold.Origin.Event.Kind != WorldInputEventKind.Press) ||
                (hold.Origin.Event.Channel != hold.Channel) || (HoldScratch[mapping.Address(logicalId: hold.Channel)].Press != 0)) {
                throw new ArgumentException(message: "input checkpoint has an invalid or duplicate hold origin", paramName: nameof(checkpoint));
            }
            HoldScratch[mapping.Address(logicalId: hold.Channel)] = hold;
        }
        var previousId = 0UL;

        foreach (var record in checkpoint.History) {
            if ((record.Id <= previousId) || (record.Id > checkpoint.EventId) || (record.Epoch > checkpoint.Epoch) ||
                (record.Event.Channel >= m_catalog.Channels.Length) || !record.Capture.Contains(offset: record.Event.Offset)) {
                throw new ArgumentException(message: "input checkpoint history is malformed", paramName: nameof(checkpoint));
            }
            previousId = record.Id;
        }
        var claimKeys = new HashSet<WorldInputClaim>();
        var switchEpoch = 0UL;

        foreach (var boundary in checkpoint.Switches) {
            if ((boundary.Epoch <= switchEpoch) || (boundary.Epoch > checkpoint.Epoch) || (boundary.From >= m_catalog.Mappings.Length) || (boundary.To >= m_catalog.Mappings.Length) ||
                (boundary.Decisions.Length > ChannelLimits.MaxChannels) || (boundary.ConsumedActivations.Length > WorldInputSwitch.MaximumConsumedActivations)) { throw new ArgumentException(message: "input checkpoint boundary is malformed", paramName: nameof(checkpoint)); }
            foreach (var decision in boundary.Decisions.Span) {
                if ((decision.Channel >= m_catalog.Channels.Length) || !Enum.IsDefined(value: decision.Reason)) { throw new ArgumentException(message: "input checkpoint continuation is malformed", paramName: nameof(checkpoint)); }
            }
            switchEpoch = boundary.Epoch;
        }
        foreach (var claim in checkpoint.Claims) {
            if ((((uint)claim.Group) >= ((uint)m_claimed.Length)) || !claimKeys.Add(item: claim) ||
                !checkpoint.History.Any(predicate: record => ((record.Epoch == checkpoint.Epoch) && (record.Id == claim.Event)))) {
                throw new ArgumentException(message: "input checkpoint claim is duplicate or outside retained history", paramName: nameof(checkpoint));
            }
        }
        var presses = (checkpoint.Presses ?? []);
        var pressed = new bool[m_pressTicks.Length];

        foreach (var press in presses) {
            var index = ((press.Channel < m_scriptByChannel.Length) ? m_scriptByChannel[press.Channel] : -1);
            var shape = ((index < 0) ? ChannelShape.Text : m_catalog.Channels[press.Channel].Shape);

            if ((index < 0) || (press.Ticks == 0) || pressed[(index - m_profileCount)] ||
                ((shape == ChannelShape.Binary) ? ((press.Level != 0) && (press.Level != FixedQ4816.One.Value)) :
                    ((press.Level > FixedQ4816.One.Value) || (press.Level < ((shape == ChannelShape.Bipolar) ? -FixedQ4816.One.Value : 0))))) {
                throw new ArgumentException(message: "input checkpoint press is malformed, duplicate or names no script source", paramName: nameof(checkpoint));
            }
            pressed[(index - m_profileCount)] = true;
        }
        Mapping = mapping;
        Epoch = checkpoint.Epoch;
        m_profile = new StreamState { Image = checkpoint.Image, Sequence = checkpoint.Sequence, LastCapture = checkpoint.LastCapture, LastOffset = checkpoint.LastOffset };
        m_script = new StreamState { Image = checkpoint.Script.Image, Sequence = checkpoint.Script.Sequence, LastCapture = checkpoint.Script.LastCapture, LastOffset = checkpoint.Script.LastOffset };
        m_scriptActivation = checkpoint.Script.Activation;
        Calibration = checkpoint.Calibration;
        LastSwitch = checkpoint.LastSwitch;
        RefusedBatches = checkpoint.RefusedBatches;
        m_eventId = checkpoint.EventId;
        m_step = checkpoint.Step;
        m_stepEvents = checkpoint.StepEvents;
        TouchScalars();
        checkpoint.Sources.CopyTo(array: m_sources, index: 0);
        // Script sources never await neutral: the owner knows its own state, so whatever installs them starts them armed.
        for (var index = m_profileCount; (index < m_sources.Length); index++) { m_sources[index] = m_sources[index] with { AwaitingNeutral = false }; }
        Array.Clear(array: m_pressTicks);
        Array.Clear(array: m_pressLevels);
        foreach (var press in presses) {
            var slot = (m_scriptByChannel[press.Channel] - m_profileCount);

            m_pressTicks[slot] = press.Ticks;
            m_pressLevels[slot] = press.Level;
        }
        checkpoint.Crossings.CopyTo(array: m_crossingHeld, index: 0);
        HoldScratch.CopyTo(array: m_holds, index: 0);
        Array.Clear(array: m_history);
        m_head = 0;
        m_count = 0;
        ReserveHistory(count: checkpoint.History.Length);
        checkpoint.History.CopyTo(array: m_history, index: 0);
        m_count = checkpoint.History.Length;
        Array.Clear(array: m_switches);
        m_switchHead = 0;
        m_switchCount = 0;
        ReserveSwitches(count: checkpoint.Switches.Length);
        checkpoint.Switches.CopyTo(array: m_switches, index: 0);
        m_switchCount = checkpoint.Switches.Length;
        foreach (var group in m_claimed) { Array.Clear(array: group); }
        foreach (var claim in checkpoint.Claims) { m_claimed[claim.Group][((int)(claim.Event % ((ulong)m_historyCapacity)))] = claim.Event; }
        Array.Clear(array: m_matchCached);
    }
    /// <summary>Hashes canonical future-decision state independently of ring storage layout.</summary>
    /// <param name="hash">The running hash.</param>
    /// <param name="recompute">Whether the retained rings and tables fold afresh instead of from the digest cached at
    /// their last write: the full recompute the cache is checked against.</param>
    /// <remarks>What an admission moves (the step's event count, the image, each profile source's level) folds each
    /// time, the sources' fixed registrations as the digest the constructor folded; the retained rings and tables (the
    /// last switch and the switch ring, holds, history, crossings, claims) and the script stream with its presses, which
    /// only an event, a press, its admission or countdown, an expiry, a switch, a consumption or a restore changes, fold
    /// once per such write as one digest.</remarks>
    public void AppendStateHash(ref ProbeHash hash, bool recompute = false) {
        if (recompute) {
            hash.Add(value: ScalarsDigest(recompute: true));
        } else {
            if (!m_scalarsDigestKnown || (m_scalarsDigestVersion != m_scalarsVersion)) {
                m_scalarsDigest = ScalarsDigest(recompute: false);
                m_scalarsDigestVersion = m_scalarsVersion;
                m_scalarsDigestKnown = true;
                ScalarsDigestFolds++;
            }
            hash.Add(value: m_scalarsDigest);
        }
        if (recompute) {
            hash.Add(value: RetainedDigest());
            return;
        }
        if (!m_retainedDigestKnown || (m_retainedDigestVersion != m_retainedVersion)) {
            m_retainedDigest = RetainedDigest();
            m_retainedDigestVersion = m_retainedVersion;
            m_retainedDigestKnown = true;
            RetainedDigestFolds++;
        }
        hash.Add(value: m_retainedDigest);
    }
    /// <summary>Gets how many times this owner folded its retained rings and tables for a hash: a load-independent
    /// count, which a steady admission never adds to.</summary>
    public long RetainedDigestFolds { get; private set; }

    // The retained state's digest and the write it was folded after. Every method that writes a retained ring or table
    // moves m_retainedVersion (TouchRetained) before it returns, and the hash is taken only between calls, under the
    // authority gate; a write that skipped the touch is caught by the full recompute (`recompute`), which
    // `puck test --reproduce` takes every replayed tick.
    private ulong m_retainedVersion;
    private ulong m_retainedDigestVersion;
    private ulong m_retainedDigest;
    private bool m_retainedDigestKnown;

    private void TouchRetained() => m_retainedVersion++;

    /// <summary>Gets how many times this owner folded its scalars and source levels for a hash.</summary>
    public long ScalarsDigestFolds { get; private set; }

    // The scalars' and the profile's source levels' digest and the write it was folded after, under the same discipline
    // as the retained state's: every method that writes a scalar (the revision, epoch, mapping, image, calibration,
    // refusals, a stream's sequence, capture and offset, the event id, the step and its events) or a source's level
    // moves m_scalarsVersion (TouchScalars) before it returns, and the full recompute catches a write that skipped it.
    private ulong m_scalarsVersion;
    private ulong m_scalarsDigestVersion;
    private ulong m_scalarsDigest;
    private bool m_scalarsDigestKnown;

    private void TouchScalars() => m_scalarsVersion++;

    // The owner's scalars and its profile sources' levels as one digest. The script stream's levels, which move only
    // when a scripted press starts or ends, fold with the retained state.
    private ulong ScalarsDigest(bool recompute) {
        var hash = ProbeHash.Create();

        hash.Add(value: Revision); hash.Add(value: Epoch); hash.Add(value: Mapping.Id);
        Image.AppendStateHash(hash: ref hash);
        hash.Add(value: Calibration.Value); hash.Add(value: RefusedBatches); hash.Add(value: m_profile.Sequence); hash.Add(value: m_eventId);
        AddInterval(hash: ref hash, interval: m_profile.LastCapture); hash.Add(value: m_profile.LastOffset.Value); hash.Add(value: m_step); hash.Add(value: ((uint)m_stepEvents));
        hash.Add(value: (recompute ? SourceRegistryDigest(sources: m_sources) : m_sourceRegistryDigest));
        foreach (var source in Sources) {
            hash.Add(value: source.RawValue); hash.Add(value: source.Activation); hash.Add(value: ((byte)(source.AwaitingNeutral ? 1 : 0)));
        }
        return hash.Value;
    }

    // The sources' registrations, fixed from the constructor on (a restore refuses a different registry), folded once
    // there into m_sourceRegistryDigest.
    private static ulong SourceRegistryDigest(WorldInputSourceState[] sources) {
        var hash = ProbeHash.Create();

        hash.Add(value: ((uint)sources.Length));
        foreach (var source in sources) {
            hash.Add(value: source.Source.Handle); hash.Add(value: source.Source.Channel); hash.Add(value: ((byte)source.Source.Kind));
            hash.Add(value: source.Source.Name); hash.Add(value: source.Source.Binding);
        }
        return hash.Value;
    }

    private ulong RetainedDigest() {
        var hash = ProbeHash.Create();

        AddSwitch(ref hash, LastSwitch);
        hash.Add(value: ((uint)m_switchCount));
        for (var index = 0; (index < m_switchCount); index++) { AddSwitch(ref hash, SwitchRecord(index: index)); }
        foreach (var hold in m_holds) {
            hash.Add(value: hold.Press);
            if (hold.Press == 0) { continue; }
            hash.Add(value: hold.Channel); hash.Add(value: ((byte)(hold.Consumed ? 1 : 0))); AddRecord(hash: ref hash, record: hold.Origin);
        }
        hash.Add(value: ((uint)m_count));
        for (var index = 0; (index < m_count); index++) { AddRecord(hash: ref hash, record: Record(index: index)); }
        hash.Add(value: ((uint)m_crossingHeld.Length));
        foreach (var held in m_crossingHeld) { hash.Add(value: ((byte)(held ? 1 : 0))); }
        hash.Add(value: ((uint)m_claimed.Length));
        for (var group = 0; (group < m_claimed.Length); group++) {
            for (var index = 0; (index < m_count); index++) {
                var record = Record(index: index);

                hash.Add(value: ((byte)((m_claimed[group][((int)(record.Id % ((ulong)m_historyCapacity)))] == record.Id) ? 1 : 0)));
            }
        }
        if (HasScripts) {
            m_script.Image.AppendStateHash(hash: ref hash);
            hash.Add(value: m_script.Sequence); AddInterval(hash: ref hash, interval: m_script.LastCapture); hash.Add(value: m_script.LastOffset.Value);
            hash.Add(value: m_scriptActivation);
            foreach (var source in ScriptSources) {
                hash.Add(value: source.RawValue); hash.Add(value: source.Activation); hash.Add(value: ((byte)(source.AwaitingNeutral ? 1 : 0)));
            }
            for (var slot = 0; (slot < m_pressTicks.Length); slot++) {
                hash.Add(value: m_pressTicks[slot]);
                if (m_pressTicks[slot] != 0) { hash.Add(value: m_pressLevels[slot]); }
            }
        }
        return hash.Value;
    }

    private static void AddInterval(ref ProbeHash hash, WorldInputInterval interval) {
        interval.AppendStateHash(hash: ref hash);
    }
    private static void AddSwitch(ref ProbeHash hash, WorldInputSwitch boundary) {
        boundary.Interval.AppendStateHash(hash: ref hash);
        hash.Add(value: boundary.Epoch); hash.Add(value: boundary.From); hash.Add(value: boundary.To);
        hash.Add(value: ((uint)boundary.ConsumedActivations.Length));
        foreach (var activation in boundary.ConsumedActivations.Span) { hash.Add(value: activation); }
        hash.Add(value: ((byte)(boundary.Reset ? 1 : 0)));
        hash.Add(value: ((uint)boundary.Decisions.Length));
        foreach (var decision in boundary.Decisions.Span) {
            hash.Add(value: decision.Channel); hash.Add(value: decision.PreviousRaw); hash.Add(value: decision.CurrentRaw); hash.Add(value: ((byte)decision.Reason));
            hash.Add(value: decision.HoldPress); hash.Add(value: decision.HeldSince.Value);
        }
    }
    private static void AddRecord(ref ProbeHash hash, WorldInputRecord record) {
        hash.Add(value: record.Id); hash.Add(value: record.Epoch); hash.Add(value: record.Event.Channel); hash.Add(value: ((byte)record.Event.Kind));
        hash.Add(value: record.Event.RawValue); hash.Add(value: record.Event.CaptureTick); hash.Add(value: record.Event.Offset.Value);
        hash.Add(value: record.Event.Sequence); hash.Add(value: record.Event.Activation); AddInterval(hash: ref hash, interval: record.Capture);
        AddInterval(hash: ref hash, interval: record.Admission); hash.Add(value: record.HoldPress); hash.Add(value: record.Crossing); hash.Add(value: record.Calibration.Value);
    }
}
