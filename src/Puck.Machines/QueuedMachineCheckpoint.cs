using System.Text;
using Puck.Abstractions.Machines;
using Puck.Maths;

namespace Puck.Machines;

internal sealed record QueuedMachineCheckpoint(string Identity, byte[] CoreState, ulong CycleRemainder,
    ulong CycleScale, long CompletedSteps, int FastForwardFactor, int RunaheadFrames) {
    private const string Format = "puck.queued-machine.v6";
    private const int MaximumBytes = ((128 * 1024) * 1024);

    public static (QueuedMachineCheckpoint Checkpoint, MachinePads Inputs, int Seats) Decode(ReadOnlyMemory<byte> bytes) {
        if (bytes.Length is < IdentityKeyBuilder.SizeInBytes or > MaximumBytes) {
            throw new InvalidDataException(message: "machine checkpoint is truncated or its content hash does not match");
        }

        Span<byte> trailer = stackalloc byte[IdentityKeyBuilder.SizeInBytes];
        var body = bytes.Span[..^IdentityKeyBuilder.SizeInBytes];
        var key = new IdentityKeyBuilder();

        key.Append(content: body);
        key.KeyTo(destination: trailer);
        if (!trailer.SequenceEqual(other: bytes.Span[^IdentityKeyBuilder.SizeInBytes..])) {
            throw new InvalidDataException(message: "machine checkpoint is truncated or its content hash does not match");
        }
        using var stream = new MemoryStream(
            bytes[..^IdentityKeyBuilder.SizeInBytes].ToArray(),
            writable: false
        );
        using var reader = new BinaryReader(
            stream,
            Encoding.UTF8
        );

        if (reader.ReadString() != Format) { throw new InvalidDataException(message: "machine checkpoint format is unsupported"); }
        var identity = reader.ReadString();
        var remainder = reader.ReadUInt64();
        var scale = reader.ReadUInt64();
        var completed = reader.ReadInt64();
        var factor = reader.ReadInt32();
        var runahead = reader.ReadInt32();
        var seats = reader.ReadInt32();

        if (seats is < 1 or > MachinePads.MaxSeats) {
            throw new InvalidDataException(message: "machine checkpoint declares an unsupported seat count");
        }
        var inputs = MachinePads.Neutral;

        for (var seat = 0; (seat < seats); ++seat) {
            inputs[seat] = MachinePadState.Decode(source: reader.ReadBytes(count: MachinePadState.EncodedBytes));
        }
        var count = reader.ReadInt32();

        if (
            string.IsNullOrWhiteSpace(value: identity) ||
            (identity.Length > 256) ||
            (scale is 0UL or > (((ulong)long.MaxValue) / FixedTickConversion.TicksPerSecond)) ||
            (remainder >= (FixedTickConversion.TicksPerSecond * scale)) ||
            (completed < 0) ||
            (factor is < 1 or > MachineTimeTravel<MachinePads>.MaxFastForwardFactor) ||
            (runahead is < 0 or > MachineTimeTravel<MachinePads>.MaxRunaheadFrames) ||
            (count <= 0) ||
            (count != (stream.Length - stream.Position))
        ) {
            throw new InvalidDataException(message: "machine checkpoint has invalid identity, pacing, or payload bounds");
        }
        return (new(
            identity,
            reader.ReadBytes(count: count),
            remainder,
            scale,
            completed,
            factor,
            runahead
        ), inputs, seats);
    }
    public byte[] Encode(in MachinePads inputs, int seats) {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            other: 1,
            value: seats
        );
        ArgumentOutOfRangeException.ThrowIfGreaterThan(
            other: MachinePads.MaxSeats,
            value: seats
        );

        using var buffer = new MemoryStream();

        using (var writer = new BinaryWriter(
            buffer,
            Encoding.UTF8,
            leaveOpen: true
        )) {
            writer.Write(value: Format);
            writer.Write(value: Identity);
            writer.Write(value: CycleRemainder);
            writer.Write(value: CycleScale);
            writer.Write(value: CompletedSteps);
            writer.Write(value: FastForwardFactor);
            writer.Write(value: RunaheadFrames);
            writer.Write(value: seats);
            Span<byte> pad = stackalloc byte[MachinePadState.EncodedBytes];
            for (var seat = 0; (seat < seats); ++seat) {
                inputs[seat].Encode(destination: pad);
                writer.Write(buffer: pad);
            }
            writer.Write(value: CoreState.Length);
            writer.Write(buffer: CoreState);
        }
        if (buffer.Length > (MaximumBytes - IdentityKeyBuilder.SizeInBytes)) { throw new InvalidDataException(message: "machine checkpoint exceeds the supported size"); }

        var key = new IdentityKeyBuilder();
        Span<byte> hash = stackalloc byte[IdentityKeyBuilder.SizeInBytes];

        key.Append(content: buffer.GetBuffer().AsSpan(
            0,
            ((int)buffer.Length)
        ));
        key.KeyTo(destination: hash);
        buffer.Write(buffer: hash);
        return buffer.ToArray();
    }
}
