using Puck.Maths;
using Puck.Networking;
using Puck.Physics;

namespace Puck.World.Server;

/// <summary>The wire forms of the live integrators a body section holds (declared in WorldWireForms.cs): each is its
/// remainders, read back bound to the engine tick (<see cref="BodySectionTime"/>), the one time base a body's
/// integrators run on.</summary>
internal static class WorldBodySectionWire {
    /// <summary>The bytes a scalar integrator writes.</summary>
    internal const int RateBytes = sizeof(long);
    /// <summary>The bytes a vector integrator writes.</summary>
    internal const int VectorRateBytes = (3 * sizeof(long));
    /// <summary>The bytes a tether writes.</summary>
    internal const int TetherBytes = (3 * sizeof(long));

    internal static void WriteRate(WireWriter writer, in FixedRateAccumulator value) => writer.WriteInt64(value: value.Remainder);
    internal static int RateSize(in FixedRateAccumulator value) => RateBytes;
    internal static FixedRateAccumulator ReadRate(ref WireReader reader) {
        var remainder = reader.ReadInt64();

        if (Math.Abs(value: remainder) >= BodySectionTime.TicksPerSecond) {
            reader.Fail(refusal: WireRefusal.PayloadMalformed, detail: "an integrator's remainder lies outside the engine tick");
            return BodySectionTime.Scalar();
        }
        return FixedRateAccumulator.FromRemainder(remainder: remainder, ticksPerSecond: BodySectionTime.TicksPerSecond);
    }

    internal static void WriteVectorRate(WireWriter writer, in FixedVector3RateAccumulator value) {
        writer.WriteInt64(value: value.XRemainder);
        writer.WriteInt64(value: value.YRemainder);
        writer.WriteInt64(value: value.ZRemainder);
    }
    internal static int VectorRateSize(in FixedVector3RateAccumulator value) => VectorRateBytes;
    internal static FixedVector3RateAccumulator ReadVectorRate(ref WireReader reader) {
        var (x, y, z) = (reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64());

        if ((Math.Abs(value: x) >= BodySectionTime.TicksPerSecond) || (Math.Abs(value: y) >= BodySectionTime.TicksPerSecond) || (Math.Abs(value: z) >= BodySectionTime.TicksPerSecond)) {
            reader.Fail(refusal: WireRefusal.PayloadMalformed, detail: "an integrator's remainder lies outside the engine tick");
            return BodySectionTime.Vector();
        }
        return FixedVector3RateAccumulator.FromRemainders(ticksPerSecond: BodySectionTime.TicksPerSecond, xRemainder: x, yRemainder: y, zRemainder: z);
    }

    internal static void WriteTether(WireWriter writer, in FixedTetherConstraint value) {
        var state = value.CaptureState();

        writer.WriteFixed(value: state.Length);
        writer.WriteFixed(value: state.MinLength);
        writer.WriteInt64(value: state.Remainder);
    }
    internal static int TetherSize(in FixedTetherConstraint value) => TetherBytes;
    internal static FixedTetherConstraint ReadTether(ref WireReader reader) {
        var (length, minLength, remainder) = (reader.ReadFixed(), reader.ReadFixed(), reader.ReadInt64());

        if ((minLength < FixedQ4816.Zero) || (length < minLength) || (Math.Abs(value: remainder) >= BodySectionTime.TicksPerSecond)) {
            reader.Fail(refusal: WireRefusal.PayloadMalformed, detail: "a tether's length, floor or remainder is out of range");
            return default;
        }
        return FixedTetherConstraint.FromState(state: new(Length: length, MinLength: minLength, Remainder: remainder));
    }
}
