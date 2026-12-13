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
        var history = new WorldInputRecord[HistoryCount];

        for (var index = 0; (index < history.Length); index++) { history[index] = Record(index: index); }
        var switches = new WorldInputSwitch[m_switchCount];

        for (var index = 0; (index < switches.Length); index++) { switches[index] = SwitchRecord(index: index); }
        var claims = new List<WorldInputClaim>();

        for (var group = 0; (group < m_claimGroups); group++) {
            foreach (var record in history) {
                if (Claimed(group: group, id: record.Id)) { claims.Add(item: new(group, record.Id)); }
            }
        }
        return new(Revision, Epoch, Mapping.Id, Image, Calibration, LastSwitch, RefusedBatches, ProfileStream.Sequence, Scalars.EventId,
            ProfileStream.LastCapture, ProfileStream.LastOffset, Scalars.Step, Scalars.StepEvents, ((WorldInputSourceState[])SourceView().Clone()),
            m_holds.Where(predicate: static hold => (hold.Press != 0)).OrderBy(keySelector: static hold => hold.Channel).ToArray(), history, ((bool[])m_crossingHeld.Clone()), claims.ToArray(), switches,
            new(ScriptStream.Image, ScriptStream.Sequence, ScriptStream.LastCapture, ScriptStream.LastOffset, m_scriptState.Read.Activation), CapturePresses());
    }
    // Whether a consumption group has claimed the record with an id: its claim-table slot (the id modulo the history
    // capacity) holds the id.
    private bool Claimed(int group, ulong id) => (m_claims.Read[ClaimSlot(group: group, id: id)] == id);
    private int ClaimSlot(int group, ulong id) => ((group * m_historyCapacity) + ((int)(id % ((ulong)m_historyCapacity))));
    // The presses in flight, in channel order.
    private WorldInputScriptPress[] CapturePresses() {
        var presses = new List<WorldInputScriptPress>();

        for (var slot = 0; (slot < m_pressTicks.Length); slot++) {
            if (m_pressTicks[slot] != 0) { presses.Add(item: new(m_registrations[(m_profileCount + slot)].Channel, m_pressLevels[slot], m_pressTicks[slot])); }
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
            (checkpoint.History.Length > m_historyCapacity) || (checkpoint.Switches.Length > m_switchCapacity) || (checkpoint.Sources.Length != m_registrations.Length) || (checkpoint.Crossings.Length != m_crossings.Length) ||
            (checkpoint.Holds.Length > ChannelLimits.MaxChannels) || (checkpoint.Calibration < -m_calibrationLimit) ||
            (checkpoint.Calibration > m_calibrationLimit) || (checkpoint.StepEvents < 0) || (checkpoint.StepEvents > m_policy.MaximumEventsPerStep) ||
            (!HasScripts && (checkpoint.Script != default))) {
            throw new ArgumentException(message: "input checkpoint violates admitted owner bounds", paramName: nameof(checkpoint));
        }
        var mapping = m_catalog.Mappings[checkpoint.Mapping];

        for (var index = 0; (index < m_registrations.Length); index++) {
            if (checkpoint.Sources[index].Source != m_registrations[index]) { throw new ArgumentException(message: "input checkpoint source registry differs", paramName: nameof(checkpoint)); }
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
            if ((((uint)claim.Group) >= ((uint)m_claimGroups)) || !claimKeys.Add(item: claim) ||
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
        m_scalars.Write = new WorldInputOwnerScalars {
            Calibration = checkpoint.Calibration,
            Epoch = checkpoint.Epoch,
            EventId = checkpoint.EventId,
            MappingId = mapping.Id,
            Profile = new WorldInputOwnerStream { Image = checkpoint.Image, Sequence = checkpoint.Sequence, LastCapture = checkpoint.LastCapture, LastOffset = checkpoint.LastOffset },
            RefusedBatches = checkpoint.RefusedBatches,
            Step = checkpoint.Step,
            StepEvents = checkpoint.StepEvents,
        };
        m_scriptState.Write = new WorldInputOwnerScript {
            Activation = checkpoint.Script.Activation,
            Stream = new WorldInputOwnerStream { Image = checkpoint.Script.Image, Sequence = checkpoint.Script.Sequence, LastCapture = checkpoint.Script.LastCapture, LastOffset = checkpoint.Script.LastOffset },
        };
        LastSwitch = checkpoint.LastSwitch;
        for (var index = 0; (index < m_registrations.Length); index++) {
            // Script sources never await neutral: the owner knows its own state, so whatever installs them starts them armed.
            var level = WorldInputSourceLevel.Of(state: in checkpoint.Sources[index]);

            m_levels.Write[index] = ((index >= m_profileCount) ? (level with { AwaitingNeutral = false }) : level);
        }
        Array.Clear(array: m_pressTicks);
        Array.Clear(array: m_pressLevels);
        foreach (var press in presses) {
            var slot = (m_scriptByChannel[press.Channel] - m_profileCount);

            m_pressTicks[slot] = press.Ticks;
            m_pressLevels[slot] = press.Level;
        }
        checkpoint.Crossings.CopyTo(array: m_crossingHeld, index: 0);
        HoldScratch.CopyTo(array: m_holds, index: 0);
        ClearHistory();
        ReserveHistory(count: checkpoint.History.Length);
        checkpoint.History.CopyTo(destination: m_history.Write);
        HistoryCount = checkpoint.History.Length;
        Array.Clear(array: m_switches);
        m_switchHead = 0;
        m_switchCount = 0;
        ReserveSwitches(count: checkpoint.Switches.Length);
        checkpoint.Switches.CopyTo(array: m_switches, index: 0);
        m_switchCount = checkpoint.Switches.Length;
        m_claims.Write.Clear();
        foreach (var claim in checkpoint.Claims) { m_claims.Write[ClaimSlot(group: claim.Group, id: claim.Event)] = claim.Event; }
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
            hash.Add(value: RetainedDigest());
            return;
        }

        var scalarsKey = (m_scalars.Version, m_levels.Version);

        if (!m_scalarsDigestKnown || (m_scalarsDigestKey != scalarsKey)) {
            m_scalarsDigest = ScalarsDigest(recompute: false);
            m_scalarsDigestKey = scalarsKey;
            m_scalarsDigestKnown = true;
            ScalarsDigestFolds++;
        }
        hash.Add(value: m_scalarsDigest);

        var retainedKey = (m_retainedVersion, m_history.Version, m_cursor.Version, m_claims.Version, m_scriptState.Version, m_levels.Version);

        if (!m_retainedDigestKnown || (m_retainedDigestKey != retainedKey)) {
            m_retainedDigest = RetainedDigest();
            m_retainedDigestKey = retainedKey;
            m_retainedDigestKnown = true;
            RetainedDigestFolds++;
        }
        hash.Add(value: m_retainedDigest);
    }
    /// <summary>Gets how many times this owner folded its retained rings and tables for a hash: a load-independent
    /// count, which a steady admission never adds to.</summary>
    public long RetainedDigestFolds { get; private set; }

    // The retained state's digest and the versions it was folded under. The history ring, its cursor, the claim tables,
    // the script stream and the script sources' levels sit behind holders whose versions move on every write; the
    // switch ring, the holds, the crossings and the presses move m_retainedVersion (TouchRetained) in every method that
    // writes them. The hash is taken only between calls, under the authority gate; a write that skipped the touch is
    // caught by the full recompute (`recompute`), which `puck test --reproduce` takes every replayed tick.
    private ulong m_retainedVersion;
    private (ulong Retained, ulong History, ulong Cursor, ulong Claims, ulong Script, ulong Levels) m_retainedDigestKey;
    private ulong m_retainedDigest;
    private bool m_retainedDigestKnown;

    private void TouchRetained() => m_retainedVersion++;

    /// <summary>Gets how many times this owner folded its scalars and source levels for a hash.</summary>
    public long ScalarsDigestFolds { get; private set; }

    // The scalars' and the profile's source levels' digest and the holder versions it was folded under: the scalars'
    // holder (the epoch, mapping, calibration, refusals, event id, step and the profile stream) and the levels' holder.
    private (ulong Scalars, ulong Levels) m_scalarsDigestKey;
    private ulong m_scalarsDigest;
    private bool m_scalarsDigestKnown;

    // The owner's scalars and its profile sources' levels as one digest. The script stream's levels, which move only
    // when a scripted press starts or ends, fold with the retained state.
    private ulong ScalarsDigest(bool recompute) {
        var hash = ProbeHash.Create();
        ref readonly var scalars = ref Scalars;

        hash.Add(value: Revision); hash.Add(value: scalars.Epoch); hash.Add(value: scalars.MappingId);
        scalars.Profile.Image.AppendStateHash(hash: ref hash);
        hash.Add(value: scalars.Calibration.Value); hash.Add(value: scalars.RefusedBatches); hash.Add(value: scalars.Profile.Sequence); hash.Add(value: scalars.EventId);
        AddInterval(hash: ref hash, interval: scalars.Profile.LastCapture); hash.Add(value: scalars.Profile.LastOffset.Value); hash.Add(value: scalars.Step); hash.Add(value: ((uint)scalars.StepEvents));
        hash.Add(value: (recompute ? SourceRegistryDigest(registrations: m_registrations) : m_sourceRegistryDigest));
        foreach (var level in m_levels.Read[..m_profileCount]) {
            hash.Add(value: level.RawValue); hash.Add(value: level.Activation); hash.Add(value: ((byte)(level.AwaitingNeutral ? 1 : 0)));
        }
        return hash.Value;
    }

    // The sources' registrations, fixed from the constructor on (a restore refuses a different registry), folded once
    // there into m_sourceRegistryDigest.
    private static ulong SourceRegistryDigest(WorldInputSource[] registrations) {
        var hash = ProbeHash.Create();

        hash.Add(value: ((uint)registrations.Length));
        foreach (var source in registrations) {
            hash.Add(value: source.Handle); hash.Add(value: source.Channel); hash.Add(value: ((byte)source.Kind));
            hash.Add(value: source.Name); hash.Add(value: source.Binding);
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
        hash.Add(value: ((uint)HistoryCount));
        for (var index = 0; (index < HistoryCount); index++) { AddRecord(hash: ref hash, record: Record(index: index)); }
        hash.Add(value: ((uint)m_crossingHeld.Length));
        foreach (var held in m_crossingHeld) { hash.Add(value: ((byte)(held ? 1 : 0))); }
        hash.Add(value: ((uint)m_claimGroups));
        for (var group = 0; (group < m_claimGroups); group++) {
            for (var index = 0; (index < HistoryCount); index++) {
                hash.Add(value: ((byte)(Claimed(group: group, id: Record(index: index).Id) ? 1 : 0)));
            }
        }
        if (HasScripts) {
            ref readonly var script = ref ScriptStream;

            script.Image.AppendStateHash(hash: ref hash);
            hash.Add(value: script.Sequence); AddInterval(hash: ref hash, interval: script.LastCapture); hash.Add(value: script.LastOffset.Value);
            hash.Add(value: m_scriptState.Read.Activation);
            foreach (var level in m_levels.Read[m_profileCount..]) {
                hash.Add(value: level.RawValue); hash.Add(value: level.Activation); hash.Add(value: ((byte)(level.AwaitingNeutral ? 1 : 0)));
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
