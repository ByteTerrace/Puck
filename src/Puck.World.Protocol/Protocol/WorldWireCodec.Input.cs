using Puck.Commands;
using Puck.Maths;
using Puck.Networking;

namespace Puck.World.Protocol;

public static partial class WorldWireCodec {
    /// <summary>The fewest bytes <see cref="WriteInputSource"/> writes: handle, channel, kind and two empty strings.</summary>
    public const int InputSourceMinimumBytes = (sizeof(ushort) + sizeof(ushort) + 1 + sizeof(ushort) + sizeof(ushort));
    /// <summary>Returns the bytes <see cref="WriteInputSource"/> writes for a source.</summary>
    /// <param name="source">The source.</param>
    /// <returns>The byte count.</returns>
    public static int InputSourceSize(WorldInputSource source) =>
        ((InputSourceMinimumBytes - (2 * sizeof(ushort))) + WireRecordSupport.StringSize(value: source.Name) + WireRecordSupport.StringSize(value: source.Binding));
    /// <summary>The bytes <see cref="WriteInputEvent"/> writes for every event.</summary>
    public const int InputEventBytes = (sizeof(ushort) + 1 + sizeof(long) + sizeof(ulong) + sizeof(long) + sizeof(uint) + sizeof(ulong));
    /// <summary>Returns the bytes <see cref="WriteInputEvent"/> writes, the same for every event.</summary>
    /// <param name="input">The event.</param>
    /// <returns>The byte count.</returns>
    public static int InputEventSize(WorldInputEvent input) => InputEventBytes;
    /// <summary>Writes source identity once at admission/publication/checkpoint, never in each held contribution.</summary>
    public static void WriteInputSource(WireWriter writer, WorldInputSource source) {
        writer.WriteUInt16(value: source.Handle); writer.WriteUInt16(value: source.Channel); writer.WriteByte(value: ((byte)source.Kind));
        writer.WriteString(value: source.Name); writer.WriteString(value: source.Binding);
    }
    /// <summary>Reads the shared admitted-source contract.</summary>
    public static WorldInputSource ReadInputSource(ref WireReader reader) {
        var handle = reader.ReadUInt16(); var channel = reader.ReadUInt16(); var kind = reader.ReadByte();
        var name = reader.ReadRequiredString("input source identity");
        var binding = reader.ReadString("input source binding", maxBytes: 16_384);

        if ((channel >= WorldInputCatalog.MaximumLogicalChannels) || (kind > ((byte)WorldInputContributionKind.Relative)) ||
            (name.Length is < 1 or > 256) || (binding.Length > 4096)) {
            reader.Fail(detail: "input source contract is invalid", refusal: WireRefusal.PayloadMalformed);
        }
        return new(Binding: binding, Channel: channel, Handle: handle, Kind: ((WorldInputContributionKind)kind), Name: name);
    }
    /// <summary>Writes the owner-filtered authority decisions accompanying a snapshot.</summary>
    public static bool TryWriteInputPublications(WireWriter writer, ReadOnlySpan<WorldInputPublication> publications) {
        if (publications.Length > ushort.MaxValue) { return false; }
        writer.WriteUInt16(value: ((ushort)publications.Length));
        foreach (var publication in publications) {
            if (!WorldGrantWire.TryWritePrincipal(writer, publication.Owner) || (publication.Sources.Length > ushort.MaxValue)) { return false; }
            writer.WriteInt32(value: publication.Body); writer.WriteInt32(value: publication.Generation);
            writer.WriteUInt32(value: publication.Revision); writer.WriteUInt64(value: publication.Epoch); writer.WriteUInt16(value: publication.Mapping);
            WriteIntent(writer, publication.Baseline);
            writer.WriteUInt16(value: ((ushort)publication.Sources.Length));
            foreach (var source in publication.Sources.Span) {
                WriteInputSource(writer, source.Source);
                writer.WriteInt64(value: source.RawValue); writer.WriteUInt64(value: source.Activation); writer.WriteBoolean(value: source.AwaitingNeutral);
            }
            WriteInputSwitch(writer, publication.Boundary);
            writer.WriteInt32(value: publication.SeatStates.Length);
            foreach (var cell in publication.SeatStates.Span) { writer.WriteString(value: cell.Family); writer.WriteString(value: cell.State); }
            writer.WriteString(value: publication.Engagement);
            writer.WriteBoolean(value: publication.DrivesDevice);
            writer.WriteInt32(value: publication.Screen);
            writer.WriteNullableString(value: publication.Tabletop);
            writer.WriteUInt64(value: publication.TickSpace);
        }
        return true;
    }
    /// <summary>Reads bounded authority decisions, checking counts against remaining bytes before allocation.</summary>
    public static WorldInputPublication[] ReadInputPublications(ref WireReader reader) {
        var count = reader.ReadUInt16();

        if ((((long)count) * 347) > reader.Remaining) { reader.Fail(detail: "input publication count exceeds payload", refusal: WireRefusal.CountOutOfRange); return []; }
        var publications = ((count == 0) ? [] : new WorldInputPublication[count]);

        for (var index = 0; ((index < publications.Length) && !reader.Failed); index++) {
            var owner = WorldGrantWire.ReadPrincipal(ref reader);
            var body = reader.ReadInt32(); var generation = reader.ReadInt32();
            var revision = reader.ReadUInt32(); var epoch = reader.ReadUInt64(); var mapping = reader.ReadUInt16();
            var baseline = ReadIntent(reader: ref reader);
            var sourceCount = reader.ReadUInt16();

            if ((revision == 0) || (epoch == 0) || (mapping >= WorldInputCatalog.MaximumTuples) || (((sourceCount * 30L) + 48) > reader.Remaining)) {
                reader.Fail(detail: "input publication metadata or source count is invalid", refusal: WireRefusal.PayloadMalformed); break;
            }
            var sources = ((sourceCount == 0) ? [] : new WorldInputSourceState[sourceCount]);

            for (var sourceIndex = 0; ((sourceIndex < sources.Length) && !reader.Failed); sourceIndex++) {
                sources[sourceIndex] = new(ReadInputSource(reader: ref reader), reader.ReadInt64(), reader.ReadUInt64(), reader.ReadBoolean());
            }
            var boundary = ReadInputSwitch(reader: ref reader);
            var states = reader.ReadArray("input seat states", static (ref WireReader r) =>
                new WorldInputSeatState(Family: r.ReadRequiredString("input seat family"), State: r.ReadRequiredString("input seat state")), WorldInputCatalog.MaximumLogicalChannels);

            var engagement = reader.ReadRequiredString("input engagement");
            var drivesDevice = reader.ReadBoolean();
            var screen = reader.ReadInt32();
            var tabletop = reader.ReadNullableString(field: "input engaged tabletop");
            var tickSpace = reader.ReadUInt64();

            if (screen < -1) { reader.Fail(detail: "input engaged screen is invalid", refusal: WireRefusal.PayloadMalformed); break; }
            if (tickSpace == 0UL) { reader.Fail(detail: "input publication names no tick space", refusal: WireRefusal.PayloadMalformed); break; }
            publications[index] = new(Baseline: baseline, Body: body, Boundary: boundary, DrivesDevice: drivesDevice, Engagement: engagement, Epoch: epoch, Generation: generation, Mapping: mapping, Owner: owner, Revision: revision, Screen: screen, SeatStates: states, Sources: sources, Tabletop: tabletop, TickSpace: tickSpace);
        }
        return publications;
    }

    /// <summary>Writes the owner-filtered input answers accompanying a snapshot.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="answers">The answers, at most one an owner.</param>
    /// <returns><see langword="false"/> when an answer cannot be written within wire bounds.</returns>
    public static bool TryWriteInputAnswers(WireWriter writer, ReadOnlySpan<WorldInputAnswer> answers) => TryWriteOwned(records: answers, writer: writer,
        write: static (w, answer) => {
            w.WriteUInt64(value: answer.Epoch); w.WriteUInt32(value: answer.Sequence); w.WriteUInt64(value: answer.Tick); w.WriteUInt64(value: answer.Wait);
            return true;
        });
    /// <summary>Reads bounded input answers, checking the count against remaining bytes before allocation.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The answers.</returns>
    public static WorldInputAnswer[] ReadInputAnswers(ref WireReader reader) => ReadOwned(field: "input answer", minimumBytes: 29, reader: ref reader,
        read: static (ref WireReader r, Puck.Commands.Principal owner) => new WorldInputAnswer(Owner: owner, Epoch: r.ReadUInt64(), Sequence: r.ReadUInt32(), Tick: r.ReadUInt64(), Wait: r.ReadUInt64()));
    /// <summary>Writes the owner-filtered own-body continuations accompanying a snapshot.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="bodies">The continuations, at most one an owner.</param>
    /// <returns><see langword="false"/> when a continuation cannot be written within wire bounds.</returns>
    public static bool TryWriteOwnBodies(WireWriter writer, ReadOnlySpan<WorldOwnBody> bodies) => TryWriteOwned(records: bodies, writer: writer,
        write: static (w, body) => {
            if (body.Entry.Length > WireLimits.MaxDocumentBytes) { return false; }
            w.WriteUInt64(value: body.Tick); w.WriteUInt64(value: body.EngineTick); w.WriteInt32(value: body.Body); w.WriteInt32(value: body.Generation);
            w.WriteBlock(value: body.Entry.Span);
            return true;
        });
    /// <summary>Reads bounded own-body continuations, checking the count against remaining bytes before allocation.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The continuations.</returns>
    public static WorldOwnBody[] ReadOwnBodies(ref WireReader reader) => ReadOwned(field: "own body", minimumBytes: 29, reader: ref reader,
        read: static (ref WireReader r, Puck.Commands.Principal owner) => new WorldOwnBody(Owner: owner, Tick: r.ReadUInt64(), EngineTick: r.ReadUInt64(), Body: r.ReadInt32(),
            Generation: r.ReadInt32(), Entry: r.ReadBlock(field: "own body entry", maxBytes: WireLimits.MaxDocumentBytes)));

    private delegate T OwnedReader<T>(ref WireReader reader, Puck.Commands.Principal owner);
    // The one encoding of a snapshot's owner-scoped records: a count, then each record's owner and its own fields.
    private static bool TryWriteOwned<T>(WireWriter writer, ReadOnlySpan<T> records, Func<WireWriter, T, bool> write) where T : struct, IWorldOwnedRecord {
        if (records.Length > ushort.MaxValue) { return false; }
        writer.WriteUInt16(value: ((ushort)records.Length));
        foreach (var record in records) {
            if (!WorldGrantWire.TryWritePrincipal(writer, record.Owner) || !write(arg1: writer, arg2: record)) { return false; }
        }
        return true;
    }
    private static T[] ReadOwned<T>(ref WireReader reader, string field, int minimumBytes, OwnedReader<T> read) where T : struct, IWorldOwnedRecord {
        var count = reader.ReadUInt16();

        if ((((long)count) * minimumBytes) > reader.Remaining) { reader.Fail(detail: $"{field} count exceeds payload", refusal: WireRefusal.CountOutOfRange); return []; }
        var records = ((count == 0) ? [] : new T[count]);

        for (var index = 0; ((index < records.Length) && !reader.Failed); index++) {
            var owner = WorldGrantWire.ReadPrincipal(ref reader);

            records[index] = read(reader: ref reader, owner: owner);
        }
        return records;
    }

    private const int ContributionBytes = 22;
    // A surface contact: device, number and phase bytes, then the ray's origin and direction as six Q48.16 raws.
    private const int ContactBytes = 51;
    private const int MaximumInputBytes = ((((37 + 256) + 48) + (ushort.MaxValue * (ContributionBytes + InputEventBytes))) + (2 + (SurfaceContact.MaximumPerTick * ContactBytes)));

    /// <summary>Writes the one length-delimited semantic ingress leaf shared by transport, tape and checkpoint.</summary>
    public static bool TryWriteInputBatch(WireWriter writer, in WorldInputBatch batch) {
        if ((batch.NumericCount > ChannelLimits.MaxAxes) || (batch.Contributions.Length > ushort.MaxValue) || (batch.Events.Length > ushort.MaxValue) ||
            (batch.Contacts.Length > SurfaceContact.MaximumPerTick)) { return false; }
        foreach (var contact in batch.Contacts.Span) {
            if (!contact.IsWellFormed()) { return false; }
        }
        for (var axis = ((int)batch.NumericCount); (axis < ChannelLimits.MaxAxes); axis++) {
            if (batch.Image.Channels.Axes[axis] != 0) { return false; }
        }
        foreach (var source in batch.Contributions.Span) {
            if ((source.Kind > WorldInputContributionKind.Relative) || (source.Channel >= WorldInputCatalog.MaximumLogicalChannels)) { return false; }
        }
        foreach (var input in batch.Events.Span) {
            if ((input.Kind > WorldInputEventKind.Text) || (input.Channel >= WorldInputCatalog.MaximumLogicalChannels)) { return false; }
        }
        writer.WriteInt32(value: ((((37 + (batch.NumericCount * 8)) + (batch.Image.SourceRay.HasValue ? 48 : 0)) +
            (batch.Contributions.Length * ContributionBytes)) + (batch.Events.Length * InputEventBytes) + (2 + (batch.Contacts.Length * ContactBytes))));
        writer.WriteUInt32(value: batch.Revision);
        writer.WriteUInt64(value: batch.Epoch);
        writer.WriteUInt16(value: batch.Mapping);
        writer.WriteUInt64(value: batch.Tick);
        writer.WriteByte(value: batch.NumericCount);
        writer.WriteBoolean(value: batch.CaptureLost);
        WriteInputImage(writer, batch.Image, batch.NumericCount);
        writer.WriteUInt16(value: ((ushort)batch.Contributions.Length));
        foreach (var source in batch.Contributions.Span) {
            writer.WriteUInt16(value: source.Handle); writer.WriteUInt16(value: source.Channel); writer.WriteByte(value: ((byte)source.Kind));
            writer.WriteInt64(value: source.RawValue); writer.WriteUInt64(value: source.Activation);
            writer.WriteBoolean(value: source.NeutralObserved);
        }
        writer.WriteUInt16(value: ((ushort)batch.Events.Length));
        foreach (var input in batch.Events.Span) { WriteInputEvent(input: input, writer: writer); }
        writer.WriteUInt16(value: ((ushort)batch.Contacts.Length));
        foreach (var contact in batch.Contacts.Span) {
            writer.WriteByte(value: ((byte)contact.Device)); writer.WriteByte(value: contact.Id); writer.WriteByte(value: ((byte)contact.Phase));
            writer.WriteFixedVector(value: contact.Ray.Origin); writer.WriteFixedVector(value: contact.Ray.Direction);
        }
        return true;
    }
    /// <summary>Reads bounded ingress. Counts are checked against admitted limits and remaining bytes before allocation.</summary>
    public static WorldInputBatch ReadInputBatch(ref WireReader reader, int maximumSources, int maximumEvents) {
        var payload = reader.ReadBlock(field: "input batch", maxBytes: MaximumInputBytes);

        if (reader.Failed) { return default; }
        var leaf = new WireReader(bytes: payload);
        var revision = leaf.ReadUInt32();
        var epoch = leaf.ReadUInt64();
        var mapping = leaf.ReadUInt16();
        var tick = leaf.ReadUInt64();
        var numericCount = leaf.ReadByte();
        var captureLost = leaf.ReadBoolean();

        if (numericCount > ChannelLimits.MaxAxes) { leaf.Fail(detail: "input numeric extent exceeds 32", refusal: WireRefusal.CountOutOfRange); }
        var image = ReadInputImage(numericCount: numericCount, reader: ref leaf);
        var count = leaf.ReadUInt16();

        if ((count > maximumSources) || (((count * ContributionBytes) + 2) > leaf.Remaining)) {
            leaf.Fail(detail: "input source count exceeds admitted profile or payload", refusal: WireRefusal.CountOutOfRange);
        }
        var sources = ((leaf.Failed || (count == 0)) ? [] : new WorldInputContribution[count]);

        for (var index = 0; ((index < sources.Length) && !leaf.Failed); index++) {
            var handle = leaf.ReadUInt16(); var channel = leaf.ReadUInt16(); var kind = leaf.ReadByte();

            if ((kind > ((byte)WorldInputContributionKind.Relative)) || (channel >= WorldInputCatalog.MaximumLogicalChannels)) {
                leaf.Fail(detail: "input source kind or logical id is invalid", refusal: WireRefusal.PayloadMalformed);
            }
            sources[index] = new(handle, channel, ((WorldInputContributionKind)kind), leaf.ReadInt64(), leaf.ReadUInt64(), leaf.ReadBoolean());
        }
        var eventCount = leaf.ReadUInt16();

        if ((eventCount > maximumEvents) || ((eventCount * InputEventBytes) > leaf.Remaining)) {
            leaf.Fail(detail: "input event count exceeds document limit or payload", refusal: WireRefusal.CountOutOfRange);
        }
        var events = ((leaf.Failed || (eventCount == 0)) ? [] : new WorldInputEvent[eventCount]);

        for (var index = 0; ((index < events.Length) && !leaf.Failed); index++) {
            events[index] = ReadInputEvent(reader: ref leaf);
            if (events[index].Kind > WorldInputEventKind.Text) { leaf.Fail(detail: "derived input event cannot arrive over ingress", refusal: WireRefusal.EnumValueUnknown); }
        }
        var contactCount = leaf.ReadUInt16();

        if ((contactCount > SurfaceContact.MaximumPerTick) || ((contactCount * ContactBytes) > leaf.Remaining)) {
            leaf.Fail(detail: "input contact count exceeds its bound or payload", refusal: WireRefusal.CountOutOfRange);
        }
        var contacts = ((leaf.Failed || (contactCount == 0)) ? [] : new SurfaceContact[contactCount]);

        for (var index = 0; ((index < contacts.Length) && !leaf.Failed); index++) {
            var device = ((ContactDevice)leaf.ReadByte()); var id = leaf.ReadByte(); var phase = ((ContactPhase)leaf.ReadByte());
            var origin = leaf.ReadFixedVector();

            contacts[index] = new SurfaceContact(Device: device, Id: id, Phase: phase, Ray: new SourceRay(Origin: origin, Direction: leaf.ReadFixedVector()));
            if (!contacts[index].IsWellFormed()) { leaf.Fail(detail: "input contact device, number or phase is invalid", refusal: WireRefusal.EnumValueUnknown); }
        }
        if (!leaf.TryFinish(failure: out var failure)) { reader.Fail(failure.Refusal, failure.Detail); return default; }
        return new(CaptureLost: captureLost, Contacts: contacts, Contributions: sources, Epoch: epoch, Events: events, Image: image, Mapping: mapping, NumericCount: numericCount, Revision: revision, Tick: tick);
    }
    /// <summary>Writes a semantic event, also used inside authority history records.</summary>
    public static void WriteInputEvent(WireWriter writer, WorldInputEvent input) {
        writer.WriteUInt16(value: input.Channel); writer.WriteByte(value: ((byte)input.Kind)); writer.WriteInt64(value: input.RawValue);
        writer.WriteUInt64(value: input.CaptureTick); writer.WriteInt64(value: input.Offset.Value); writer.WriteUInt32(value: input.Sequence); writer.WriteUInt64(value: input.Activation);
    }
    /// <summary>Reads one event. Authority-derived kinds are admitted here only for history leaves.</summary>
    public static WorldInputEvent ReadInputEvent(ref WireReader reader) {
        var channel = reader.ReadUInt16(); var kind = reader.ReadByte();

        if ((channel >= WorldInputCatalog.MaximumLogicalChannels) || (kind > ((byte)WorldInputEventKind.Cancel))) {
            reader.Fail(detail: "input event logical id or kind is invalid", refusal: WireRefusal.PayloadMalformed);
        }
        return new(channel, ((WorldInputEventKind)kind), reader.ReadInt64(), reader.ReadUInt64(),
            FixedQ4816.FromRawBits(value: reader.ReadInt64()), reader.ReadUInt32(), reader.ReadUInt64());
    }
}
