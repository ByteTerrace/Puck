using Puck.Abstractions.Memory;
using System.Globalization;
using Puck.Abstractions.Collections;
using Puck.Commands;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World.Server;

/// <summary>One admitted input owner's epoch, source provenance, held origins and bounded history.</summary>
public sealed partial class WorldInputOwner {
    private readonly WorldInputCatalog m_catalog;
    private readonly WorldInputHistory m_policy;
    private readonly FixedQ4816 m_retention;
    private readonly FixedQ4816 m_lateness;
    private readonly FixedQ4816 m_calibrationLimit;
    private readonly WorldInputSourceState[] m_sources;
    // Every source's registration (handle, channel, kind, name, binding) is fixed for the owner's life: a batch writes
    // a source's level, a restore refuses another registry. So the hash folds the registrations once, here.
    private readonly ulong m_sourceRegistryDigest;
    private readonly WorldInputSourceState[] m_sourceScratch;
    private readonly bool[] m_seen;
    private readonly Dictionary<ushort, int> m_handles;
    private readonly HashSet<ulong> m_reboundActivations;
    private readonly HashSet<string> m_reboundSources;
    // The history and switch rings, and the step's event scratch, hold what the owner has written and grow by doubling
    // to their admitted capacities (m_historyCapacity, m_switchCapacity, m_scratchCapacity), so an owner that sees few
    // events (most of a world's producer-driven bodies) never holds its whole bound. Every capacity test reads the
    // capacity, never a storage length; a grown ring is laid out oldest first from slot zero, so its order is unchanged.
    // Record ids index the claim tables modulo the history capacity.
    private WorldInputRecord[] m_history;
    private WorldInputSwitch[] m_switches;
    private readonly int m_historyCapacity;
    private readonly int m_switchCapacity;
    private readonly int m_scratchCapacity;

    private int m_switchHead;
    private int m_switchCount;

    private WorldInputRecord[] m_eventScratch;
    private readonly (ushort Channel, long Press, long Release, int Direction)[] m_crossings;
    private readonly bool[] m_crossingHeld;
    private readonly bool[] m_crossingScratch;
    private readonly bool m_usesFacing;

    private readonly WorldInputHold[] m_holds = new WorldInputHold[ChannelLimits.MaxChannels];
    // The holds a call stages before it commits them to m_holds: per-call scratch, so one per thread serves every owner.
    // A switch or restore clears it before writing; an admission reads back only the addresses it wrote this call
    // (its holdsWritten mask), so nothing a call leaves behind is read by the next.
    [ThreadStatic]
    private static WorldInputHold[]? HoldScratchStorage;
    private static WorldInputHold[] HoldScratch => (HoldScratchStorage ??= new WorldInputHold[ChannelLimits.MaxChannels]);
    private readonly Int128[] m_sum = new Int128[ChannelLimits.MaxChannels];
    private readonly long[] m_maximum = new long[ChannelLimits.MaxChannels];

    private int m_head;
    private int m_count;
    private ulong m_eventId;
    private ulong m_step;
    private int m_stepEvents;

    // An owner's input arrives as two streams, each the complete image of its own sources: the profile stream, which its
    // producer (the host's devices and bindings, or a synthetic producer) sends, and the script stream, which the
    // authority produces from the owner's own scripted presses. The registry holds the profile's sources first and the
    // script sources after them (m_profileCount marks the split), and a batch names one stream and contributes only to
    // its sources. Each stream keeps its own image, event order and steadiness, so neither producer has to know of the
    // other; the owner's history and holds follow the two images composed (Combined), the one semantic input rules read.
    private struct StreamState {
        public PlayerIntent Image;
        public uint Sequence;
        public WorldInputInterval LastCapture;
        public FixedQ4816 LastOffset;
        public bool Steady;
    }

    private readonly int m_profileCount;
    private StreamState m_profile;
    private StreamState m_script;
    // The highest activation the script stream has admitted. Script activations count up from ScriptActivationBase, a
    // range no host's activations reach, so consuming one stream's activation never consumes the other's.
    private ulong m_scriptActivation;

    /// <summary>The first activation the script stream assigns: the top half of the activation space, which a host's
    /// own counting from one does not reach.</summary>
    public const ulong ScriptActivationBase = (1UL << 63);

    /// <summary>Admits an owner and allocates its bounded storage. Source handles are immutable until a reset/re-admission.</summary>
    /// <param name="catalog">The logical vocabulary the owner's sources and history are written in.</param>
    /// <param name="mapping">The mapping the owner starts in.</param>
    /// <param name="policy">The world's input history policy.</param>
    /// <param name="sources">The producer's profile: the sources its batches contribute through.</param>
    /// <param name="revision">The profile's revision.</param>
    /// <param name="patterns">The world's authored input patterns, or <see langword="null"/> for none.</param>
    /// <param name="scripts">Whether the owner also admits its own scripted presses, through the catalog's script
    /// sources (<see cref="WorldInputCatalog.ScriptSources"/>) appended after the profile.</param>
    /// <exception cref="ArgumentException">A profile source claims a script source's name, or the sources are invalid.</exception>
    public WorldInputOwner(WorldInputCatalog catalog, WorldInputMapping mapping, WorldInputHistory policy,
        IReadOnlyList<WorldInputSource> sources, uint revision = 1, IReadOnlyList<WorldInputPattern>? patterns = null, bool scripts = false) {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(policy);
        policy.Validate();
        if (sources.Any(predicate: WorldInputCatalog.IsScriptSource)) {
            throw new ArgumentException(message: $"input profile claims the reserved source prefix '{WorldInputCatalog.ScriptSourcePrefix}'", paramName: nameof(sources));
        }
        m_catalog = catalog;
        Mapping = mapping;
        Revision = revision;
        m_policy = policy;
        m_retention = Parse(value: policy.RetentionSeconds);
        m_lateness = Parse(value: policy.MaximumLatenessSeconds);
        m_calibrationLimit = Parse(value: policy.CalibrationLimitSeconds);
        m_profileCount = sources.Count;
        var registry = (scripts ? [.. sources, .. catalog.ScriptSources()] : sources);

        m_sources = catalog.CompileSources(sources: registry, handles: out m_handles);
        m_sourceRegistryDigest = SourceRegistryDigest(sources: m_sources);
        m_sourceScratch = new WorldInputSourceState[registry.Count];
        m_seen = new bool[registry.Count];
        m_reboundActivations = new HashSet<ulong>(capacity: registry.Count);
        m_reboundSources = new HashSet<string>(capacity: registry.Count, comparer: StringComparer.Ordinal);
        m_historyCapacity = catalog.HistoryCapacity(ingressCapacity: policy.EventCapacity);
        m_switchCapacity = policy.EventCapacity;
        m_scratchCapacity = policy.MaximumEventsPerStep;
        m_history = [];
        m_switches = [];
        m_eventScratch = [];
        m_patterns = CompiledWorldInputPattern.Compile(catalog: catalog, declarations: (patterns ?? []), policy: policy);
        var stages = ((m_patterns.Length == 0) ? 0 : m_patterns.Max(selector: static row => row.Stages.Length));

        m_matchWidth = ((m_patterns.Length == 0) ? 0 : m_patterns.Max(selector: static row => row.Width));
        var matchSize = checked(((stages * m_historyCapacity) * m_matchWidth));

        if (matchSize > (1024 * 1024)) { throw new ArgumentException(message: "inputPatterns matching scratch exceeds 4 MiB per owner"); }
        m_matchPaths = new int[matchSize];
        m_matchValid = new bool[(stages * m_historyCapacity)];
        m_matchNext = new int[(m_matchWidth * m_historyCapacity)];
        m_matchPrevious = new int[(m_matchWidth * m_historyCapacity)];
        m_matchCache = new WorldInputMatch[m_patterns.Length];
        m_matchCached = new bool[m_patterns.Length];
        m_claimed = new ulong[((m_patterns.Length == 0) ? 0 : (m_patterns.Max(selector: static row => row.Group) + 1))][];
        for (var group = 0; (group < m_claimed.Length); group++) { m_claimed[group] = new ulong[m_historyCapacity]; }
        m_crossings = new (ushort, long, long, int)[(policy.Crossings?.Count ?? 0)];
        m_crossingHeld = new bool[m_crossings.Length];
        m_crossingScratch = new bool[m_crossings.Length];
        var crossingNames = new HashSet<string>(comparer: StringComparer.Ordinal);

        for (var index = 0; (index < m_crossings.Length); index++) {
            var row = policy.Crossings![index];

            m_usesFacing |= (row.FacingState is not null);
            if (string.IsNullOrWhiteSpace(value: row.Name) || !crossingNames.Add(item: row.Name) ||
                !catalog.TryGetLogicalId(row.Channel, out var channel) ||
                (catalog.Channels[channel].Shape is not (ChannelShape.Bipolar or ChannelShape.Unipolar)) ||
                (row.Direction is not (1 or -1)) || ((row.Press * row.Direction) <= (row.Release * row.Direction)) ||
                (row.Press > 1) || (row.Release > 1) || (row.Press < ((catalog.Channels[channel].Shape == ChannelShape.Unipolar) ? 0 : -1)) ||
                (row.Release < ((catalog.Channels[channel].Shape == ChannelShape.Unipolar) ? 0 : -1))) {
                throw new ArgumentException(message: $"inputHistory crossing '{row.Name}' has invalid channel, thresholds or direction", paramName: nameof(policy));
            }
            m_crossings[index] = (channel, Parse(value: row.Press).Value, Parse(value: row.Release).Value, row.Direction);
        }
    }

    /// <summary>Installed tuple, chosen only by authoritative selectors.</summary>
    public WorldInputMapping Mapping { get; private set; }
    /// <summary>Installed definition's mapping revision.</summary>
    public uint Revision { get; }

    /// <summary>Current authority-issued input epoch.</summary>
    public ulong Epoch { get; private set; } = 1;

    /// <summary>Last admitted wire sequence of the profile stream, for resuming an authority-owned synthetic producer.</summary>
    public uint Sequence => m_profile.Sequence;
    /// <summary>Accepted final image of the profile stream: what the owner's producer last sent, the baseline it
    /// reconciles to.</summary>
    public PlayerIntent Image => m_profile.Image;
    /// <summary>Gets whether the owner admits its own scripted presses (a script stream beside its profile).</summary>
    public bool HasScripts => (m_profileCount != m_sources.Length);
    /// <summary>Accepted final image of the script stream; neutral for an owner without one.</summary>
    public PlayerIntent ScriptImage => m_script.Image;
    /// <summary>Last admitted wire sequence of the script stream.</summary>
    public uint ScriptSequence => m_script.Sequence;
    /// <summary>The highest activation the script stream has admitted, at least <see cref="ScriptActivationBase"/>; the
    /// next fresh scripted press takes the one after it.</summary>
    public ulong ScriptActivation => Math.Max(val1: m_scriptActivation, val2: ScriptActivationBase);
    /// <summary>Gets whether a script source holds a level or awaits neutral: the script stream has input to finish.</summary>
    /// <remarks>Every write of a script source moves the retained version (they fold into the retained digest), so the
    /// answer is kept until the version moves.</remarks>
    public bool ScriptActive {
        get {
            if (m_scriptActiveVersion != m_retainedVersion) {
                m_scriptActive = false;
                foreach (var source in ScriptSources) {
                    if ((source.RawValue != 0) || source.AwaitingNeutral) { m_scriptActive = true; break; }
                }
                m_scriptActiveVersion = m_retainedVersion;
            }
            return m_scriptActive;
        }
    }
    private bool m_scriptActive;
    private ulong m_scriptActiveVersion = ulong.MaxValue;
    /// <summary>Bounded signed calibration in fixed seconds.</summary>
    public FixedQ4816 Calibration { get; private set; }
    /// <summary>Latest committed barrier.</summary>
    public WorldInputSwitch LastSwitch { get; private set; }
    /// <summary>Current ring occupancy.</summary>
    public int Count => m_count;
    /// <summary>Retained commit boundaries, including intermediate switches within one simulation tick.</summary>
    public int SwitchCount => m_switchCount;

    /// <summary>Reads one retained boundary in commit order.</summary>
    public WorldInputSwitch SwitchRecord(int index) {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, m_switchCount);
        return m_switches[((m_switchHead + index) % m_switches.Length)];
    }

    /// <summary>Capacity outcomes, retained independently of ring eviction.</summary>
    public ulong RefusedBatches { get; private set; }
    /// <summary>Accepted source/rearm state of the profile, for publication to its producer.</summary>
    public ReadOnlySpan<WorldInputSourceState> Sources => m_sources.AsSpan(start: 0, length: m_profileCount);
    /// <summary>Accepted source/rearm state of the script stream; empty for an owner without one.</summary>
    public ReadOnlySpan<WorldInputSourceState> ScriptSources => m_sources.AsSpan(start: m_profileCount);
    // The owner's semantic level on one address of its mapping: the two streams' images composed by the channel's shape
    // (WorldChannelTable.ComposeHeld, the rule every held overlay composes by). The history and holds follow it.
    private FixedQ4816 Combined(int address) => Compose(address: address, left: m_profile.Image[address], mapping: Mapping, right: m_script.Image[address]);
    private static FixedQ4816 Compose(WorldInputMapping mapping, int address, FixedQ4816 left, FixedQ4816 right) => ((right == FixedQ4816.Zero)
        ? left
        : FixedQ4816.FromRawBits(value: WorldChannelTable.ComposeHeld(a: left.Value, b: right.Value, shape: mapping.Channels.Shape(ordinal: address))));

    /// <summary>Reads a retained record in oldest-first order.</summary>
    public WorldInputRecord Record(int index) {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, m_count);
        return m_history[((m_head + index) % m_history.Length)];
    }
    /// <summary>Reads the original held press without exposing it as a fresh edge.</summary>
    public bool TryHeld(ushort channel, out WorldInputHold hold) {
        var address = Mapping.Address(logicalId: channel);

        hold = ((address >= 0) ? m_holds[address] : default);
        return ((hold.Press != 0) && (Combined(address: address) != FixedQ4816.Zero));
    }
    /// <summary>Returns an indexed newest matching event in the current epoch; missing time is never zero.</summary>
    public bool TryEvent(ushort channel, WorldInputEventKind kind, int occurrence, out WorldInputRecord record) {
        if (occurrence >= 0) {
            for (var index = (m_count - 1); (index >= 0); index--) {
                var candidate = Record(index: index);

                if ((candidate.Epoch == Epoch) && (candidate.Event.Channel == channel) && (candidate.Event.Kind == kind) && (occurrence-- == 0)) {
                    record = candidate;
                    return true;
                }
            }
        }
        record = default;
        return false;
    }
    // Makes room for `count` records in the history ring, at most its capacity, laying a grown ring out oldest first.
    private void ReserveHistory(int count) =>
        m_history = Rings.Regrown(capacity: m_historyCapacity, count: m_count, head: ref m_head, needed: count, ring: m_history);
    // Makes room for `count` boundaries in the switch ring, at most its capacity.
    private void ReserveSwitches(int count) =>
        m_switches = Rings.Regrown(capacity: m_switchCapacity, count: m_switchCount, head: ref m_switchHead, needed: count, ring: m_switches);
    /// <summary>Expires records in sequence order, retaining original held identity separately.</summary>
    public void Expire(WorldInputInterval now) {
        var time = now.Time(default);

        while ((m_switchCount != 0) && ((time - SwitchRecord(index: 0).Interval.Time(default)) > m_retention)) {
            TouchRetained();
            m_switches[m_switchHead] = default;
            m_switchHead = ((m_switchHead + 1) % m_switches.Length);
            m_switchCount--;
        }
        while ((m_count != 0) && ((time - Record(index: 0).Capture.Time(Record(index: 0).Event.Offset)) > m_retention)) {
            TouchRetained();
            m_history[m_head] = default;
            m_head = ((m_head + 1) % m_history.Length);
            m_count--;
            Array.Clear(array: m_matchCached);
        }
    }
    /// <summary>Returns whether a batch with no event that carries <paramref name="image"/> and the contributions last
    /// accepted would be admitted without changing what the owner holds: the steady case of
    /// <see cref="TryAdmit"/>.</summary>
    /// <param name="image">The final image such a batch would carry.</param>
    /// <returns><see langword="true"/> when the owner holds that image, verified against its sources.</returns>
    public bool HoldsSteady(in PlayerIntent image) => (m_profile.Steady && (Image == image));
    /// <summary>Gets how many events' capture times this owner moved to the tick that admitted them.</summary>
    public long RetimedEvents { get; private set; }
    /// <summary>Gets the most events one batch can carry: the per-step bound of <c>inputHistory</c>, which is also within
    /// its retained capacity. A batch over it is refused by <see cref="TryAdmit"/> however long it waits.</summary>
    public int StepCapacity => m_policy.MaximumEventsPerStep;

    /// <summary>Returns how many events a batch admitted in the interval of <paramref name="tick"/> may still carry
    /// beside those that step and the retained history already hold: <see cref="TryAdmit"/> refuses a batch with more,
    /// counting before any crossing it derives, and resets the owner. The room grows as the step ends and as retained
    /// events expire.</summary>
    /// <param name="tick">The simulation tick whose interval would admit the batch.</param>
    /// <returns>The events, never negative.</returns>
    public int Room(ulong tick) {
        var stepEvents = ((m_step == tick) ? m_stepEvents : 0);

        return Math.Max(val1: 0, val2: Math.Min(val1: (m_policy.MaximumEventsPerStep - stepEvents), val2: (m_policy.EventCapacity - m_count)));
    }

    /// <summary>Preflights every source, timestamp and transition before atomically installing levels and history.</summary>
    /// <param name="batch">The batch to admit.</param>
    /// <param name="admission">The interval that admits the batch.</param>
    /// <param name="captureIntervals">The earlier intervals an event may still claim.</param>
    /// <param name="reason">The named refusal, on failure.</param>
    /// <param name="facing">Each crossing's authority orientation.</param>
    /// <param name="retime">Whether an event whose claimed capture time cannot be honoured is moved to
    /// <paramref name="admission"/>, at or after the last event admitted, instead of refusing the batch. A batch from
    /// another process claims times its sender could only estimate, so its authority decides them; a batch stamped in
    /// this process is refused.</param>
    /// <param name="script">Whether the batch is the owner's script stream (its own scripted presses, which the authority
    /// produces) rather than its producer's profile stream. Each stream's batch is the complete image of its own sources
    /// and is checked against its own image and event order; the history records a stream's event only where it moves the
    /// owner's composed level, so a press the other stream already holds adds no edge.</param>
    /// <returns><see langword="true"/> when the batch was installed.</returns>
    /// <remarks>The one door every input record enters the owner's history through, but for the cancellations a
    /// boundary writes (<see cref="Switch"/>).</remarks>
    public bool TryAdmit(in WorldInputBatch batch, WorldInputInterval admission, ReadOnlySpan<WorldInputInterval> captureIntervals, out string reason,
        ReadOnlySpan<int> facing = default, bool retime = false, bool script = false) {
        reason = string.Empty;
        if (script && !HasScripts) { reason = "input.sources: the owner admits no scripted presses"; return false; }
        ref var stream = ref (script ? ref m_script : ref m_profile);
        // The other stream's image, which this batch cannot change: what its events compose with.
        var other = (script ? m_profile.Image : m_script.Image);
        var first = (script ? m_profileCount : 0);
        var end = (script ? m_sources.Length : m_profileCount);

        if ((batch.Revision != Revision) || (batch.Epoch != Epoch) || (batch.Mapping != Mapping.Id) || (batch.Tick != admission.Tick) || (batch.NumericCount != Mapping.NumericCount)) {
            reason = $"input.mapping: stale revision, epoch, mapping or assigned tick (the batch names revision {batch.Revision} epoch {batch.Epoch} mapping {batch.Mapping} numerics {batch.NumericCount}{((batch.Tick != admission.Tick) ? $" tick {batch.Tick}" : string.Empty)}; the owner holds revision {Revision} epoch {Epoch} mapping {Mapping.Id} numerics {Mapping.NumericCount}{((batch.Tick != admission.Tick) ? $" tick {admission.Tick}" : string.Empty)})";
            return false;
        }
        if (m_usesFacing && (facing.Length != m_crossings.Length)) { reason = "input.facing: authority orientation is missing"; return false; }
        foreach (var orientation in facing) {
            if (orientation is < -1 or > 1) { reason = "input.facing: invalid authority orientation"; return false; }
        }
        Expire(now: admission);
        if (batch.CaptureLost) {
            RefusedBatches++;
            Switch(Mapping, admission, reset: true);
            reason = "input.capture: capture loss reset the owner";
            return false;
        }
        var stepEvents = ((m_step == admission.Tick) ? m_stepEvents : 0);

        if (batch.Events.Length > Room(tick: admission.Tick)) {
            RefusedBatches++;
            Array.Clear(array: m_history);
            m_head = 0;
            m_count = 0;
            Switch(Mapping, admission, reset: true);
            reason = "input.capacity: atomic batch exceeds step or retained history capacity; owner reset";
            return false;
        }
        if (batch.Contributions.Length > (end - first)) { reason = "input.sources: contribution count exceeds admitted profile"; return false; }
        if (batch.Contacts.Length > SurfaceContact.MaximumPerTick) { reason = $"input.contacts: a batch carries at most {SurfaceContact.MaximumPerTick} contact events"; return false; }
        foreach (var contact in batch.Contacts.Span) {
            if (!contact.IsWellFormed()) { reason = "input.contacts: a contact names an unknown device or phase, or a number outside its device's range"; return false; }
        }
        // The steady case changes no hashed state, as a world's own producer skips the admission altogether when it holds
        // steady (WorldInputRuntime.AdmitProgramSnapshot).
        if (stream.Steady && batch.Events.IsEmpty && (batch.Image == stream.Image) && ContributionsMatchAccepted(contributions: batch.Contributions.Span, first: first, end: end)) {
            AdmitContacts(batch: in batch, tick: admission.Tick);
            return true;
        }
        Array.Clear(array: m_seen);
        // The fold reads only the live addresses, so only theirs start the batch at zero; a contribution to any other
        // address accumulates where nothing reads it.
        foreach (var channel in Mapping.Live) {
            var address = Mapping.Address(logicalId: channel);

            if (address < 0) { continue; }
            m_sum[address] = 0;
            m_maximum[address] = 0;
        }
        // Only the stream's own sources are read and written below; the other stream's keep what it last admitted.
        for (var index = first; (index < end); index++) {
            m_sourceScratch[index] = m_sources[index] with { RawValue = 0 };
        }
        foreach (var contribution in batch.Contributions.Span) {
            if (!m_handles.TryGetValue(key: contribution.Handle, value: out var index) || (index < first) || (index >= end) || m_seen[index]) {
                reason = "input.sources: unknown or duplicate source handle";
                return false;
            }
            m_seen[index] = true;
            var previous = m_sources[index];

            if ((contribution.Channel != previous.Source.Channel) || (contribution.Kind != previous.Source.Kind)) { reason = "input.sources: registered source contract differs"; return false; }
            var channel = contribution.Channel;
            var address = Mapping.Address(logicalId: channel);

            if ((address < 0) && (contribution.RawValue != 0)) { reason = "input.inactive: source targets an inactive action"; return false; }
            if (previous.AwaitingNeutral && (contribution.RawValue != 0) && !contribution.NeutralObserved) { reason = "input.neutral: released source must report neutral before re-actuation"; return false; }
            var raw = contribution.RawValue;
            var shape = m_catalog.Channels[channel].Shape;

            if ((shape != ChannelShape.Relative) && ((raw > FixedQ4816.One.Value) || (raw < ((shape == ChannelShape.Bipolar) ? -FixedQ4816.One.Value : 0)))) {
                reason = "input.range: source value is outside its channel shape";
                return false;
            }
            m_sourceScratch[index] = new(previous.Source, raw, contribution.Activation, false);
            if (address < 0) { continue; }
            if (shape is ChannelShape.Relative or ChannelShape.Bipolar or ChannelShape.Binary) { m_sum[address] += raw; } else { m_maximum[address] = Math.Max(val1: m_maximum[address], val2: raw); }
        }
        // The fold writes one bank in place: an intent rebuilt per channel copies the whole bank twice for each.
        var bank = default(ChannelValues);

        foreach (var channel in Mapping.Live) {
            var address = Mapping.Address(logicalId: channel);

            if (address < 0) { continue; }
            var shape = m_catalog.Channels[channel].Shape;

            if (shape == ChannelShape.Relative) { bank.SetRelative(ordinal: address, value: Mapping.Channels.ClampRelative(ordinal: address, raw: m_sum[address])); } else {
                var raw = ((shape == ChannelShape.Unipolar) ? m_maximum[address] :
                    (long)Int128.Clamp(m_sum[address], ((shape == ChannelShape.Bipolar) ? -FixedQ4816.One.Value : 0), FixedQ4816.One.Value));

                bank[address] = Mapping.Channels.Quantize(ordinal: address, value: FixedQ4816.FromRawBits(value: raw));
            }
        }
        var folded = new PlayerIntent(Channels: bank, SourceRay: batch.Image.SourceRay);

        if (folded != batch.Image) { reason = "input.image: complete source fold differs from final image"; return false; }
        if ((Epoch > 1) && (LastSwitch.Tick == admission.Tick)) {
            if (!batch.Events.IsEmpty || (batch.Image != stream.Image)) {
                reason = "input.barrier: fresh input for the new epoch starts on the following tick";
                return false;
            }
            for (var index = first; (index < end); index++) {
                if ((m_sourceScratch[index].RawValue != m_sources[index].RawValue) ||
                    (m_sourceScratch[index].Activation != m_sources[index].Activation)) {
                    reason = "input.barrier: source continuation cannot change during the switch tick";
                    return false;
                }
            }
        }
        var eventImage = stream.Image;
        var hasEvents = !batch.Events.IsEmpty;

        // The batch's holds overlay the accepted ones: an address the batch wrote reads its scratch entry, every other
        // address the accepted hold, and the commit copies only the addresses written.
        var holdsWritten = UInt128.Zero;

        if (hasEvents) {
            m_crossingHeld.CopyTo(array: m_crossingScratch, index: 0);
        }
        var sequence = stream.Sequence;
        var lastCapture = stream.LastCapture;
        var lastOffset = stream.LastOffset;
        var eventCount = 0;
        var moved = 0;

        foreach (var claimed in batch.Events.Span) {
            var input = claimed;

            if ((input.Channel >= m_catalog.Channels.Length) || !Mapping.IsLive(logicalId: input.Channel)) { reason = "input.event: unknown or inactive logical action"; return false; }
            if ((input.Sequence <= sequence) || (input.Kind > WorldInputEventKind.Text)) { reason = "input.sequence: duplicate, exhausted or invalid event kind"; return false; }
            var capture = default(WorldInputInterval);
            var found = false;

            if (input.CaptureTick == admission.Tick) { capture = admission; found = true; } else {
                foreach (var interval in captureIntervals) {
                    if (interval.Tick == input.CaptureTick) { capture = interval; found = true; break; }
                }
            }
            if (retime && !(
                found && (capture.Tick <= admission.Tick) && capture.Contains(offset: input.Offset) &&
                ((sequence == 0) || (capture.EngineStart > lastCapture.EngineStart) || ((capture.EngineStart == lastCapture.EngineStart) && (input.Offset >= lastOffset))) &&
                ((capture.Tick == admission.Tick) || ((admission.Time(default) - capture.Time(input.Offset)) <= m_lateness))
            )) {
                // The claim is late, ahead or out of order, so the event happened when it was admitted: in this
                // interval, no earlier than the last event, which keeps the checks below true by construction.
                capture = admission;
                input = input with {
                    CaptureTick = admission.Tick,
                    Offset = (((sequence != 0) && (lastCapture.EngineStart == admission.EngineStart)) ? lastOffset : default),
                };
                found = true;
                moved++;
            }
            if (!found || (capture.Tick > admission.Tick) || !capture.Contains(offset: input.Offset)) {
                reason = $"input.time: unknown, future or out-of-interval capture (captured at tick {input.CaptureTick}, admitted at tick {admission.Tick}, {captureIntervals.Length} earlier intervals held)";
                return false;
            }
            if ((sequence != 0) && ((capture.EngineStart < lastCapture.EngineStart) || ((capture.EngineStart == lastCapture.EngineStart) && (input.Offset < lastOffset)))) {
                reason = "input.time: capture must be monotonic with sequence";
                return false;
            }
            if ((capture.Tick != admission.Tick) && ((admission.Time(default) - capture.Time(input.Offset)) > m_lateness)) { reason = "input.late: capture exceeds the admitted lateness horizon"; return false; }
            var shape = m_catalog.Channels[input.Channel].Shape;
            var address = Mapping.Address(logicalId: input.Channel);
            var holdPress = 0UL;
            var id = checked(((m_eventId + ((ulong)eventCount)) + 1));
            // Whether the event moves the owner's composed level, and so enters the history: always while the other
            // stream holds nothing on the channel, never for a press or release it holds through.
            var recorded = true;

            switch (input.Kind) {
                case WorldInputEventKind.Press:
                case WorldInputEventKind.Release:
                    var press = (input.Kind == WorldInputEventKind.Press);
                    if ((shape != ChannelShape.Binary) || (input.RawValue != (press ? FixedQ4816.One.Value : 0)) ||
                        ((eventImage[address] != FixedQ4816.Zero) == press)) { reason = "input.transition: impossible press/release sequence"; return false; }
                    recorded = (other[address] == FixedQ4816.Zero);
                    holdPress = (press ? id : (((holdsWritten & (UInt128.One << address)) != 0) ? HoldScratch[address] : m_holds[address]).Press);
                    eventImage = eventImage.WithChannel(ordinal: address, value: (press ? FixedQ4816.One : FixedQ4816.Zero));
                    break;
                case WorldInputEventKind.AxisSample:
                    if ((shape is not (ChannelShape.Bipolar or ChannelShape.Unipolar)) || (input.RawValue > FixedQ4816.One.Value) ||
                        (input.RawValue < ((shape == ChannelShape.Bipolar) ? -FixedQ4816.One.Value : 0))) { reason = "input.event: invalid normalized axis sample"; return false; }
                    var sample = FixedQ4816.FromRawBits(value: input.RawValue);

                    if (other[address] != FixedQ4816.Zero) {
                        // The history samples the composed level, so its crossings are the owner's, not one stream's.
                        var before = Compose(address: address, left: eventImage[address], mapping: Mapping, right: other[address]);
                        var after = Compose(address: address, left: sample, mapping: Mapping, right: other[address]);

                        recorded = (after != before);
                        input = input with { RawValue = after.Value };
                    }
                    eventImage = eventImage.WithChannel(ordinal: address, value: sample);
                    break;
                case WorldInputEventKind.Text:
                    if ((shape != ChannelShape.Text) || (input.RawValue < 0) || (input.RawValue > 0x10ffff) || (input.RawValue is >= 0xd800 and <= 0xdfff)) {
                        reason = "input.text: expected one Unicode scalar on a live text channel";
                        return false;
                    }
                    break;
            }
            if (!recorded) {
                sequence = input.Sequence;
                lastCapture = capture;
                lastOffset = input.Offset;
                continue;
            }
            var record = new WorldInputRecord(id, Epoch, input, capture, admission, holdPress, Calibration: Calibration);

            if (!TryStageEvent(admission: admission, count: ref eventCount, prior: stepEvents, reason: out reason, record: record)) { return false; }
            if (input.Kind == WorldInputEventKind.AxisSample) {
                for (var crossing = 0; (crossing < m_crossings.Length); crossing++) {
                    var predicate = m_crossings[crossing];

                    if (predicate.Channel != input.Channel) { continue; }
                    var held = m_crossingScratch[crossing];
                    var orientation = ((m_policy.Crossings![crossing].FacingState is null) ? 1 : facing[crossing]);
                    var value = ((input.RawValue * predicate.Direction) * orientation);
                    var next = ((orientation != 0) && (held ? (value > (predicate.Release * predicate.Direction)) : (value >= (predicate.Press * predicate.Direction))));

                    if (next == held) { continue; }
                    m_crossingScratch[crossing] = next;
                    var derived = record with {
                        Id = checked(((m_eventId + ((ulong)eventCount)) + 1)),
                        Crossing = crossing,
                        Event = input with { Kind = WorldInputEventKind.AxisCrossing, RawValue = (next ? FixedQ4816.One.Value : 0) },
                    };

                    if (!TryStageEvent(admission: admission, count: ref eventCount, prior: stepEvents, reason: out reason, record: derived)) { return false; }
                }
            }
            if (input.Kind == WorldInputEventKind.Press) {
                HoldScratch[address] = new(input.Channel, id, record, false);
                holdsWritten |= (UInt128.One << address);
            } else if (input.Kind == WorldInputEventKind.Release) {
                HoldScratch[address] = default;
                holdsWritten |= (UInt128.One << address);
            }
            sequence = input.Sequence;
            lastCapture = capture;
            lastOffset = input.Offset;
        }
        foreach (var channel in Mapping.Live) {
            var address = Mapping.Address(logicalId: channel);

            if ((m_catalog.Channels[channel].Shape is ChannelShape.Binary or ChannelShape.Bipolar or ChannelShape.Unipolar) && (eventImage[address] != folded[address])) {
                reason = "input.image: ordered transitions disagree with final image";
                return false;
            }
        }
        var imageChanged = (folded != stream.Image);
        var scriptSourcesMoved = false;

        // A batch changes a source's value, activation and neutral latch, never its registration, so only a source whose
        // state moved is written back.
        for (var index = first; (index < end); index++) {
            ref readonly var next = ref m_sourceScratch[index];
            ref var accepted = ref m_sources[index];

            if ((next.RawValue != accepted.RawValue) || (next.Activation != accepted.Activation) || (next.AwaitingNeutral != accepted.AwaitingNeutral)) {
                accepted = next;
                scriptSourcesMoved |= script;
                if (script) { m_scriptActivation = Math.Max(val1: m_scriptActivation, val2: next.Activation); }
            }
        }
        // The script sources fold into the retained digest, since they move only when a scripted press starts or ends.
        if (scriptSourcesMoved) { TouchRetained(); }
        if (hasEvents) {
            TouchRetained();
            for (var written = holdsWritten; (written != 0); written &= (written - 1)) {
                var address = (int)UInt128.TrailingZeroCount(value: written);

                m_holds[address] = HoldScratch[address];
            }
            m_crossingScratch.CopyTo(array: m_crossingHeld, index: 0);
            ReserveHistory(count: (m_count + eventCount));
            for (var index = 0; (index < eventCount); index++) { m_history[((m_head + m_count++) % m_history.Length)] = m_eventScratch[index]; }
            stream.Sequence = sequence;
            stream.LastCapture = lastCapture;
            stream.LastOffset = lastOffset;
            m_eventId += ((ulong)eventCount);
            RetimedEvents += moved;
        }
        // The step's count moves only with an event: a batch without one leaves it as the steady branch does, so an owner
        // that folds a held image afresh (a restored one, whose steadiness is not yet verified) hashes as one that skipped it.
        if (eventCount > 0) {
            m_step = admission.Tick;
            m_stepEvents = (stepEvents + eventCount);
        }
        stream.Image = folded;
        stream.Steady = true;
        if (hasEvents || imageChanged) {
            Array.Clear(array: m_matchCached);
        }
        AdmitContacts(batch: in batch, tick: admission.Tick);
        return true;
    }
    /// <summary>Returns the pointing-contact events admitted for one tick, in the order they happened, or none when no
    /// batch for that tick carried any. A contact is the tick's alone: a later tick reads none of it.</summary>
    /// <param name="tick">The simulation tick.</param>
    /// <returns>The tick's contacts.</returns>
    public ReadOnlySpan<SurfaceContact> ContactsAt(ulong tick) => ((m_contactTick == tick)
        ? m_contacts.AsSpan(start: 0, length: m_contactCount)
        : []);

    // Keeps an admitted batch's contacts for its tick, after any the tick's earlier batches carried, up to the per-tick
    // bound. The switch tick admits none, as it admits no fresh event: a new epoch's input starts on the following tick.
    private void AdmitContacts(in WorldInputBatch batch, ulong tick) {
        if (m_contactTick != tick) {
            m_contactTick = tick;
            m_contactCount = 0;
        }
        if (batch.Contacts.IsEmpty || ((Epoch > 1) && (LastSwitch.Tick == tick))) {
            return;
        }

        foreach (var contact in batch.Contacts.Span) {
            if (m_contactCount == m_contacts.Length) {
                return;
            }

            m_contacts[m_contactCount++] = contact;
        }
    }

    private readonly SurfaceContact[] m_contacts = new SurfaceContact[SurfaceContact.MaximumPerTick];
    private int m_contactCount;
    private ulong m_contactTick = ulong.MaxValue;

    // Whether a stream's contributions are exactly the levels its sources (the registry from first up to end) hold.
    private bool ContributionsMatchAccepted(ReadOnlySpan<WorldInputContribution> contributions, int first, int end) {
        var cursor = 0;

        for (var index = first; (index < end); index++) {
            ref readonly var state = ref m_sources[index];

            if ((cursor < contributions.Length) && (contributions[cursor].Handle == state.Source.Handle)) {
                ref readonly var contribution = ref contributions[cursor];

                if (contribution.NeutralObserved || state.AwaitingNeutral ||
                    (contribution.Channel != state.Source.Channel) ||
                    (contribution.Kind != state.Source.Kind) ||
                    (contribution.RawValue != state.RawValue) ||
                    (contribution.Activation != state.Activation)) {
                    return false;
                }
                cursor++;
            } else if (state.RawValue != 0) {
                return false;
            }
        }
        return (cursor == contributions.Length);
    }

    private bool TryStageEvent(WorldInputRecord record, ref int count, int prior, WorldInputInterval admission, out string reason) {
        if ((count >= (m_scratchCapacity - prior)) || (count >= Math.Max(val1: 0, val2: (m_policy.EventCapacity - m_count)))) {
            RefusedBatches++;
            Array.Clear(array: m_history);
            m_head = 0;
            m_count = 0;
            Switch(Mapping, admission, reset: true);
            reason = "input.capacity: derived events exceed step or retained history capacity; owner reset";
            return false;
        }
        if (count >= m_eventScratch.Length) {
            Array.Resize(array: ref m_eventScratch, newSize: ArrayCapacity.Grown(ceiling: m_scratchCapacity, current: m_eventScratch.Length, minimum: 8, required: (count + 1)));
        }
        m_eventScratch[count++] = record;
        reason = string.Empty;
        return true;
    }

    /// <summary>Requires neutral observations from a replaced profile before any source may act in its new meaning. A
    /// scripted press the replaced owner still held must end before the script stream presses again; one it held nothing
    /// on presses at once.</summary>
    /// <param name="previous">The owner this one replaces.</param>
    public void RequireNeutralSources(WorldInputOwner previous) {
        TouchRetained();
        for (var index = 0; (index < m_profileCount); index++) {
            m_sources[index] = m_sources[index] with { RawValue = 0, AwaitingNeutral = true };
        }
        for (var index = m_profileCount; (index < m_sources.Length); index++) {
            var name = m_sources[index].Source.Name;
            var held = false;

            foreach (var prior in previous.ScriptSources) {
                if (prior.Source.Name == name) { held = ((prior.RawValue != 0) || prior.AwaitingNeutral); break; }
            }
            m_sources[index] = m_sources[index] with { RawValue = 0, AwaitingNeutral = held };
        }
        m_profile.Image = default;
        m_profile.Steady = false;
        m_script.Image = default;
        m_script.Steady = false;
        m_scriptActivation = previous.m_scriptActivation;
        Array.Clear(array: m_holds);
        Epoch = checked((previous.Epoch + 1));
        m_eventId = previous.m_eventId;
    }
    /// <summary>Replaces a source profile under the same input contract, preserving only identical source meanings.</summary>
    public void InheritProfile(WorldInputOwner previous, WorldInputInterval interval) {
        var checkpoint = previous.Capture();
        var sources = new WorldInputSourceState[m_sources.Length];
        var rebound = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var old in previous.m_sources) {
            if ((old.Source.Kind == WorldInputContributionKind.Level) &&
                !m_sources.Any(predicate: current => SameMeaning(left: old.Source, right: current.Source))) { rebound.Add(item: old.Source.Name); }
        }
        foreach (var current in m_sources) {
            if ((current.Source.Kind == WorldInputContributionKind.Level) &&
                !previous.m_sources.Any(predicate: old => SameMeaning(left: old.Source, right: current.Source))) { rebound.Add(item: current.Source.Name); }
        }
        for (var index = 0; (index < sources.Length); index++) {
            var target = m_sources[index].Source;

            sources[index] = new(Activation: 0, AwaitingNeutral: true, RawValue: 0, Source: target);
            foreach (var prior in previous.m_sources) {
                if (SameMeaning(left: prior.Source, right: target) && ((target.Kind != WorldInputContributionKind.Level) || !rebound.Contains(item: target.Name))) {
                    sources[index] = prior with { Source = target };
                    break;
                }
            }
        }
        Restore(checkpoint: checkpoint with { Revision = Revision, Sources = sources });
        Switch(Mapping, interval);

        static bool SameMeaning(WorldInputSource left, WorldInputSource right) => ((left.Name == right.Name) &&
            (left.Channel == right.Channel) && (left.Kind == right.Kind) && (left.Binding == right.Binding));
    }
    /// <summary>Installs a committed mode/dispatch boundary; source provenance is filtered before refolding.</summary>
    public void Switch(WorldInputMapping next, WorldInputInterval interval, ulong consumedActivation = 0, bool reset = false,
        scoped ReadOnlySpan<ulong> consumedActivations = default) {
        ReadOnlySpan<ulong> single = new(reference: in consumedActivation);

        if (consumedActivations.IsEmpty && (consumedActivation != 0)) { consumedActivations = single; }
        if (consumedActivations.Length > WorldInputSwitch.MaximumConsumedActivations) { throw new ArgumentException(message: "input boundary exceeds its activation budget", paramName: nameof(consumedActivations)); }
        var previous = Mapping;

        TouchRetained();
        Expire(now: interval);
        if (m_switchCount == m_switchCapacity) {
            RefusedBatches++;
            reset = true;
            Array.Clear(array: m_switches);
            m_switchHead = 0;
            m_switchCount = 0;
        }
        Array.Clear(array: HoldScratch);
        m_reboundActivations.Clear();
        m_reboundSources.Clear();
        foreach (var source in m_sources) {
            if ((source.Source.Kind == WorldInputContributionKind.Level) &&
                (source.RawValue != 0) && (reset || !m_catalog.Keeps(previous, next, source.Source.Channel))) {
                if (source.Activation != 0) { m_reboundActivations.Add(item: source.Activation); }
                m_reboundSources.Add(item: source.Source.Name);
            }
        }
        for (var index = 0; (index < m_sources.Length); index++) {
            var source = m_sources[index];
            var channel = source.Source.Channel;
            var keep = (!reset && m_catalog.Keeps(from: previous, logicalId: channel, to: next) && (source.Source.Kind != WorldInputContributionKind.Relative) &&
                ((source.Source.Kind != WorldInputContributionKind.Level) ||
                    (!m_reboundSources.Contains(item: source.Source.Name) && !m_reboundActivations.Contains(item: source.Activation))));

            if (!keep) {
                m_sources[index] = source with {
                    RawValue = 0,
                    AwaitingNeutral = (source.AwaitingNeutral || (source.RawValue != 0) ||
                    ((source.Source.Kind == WorldInputContributionKind.Level) && m_reboundSources.Contains(item: source.Source.Name))),
                };
                continue;
            }
            var address = next.Address(logicalId: channel);
            var hold = m_holds[previous.Address(logicalId: channel)];

            if ((source.RawValue != 0) && (hold.Press != 0)) {
                HoldScratch[address] = hold with { Consumed = (hold.Consumed || consumedActivations.Contains(value: hold.Origin.Event.Activation)) };
            }
        }
        // Each stream refolds from the sources it keeps (the others now read zero); a hold survives where the composed
        // level does.
        var image = FoldSources(first: 0, end: m_profileCount, mapping: next);
        var scriptImage = FoldSources(first: m_profileCount, end: m_sources.Length, mapping: next);

        foreach (var channel in next.Live) {
            var address = next.Address(logicalId: channel);

            if ((address >= 0) && (m_catalog.Channels[channel].Shape != ChannelShape.Relative) &&
                (Compose(address: address, left: image[address], mapping: next, right: scriptImage[address]) == FixedQ4816.Zero)) { HoldScratch[address] = default; }
        }
        var cancellations = 0;

        foreach (var hold in m_holds) {
            if ((hold.Press != 0) && ((next.Address(logicalId: hold.Channel) < 0) || (HoldScratch[next.Address(logicalId: hold.Channel)].Press != hold.Press))) { cancellations++; }
        }
        if ((m_count + cancellations) > m_historyCapacity) {
            // A terminal boundary cannot be refused. Overflow resets all continuation and uses the reserved cancellation slots.
            RefusedBatches++;
            Array.Clear(array: m_history);
            m_head = 0;
            m_count = 0;
            Array.Clear(array: HoldScratch);
            image = default;
            scriptImage = default;
            reset = true;
            for (var index = 0; (index < m_sources.Length); index++) {
                var source = m_sources[index];

                m_sources[index] = source with { RawValue = 0, AwaitingNeutral = (source.AwaitingNeutral || (source.RawValue != 0)) };
            }
        }
        var epoch = checked((Epoch + 1));

        ReserveHistory(count: (m_count + cancellations));
        foreach (var hold in m_holds) {
            if ((hold.Press == 0) || ((next.Address(logicalId: hold.Channel) >= 0) && (HoldScratch[next.Address(logicalId: hold.Channel)].Press == hold.Press))) { continue; }
            var cause = (consumedActivations.Contains(value: hold.Origin.Event.Activation) ? hold.Origin.Event.Activation : 0);
            var input = new WorldInputEvent(hold.Channel, WorldInputEventKind.Cancel, 0, interval.Tick, default, 0, cause);

            m_history[((m_head + m_count++) % m_history.Length)] = new(checked(++m_eventId), epoch, input, interval, interval, hold.Press, Calibration: Calibration);
        }
        var decisions = new List<WorldInputContinuation>();

        foreach (var channel in previous.Live) {
            var address = previous.Address(logicalId: channel);

            if (address < 0) { continue; }
            // The mapping is still the previous one, so Combined reads the level the boundary closes.
            var prior = Combined(address: address).Value;

            if (prior == 0) { continue; }
            var target = next.Address(logicalId: channel);
            var raw = ((target >= 0) ? Compose(address: target, left: image[target], mapping: next, right: scriptImage[target]).Value : 0);
            var hold = m_holds[address];
            var reason = (reset ? WorldInputContinuationReason.Reset : ((raw != 0) ? WorldInputContinuationReason.Kept :
                ((target < 0) ? WorldInputContinuationReason.Inactive : (!m_catalog.Keeps(from: previous, logicalId: channel, to: next) ? WorldInputContinuationReason.Unlisted :
                WorldInputContinuationReason.Rebound))));

            decisions.Add(item: new(channel, prior, raw, reason, hold.Press, ((hold.Press == 0) ? default : hold.Origin.Time(policy: WorldInputJudgement.Capture))));
        }
        HoldScratch.CopyTo(array: m_holds, index: 0);
        Mapping = next;
        m_profile = new StreamState { Image = image };
        m_script = new StreamState { Image = scriptImage };
        for (var crossing = 0; (crossing < m_crossings.Length); crossing++) {
            if (reset || !m_catalog.Keeps(previous, next, m_crossings[crossing].Channel)) { m_crossingHeld[crossing] = false; }
        }
        Epoch = epoch;
        LastSwitch = new(interval, Epoch, previous.Id, next.Id, consumedActivations.ToArray(), reset, decisions.ToArray());
        ReserveSwitches(count: (m_switchCount + 1));
        m_switches[((m_switchHead + m_switchCount++) % m_switches.Length)] = LastSwitch;
        foreach (var claims in m_claimed) { Array.Clear(array: claims); }
        Array.Clear(array: m_matchCached);
    }
    // Folds the held levels of the registry's sources from first up to end under a mapping, by the rule an admission
    // folds a batch's contributions by: binary and bipolar levels sum and clamp, unipolar levels take their maximum, each
    // quantized to its channel. Relative channels hold no level and stay at rest.
    private PlayerIntent FoldSources(int first, int end, WorldInputMapping mapping) {
        Array.Clear(array: m_sum);
        Array.Clear(array: m_maximum);
        for (var index = first; (index < end); index++) {
            var source = m_sources[index];
            var address = mapping.Address(logicalId: source.Source.Channel);
            var shape = m_catalog.Channels[source.Source.Channel].Shape;

            if ((source.RawValue == 0) || (address < 0) || (shape == ChannelShape.Relative)) { continue; }
            if (shape is ChannelShape.Bipolar or ChannelShape.Binary) { m_sum[address] += source.RawValue; } else { m_maximum[address] = Math.Max(val1: m_maximum[address], val2: source.RawValue); }
        }
        var bank = default(ChannelValues);

        foreach (var channel in mapping.Live) {
            var address = mapping.Address(logicalId: channel);
            var shape = m_catalog.Channels[channel].Shape;

            if ((address < 0) || (shape == ChannelShape.Relative)) { continue; }
            var raw = ((shape == ChannelShape.Unipolar) ? m_maximum[address] :
                (long)Int128.Clamp(m_sum[address], ((shape == ChannelShape.Bipolar) ? -FixedQ4816.One.Value : 0), FixedQ4816.One.Value));

            bank[address] = mapping.Channels.Quantize(ordinal: address, value: FixedQ4816.FromRawBits(value: raw));
        }
        return new PlayerIntent(Channels: bank);
    }
    /// <summary>Changes calibration at an unconditional epoch boundary; historical records keep their admitted value.</summary>
    public bool TryCalibrate(FixedQ4816 value, WorldInputInterval interval) {
        if ((value < -m_calibrationLimit) || (value > m_calibrationLimit)) { return false; }
        if (value == Calibration) { return true; }
        Switch(Mapping, interval, reset: true);
        Calibration = value;
        return true;
    }

    private static FixedQ4816 Parse(decimal value) => FixedQ4816.Parse(value.ToString(provider: CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
}
