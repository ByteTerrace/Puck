using System.Numerics;
using Puck.Maths;

namespace Puck.Abstractions.Machines;

/// <summary>
/// A validated normalized standard-controller image for an <see cref="IMachineInputPort"/>. Stick and tilt axes are
/// finite values in -1..1 and triggers are finite values in 0..1. The default value is the neutral image.
/// </summary>
public readonly record struct MachinePadState {
    /// <summary>Initializes a normalized pad image.</summary>
    public MachinePadState(
        MachineButtons Buttons,
        Vector2 LeftStick,
        Vector2 RightStick,
        float LeftTrigger,
        float RightTrigger,
        Vector2 Tilt = default,
        byte LightLevel = 0,
        MachinePointer Pointer = default
    ) {
        ValidateAxes(
            value: LeftStick,
            paramName: nameof(LeftStick)
        );
        ValidateAxes(
            value: RightStick,
            paramName: nameof(RightStick)
        );
        ValidateUnit(
            value: LeftTrigger,
            paramName: nameof(LeftTrigger)
        );
        ValidateUnit(
            value: RightTrigger,
            paramName: nameof(RightTrigger)
        );
        ValidateAxes(
            value: Tilt,
            paramName: nameof(Tilt)
        );

        this.Buttons = Buttons;
        this.LeftStick = LeftStick;
        this.RightStick = RightStick;
        this.LeftTrigger = LeftTrigger;
        this.RightTrigger = RightTrigger;
        this.Tilt = Tilt;
        this.LightLevel = LightLevel;
        this.Pointer = Pointer;
    }

    /// <summary>Gets the digital buttons held this frame.</summary>
    public MachineButtons Buttons { get; init; }
    /// <summary>Gets the left stick, normalized per axis to -1..1.</summary>
    public Vector2 LeftStick { get; }
    /// <summary>Gets the left trigger in 0..1.</summary>
    public float LeftTrigger { get; }
    /// <summary>Gets the ambient-light sample, from 0 (darkest) to 255 (brightest).</summary>
    public byte LightLevel { get; }
    /// <summary>Gets a neutral image with no active input.</summary>
    public static MachinePadState Neutral => default;
    /// <summary>Gets where the light gun aimed at the machine's video output lands, off the screen when no pointer
    /// reaches it.</summary>
    public MachinePointer Pointer { get; init; }
    /// <summary>Gets the right stick, normalized per axis to -1..1.</summary>
    public Vector2 RightStick { get; }
    /// <summary>Gets the right trigger in 0..1.</summary>
    public float RightTrigger { get; }
    /// <summary>Gets the recorded tilt sample, normalized per axis to -1..1.</summary>
    public Vector2 Tilt { get; }

    private static void ValidateAxes(Vector2 value, string paramName) {
        if (
            !VectorFunctions.IsFinite(vector: value) ||
            (value.X < -1f) ||
            (value.X > 1f) ||
            (value.Y < -1f) ||
            (value.Y > 1f)
        ) {
            throw new ArgumentOutOfRangeException(
                actualValue: value,
                message: "Each axis must be finite and in the inclusive range -1..1.",
                paramName: paramName
            );
        }
    }
    private static void ValidateUnit(float value, string paramName) {
        if (
            !float.IsFinite(f: value) ||
            (value < 0f) ||
            (value > 1f)
        ) {
            throw new ArgumentOutOfRangeException(
                actualValue: value,
                message: "The value must be finite and in the inclusive range 0..1.",
                paramName: paramName
            );
        }
    }

    /// <summary>The bytes one encoded pad image takes (<see cref="Encode"/>): the buttons, the two sticks, the two
    /// triggers and the tilt as little-endian values, the light level, then the pointer's on-screen flag and position.</summary>
    public const int EncodedBytes = (sizeof(uint) + (8 * sizeof(float)) + sizeof(byte) + sizeof(byte) + (2 * sizeof(ushort)));

    /// <summary>Writes the image's one byte encoding, which every store and stream of pad images carries (a machine
    /// checkpoint's held inputs, a relayed machine step's pads).</summary>
    /// <param name="destination">At least <see cref="EncodedBytes"/> bytes.</param>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than <see cref="EncodedBytes"/>.</exception>
    public void Encode(Span<byte> destination) {
        if (destination.Length < EncodedBytes) {
            throw new ArgumentException(message: $"A pad image takes {EncodedBytes} bytes.", paramName: nameof(destination));
        }
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(destination: destination, value: (uint)Buttons);
        var at = sizeof(uint);
        foreach (var value in (ReadOnlySpan<float>)[LeftStick.X, LeftStick.Y, RightStick.X, RightStick.Y, LeftTrigger, RightTrigger, Tilt.X, Tilt.Y]) {
            System.Buffers.Binary.BinaryPrimitives.WriteSingleLittleEndian(destination: destination[at..], value: value);
            at += sizeof(float);
        }
        destination[at++] = LightLevel;
        destination[at++] = (Pointer.OnScreen ? (byte)1 : (byte)0);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(destination: destination[at..], value: Pointer.X);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(destination: destination[(at + sizeof(ushort))..], value: Pointer.Y);
    }
    /// <summary>Reads an image <see cref="Encode"/> wrote, validating it as the constructor does.</summary>
    /// <param name="source">At least <see cref="EncodedBytes"/> bytes.</param>
    /// <returns>The image.</returns>
    /// <exception cref="ArgumentException"><paramref name="source"/> is shorter than <see cref="EncodedBytes"/>, or an
    /// axis or trigger lies outside its domain.</exception>
    /// <exception cref="InvalidDataException">The pointer is off the screen yet carries a position, or its flag is
    /// neither 0 nor 1.</exception>
    public static MachinePadState Decode(ReadOnlySpan<byte> source) {
        if (source.Length < EncodedBytes) {
            throw new ArgumentException(message: $"A pad image takes {EncodedBytes} bytes.", paramName: nameof(source));
        }
        static float Next(ReadOnlySpan<byte> bytes, ref int offset) {
            var value = System.Buffers.Binary.BinaryPrimitives.ReadSingleLittleEndian(source: bytes[offset..]);
            offset += sizeof(float);
            return value;
        }
        var at = sizeof(uint);
        var left = new Vector2(x: Next(source, ref at), y: Next(source, ref at));
        var right = new Vector2(x: Next(source, ref at), y: Next(source, ref at));
        var leftTrigger = Next(source, ref at);
        var rightTrigger = Next(source, ref at);
        var tilt = new Vector2(x: Next(source, ref at), y: Next(source, ref at));
        var light = source[at++];
        var onScreen = source[at++];
        var x = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(source: source[at..]);
        var y = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(source: source[(at + sizeof(ushort))..]);

        if ((onScreen > 1) || ((onScreen == 0) && ((x != 0) || (y != 0)))) {
            throw new InvalidDataException(message: "a pad image carries an off-screen pointer with a position, or a malformed pointer flag");
        }

        return new MachinePadState(
            Buttons: (MachineButtons)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(source: source),
            LeftStick: left,
            LeftTrigger: leftTrigger,
            LightLevel: light,
            Pointer: ((onScreen != 0) ? new MachinePointer(x: x, y: y) : MachinePointer.Off),
            RightStick: right,
            RightTrigger: rightTrigger,
            Tilt: tilt
        );
    }

    /// <summary>Merges two validated pad images, clamping summed analog channels to their normalized domains. A machine
    /// reads one light gun, so the merged pointer is the first image's when it lands on the screen and the second's
    /// otherwise.</summary>
    /// <param name="first">The image that wins the pointer while its own lands on the screen.</param>
    /// <param name="second">The other image.</param>
    /// <returns>The merged image.</returns>
    public static MachinePadState Merge(in MachinePadState first, in MachinePadState second) => new(
        Buttons: first.Buttons | second.Buttons,
        LeftStick: Vector2.Clamp(max: Vector2.One, min: -Vector2.One, value1: (first.LeftStick + second.LeftStick)),
        RightStick: Vector2.Clamp(max: Vector2.One, min: -Vector2.One, value1: (first.RightStick + second.RightStick)),
        LeftTrigger: Math.Clamp(
            (first.LeftTrigger + second.LeftTrigger),
            0f,
            1f
        ),
        RightTrigger: Math.Clamp(
            (first.RightTrigger + second.RightTrigger),
            0f,
            1f
        ),
        Tilt: Vector2.Clamp(max: Vector2.One, min: -Vector2.One, value1: (first.Tilt + second.Tilt)),
        LightLevel: Math.Max(
            val1: first.LightLevel,
            val2: second.LightLevel
        ),
        Pointer: (first.Pointer.OnScreen
            ? first.Pointer
            : second.Pointer
        )
    );
}
