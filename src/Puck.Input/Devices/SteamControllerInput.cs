using System.Buffers.Binary;
using System.Numerics;

namespace Puck.Input.Devices;

/// <summary>Owns the calibrated stick, trackpad and motion decoding shared by the Steam-family reports.</summary>
internal static class SteamControllerInput {
    private const float PadHalf = 0.5f;
    private const float PadRange = 65536f;
    private const float PressureRange = 32768f;
    private const float StickDeadzone = GamepadNormalization.DefaultStickDeadzone;
    private const float StickRange = 32768f;

    /// <summary>The accelerometer scale of the Triton and the Steam Deck: ±2 g over int16 (SDL, Linux).</summary>
    public const float AccelerometerGPerLsb = (1f / 16384f);
    /// <summary>The trigger travel both report, over 0..32768 with a small resting offset.</summary>
    public const float TriggerRange = 32768f;
    /// <summary>The raw trigger value that still reads as released.</summary>
    public const float TriggerThreshold = 256f;

    /// <summary>The gyro scale of the whole family: ±2000 deg/s over int16 (SDL, Linux).</summary>
    public static readonly float GyroRadiansPerSecondPerLsb = float.DegreesToRadians(degrees: (2000f / 32768f));

    /// <summary>Projects a calibrated stick onto the unit disc.</summary>
    public static Vector2 NormalizeStick(Vector2 stick) {
        return GamepadNormalization.ApplyRadialDeadzone(
            deadzone: StickDeadzone,
            stick: stick
        );
    }
    /// <summary>Reads the accelerometer of a Triton or Steam Deck report, in g, in the fusion frame.</summary>
    public static Vector3 ReadAccelerometer(ReadOnlySpan<byte> report, int offset) => ToFusionFrame(sensor: GamepadNormalization.ReadVector3Int16(
        offset: offset,
        scale: AccelerometerGPerLsb,
        source: report
    ));
    /// <summary>Reads the gyro of a Triton or Steam Deck report, in radians per second, in the fusion frame.</summary>
    public static Vector3 ReadGyro(ReadOnlySpan<byte> report, int offset) => ToFusionFrame(sensor: GamepadNormalization.ReadVector3Int16(
        offset: offset,
        scale: GyroRadiansPerSecondPerLsb,
        source: report
    ));
    /// <summary>Reads one Steam-family stick into normalized units.</summary>
    public static Vector2 ReadStick(ReadOnlySpan<byte> report, int offset) {
        return NormalizeStick(stick: new Vector2(
            x: (BinaryPrimitives.ReadInt16LittleEndian(source: report[offset..]) / StickRange),
            y: (BinaryPrimitives.ReadInt16LittleEndian(source: report[(offset + 2)..]) / StickRange)
        ));
    }
    /// <summary>Reads a touched trackpad of a Triton or Steam Deck report: signed int16 X (left to right) and Y (bottom
    /// to top), normalized as raw / 65536 + 0.5 with Y flipped to the top-left touch origin, and a u16 pressure over
    /// 0..32768.</summary>
    public static GamepadTouchPoint ReadTouch(ReadOnlySpan<byte> report, int offset, int pressureOffset, byte id) {
        var x = BinaryPrimitives.ReadInt16LittleEndian(source: report[offset..]);
        var y = BinaryPrimitives.ReadInt16LittleEndian(source: report[(offset + 2)..]);

        return new GamepadTouchPoint(
            Id: id,
            IsActive: true,
            Position: new Vector2(
                x: ((x / PadRange) + PadHalf),
                y: (1f - ((y / PadRange) + PadHalf))
            ),
            Pressure: Math.Min(
                val1: (BinaryPrimitives.ReadUInt16LittleEndian(source: report[pressureOffset..]) / PressureRange),
                val2: 1f
            )
        );
    }
    /// <summary>Reads one analog trigger of a Triton or Steam Deck report into 0..1.</summary>
    public static float ReadTrigger(ReadOnlySpan<byte> report, int offset) => GamepadNormalization.NormalizeTrigger(
        raw: BinaryPrimitives.ReadUInt16LittleEndian(source: report[offset..]),
        threshold: TriggerThreshold,
        range: TriggerRange
    );
    /// <summary>Maps a Triton or Steam Deck IMU axis triple into the fusion frame (X right, Y up, Z toward the player) as
    /// (x, z, -y), for the gyro and the accelerometer alike (SDL, Linux); the pad rests with +Z up.</summary>
    private static Vector3 ToFusionFrame(Vector3 sensor) => new(
        x: sensor.X,
        y: sensor.Z,
        z: -sensor.Y
    );
}
