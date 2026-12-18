using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Puck.Launcher.Setup;

namespace Puck.Platform.Linux.Tests;

/// <summary>A HID device the running kernel makes from this process through <c>/dev/uhid</c>, so its own drivers bind to it
/// (<c>linux/uhid.h</c>).</summary>
internal sealed class UhidDevice : IDisposable {
    private const int DataBytes = 4096;
    private const int EventBytes = (((((((4 + 128) + 64) + 64) + 2) + 2) + 16) + DataBytes);
    private const uint EventCreate = 11;
    private const uint EventGetReport = 9;
    private const uint EventGetReportReply = 10;
    private const uint EventInput = 12;
    private const uint EventOutput = 6;
    private const uint EventSetReport = 13;
    private const uint EventSetReportReply = 14;

    private readonly SafeFileHandle m_handle;

    /// <summary>Gets whether this process may make HID devices here.</summary>
    public static bool IsAvailable => (OperatingSystem.IsLinux() && (Native.Access(mode: 2, path: "/dev/uhid") == 0));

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
        var message = new byte[((4 + 2) + report.Length)];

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
        } catch (Exception exception) when ((exception is IOException or ObjectDisposedException)) {
            // The device was destroyed.
        }
    }
    private void Write(byte[] message) => Native.Check(result: ((int)Native.Write(buffer: message, count: message.Length, descriptor: m_handle)));
}
