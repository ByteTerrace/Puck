using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Puck.Platform.Linux.Gamepad;

namespace Puck.Launcher.Setup;

/// <summary>A gamepad the running kernel makes from this process through <c>/dev/uinput</c>, the way Steam makes its
/// virtual pads (<c>linux/uinput.h</c>).</summary>
internal sealed class UinputPad : IDisposable {
    public const string CheckName = "Puck check pad";

    public static UinputPad CreateCheckPad() => new(name: CheckName, product: 0x1001, vendor: 0xF055);
    public void Sticks(int forward, int turn) => Send((EvdevCodes.TypeAbsolute, EvdevCodes.AxisY, (-32767 * forward)), (EvdevCodes.TypeAbsolute, EvdevCodes.AxisRightX, (32767 * turn)));
    public void Confirm(bool down) => Send((EvdevCodes.TypeKey, EvdevCodes.ButtonSouth, (down ? 1 : 0)));

    private const int EffectBytes = 48;
    private const ushort TypeForceFeedback = 0x15;
    private const ushort TypeUinput = 0x0101;

    private readonly SafeFileHandle m_handle;
    private readonly Thread m_driver;

    /// <summary>Gets whether this process may make devices here.</summary>
    public static bool IsAvailable => (OperatingSystem.IsLinux() && (Native.Access(mode: 2, path: "/dev/uinput") == 0));

    /// <summary>Makes a device with an Xbox 360 pad's controls.</summary>
    public UinputPad(string name, ushort vendor, ushort product) {
        m_handle = new SafeFileHandle(ownsHandle: true, preexistingHandle: Native.Check(result: Native.Open(flags: 0x80002, path: "/dev/uinput")));

        foreach (var type in ((ushort[])[EvdevCodes.TypeKey, EvdevCodes.TypeAbsolute, TypeForceFeedback])) {
            Set(number: 100, value: type);
        }

        foreach (var key in ((ushort[])[0x130, 0x131, 0x133, 0x134, 0x136, 0x137, 0x13A, 0x13B, 0x13C, 0x13D, 0x13E])) {
            Set(number: 101, value: key);
        }

        Set(number: 107, value: 0x50);

        foreach (var axis in ((ushort[])[0, 1, 2, 3, 4, 5, 0x10, 0x11])) {
            var (minimum, maximum) = (axis switch { 2 or 5 => (0, 255), >= 0x10 => (-1, 1), _ => (-32768, 32767) });
            var setup = new byte[28];

            Set(number: 103, value: axis);
            BinaryPrimitives.WriteUInt16LittleEndian(destination: setup, value: axis);
            BinaryPrimitives.WriteInt32LittleEndian(destination: setup.AsSpan(start: 8), value: minimum);
            BinaryPrimitives.WriteInt32LittleEndian(destination: setup.AsSpan(start: 12), value: maximum);
            Control(argument: setup, number: 4);
        }

        var device = new byte[92];

        BinaryPrimitives.WriteUInt16LittleEndian(destination: device, value: 3);
        BinaryPrimitives.WriteUInt16LittleEndian(destination: device.AsSpan(start: 2), value: vendor);
        BinaryPrimitives.WriteUInt16LittleEndian(destination: device.AsSpan(start: 4), value: product);
        _ = Encoding.ASCII.GetBytes(bytes: device.AsSpan(start: 8), chars: name);
        BinaryPrimitives.WriteInt32LittleEndian(destination: device.AsSpan(start: 88), value: 16);
        Control(argument: device, number: 3);
        _ = Native.Check(result: Native.Ioctl(argument: 0, descriptor: m_handle, request: ('U' << 8) | 1));
        m_driver = new Thread(start: Drive) { IsBackground = true };
        m_driver.Start();
    }

    /// <summary>Gets the rumbles the kernel handed this driver: strong and weak magnitude and length, or zeros for a
    /// stop.</summary>
    public List<(ushort Strong, ushort Weak, ushort Milliseconds)> Rumbles { get; } = [];
    /// <summary>Gets how many times an effect was started and stopped.</summary>
    public List<int> Plays { get; } = [];

    /// <summary>Destroys the device, as Steam does when it exits.</summary>
    public void Dispose() {
        if (!m_handle.IsClosed) {
            _ = Native.Ioctl(argument: 0, descriptor: m_handle, request: ('U' << 8) | 2);
            m_handle.Dispose();
        }
    }
    /// <summary>Reports events and ends the report.</summary>
    public void Send(params ReadOnlySpan<(ushort Type, ushort Code, int Value)> events) {
        foreach (var (type, code, value) in events) {
            Write(code: code, type: type, value: value);
        }

        Write(code: 0, type: 0, value: 0);
    }

    // Answers the kernel's requests to store an effect, without which the game's call never returns.
    private void Drive() {
        var input = new byte[24];

        try {
            while (Native.Read(buffer: input, count: 24, descriptor: m_handle) == 24) {
                var type = BinaryPrimitives.ReadUInt16LittleEndian(source: input.AsSpan(start: 16));
                var code = BinaryPrimitives.ReadUInt16LittleEndian(source: input.AsSpan(start: 18));
                var value = BinaryPrimitives.ReadInt32LittleEndian(source: input.AsSpan(start: 20));

                if (type == TypeForceFeedback) {
                    lock (Rumbles) {
                        Plays.Add(item: value);
                    }
                } else if ((type == TypeUinput) && (code == 1)) {
                    var upload = new byte[(8 + (2 * EffectBytes))];

                    BinaryPrimitives.WriteInt32LittleEndian(destination: upload, value: value);
                    Control(argument: upload, direction: 3, number: 200);

                    lock (Rumbles) {
                        Rumbles.Add(item: (
                            BinaryPrimitives.ReadUInt16LittleEndian(source: upload.AsSpan(start: (8 + 16))),
                            BinaryPrimitives.ReadUInt16LittleEndian(source: upload.AsSpan(start: (8 + 18))),
                            BinaryPrimitives.ReadUInt16LittleEndian(source: upload.AsSpan(start: (8 + 10)))
                        ));
                    }

                    Control(argument: upload, number: 201);
                } else if ((type == TypeUinput) && (code == 2)) {
                    var erase = new byte[12];

                    BinaryPrimitives.WriteInt32LittleEndian(destination: erase, value: value);
                    Control(argument: erase, direction: 3, number: 202);
                    Control(argument: erase, number: 203);
                }
            }
        } catch (Exception exception) when ((exception is IOException or ObjectDisposedException)) {
            // The device was destroyed.
        }
    }
    private void Control(int number, byte[] argument, uint direction = 1) => Native.Check(result: Native.Ioctl(
        argument: argument,
        descriptor: m_handle,
        request: ((nuint)((direction << 30) | (((uint)argument.Length) << 16) | ('U' << 8) | ((uint)number)))
    ));
    private void Set(int number, int value) => Native.Check(result: Native.Ioctl(
        argument: value,
        descriptor: m_handle,
        request: ((nuint)((1U << 30) | (4U << 16) | ('U' << 8) | ((uint)number)))
    ));
    private void Write(ushort type, ushort code, int value) {
        var input = new byte[24];

        BinaryPrimitives.WriteUInt16LittleEndian(destination: input.AsSpan(start: 16), value: type);
        BinaryPrimitives.WriteUInt16LittleEndian(destination: input.AsSpan(start: 18), value: code);
        BinaryPrimitives.WriteInt32LittleEndian(destination: input.AsSpan(start: 20), value: value);
        _ = Native.Check(result: ((int)Native.Write(buffer: input, count: 24, descriptor: m_handle)));
    }
}
internal static class Native {
    [DllImport("libc", EntryPoint = "access", SetLastError = true)]
    public static extern int Access([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int mode);
    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static extern int Ioctl(SafeFileHandle descriptor, nuint request, byte[] argument);
    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static extern int Ioctl(SafeFileHandle descriptor, nuint request, nint argument);
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    public static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", EntryPoint = "read", SetLastError = true)]
    public static extern nint Read(SafeFileHandle descriptor, byte[] buffer, nint count);
    [DllImport("libc", EntryPoint = "write", SetLastError = true)]
    public static extern nint Write(SafeFileHandle descriptor, byte[] buffer, nint count);
    public static int Check(int result) => ((result >= 0) ? result : throw new IOException(message: $"errno {Marshal.GetLastPInvokeError()}"));
}
