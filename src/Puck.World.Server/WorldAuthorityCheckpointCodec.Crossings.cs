using Puck.Networking;

namespace Puck.World.Server;

public static partial class WorldAuthorityCheckpointCodec {
    /// <summary>Encodes one destination arrival — the leaf a destination tape and a crossing-log arrival record
    /// share.</summary>
    /// <param name="arrival">The arrival to encode.</param>
    /// <returns>The encoded arrival.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="arrival"/> is <see langword="null"/>.</exception>
    public static byte[] EncodeCrossingArrival(WorldCrossingArrival arrival) {
        ArgumentNullException.ThrowIfNull(argument: arrival);

        return WireRecordSupport.Encode(value: arrival);
    }
    /// <summary>Decodes one destination arrival encoded by <see cref="EncodeCrossingArrival"/>.</summary>
    /// <param name="bytes">The encoded arrival.</param>
    /// <param name="arrival">The decoded arrival on success.</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <returns><see langword="true"/> when the bytes decoded exactly.</returns>
    public static bool TryDecodeCrossingArrival(ReadOnlySpan<byte> bytes, out WorldCrossingArrival? arrival, out string reason) {
        var reader = new WireReader(bytes: bytes);
        var decoded = WorldCrossingArrival.Read(reader: ref reader);

        if (!reader.TryFinish(failure: out var failure)) {
            arrival = null;
            reason = $"crossing arrival: {failure}";

            return false;
        }

        arrival = decoded;
        reason = string.Empty;

        return true;
    }
    /// <summary>Encodes one crossing-log entry: its sequence, its tick, and its record.</summary>
    /// <param name="entry">The entry to encode.</param>
    /// <returns>The encoded entry.</returns>
    /// <exception cref="ArgumentNullException">The entry's record is <see langword="null"/>.</exception>
    public static byte[] EncodeCrossingEntry(in WorldCrossingEntry entry) {
        ArgumentNullException.ThrowIfNull(argument: entry.Record);

        var writer = new WireWriter();

        writer.WriteUInt64(value: entry.Sequence);
        writer.WriteUInt64(value: entry.Tick);
        WorldCrossingRecord.Write(writer: writer, value: entry.Record);

        return writer.ToArray();
    }
    /// <summary>Encodes one crossing record alone: the leaf a crossing-log entry, an escrow checkpoint's custody history
    /// and a replay tape's custody entry share.</summary>
    /// <param name="record">The record to encode.</param>
    /// <returns>The encoded record.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="record"/> is <see langword="null"/>.</exception>
    public static byte[] EncodeCrossingRecord(WorldCrossingRecord record) {
        ArgumentNullException.ThrowIfNull(argument: record);

        return WireRecordSupport.Encode(value: record);
    }
    /// <summary>Decodes one crossing record encoded by <see cref="EncodeCrossingRecord"/>.</summary>
    /// <param name="bytes">The encoded record.</param>
    /// <param name="record">The decoded record on success.</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <returns><see langword="true"/> when the bytes decoded exactly.</returns>
    public static bool TryDecodeCrossingRecord(ReadOnlySpan<byte> bytes, out WorldCrossingRecord? record, out string reason) {
        var reader = new WireReader(bytes: bytes);
        var decoded = WorldCrossingRecord.Read(reader: ref reader);

        if (!reader.TryFinish(failure: out var failure)) {
            record = null;
            reason = $"crossing record: {failure}";

            return false;
        }

        record = decoded;
        reason = string.Empty;

        return true;
    }
    /// <summary>Decodes one crossing-log entry encoded by <see cref="EncodeCrossingEntry"/>.</summary>
    /// <param name="bytes">The encoded entry.</param>
    /// <param name="entry">The decoded entry on success.</param>
    /// <param name="reason">The one-line refusal reason, or empty on success.</param>
    /// <returns><see langword="true"/> when the bytes decoded exactly.</returns>
    public static bool TryDecodeCrossingEntry(ReadOnlySpan<byte> bytes, out WorldCrossingEntry entry, out string reason) {
        var reader = new WireReader(bytes: bytes);
        var sequence = reader.ReadUInt64();
        var tick = reader.ReadUInt64();
        var record = WorldCrossingRecord.Read(reader: ref reader);

        if (!reader.TryFinish(failure: out var failure)) {
            entry = default;
            reason = $"crossing entry: {failure}";

            return false;
        }

        entry = new WorldCrossingEntry(
            Record: record,
            Sequence: sequence,
            Tick: tick
        );
        reason = string.Empty;

        return true;
    }
}
