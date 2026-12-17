using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Puck.Platform.Linux.Interop;

/// <summary>Bindings for the libc entry points more than one Linux backend needs: memory libxcb allocates, descriptor
/// opens, transfers, waits and closes, file mappings and sleeps. The constants are the generic Linux ABI's, shared by x86-64 and
/// arm64.</summary>
internal static unsafe partial class Libc {
    /// <summary>The <c>CLOCK_MONOTONIC</c> clock id.</summary>
    public const int ClockMonotonic = 1;
    /// <summary>The <c>EINTR</c> error number: a signal ended the call early.</summary>
    public const int Interrupted = 4;
    /// <summary>The <c>POLLIN</c> event bit: the descriptor has data to read.</summary>
    public const short PollIn = 0x1;
    /// <summary>The <c>PROT_READ</c> mapping protection.</summary>
    public const int ProtectRead = 0x1;
    /// <summary>The <c>MAP_PRIVATE</c> mapping flag.</summary>
    public const int MapPrivate = 0x2;
    /// <summary>The <c>O_RDONLY</c> access mode.</summary>
    public const int OpenReadOnly = 0x0;
    /// <summary>The <c>O_RDWR</c> access mode.</summary>
    public const int OpenReadWrite = 0x2;
    /// <summary>The <c>O_NONBLOCK</c> open flag.</summary>
    public const int OpenNonBlocking = 0x800;
    /// <summary>The <c>O_CLOEXEC</c> open flag.</summary>
    public const int OpenCloseOnExec = 0x80000;
    /// <summary>The <c>EFD_CLOEXEC</c> flag of <see cref="EventDescriptor"/>.</summary>
    public const int EventCloseOnExec = 0x80000;
    /// <summary>The <c>EFD_NONBLOCK</c> flag of <see cref="EventDescriptor"/>.</summary>
    public const int EventNonBlocking = 0x800;
    /// <summary>The <c>EAGAIN</c> error number: a non-blocking read found nothing.</summary>
    public const int ErrorWouldBlock = 11;
    /// <summary>The <c>R_OK</c> mode of <see cref="Access"/>.</summary>
    public const int AccessRead = 4;
    /// <summary>The <c>W_OK</c> mode of <see cref="Access"/>.</summary>
    public const int AccessWrite = 2;
    /// <summary>The <c>MAP_FAILED</c> result of <see cref="mmap"/>.</summary>
    public static readonly nint MapFailed = -1;

    /// <summary>The C <c>struct timespec</c> of a 64-bit Linux target.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Timespec {
        public long Seconds;
        public long Nanoseconds;
    }

    /// <summary>The C <c>struct pollfd</c>.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PollDescriptor {
        public int Descriptor;
        public short Events;
        public short ReturnedEvents;
    }

    [LibraryImport("libc")]
    public static partial void free(nint pointer);
    /// <summary>Sleeps on <paramref name="clock"/> for the relative <paramref name="request"/>; returns zero, or the error
    /// number (not -1 with <c>errno</c>) and, for <see cref="Interrupted"/>, the time left in <paramref name="remain"/>.</summary>
    [LibraryImport("libc")]
    public static partial int clock_nanosleep(int clock, int flags, in Timespec request, out Timespec remain);
    [LibraryImport("libc", EntryPoint = "close", SetLastError = true)]
    public static partial int Close(int descriptor);
    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    public static partial int Open(string path, int flags);
    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    public static partial nint Read(int descriptor, byte* buffer, nuint count);
    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    public static partial nint Write(int descriptor, byte* buffer, nuint count);
    // A controller is read, written and closed on different threads. These take the safe handle, so a call in flight keeps
    // its descriptor open, and one made after the close throws rather than reach whatever file took the number since.
    [LibraryImport("libc", EntryPoint = "read", SetLastError = true)]
    public static partial nint Read(SafeFileHandle device, void* buffer, nuint count);
    [LibraryImport("libc", EntryPoint = "write", SetLastError = true)]
    public static partial nint Write(SafeFileHandle device, void* buffer, nuint count);
    [LibraryImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    public static partial int Ioctl(SafeFileHandle device, nuint request, void* argument);
    [LibraryImport("libc", EntryPoint = "eventfd", SetLastError = true)]
    public static partial int EventDescriptor(uint initialValue, int flags);
    /// <summary>Returns zero when this process may open <paramref name="path"/> with <paramref name="mode"/>.</summary>
    [LibraryImport("libc", EntryPoint = "access", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    public static partial int Access(string path, int mode);
    [LibraryImport("libc", EntryPoint = "poll", SetLastError = true)]
    public static partial int Poll(PollDescriptor* descriptors, nuint count, int timeoutMilliseconds);
    [LibraryImport("libc", SetLastError = true)]
    public static partial nint mmap(nint address, nuint length, int protection, int flags, int descriptor, long offset);
    [LibraryImport("libc", SetLastError = true)]
    public static partial int munmap(nint address, nuint length);
}
