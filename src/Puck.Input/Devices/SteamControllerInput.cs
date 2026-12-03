using System.Buffers.Binary;
using System.Numerics;

namespace Puck.Input.Devices;

/// <summary>Owns the calibrated stick decoding shared by the Steam-family reports.</summary>
internal static class SteamControllerInput {
    private const float StickDeadzone = GamepadNormalization.DefaultStickDeadzone;
    private const float StickRange = 32768f;

    /// <summary>Projects a calibrated stick onto the unit disc.</summary>
    public static Vector2 NormalizeStick(Vector2 stick) {
        return GamepadNormalization.ApplyRadialDeadzone(
            deadzone: StickDeadzone,
            stick: stick
        );
    }
    /// <summary>Reads one Steam-family stick into normalized units.</summary>
    public static Vector2 ReadStick(ReadOnlySpan<byte> report, int offset) {
        return NormalizeStick(stick: new Vector2(
            x: (BinaryPrimitives.ReadInt16LittleEndian(source: report[offset..]) / StickRange),
            y: (BinaryPrimitives.ReadInt16LittleEndian(source: report[(offset + 2)..]) / StickRange)
        ));
    }
}
