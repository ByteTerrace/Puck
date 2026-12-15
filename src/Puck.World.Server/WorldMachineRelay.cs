using Puck.Abstractions.Machines;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.Networking;
using Puck.World.Protocol;

namespace Puck.World.Server;

// A world's machines reach a client that presents the world on another authority as their inputs, never as pictures
// (src/Puck.World.Server/README.md): the authority records every call its tick makes into its machine host
// (WorldMachineTape), and a client starts a copy of the machines from an image of them and replays those calls
// (WorldMachineReplica). The same content and the same calls give the same machine state on every machine (AGENTS.md
// rule 4), and a digest the authority sends every DigestInterval ticks shows when they do not.

/// <summary>One prepared asset a relayed machine runs: the executable bytes its provider was created with, keyed by the
/// configuration field that named them. The replica creates its machine from these bytes and opens no path.</summary>
/// <param name="FieldPath">The dotted configuration field that names the asset (<c>content.path</c>).</param>
/// <param name="Path">The path the authority's declaration names, a label only.</param>
/// <param name="Image">The executable bytes the provider was created with.</param>
/// <param name="ContentHash">The pin of the bytes the authority read.</param>
/// <param name="ImageHash">The pin of <paramref name="Image"/> when a content provider prepared it, or
/// <see langword="null"/> when the bytes ran as read.</param>
/// <param name="Role">The field's role.</param>
public sealed record WorldMachineReplicaAsset(string FieldPath, string Path, byte[] Image, string ContentHash, string? ImageHash, MachineFieldRole Role);
/// <summary>One machine as it runs on its authority: its declaration with the content it runs now, the assets its
/// provider was created with and the tick's verdicts, beside its runtime image in <see cref="WorldMachineReplicaImage.Host"/>.</summary>
/// <param name="Name">The authored instance name.</param>
/// <param name="Engine">The provider id.</param>
/// <param name="Configuration">The configuration the provider was created with, as JSON text.</param>
/// <param name="Running">Whether the host advances the instance.</param>
/// <param name="ContentSelection">The library title the instance runs, 0 for its own content.</param>
/// <param name="GatedOff">Whether its <see cref="WorldMachine.RunsWhen"/> held it back at the last tick.</param>
/// <param name="Unattended">Whether nobody attended it at the last tick.</param>
/// <param name="Assets">The prepared assets the provider was created with.</param>
public sealed record WorldMachineReplicaInstance(string Name, string Engine, string Configuration, bool Running, int ContentSelection,
    bool GatedOff, bool Unattended, IReadOnlyList<WorldMachineReplicaAsset> Assets);
/// <summary>The image a replica of a world's machines starts from: every relayed machine as it runs, and the host's
/// checkpoint of their runtimes, slots and links, taken at a tick boundary.</summary>
/// <param name="Instances">The relayed machines, in instance-name order.</param>
/// <param name="Host">The host checkpoint over exactly <paramref name="Instances"/>.</param>
public sealed record WorldMachineReplicaImage(IReadOnlyList<WorldMachineReplicaInstance> Instances, WorldMachineHostCheckpoint Host);

/// <summary>One decoded machine record of an observation stream: an image to start from, or the calls of one
/// authoritative tick to replay.</summary>
/// <param name="Epoch">The authority's tape epoch: a record of another epoch than the replica's image is not
/// replayed.</param>
/// <param name="Tick">The authoritative tick the record ends at.</param>
/// <param name="Image">The image to start from, or <see langword="null"/> for a step record.</param>
/// <param name="Unavailable">Why the authority sends no image, or <see langword="null"/>.</param>
/// <param name="Calls">The encoded calls of the tick (<see cref="WorldMachineRelay.Replay"/>), empty for an image.</param>
/// <param name="Digests">Each relayed machine's state digest after <paramref name="DigestTick"/>, or empty between
/// digests.</param>
/// <param name="DigestTick">The earlier tick of the same epoch whose state <paramref name="Digests"/> describe: the
/// authority captures a digest at its tick and sends it on the first record after the capture completes. Zero when
/// <paramref name="Digests"/> is empty.</param>
public sealed record WorldMachineRelayRecord(ulong Epoch, ulong Tick, WorldMachineReplicaImage? Image, string? Unavailable, byte[] Calls,
    IReadOnlyList<KeyValuePair<string, ulong>> Digests, ulong DigestTick = 0UL);

/// <summary>The wire form of a world's machine calls and images, shared by the authority's tape and the client's
/// replica, so the one encoding is the one decoding.</summary>
public static class WorldMachineRelay {
    /// <summary>The authoritative ticks between two digests of the relayed machines' state.</summary>
    public const ulong DigestInterval = 150UL;

    private const byte GateCall = 1;
    private const byte WriteCall = 2;
    private const byte AdvanceCall = 3;
    private const byte ImageRecord = 1;
    private const byte StepRecord = 2;
    private const byte UnavailableRecord = 3;
    private const int MaxCount = 65536;

    /// <summary>Writes a gate call (<see cref="IWorldMachineHost.GateRunning"/>).</summary>
    public static void WriteGate(WireWriter writer, string instance, bool runs, bool attended) {
        writer.WriteByte(value: GateCall);
        writer.WriteString(value: instance);
        writer.WriteByte(value: (byte)((runs ? 1 : 0) | (attended ? 2 : 0)));
    }
    /// <summary>Writes a hardware write (<see cref="IWorldMachineHost.WriteHardware"/>).</summary>
    public static void WriteWrite(WireWriter writer, string instance, ulong generation, in MachineMemoryAddress address, ulong value, MachineAccessMode mode) {
        writer.WriteByte(value: WriteCall);
        writer.WriteString(value: instance);
        writer.WriteUInt64(value: generation);
        writer.WriteString(value: address.Space);
        writer.WriteUInt64(value: address.Address);
        writer.WriteInt32(value: address.Width);
        writer.WriteUInt64(value: value);
        writer.WriteByte(value: (byte)mode);
    }
    /// <summary>Writes a step (<see cref="IWorldMachineHost.TryAdvance"/>) with each screen's whole pad lane, its timed
    /// changes within the step included.</summary>
    public static void WriteAdvance(WireWriter writer, ulong stepTicks, ReadOnlySpan<ScreenPadSnapshot> pads, IReadOnlySet<int>? withheldScreens) {
        writer.WriteByte(value: AdvanceCall);
        writer.WriteUInt64(value: stepTicks);
        var count = 0;
        foreach (var pad in pads) { if (withheldScreens?.Contains(pad.ScreenIndex) != true) { count++; } }
        writer.WriteInt32(value: count);
        foreach (var pad in pads) {
            if (withheldScreens?.Contains(pad.ScreenIndex) == true) { continue; }
            writer.WriteInt32(value: pad.ScreenIndex);
            writer.WriteNullableString(value: pad.Port);
            WritePad(writer: writer, pad: pad.Pad);
            if (pad.Timeline is { } timeline) {
                writer.WriteBoolean(value: true);
                WritePad(writer: writer, pad: timeline.Start);
                writer.WriteInt32(value: timeline.Changes.Length);
                foreach (var change in timeline.Changes) {
                    writer.WriteUInt64(value: change.OffsetTicks);
                    WritePad(writer: writer, pad: change.Pad);
                }
            } else {
                writer.WriteBoolean(value: false);
            }
        }
    }
    // A pad crosses the wire in its own one encoding (MachinePadState.Encode), the bytes a machine checkpoint holds it in.
    private static void WritePad(WireWriter writer, in MachinePadState pad) {
        Span<byte> bytes = stackalloc byte[MachinePadState.EncodedBytes];
        pad.Encode(destination: bytes);
        writer.WriteBytes(value: bytes);
    }
    private static MachinePadState ReadPad(ref WireReader reader) {
        var bytes = reader.ReadFixedBytes(count: MachinePadState.EncodedBytes);

        return (bytes.IsEmpty ? MachinePadState.Neutral : MachinePadState.Decode(source: bytes));
    }

    /// <summary>Replays one tick's encoded calls into a replica host, in the order the authority made them.</summary>
    /// <param name="host">The replica host.</param>
    /// <param name="calls">The encoded calls.</param>
    /// <param name="steps">The steps replayed, added to.</param>
    /// <returns><see langword="null"/> when every call replayed, else why the record could not be read.</returns>
    public static string? Replay(IWorldMachineHost host, ReadOnlySpan<byte> calls, ref long steps) {
        var reader = new WireReader(bytes: calls);

        try {
            while (!reader.Failed && (reader.Remaining > 0)) {
                switch (reader.ReadByte()) {
                    case GateCall: {
                            var instance = reader.ReadRequiredString(field: "machine gate instance");
                            var verdicts = reader.ReadByte();
                            host.GateRunning(attended: ((verdicts & 2) != 0), instance: instance, runs: ((verdicts & 1) != 0));
                            break;
                        }
                    case WriteCall: {
                            var instance = reader.ReadRequiredString(field: "machine write instance");
                            var generation = reader.ReadUInt64();
                            var address = new MachineMemoryAddress(Space: reader.ReadRequiredString(field: "machine write space"), Address: reader.ReadUInt64(), Width: reader.ReadInt32());
                            var value = reader.ReadUInt64();
                            var mode = (MachineAccessMode)reader.ReadByte();
                            if (!reader.Failed) { _ = host.WriteHardware(address: address, generation: generation, instance: instance, mode: mode, value: value); }
                            break;
                        }
                    case AdvanceCall: {
                            var stepTicks = reader.ReadUInt64();
                            var count = reader.ReadCount(field: "machine pads", maximum: MaxCount, minimum: 0);
                            var pads = new ScreenPadSnapshot[count];
                            for (var index = 0; ((index < count) && !reader.Failed); index++) {
                                var screen = reader.ReadInt32();
                                var port = reader.ReadNullableString(field: "machine pad port");
                                var pad = ReadPad(reader: ref reader);
                                MachinePadTimeline? timeline = null;
                                if (reader.ReadBoolean()) {
                                    timeline = new MachinePadTimeline();
                                    timeline.Reset(start: ReadPad(reader: ref reader));
                                    var changes = reader.ReadCount(field: "machine pad changes", maximum: MaxCount, minimum: 0);
                                    for (var change = 0; ((change < changes) && !reader.Failed); change++) {
                                        var offset = reader.ReadUInt64();
                                        timeline.Add(offsetTicks: offset, pad: ReadPad(reader: ref reader));
                                    }
                                }
                                pads[index] = new ScreenPadSnapshot(ScreenIndex: screen, Pad: pad, Timeline: timeline, Port: port);
                            }
                            if (!reader.Failed) {
                                host.Advance(pads: pads, stepTicks: stepTicks);
                                steps++;
                            }
                            break;
                        }
                    default:
                        return "an unknown machine call";
                }
            }
        } catch (Exception exception) when (exception is ArgumentException or InvalidDataException) {
            return exception.Message;
        }

        return (reader.Failed ? reader.Failure.ToString() : null);
    }

    /// <summary>Encodes an image record, followed by the step records since the image was taken.</summary>
    public static byte[] EncodeImage(ulong epoch, ulong tick, WorldMachineReplicaImage image) {
        var writer = new WireWriter();

        writer.WriteByte(value: ImageRecord);
        writer.WriteUInt64(value: epoch);
        writer.WriteUInt64(value: tick);
        writer.WriteBlock(value: WireRecordSupport.Encode(value: image.Host));
        writer.WriteArray(items: image.Instances, writeItem: static (w, row) => {
            w.WriteString(value: row.Name);
            w.WriteString(value: row.Engine);
            w.WriteString(value: row.Configuration);
            w.WriteBoolean(value: row.Running);
            w.WriteInt32(value: row.ContentSelection);
            w.WriteBoolean(value: row.GatedOff);
            w.WriteBoolean(value: row.Unattended);
            w.WriteArray(items: row.Assets, writeItem: static (a, asset) => {
                a.WriteString(value: asset.FieldPath);
                a.WriteString(value: asset.Path);
                a.WriteBlock(value: asset.Image);
                a.WriteString(value: asset.ContentHash);
                a.WriteNullableString(value: asset.ImageHash);
                a.WriteByte(value: (byte)asset.Role);
            });
        });

        return writer.ToArray();
    }
    /// <summary>Encodes the record that says why the authority sends no image of its machines.</summary>
    public static byte[] EncodeUnavailable(ulong epoch, ulong tick, string reason) {
        var writer = new WireWriter();

        writer.WriteByte(value: UnavailableRecord);
        writer.WriteUInt64(value: epoch);
        writer.WriteUInt64(value: tick);
        writer.WriteString(value: reason);

        return writer.ToArray();
    }
    /// <summary>Encodes one tick's step record: its calls and, on the record after a digest's capture completes, the
    /// digests of the earlier tick <paramref name="digestTick"/>.</summary>
    public static byte[] EncodeStep(ulong epoch, ulong tick, ReadOnlySpan<byte> calls, IReadOnlyList<KeyValuePair<string, ulong>> digests, ulong digestTick) {
        var writer = new WireWriter(capacity: (calls.Length + 64));

        writer.WriteByte(value: StepRecord);
        writer.WriteUInt64(value: epoch);
        writer.WriteUInt64(value: tick);
        writer.WriteBlock(value: calls);
        writer.WriteUInt64(value: digestTick);
        writer.WriteArray(items: digests, writeItem: static (w, pair) => { w.WriteString(value: pair.Key); w.WriteUInt64(value: pair.Value); });

        return writer.ToArray();
    }
    /// <summary>Decodes one machine record.</summary>
    /// <param name="body">The record's body, behind its stream stamp.</param>
    /// <param name="record">The record on success.</param>
    /// <param name="failure">Why the record did not decode.</param>
    /// <returns>Whether the record decoded.</returns>
    public static bool TryDecode(ReadOnlySpan<byte> body, out WorldMachineRelayRecord? record, out string? failure) {
        var reader = new WireReader(bytes: body);
        record = null;

        try {
            var kind = reader.ReadByte();
            var epoch = reader.ReadUInt64();
            var tick = reader.ReadUInt64();

            switch (kind) {
                case ImageRecord: {
                        var hostBytes = reader.ReadBlock(field: "machine image host", maxBytes: WorldAuthorityCheckpointCodec.MaxSectionBytes);
                        var instances = reader.ReadArray(field: "machine image instances", maximum: MaxCount, readItem: static (ref WireReader r) => new WorldMachineReplicaInstance(
                            Name: r.ReadRequiredString(field: "machine name"),
                            Engine: r.ReadRequiredString(field: "machine engine"),
                            Configuration: r.ReadString(field: "machine configuration", maxBytes: WireLimits.MaxDocumentBytes),
                            Running: r.ReadBoolean(),
                            ContentSelection: r.ReadInt32(),
                            GatedOff: r.ReadBoolean(),
                            Unattended: r.ReadBoolean(),
                            Assets: r.ReadArray(field: "machine assets", maximum: MaxCount, readItem: static (ref WireReader a) => new WorldMachineReplicaAsset(
                                FieldPath: a.ReadRequiredString(field: "machine asset field"),
                                Path: a.ReadString(field: "machine asset path"),
                                Image: a.ReadBlock(field: "machine asset image", maxBytes: WorldAuthorityCheckpointCodec.MaxSectionBytes),
                                ContentHash: a.ReadString(field: "machine asset hash"),
                                ImageHash: a.ReadNullableString(field: "machine asset image hash"),
                                Role: (MachineFieldRole)a.ReadByte()
                            ))
                        ));
                        if (reader.Failed) { break; }
                        if (!WorldAuthorityCheckpointCodec.TryDecodeSection(bytes: hostBytes, name: "machine", reason: out var reason, section: out WorldMachineHostCheckpoint host)) {
                            failure = reason;
                            return false;
                        }
                        record = new WorldMachineRelayRecord(Calls: [], Digests: [], Epoch: epoch, Image: new WorldMachineReplicaImage(Host: host, Instances: instances), Tick: tick, Unavailable: null);
                        break;
                    }
                case StepRecord: {
                        var calls = reader.ReadBlock(field: "machine calls", maxBytes: WorldAuthorityCheckpointCodec.MaxSectionBytes);
                        var digestTick = reader.ReadUInt64();
                        var digests = reader.ReadArray(field: "machine digests", maximum: MaxCount, readItem: static (ref WireReader r) => new KeyValuePair<string, ulong>(
                            r.ReadRequiredString(field: "machine digest name"), r.ReadUInt64()));
                        record = new WorldMachineRelayRecord(Calls: calls, Digests: digests, Epoch: epoch, Image: null, Tick: tick, Unavailable: null, DigestTick: digestTick);
                        break;
                    }
                case UnavailableRecord:
                    record = new WorldMachineRelayRecord(Calls: [], Digests: [], Epoch: epoch, Image: null, Tick: tick, Unavailable: reader.ReadString(field: "machine unavailable reason"));
                    break;
                default:
                    failure = $"an unknown machine record kind {kind}";
                    return false;
            }
        } catch (ArgumentException exception) {
            failure = exception.Message;
            return false;
        }
        if (reader.Failed || (record is null)) {
            failure = reader.Failure.ToString();
            record = null;
            return false;
        }
        failure = null;
        return true;
    }
    /// <summary>Digests one runtime image: the value a replica compares with the authority's after the same tick.</summary>
    public static ulong Digest(ReadOnlySpan<byte> runtimeState) => ProbeHash.Compute(values: runtimeState);
}

/// <summary>
/// The authority's record of every call its tick makes into its machine host, for the clients that run the world's
/// machines from their inputs (<see cref="WorldMachineReplica"/>). The tick writes each call as it makes it
/// (<c>WorldTick.GateMachines</c>, the step's <see cref="IWorldMachineHost.TryAdvance"/>, a binding's
/// <see cref="IWorldMachineHost.WriteHardware"/>); a stream seals the calls once per authoritative tick and sends them to
/// its recipient. A change that replaces machines rather than steps them (a new document, a restore, an operation, a
/// cable, a new instance revision) ends the epoch, and every recipient is sent a new image. It records nothing while no
/// stream relays it.
/// <para>
/// Invariant: a replica is at the authority's machine state for every tick it has replayed. Enforced by this tape being
/// written at the only three places the tick calls into the host each tick, and by the epoch ending at every other
/// mutating call; a call added elsewhere is caught by the digest (<see cref="WorldMachineRelay.DigestInterval"/>), which
/// the replica counts and answers with a new image. Every member runs on the authority's tick thread.
/// </para>
/// <para>
/// An image is taken in two halves: the tick it is asked for orders its capture behind the machines' accepted work
/// (<see cref="IWorldMachineHost.BeginCaptureReplica"/>), and a pool thread waits for the capture and encodes it, while
/// the tick goes on and the tape keeps the step records after the image's tick. A stream that asked is sent the image and
/// those records on the first tick after it is ready, so the image costs the tick only what the host holds itself.
/// </para>
/// <para>
/// A digest is taken the same way: the tick it is due at orders each runtime's capture behind the machines' accepted work
/// (<see cref="IWorldMachineHost.BeginCaptureDigests"/>), a pool thread waits for the captures and hashes them, and the
/// first record sealed after they complete carries them with the tick they describe, which the replica compares with its
/// own digest of that tick. An epoch that ends drops a digest still pending, so a digest never describes another epoch's
/// machines.
/// </para>
/// </summary>
public sealed class WorldMachineTape {
    // The ticks of records a held image may be followed by before a new recipient is sent a fresh image instead.
    private const int ShareTicks = 300;

    private readonly WireWriter m_calls = new(capacity: 1024);
    private readonly List<(ulong Tick, byte[] Record)> m_since = [];
    private ulong m_epoch = 1UL;
    private ulong m_revision = ulong.MaxValue;
    private int m_watchers;
    private byte[]? m_image;
    // The image of m_imageTick while a pool thread still captures and encodes it.
    private Task<byte[]>? m_pending;
    private string? m_unavailable;
    private ulong m_imageTick;
    // Whether this epoch's machines were imaged for a stream, so a replica of them may be running and is owed digests.
    private bool m_imaged;
    // The digests of m_digestTick while a pool thread still captures and hashes them.
    private Task<IReadOnlyList<KeyValuePair<string, ulong>>>? m_digests;
    private ulong m_digestTick;
    private (ulong Tick, byte[] Record)? m_sealed;
    private HashSet<string> m_withheld = new(comparer: StringComparer.Ordinal);
    private HashSet<int> m_withheldScreens = [];
    private IReadOnlyList<WorldMachine>? m_withheldFrom;

    /// <summary>Gets the epoch: it moves whenever the machines are replaced rather than stepped.</summary>
    public ulong Epoch => m_epoch;
    /// <summary>Gets whether any stream relays the tape, so it records.</summary>
    public bool Recording => (Volatile.Read(location: ref m_watchers) > 0);

    /// <summary>Starts relaying to one more stream; dispose the result when the stream ends.</summary>
    /// <returns>The stream's hold on the tape.</returns>
    public IDisposable Watch() {
        _ = Interlocked.Increment(location: ref m_watchers);
        return new Hold(this);
    }
    private sealed class Hold(WorldMachineTape tape) : IDisposable {
        private int m_released;
        public void Dispose() {
            if (Interlocked.Exchange(location1: ref m_released, value: 1) == 0) { _ = Interlocked.Decrement(location: ref tape.m_watchers); }
        }
    }

    /// <summary>Ends the epoch: the machines were replaced rather than stepped, so every recipient takes a new image.</summary>
    public void EndEpoch() {
        m_epoch++;
        m_calls.Reset();
        m_since.Clear();
        m_image = null;
        m_pending = null;
        m_unavailable = null;
        m_imaged = false;
        m_digests = null;
        m_sealed = null;
    }
    /// <summary>Records a gate call.</summary>
    public void Gate(string instance, bool runs, bool attended) {
        if (Recording && !m_withheld.Contains(item: instance)) { WorldMachineRelay.WriteGate(attended: attended, instance: instance, runs: runs, writer: m_calls); }
    }
    /// <summary>Records a hardware write.</summary>
    public void Write(string instance, ulong generation, in MachineMemoryAddress address, ulong value, MachineAccessMode mode) {
        if (Recording && !m_withheld.Contains(item: instance)) { WorldMachineRelay.WriteWrite(address: in address, generation: generation, instance: instance, mode: mode, value: value, writer: m_calls); }
    }
    /// <summary>Records a step.</summary>
    public void Advance(ulong stepTicks, ReadOnlySpan<ScreenPadSnapshot> pads) {
        if (Recording) { WorldMachineRelay.WriteAdvance(pads: pads, stepTicks: stepTicks, withheldScreens: m_withheldScreens, writer: m_calls); }
    }

    /// <summary>Seals the calls made through <paramref name="tick"/> into that tick's step record, once however many
    /// streams ask, and returns it.</summary>
    /// <param name="tick">The authoritative tick just completed.</param>
    /// <param name="machines">The authority's machine host.</param>
    /// <param name="definition">The authority's live document.</param>
    /// <returns>The tick's step record, its epoch's.</returns>
    /// <remarks>A digest's capture waits for the machines' own threads to reach it, which no pool worker may wait for, so
    /// it is taken and hashed on the runtime's thread pool.</remarks>
    [OffPool(reason: OffPoolReason.DedicatedThread)]
    public byte[] Seal(ulong tick, IWorldMachineHost machines, WorldDefinition definition) {
        if (m_sealed is { } held && (held.Tick == tick)) { return held.Record; }
        Follow(definition: definition, machines: machines, tick: tick);

        if (m_imaged && (m_digests is null) && ((tick % WorldMachineRelay.DigestInterval) == 0UL)) {
            var capture = machines.BeginCaptureDigests(withheld: m_withheld);

            m_digestTick = tick;
            m_digests = Task.Run(function: capture);
        }
        IReadOnlyList<KeyValuePair<string, ulong>> digests = [];
        var digestTick = 0UL;

        if (m_digests is { IsCompleted: true } done) {
            m_digests = null;
            // A capture that failed (a runtime faulted or closed) sends no digest; the next interval asks again.
            if (done.IsCompletedSuccessfully) {
                digests = done.Result;
                digestTick = m_digestTick;
            } else {
                _ = done.Exception;
            }
        }
        var record = WorldMachineRelay.EncodeStep(calls: m_calls.WrittenSpan, digestTick: digestTick, digests: digests, epoch: m_epoch, tick: tick);

        m_calls.Reset();
        m_sealed = (tick, record);
        if ((m_image is not null) || (m_pending is not null)) {
            m_since.Add(item: (tick, record));
            // A held image is shared only while its steps are few: past that the next stream to start is sent a fresh one.
            if ((m_image is not null) && (m_since.Count > ShareTicks)) {
                m_image = null;
                m_since.Clear();
            }
        }
        WorldProjectionWork.Count(kind: WorldProjectionWork.MachineSteps);

        return record;
    }
    // Ends the epoch when the host's instances moved, the document's machines changed, or a tick went unsealed (no
    // stream relayed it, so no record of its calls exists) since the tape last looked.
    private void Follow(IWorldMachineHost machines, WorldDefinition definition, ulong tick) {
        if ((m_sealed is not { } last) || (last.Tick != (tick - 1UL))) {
            EndEpoch();
        }
        if (!ReferenceEquals(objA: definition.Machines, objB: m_withheldFrom)) {
            m_withheldFrom = definition.Machines;
            m_withheld = definition.Machines.Where(predicate: static machine => (machine.Remote != WorldMachineRemote.Inputs)).Select(selector: static machine => machine.Name).ToHashSet(comparer: StringComparer.Ordinal);
            m_withheldScreens = definition.Screens
                .Where(predicate: screen => ((screen.Source is WorldScreenSource.Machine machine) && m_withheld.Contains(item: machine.Instance)))
                .Select(selector: static screen => screen.Index).ToHashSet();
            EndEpoch();
        }
        if (machines.InstanceRevision != m_revision) {
            m_revision = machines.InstanceRevision;
            EndEpoch();
        }
    }
    /// <summary>Gets the records a stream that starts at <paramref name="tick"/> is sent: an image of the machines and
    /// the step records since it, sharing a recent image with every stream that started since; or the record that says
    /// why none can be taken; or nothing while that image is still being taken, for the stream to ask again on a later
    /// tick. Call after <see cref="Seal"/> for the same tick.</summary>
    /// <param name="tick">The authoritative tick just completed.</param>
    /// <param name="machines">The authority's machine host.</param>
    /// <param name="records">Adds the records in order.</param>
    /// <returns><see langword="true"/> when the records were added; <see langword="false"/> while the image is taken.</returns>
    /// <remarks>An image's capture waits for the machines' own threads to reach it, which no pool worker may wait for, so
    /// it is taken and encoded on the runtime's thread pool.</remarks>
    [OffPool(reason: OffPoolReason.DedicatedThread)]
    public bool Start(ulong tick, IWorldMachineHost machines, List<byte[]> records) {
        if ((m_image is null) && (m_unavailable is null) && (m_pending is null)) {
            m_imageTick = tick;
            m_since.Clear();
            try {
                var capture = machines.BeginCaptureReplica(withheld: m_withheld);
                var epoch = m_epoch;

                m_pending = Task.Run(function: () => WorldMachineRelay.EncodeImage(epoch: epoch, image: capture(), tick: tick));
            } catch (InvalidOperationException exception) {
                m_unavailable = exception.Message;
            }
        }
        if (m_pending is { } pending) {
            if (!pending.IsCompleted) {
                return false;
            }
            m_pending = null;
            try {
                m_image = pending.GetAwaiter().GetResult();
                WorldProjectionWork.Count(kind: WorldProjectionWork.MachineImageBytes, amount: m_image.Length);
            } catch (InvalidOperationException exception) {
                m_unavailable = exception.Message;
                m_since.Clear();
            }
        }
        if (m_image is null) {
            records.Add(item: WorldMachineRelay.EncodeUnavailable(epoch: m_epoch, reason: m_unavailable!, tick: tick));
            return true;
        }
        WorldProjectionWork.Count(kind: WorldProjectionWork.MachineImages);
        m_imaged = true;
        records.Add(item: m_image);
        foreach (var (since, record) in m_since) {
            if (since > m_imageTick) { records.Add(item: record); }
        }
        return true;
    }
}

/// <summary>
/// A client's copy of the machines of a world another authority runs: a machine host started from the authority's
/// image (<see cref="IWorldMachineHost.AdoptReplica"/>) and fed every call the authority's tick made, so its screens show
/// what the authority's show (src/Puck.World.Server/README.md). Records arrive on the stream's thread and are
/// replayed, in the order they arrived, on the replica's own serial worker (a <see cref="BoundedWorkQueue{T}"/> of one),
/// never on the pump: replaying is the authority's emulation over again, as long as the ticks it covers, and a client
/// that fell behind (a cold bake, a stall) would otherwise hold its frame thread for the whole backlog. The copy is
/// presentation only, never this process's simulation state, so where it runs moves no state hash; the order its calls
/// replay in, which the authority's digests check, is the stream's.
/// <para>
/// The worker owns the machine host: it alone creates, steps and disposes it. A frame reads only
/// <see cref="Presentation"/>, the whole record the worker publishes after each record it replays, whose outputs are the
/// runtimes' own presentation objects that the machines' threads already hand completed frames to.
/// </para>
/// </summary>
public sealed class WorldMachineReplica : IDisposable {
    private readonly BoundedWorkQueue<WorldMachineRelayRecord?> m_replay;
    private readonly Func<IReadOnlyList<WorldScreen>, IWorldMachineHost> m_create;
    private readonly Func<IReadOnlyList<WorldScreen>> m_screens;
    // The ledger the replayed steps count into: the one attributed where the replica was made, since the worker's pool
    // thread carries no flow of its own.
    private readonly WorldProjectionWork m_ledger = WorldProjectionWork.Current;
    // The worker's alone.
    private IWorldMachineHost? m_host;
    private ulong m_epoch;
    // This copy's own digests of the digest ticks it replayed, oldest first, until the authority's of the same tick
    // arrive on a later record (WorldMachineTape); bounded, since an authority whose capture fails sends none.
    private const int OwnedDigests = 4;
    private readonly Queue<(ulong Tick, Func<IReadOnlyList<KeyValuePair<string, ulong>>> Digests)> m_owned = new();
    private string? m_fault;
    private readonly Lock m_presentationGate = new();
    private WorldMachinePresentation? m_presentation;
    private volatile bool m_disposed;

    /// <summary>Initializes a new instance of the <see cref="WorldMachineReplica"/> class. No machine runs until the
    /// stream delivers an image.</summary>
    /// <param name="create">Builds an empty machine host over the screens of the world the records are of; called on the
    /// replica's worker.</param>
    /// <param name="screens">Reads the screens of the delivered world; called on the replica's worker, so it reads a
    /// value published for other threads.</param>
    /// <exception cref="ArgumentNullException"><paramref name="create"/> or <paramref name="screens"/> is
    /// <see langword="null"/>.</exception>
    public WorldMachineReplica(Func<IReadOnlyList<WorldScreen>, IWorldMachineHost> create, Func<IReadOnlyList<WorldScreen>> screens) {
        ArgumentNullException.ThrowIfNull(argument: create);
        ArgumentNullException.ThrowIfNull(argument: screens);
        m_create = create;
        m_screens = screens;
        m_replay = new BoundedWorkQueue<WorldMachineRelayRecord?>(concurrency: 1, run: Replay);
    }

    /// <summary>Gets the replica's presentation as its worker last published it, or <see langword="null"/> before its
    /// first image, after a fault and once disposed.</summary>
    public WorldMachinePresentation? Presentation {
        get { lock (m_presentationGate) { return m_presentation; } }
    }
    /// <summary>Gets why the replica shows no machines, or <see langword="null"/> while it runs them.</summary>
    public string? Fault => Volatile.Read(location: ref m_fault);
    /// <summary>Gets the records delivered and not yet replayed, the one replaying included: how far the copy runs
    /// behind the stream.</summary>
    public int Behind => m_replay.Unfinished;

    /// <summary>Queues one record from the stream's thread for the replica's worker.</summary>
    /// <param name="record">The record.</param>
    public void Deliver(WorldMachineRelayRecord record) {
        if (!m_disposed) { m_replay.Enqueue(item: record); }
    }
    // Replays one record on the worker and publishes the presentation it leaves. The null record is Dispose's: the
    // worker retires the host it owns.
    private void Replay(WorldMachineRelayRecord? record) {
        using var attributed = WorldProjectionWork.Attribute(work: m_ledger);

        try {
            if (m_disposed || (record is null)) {
                Retire();
                return;
            }
            if (record.Unavailable is { } reason) {
                Retire();
                m_epoch = record.Epoch;
                Volatile.Write(location: ref m_fault, value: reason);
                return;
            }
            if (record.Image is { } image) {
                Adopt(epoch: record.Epoch, image: image);
            } else if ((m_host is { } host) && (record.Epoch == m_epoch)) {
                // A step of another epoch than the image held is skipped: its image follows it on the stream.
                var steps = 0L;

                if (WorldMachineRelay.Replay(calls: record.Calls, host: host, steps: ref steps) is { } failure) {
                    Fail(reason: $"a step record did not replay ({failure})");
                    return;
                }
                WorldProjectionWork.Count(kind: WorldProjectionWork.MachineStepsReplayed, amount: steps);
                if ((record.Tick % WorldMachineRelay.DigestInterval) == 0UL) {
                    if (m_owned.Count == OwnedDigests) { _ = m_owned.Dequeue(); }
                    m_owned.Enqueue(item: (record.Tick, host.BeginCaptureDigests(withheld: null)));
                }
                if (record.Digests.Count > 0) {
                    Compare(digests: record.Digests, tick: record.DigestTick);
                }
            }
            var presentation = m_host?.CapturePresentation();
            lock (m_presentationGate) {
                if (!m_disposed) { m_presentation = presentation; }
            }
        } catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException or ArgumentException or MachineContentException or TimeoutException) {
            // An exception escaping the worker's pool item would end the process: a copy that cannot go on shows its
            // fault and waits for the next image instead.
            Fail(reason: $"a record did not replay ({exception.Message.ReplaceLineEndings(replacementText: " ")})");
        }
    }
    private void Adopt(ulong epoch, WorldMachineReplicaImage image) {
        Retire();
        m_epoch = epoch;
        IWorldMachineHost? host = null;
        try {
            host = m_create(m_screens());
            host.AdoptReplica(image: image);
            m_host = host;
            Volatile.Write(location: ref m_fault, value: null);
            WorldProjectionWork.Count(kind: WorldProjectionWork.MachineImagesAdopted);
        } catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException or ArgumentException or MachineContentException) {
            host?.Dispose();
            Volatile.Write(location: ref m_fault, value: $"the image did not start ({exception.Message.ReplaceLineEndings(replacementText: " ")})");
        }
    }
    // Compares the authority's digests of an earlier tick with this copy's own of the same tick. A tick this copy did
    // not replay (its image came after it) has no digest of its own and compares nothing.
    private void Compare(IReadOnlyList<KeyValuePair<string, ulong>> digests, ulong tick) {
        while ((m_owned.Count > 0) && (m_owned.Peek().Tick < tick)) { _ = m_owned.Dequeue(); }
        if ((m_owned.Count == 0) || (m_owned.Peek().Tick != tick)) { return; }
        var held = m_owned.Dequeue().Digests();
        var differs = (held.Count != digests.Count);

        for (var index = 0; (!differs && (index < digests.Count)); index++) {
            differs = !string.Equals(a: held[index].Key, b: digests[index].Key, comparisonType: StringComparison.Ordinal) || (held[index].Value != digests[index].Value);
        }
        if (differs) {
            // An engine defect (AGENTS.md rule 4), never smoothed over: counted, and the replica waits for a new image.
            WorldProjectionWork.Count(kind: WorldProjectionWork.MachineDigestDifferences);
            Fail(reason: "its state differs from the authority's");
        }
    }
    private void Fail(string reason) {
        Retire();
        Volatile.Write(location: ref m_fault, value: reason);
    }
    private void Retire() {
        m_owned.Clear();
        m_host?.Dispose();
        m_host = null;
        lock (m_presentationGate) { m_presentation = null; }
    }
    /// <summary>Stops the replica: the records still queued replay nothing, and the worker disposes the machine host it
    /// owns once the record it may be replaying ends.</summary>
    public void Dispose() {
        if (m_disposed) { return; }
        m_disposed = true;
        lock (m_presentationGate) { m_presentation = null; }
        m_replay.Enqueue(item: null);
    }
}
