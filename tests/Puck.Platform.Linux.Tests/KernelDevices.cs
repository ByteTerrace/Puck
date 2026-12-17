using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Puck.Platform.Linux.Gamepad;

namespace Puck.Platform.Linux.Tests;

/// <summary>A gamepad the running kernel makes from this process through <c>/dev/uinput</c>, the way Steam makes its
/// virtual pads (<c>linux/uinput.h</c>).</summary>
internal sealed class UinputPad : IDisposable {
    private const int EffectBytes = 48;
    private const ushort TypeForceFeedback = 0x15;
    private const ushort TypeUinput = 0x0101;

    private readonly SafeFileHandle m_handle;
    private readonly Thread m_driver;

    /// <summary>Gets whether this process may make devices here.</summary>
    public static bool IsAvailable => (OperatingSystem.IsLinux() && (Native.Access(path: "/dev/uinput", mode: 2) == 0));

    /// <summary>Makes a device with an Xbox 360 pad's controls.</summary>
    public UinputPad(string name, ushort vendor, ushort product) {
        m_handle = new SafeFileHandle(ownsHandle: true, preexistingHandle: Native.Check(result: Native.Open(flags: 0x80002, path: "/dev/uinput")));

        foreach (var type in (ushort[])[EvdevCodes.TypeKey, EvdevCodes.TypeAbsolute, TypeForceFeedback]) {
            Set(number: 100, value: type);
        }

        foreach (var key in (ushort[])[0x130, 0x131, 0x133, 0x134, 0x136, 0x137, 0x13A, 0x13B, 0x13C, 0x13D, 0x13E]) {
            Set(number: 101, value: key);
        }

        Set(number: 107, value: 0x50);

        foreach (var axis in (ushort[])[0, 1, 2, 3, 4, 5, 0x10, 0x11]) {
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
        _ = Native.Check(result: Native.Ioctl(argument: 0, descriptor: m_handle, request: (('U' << 8) | 1)));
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
            _ = Native.Ioctl(argument: 0, descriptor: m_handle, request: (('U' << 8) | 2));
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
                    var upload = new byte[8 + (2 * EffectBytes)];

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
        } catch (Exception exception) when (exception is IOException or ObjectDisposedException) {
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
/// <summary>A HID device the running kernel makes from this process through <c>/dev/uhid</c>, so its own drivers bind to it
/// (<c>linux/uhid.h</c>).</summary>
internal sealed class UhidDevice : IDisposable {
    private const int DataBytes = 4096;
    private const uint EventCreate = 11;
    private const uint EventGetReport = 9;
    private const uint EventGetReportReply = 10;
    private const uint EventInput = 12;
    private const uint EventOutput = 6;
    private const uint EventSetReport = 13;
    private const uint EventSetReportReply = 14;
    private const int EventBytes = (4 + 128 + 64 + 64 + 2 + 2 + 16 + DataBytes);

    private readonly SafeFileHandle m_handle;

    /// <summary>Gets whether this process may make HID devices here.</summary>
    public static bool IsAvailable => (OperatingSystem.IsLinux() && (Native.Access(path: "/dev/uhid", mode: 2) == 0));

    /// <summary>Makes a USB HID device.</summary>
    public UhidDevice(string name, ushort vendor, ushort product, ReadOnlySpan<byte> descriptor) {
        m_handle = new SafeFileHandle(ownsHandle: true, preexistingHandle: Native.Check(result: Native.Open(flags: 0x80002, path: "/dev/uhid")));

        var create = new byte[EventBytes];

        BinaryPrimitives.WriteUInt32LittleEndian(destination: create, value: EventCreate);
        _ = Encoding.ASCII.GetBytes(bytes: create.AsSpan(start: 4), chars: name);
        _ = Encoding.ASCII.GetBytes(bytes: create.AsSpan(start: 132), chars: "puck-law/input2");
        BinaryPrimitives.WriteUInt16LittleEndian(destination: create.AsSpan(start: 260), value: ((ushort)descriptor.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(destination: create.AsSpan(start: 262), value: 3);
        BinaryPrimitives.WriteUInt32LittleEndian(destination: create.AsSpan(start: 264), value: vendor);
        BinaryPrimitives.WriteUInt32LittleEndian(destination: create.AsSpan(start: 268), value: product);
        descriptor.CopyTo(destination: create.AsSpan(start: 280));
        Write(message: create);
        new Thread(start: Drive) { IsBackground = true }.Start();
    }

    /// <summary>Gets the feature reports the kernel delivered, report id first.</summary>
    public List<byte[]> FeatureWrites { get; } = [];
    /// <summary>Gets the output reports the kernel delivered.</summary>
    public List<byte[]> OutputWrites { get; } = [];

    /// <summary>Destroys the device.</summary>
    public void Dispose() => m_handle.Dispose();
    /// <summary>Sends an input report, as the wire carries it.</summary>
    public void Send(ReadOnlySpan<byte> report) {
        var message = new byte[4 + 2 + report.Length];

        BinaryPrimitives.WriteUInt32LittleEndian(destination: message, value: EventInput);
        BinaryPrimitives.WriteUInt16LittleEndian(destination: message.AsSpan(start: 4), value: ((ushort)report.Length));
        report.CopyTo(destination: message.AsSpan(start: 6));
        Write(message: message);
    }

    private void Drive() {
        var message = new byte[EventBytes];

        try {
            while (Native.Read(buffer: message, count: message.Length, descriptor: m_handle) > 0) {
                var type = BinaryPrimitives.ReadUInt32LittleEndian(source: message);

                if (type == EventOutput) {
                    lock (FeatureWrites) {
                        OutputWrites.Add(item: message.AsSpan(length: BinaryPrimitives.ReadUInt16LittleEndian(source: message.AsSpan(start: (4 + DataBytes))), start: 4).ToArray());
                    }
                } else if (type == EventSetReport) {
                    var size = BinaryPrimitives.ReadUInt16LittleEndian(source: message.AsSpan(start: 10));
                    var reply = new byte[10];

                    lock (FeatureWrites) {
                        FeatureWrites.Add(item: message.AsSpan(length: size, start: 12).ToArray());
                    }

                    BinaryPrimitives.WriteUInt32LittleEndian(destination: reply, value: EventSetReportReply);
                    message.AsSpan(length: 4, start: 4).CopyTo(destination: reply.AsSpan(start: 4));
                    Write(message: reply);
                } else if (type == EventGetReport) {
                    // Nothing to say: the driver falls back as it does on a controller that does not answer.
                    var reply = new byte[12];

                    BinaryPrimitives.WriteUInt32LittleEndian(destination: reply, value: EventGetReportReply);
                    message.AsSpan(length: 4, start: 4).CopyTo(destination: reply.AsSpan(start: 4));
                    BinaryPrimitives.WriteUInt16LittleEndian(destination: reply.AsSpan(start: 8), value: 5);
                    Write(message: reply);
                }
            }
        } catch (Exception exception) when (exception is IOException or ObjectDisposedException) {
            // The device was destroyed.
        }
    }
    private void Write(byte[] message) => Native.Check(result: ((int)Native.Write(buffer: message, count: message.Length, descriptor: m_handle)));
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
