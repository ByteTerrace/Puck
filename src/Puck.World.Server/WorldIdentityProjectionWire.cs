using System.Text.Json;
using Puck.Networking;

namespace Puck.World.Server;

/// <summary>
/// The one wire form of a <see cref="WorldIdentityProjection"/>. Every leaf that carries a traveler's identity writes it
/// here: a federation reservation and commit, a crossing-log and arrival-tape arrival, the escrow and in-doubt rows a
/// checkpoint keeps, and a checkpointed body's profile. It writes the projection's id, name, color, the two rates, the
/// selected records and the facts row, and nothing from the owned document behind them. Every reader is bounded and
/// Try-shaped, since a federated peer's bytes are untrusted.
/// </summary>
public static class WorldIdentityProjectionWire {
    // A projection's records and facts are immutable values, and a profiled body's continuation folds its projection
    // on every tick a replay records or a history captures. Each instance's records are serialized the first time it is
    // written (the validators check each instance once); a later write of the same instance writes what that first write produced, so the
    // steady fold allocates nothing and every leaf still writes the one encoding below. A write or an adoption that
    // changes a row or a pool builds a new instance, which misses here.
    private static readonly Puck.Abstractions.CodeDerivedTable<WorldStateSection, byte[]> RecordBytes = new();
    // A continuation carries its body's projection on every tick, the same records each time: a read of bytes already
    // read and validated takes the instance that read made, so the validation (a state arena built over the records)
    // runs once per distinct records, and a later write of that instance hits RecordBytes.
    private static readonly Puck.Abstractions.ContentDerivedTable<WorldStateSection> ReadRecordsByContent = new(capacity: 64);

    /// <summary>Writes a projection.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="projection">The projection to write.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The records or the facts row are not a shape a projection carries, or
    /// the records exceed the document wire budget.</exception>
    public static void Write(WireWriter writer, WorldIdentityProjection projection) {
        ArgumentNullException.ThrowIfNull(argument: writer);

        writer.WriteString(value: projection.Id);
        writer.WriteString(value: projection.Name);
        writer.WriteString(value: projection.ColorHex);
        writer.WriteNullableFixed(value: projection.MoveSpeed);
        writer.WriteNullableFixed(value: projection.TurnSpeed);
        WriteRecords(
            records: projection.Records,
            writer: writer
        );
        WriteFacts(
            facts: projection.Facts,
            writer: writer
        );
        writer.WriteNullableString(value: projection.Avatar);
    }
    /// <summary>Returns the bytes <see cref="Write"/> writes for a projection.</summary>
    /// <param name="projection">The projection.</param>
    /// <returns>The byte count.</returns>
    /// <exception cref="InvalidOperationException">The records are not a shape a projection carries, or exceed the
    /// document wire budget.</exception>
    public static int Size(WorldIdentityProjection projection) {
        var facts = 1;

        if (projection.Facts is { } row) {
            var cells = (row.Cells ?? []);

            facts += WireRecordSupport.StringSize(value: row.Name.Value) + sizeof(int) + sizeof(int);
            for (var index = 0; (index < cells.Count); index++) {
                facts += WireRecordSupport.StringSize(value: cells[index].Key.Value) + sizeof(long);
            }
        }
        return WireRecordSupport.StringSize(value: projection.Id) + WireRecordSupport.StringSize(value: projection.Name) +
            WireRecordSupport.StringSize(value: projection.ColorHex) +
            1 + (projection.MoveSpeed.HasValue ? sizeof(long) : 0) +
            1 + (projection.TurnSpeed.HasValue ? sizeof(long) : 0) +
            sizeof(int) + RecordBytesOf(records: projection.Records).Length +
            facts +
            WireRecordSupport.NullableStringSize(value: projection.Avatar);
    }
    /// <summary>The fewest bytes <see cref="Write"/> writes: three empty strings, two absent rates, no records, no facts
    /// and no avatar.</summary>
    public const int MinimumBytes = ((3 * sizeof(ushort)) + 1 + 1 + sizeof(int) + 1 + 1);
    /// <summary>Reads a projection written by <see cref="Write"/>, failing the reader by name on a malformed one.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The projection; meaningful only while the reader has not failed.</returns>
    public static WorldIdentityProjection Read(ref WireReader reader) => new(
        Id: reader.ReadRequiredString(field: "identity id"),
        Name: reader.ReadString(field: "identity name"),
        ColorHex: reader.ReadString(field: "identity color"),
        MoveSpeed: reader.ReadNullableFixed(),
        TurnSpeed: reader.ReadNullableFixed(),
        Records: ReadRecords(reader: ref reader),
        Facts: ReadFacts(reader: ref reader),
        Avatar: reader.ReadNullableString(field: "identity avatar")
    );
    /// <summary>Writes a projection that may be absent.</summary>
    /// <param name="writer">The writer.</param>
    /// <param name="projection">The projection, or <see langword="null"/>.</param>
    public static void WriteOptional(WireWriter writer, WorldIdentityProjection? projection) => writer.WriteOptional(
        value: projection,
        writeValue: static (w, value) => Write(
            projection: value,
            writer: w
        )
    );
    /// <summary>Reads a projection written by <see cref="WriteOptional"/>.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The projection, or <see langword="null"/> when none was written.</returns>
    public static WorldIdentityProjection? ReadOptional(ref WireReader reader) => reader.ReadOptional(
        readValue: static (ref WireReader r) => Read(reader: ref r)
    );
    /// <summary>Returns whether two projections carry the same bytes on this wire: the one equality an idempotent
    /// commit receipt compares travelers by.</summary>
    /// <param name="left">The first projection, or <see langword="null"/>.</param>
    /// <param name="right">The second projection, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when both are absent, or both encode to identical bytes.</returns>
    public static bool Matches(WorldIdentityProjection? left, WorldIdentityProjection? right) {
        if (
            (left is not { } a) ||
            (right is not { } b)
        ) {
            return (!left.HasValue && !right.HasValue);
        }

        var leftWriter = new WireWriter();
        var rightWriter = new WireWriter();

        Write(
            projection: a,
            writer: leftWriter
        );
        Write(
            projection: b,
            writer: rightWriter
        );

        return leftWriter.WrittenSpan.SequenceEqual(other: rightWriter.WrittenSpan);
    }

    private static void WriteRecords(WireWriter writer, WorldStateSection? records) => writer.WriteBlock(value: RecordBytesOf(records: records));
    // The serialized records a projection's block carries, validated and cached per instance.
    private static ReadOnlySpan<byte> RecordBytesOf(WorldStateSection? records) {
        if (records is null) {
            return [];
        }
        if (!RecordBytes.TryGetValue(key: records, value: out var bytes)) {
            WorldIdentityRecords.Validate(section: records);
            bytes = JsonSerializer.SerializeToUtf8Bytes(
                jsonTypeInfo: WorldJsonContext.Default.WorldStateSection,
                value: records
            );

            if (bytes.Length > WireLimits.MaxDocumentBytes) {
                throw new InvalidOperationException(message: "identity records exceed the document wire budget");
            }

            RecordBytes.AddOrUpdate(key: records, value: bytes);
        }

        return bytes;
    }
    private static WorldStateSection? ReadRecords(ref WireReader reader) {
        var bytes = reader.ReadBlock(
            field: "identity records",
            maxBytes: WireLimits.MaxDocumentBytes
        );

        if (
            reader.Failed ||
            (bytes.Length == 0)
        ) {
            return null;
        }
        if (ReadRecordsByContent.Find(content: bytes) is { } held) {
            return held;
        }

        try {
            var records = (JsonSerializer.Deserialize(
                jsonTypeInfo: WorldJsonContext.Default.WorldStateSection,
                utf8Json: bytes
            ) ?? throw new InvalidOperationException(message: "identity record payload is null"));

            WorldIdentityRecords.Validate(section: records);

            return ReadRecordsByContent.Hold(content: bytes, value: records);
        } catch (Exception exception) when ((exception is JsonException or InvalidOperationException or ArgumentException or FormatException or NotSupportedException)) {
            reader.Fail(
                detail: $"identity records refuse: {exception.Message}",
                refusal: WireRefusal.PayloadMalformed
            );

            return null;
        }
    }
    private static void WriteFacts(WireWriter writer, WorldStateRow? facts) {
        writer.WriteBoolean(value: (facts is not null));

        if (facts is null) {
            return;
        }
        WorldIdentityFacts.Validate(row: facts);

        var cells = (facts.Cells ?? []);

        writer.WriteString(value: facts.Name.Value);
        writer.WriteInt32(value: facts.Capacity!.Value);
        writer.WriteInt32(value: cells.Count);

        // Indexed rather than enumerated: an interface enumerator over the cells is an allocation per write.
        for (var index = 0; (index < cells.Count); index++) {
            writer.WriteString(value: cells[index].Key.Value);
            writer.WriteInt64(value: cells[index].Value.AsInt);
        }
    }
    private static WorldStateRow? ReadFacts(ref WireReader reader) {
        if (!reader.ReadBoolean()) {
            return null;
        }

        var name = reader.ReadRequiredString(field: "identity facts row");
        var capacity = reader.ReadCount(
            field: "identity facts capacity",
            maximum: StateCapacity.MaxCellsPerRow,
            minimum: 1
        );
        var count = reader.ReadCount(
            field: "identity facts count",
            maximum: StateCapacity.MaxCellsPerRow,
            minimum: 0
        );
        var cells = new StateCell[(reader.Failed
            ? 0
            : count)];

        for (var index = 0; (index < cells.Length); index++) {
            var key = reader.ReadRequiredString(field: "identity fact key");
            var value = reader.ReadInt64();

            if (reader.Failed) {
                return null;
            }
            if (!CellName.TryParse(
                candidate: key,
                name: out var cellName,
                reason: out var keyReason
            )) {
                reader.Fail(
                    detail: $"identity fact key '{key}' refuses: {keyReason}",
                    refusal: WireRefusal.PayloadMalformed
                );

                return null;
            }

            cells[index] = new StateCell(
                Key: cellName,
                Value: CellValue.Int(value: value)
            );
        }

        if (reader.Failed) {
            return null;
        }
        if (!CellName.TryParse(
            candidate: name,
            name: out var rowName,
            reason: out var nameReason
        )) {
            reader.Fail(
                detail: $"identity facts row '{name}' refuses: {nameReason}",
                refusal: WireRefusal.PayloadMalformed
            );

            return null;
        }

        var row = new WorldStateRow(
            Name: rowName,
            Kind: CellKind.Int,
            Capacity: capacity,
            Cells: cells
        );

        try {
            WorldIdentityFacts.Validate(row: row);
        } catch (InvalidOperationException exception) {
            reader.Fail(
                detail: exception.Message,
                refusal: WireRefusal.PayloadMalformed
            );

            return null;
        }

        return row;
    }
}
