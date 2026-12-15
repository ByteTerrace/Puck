using Puck.Commands;
using Puck.Networking;

namespace Puck.World.Protocol;

public static partial class WorldWireCodec {
    [WireRecord]
    private readonly partial record struct InputPublications(
        [WireSent(Cap = ushort.MaxValue, Count16 = true)] WorldInputPublication[] Entries);

    [WireRecord]
    private readonly partial record struct InputAnswers(
        [WireSent(Cap = ushort.MaxValue, Count16 = true)] WorldInputAnswer[] Entries);

    [WireRecord]
    private readonly partial record struct OwnBodies(
        [WireSent(Cap = ushort.MaxValue, Count16 = true)] WorldOwnBody[] Entries);

    /// <summary>Writes the owner-filtered authority decisions accompanying a snapshot.</summary>
    public static bool TryWriteInputPublications(WireWriter writer, ReadOnlySpan<WorldInputPublication> publications) {
        if (publications.Length > ushort.MaxValue) { return false; }
        foreach (ref readonly var publication in publications) {
            if (!WorldGrantWire.TryToWire(publication.Owner.Kind, out _) ||
                publication.Sources.Length > WorldInputCatalog.MaximumSources ||
                publication.SeatStates.Length > WorldInputCatalog.MaximumLogicalChannels) { return false; }
        }
        InputPublications.WriteTable(writer, publications);
        return true;
    }

    /// <summary>Reads the input decisions, checking the declared count against the remaining payload before allocation.</summary>
    public static WorldInputPublication[] ReadInputPublications(ref WireReader reader) =>
        InputPublications.Read(ref reader).Entries ?? [];

    /// <summary>Writes the owner-filtered input answers accompanying a snapshot.</summary>
    public static bool TryWriteInputAnswers(WireWriter writer, ReadOnlySpan<WorldInputAnswer> answers) {
        if (answers.Length > ushort.MaxValue) { return false; }
        foreach (ref readonly var answer in answers) {
            if (!WorldGrantWire.TryToWire(answer.Owner.Kind, out _)) { return false; }
        }
        InputAnswers.WriteTable(writer, answers);
        return true;
    }

    /// <summary>Reads bounded input answers.</summary>
    public static WorldInputAnswer[] ReadInputAnswers(ref WireReader reader) =>
        InputAnswers.Read(ref reader).Entries ?? [];

    /// <summary>Writes the owner-filtered own-body continuations accompanying a snapshot.</summary>
    public static bool TryWriteOwnBodies(WireWriter writer, ReadOnlySpan<WorldOwnBody> bodies) {
        if (bodies.Length > ushort.MaxValue) { return false; }
        foreach (ref readonly var body in bodies) {
            if (!WorldGrantWire.TryToWire(body.Owner.Kind, out _) || body.Entry.Length > WireLimits.MaxDocumentBytes) {
                return false;
            }
        }
        OwnBodies.WriteTable(writer, bodies);
        return true;
    }

    /// <summary>Reads bounded own-body continuations.</summary>
    public static WorldOwnBody[] ReadOwnBodies(ref WireReader reader) =>
        OwnBodies.Read(ref reader).Entries ?? [];

    private const int InputEventBytes = sizeof(ushort) + sizeof(byte) + sizeof(long) + sizeof(ulong) + sizeof(long) + sizeof(uint) + sizeof(ulong);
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
        foreach (ref readonly var source in batch.Contributions.Span) { WorldInputContribution.Write(writer, source); }
        writer.WriteUInt16(value: ((ushort)batch.Events.Length));
        foreach (ref readonly var input in batch.Events.Span) { WorldInputEvent.Write(writer, input); }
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
            sources[index] = WorldInputContribution.Read(ref leaf);
        }
        var eventCount = leaf.ReadUInt16();

        if ((eventCount > maximumEvents) || ((eventCount * InputEventBytes) > leaf.Remaining)) {
            leaf.Fail(detail: "input event count exceeds document limit or payload", refusal: WireRefusal.CountOutOfRange);
        }
        var events = ((leaf.Failed || (eventCount == 0)) ? [] : new WorldInputEvent[eventCount]);

        for (var index = 0; ((index < events.Length) && !leaf.Failed); index++) {
            events[index] = WorldInputEvent.Read(reader: ref leaf);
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

}
