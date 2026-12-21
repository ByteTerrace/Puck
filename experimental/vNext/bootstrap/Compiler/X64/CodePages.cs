using System.Runtime.InteropServices;

namespace Puck.Compiler.X64;

/// <summary>Whole pages from the operating system, for machine code that this process runs.</summary>
public static partial class CodePages {
    public static nint Allocate(nuint size) {
        var p = OperatingSystem.IsWindows() ? VirtualAlloc(0, size, 0x3000, 0x04) : mmap(0, size, 3, 0x22, -1, 0);
        return p != 0 && p != -1 ? p : throw new InvalidOperationException("failed to allocate memory for native code");
    }

    /// <summary>Makes pages readable alone, or readable and <paramref name="executable"/>.</summary>
    public static void Protect(nint at, nuint size, bool executable) {
        var ok = OperatingSystem.IsWindows()
            ? VirtualProtect(at, size, executable ? 0x20u : 0x02u, out _) != 0
            : mprotect(at, size, executable ? 5 : 1) == 0;
        if (!ok) throw new InvalidOperationException("failed to set memory protection for native code");
    }

    public static void Free(nint at, nuint size) {
        if (OperatingSystem.IsWindows()) {
            VirtualFree(at, 0, 0x8000);
        } else {
            munmap(at, size);
        }
    }

    [LibraryImport("kernel32")] private static partial nint VirtualAlloc(nint address, nuint size, uint type, uint protect);
    [LibraryImport("kernel32")] private static partial int VirtualProtect(nint address, nuint size, uint protect, out uint old);
    [LibraryImport("kernel32")] private static partial int VirtualFree(nint address, nuint size, uint type);
    [LibraryImport("libc", EntryPoint = "mmap")] private static partial nint mmap(nint address, nuint size, int prot, int flags, int fd, nint offset);
    [LibraryImport("libc", EntryPoint = "mprotect")] private static partial int mprotect(nint address, nuint size, int prot);
    [LibraryImport("libc", EntryPoint = "munmap")] private static partial int munmap(nint address, nuint size);
}
