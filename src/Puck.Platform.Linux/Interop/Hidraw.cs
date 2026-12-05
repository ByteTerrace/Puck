using System.Runtime.InteropServices;

namespace Puck.Platform.Linux.Interop;

/// <summary>The libc entry points and <c>hidraw</c> ioctls (<c>linux/hidraw.h</c>) the Linux HID transport uses.
/// The flag values are the generic Linux ABI's, shared by x86-64 and arm64.</summary>
internal static unsafe partial class Hidraw {
    public const int OpenReadOnly = 0x0;
    public const int OpenReadWrite = 0x2;
    public const int OpenNonBlocking = 0x800;
    public const int OpenCloseOnExec = 0x80000;
    public const int EventCloseOnExec = 0x80000;
    public const int EventNonBlocking = 0x800;
    public const short PollIn = 0x1;
    public const int ErrorInterrupted = 4;
    public const int ErrorAccessDenied = 13;
    public const int ErrorWouldBlock = 11;

    /// <summary>The C <c>struct pollfd</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PollDescriptor {
        public int Descriptor;
        public short Events;
        public short ReturnedEvents;
    }

    // _IOC(_IOC_READ | _IOC_WRITE, 'H', nr, len): direction in bits 30-31, length in 16-29, type in 8-15.
    private static nuint FeatureIoctl(int number, int length) => (nuint)((3U << 30) | ((uint)length << 16) | ('H' << 8) | (uint)number);

    /// <summary>Returns <c>HIDIOCGFEATURE(length)</c>.</summary>
    /// <param name="length">The buffer length in bytes, report id byte included.</param>
    /// <returns>The request code.</returns>
    public static nuint GetFeature(int length) => FeatureIoctl(number: 0x07, length: length);
    /// <summary>Returns <c>HIDIOCSFEATURE(length)</c>.</summary>
    /// <param name="length">The buffer length in bytes, report id byte included.</param>
    /// <returns>The request code.</returns>
    public static nuint SetFeature(int length) => FeatureIoctl(number: 0x06, length: length);

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    public static partial int Open(string path, int flags);
    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    public static partial int Close(int descriptor);
    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    public static partial nint Read(int descriptor, byte* buffer, nuint count);
    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    public static partial nint Write(int descriptor, byte* buffer, nuint count);
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int Ioctl(int descriptor, nuint request, byte* argument);
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    public static partial int Poll(PollDescriptor* descriptors, nuint count, int timeoutMilliseconds);
    [LibraryImport("libc", EntryPoint = "eventfd", SetLastError = true)]
    public static partial int EventDescriptor(uint initialValue, int flags);
}
