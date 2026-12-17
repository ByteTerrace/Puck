using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Puck.Platform.Linux.Interop;

/// <summary>One event as the kernel writes it (<c>struct input_event</c> of a 64-bit target).</summary>
/// <param name="Seconds">The event time's whole seconds.</param>
/// <param name="Microseconds">The event time's microseconds.</param>
/// <param name="Type">The event type (<c>EV_*</c>).</param>
/// <param name="Code">The event code within its type.</param>
/// <param name="Value">The event's value.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct EvdevEvent(long Seconds, long Microseconds, ushort Type, ushort Code, int Value) {
    /// <summary>Creates an untimed event.</summary>
    public EvdevEvent(ushort type, ushort code, int value) : this(Code: code, Microseconds: 0L, Seconds: 0L, Type: type, Value: value) { }
}
/// <summary>An absolute axis as the kernel describes it (<c>struct input_absinfo</c>).</summary>
/// <param name="Value">The axis' current value.</param>
/// <param name="Minimum">The lowest value the device reports.</param>
/// <param name="Maximum">The highest value the device reports.</param>
/// <param name="Fuzz">The noise the kernel already filters.</param>
/// <param name="Flat">The resting band around the centre.</param>
/// <param name="Resolution">Units per millimetre or radian.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct EvdevAxis(int Value, int Minimum, int Maximum, int Fuzz, int Flat, int Resolution);
/// <summary>A dual-motor rumble effect (<c>struct ff_effect</c> of a 64-bit target with <c>struct ff_rumble_effect</c> in its
/// union, whose pointer member aligns the union to eight bytes and sizes the whole to 48).</summary>
[StructLayout(LayoutKind.Explicit, Size = 48)]
internal struct EvdevRumble {
    [FieldOffset(0)] public ushort Type;
    [FieldOffset(2)] public short Id;
    [FieldOffset(10)] public ushort LengthMilliseconds;
    [FieldOffset(16)] public ushort StrongMagnitude;
    [FieldOffset(18)] public ushort WeakMagnitude;
}
/// <summary>The evdev ioctl requests (<c>linux/input.h</c>) and the calls that make them. Each takes the safe handle, so a
/// device closing on another thread cannot hand a call some other file's descriptor.</summary>
internal static unsafe partial class Evdev {
    /// <summary>The <c>EV_FF</c> event type, which starts and stops an uploaded effect.</summary>
    public const ushort ForceFeedback = 0x15;
    /// <summary>The <c>FF_RUMBLE</c> effect type.</summary>
    public const ushort Rumble = 0x50;

    // _IOC(direction, 'E', number, length): direction in bits 30-31 (1 write, 2 read), length in 16-29, type in 8-15.
    private static nuint Request(uint direction, int number, int length) => ((nuint)((direction << 30) | (((uint)length) << 16) | ('E' << 8) | ((uint)number)));

    /// <summary><c>EVIOCGKEY(length)</c>: the keys now down, one bit each.</summary>
    public static nuint GetKeys(int length) => Request(direction: 2, length: length, number: 0x18);
    /// <summary><c>EVIOCGABS(axis)</c>.</summary>
    public static nuint GetAxis(int axis) => Request(direction: 2, length: sizeof(EvdevAxis), number: (0x40 + axis));
    /// <summary><c>EVIOCSFF</c>: uploads an effect, or changes the one its id names.</summary>
    public static nuint SetEffect => Request(direction: 1, length: sizeof(EvdevRumble), number: 0x80);

    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int Ioctl(SafeFileHandle device, nuint request, void* argument);
    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    public static partial nint Read(SafeFileHandle device, EvdevEvent* buffer, nuint count);
    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    public static partial nint Write(SafeFileHandle device, EvdevEvent* buffer, nuint count);
}
