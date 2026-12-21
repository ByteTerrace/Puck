using System.Runtime.InteropServices;

using Puck.Compiler.X64;
namespace Puck.Laws;

// An ordinary readable, writable page used to detect unexpected loads or stores in dead branches.
// Residency is evidence of access. An access followed by eviction can go unnoticed.
public sealed unsafe partial class Untouched : IDisposable {
    const int Page = 4096;

    public nint At { get; private set; } = CodePages.Allocate(Page);

    // Check current residency via the Windows working set or Linux mincore.
    public bool IsReached {
        get {
            if (OperatingSystem.IsWindows()) {
                var one = new WorkingSet { Address = At };
                Assert.True(K32QueryWorkingSetEx(-1, &one, (uint)sizeof(WorkingSet)) != 0, "K32QueryWorkingSetEx failed");
                return (one.Attributes & 1) != 0;
            }
            byte there;
            Assert.Equal(0, mincore(At, Page, &there), "mincore failed");
            return (there & 1) != 0;
        }
    }

    // Replaces the current page with a fresh untouched allocation.
    public void Renew() {
        Dispose();
        At = CodePages.Allocate(Page);
    }

    public void Dispose() => CodePages.Free(At, Page);

    [StructLayout(LayoutKind.Sequential)]
    struct WorkingSet {
        public nint Address;
        public nuint Attributes;
    }

    [LibraryImport("kernel32")] private static partial int K32QueryWorkingSetEx(nint process, WorkingSet* pages, uint bytes);
    [LibraryImport("libc")] private static partial int mincore(nint address, nuint length, byte* pages);
}
