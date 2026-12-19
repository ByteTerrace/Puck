using System.Runtime.InteropServices;

namespace Puck.Laws;

/// <summary>
/// A page of memory that says whether anything has read or written it. The system gives a process's memory its pages when they are first
/// reached, and tells which have one: so code that reaches here leaves a trace and no fault, and the law can name it.
/// </summary>
public sealed unsafe partial class Untouched : IDisposable {
    const int Page = 4096;

    public nint At { get; private set; } = Native.Memory.Allocate(Page);

    /// <summary>Whether something has reached the page since it was made.</summary>
    public bool IsReached {
        get {
            if (OperatingSystem.IsWindows()) {
                var one = new WorkingSet { Address = At };
                Assert.True(K32QueryWorkingSetEx(-1, &one, (uint)sizeof(WorkingSet)) != 0, "Windows says which pages are in memory");
                return (one.Attributes & 1) != 0;
            }
            byte there;
            Assert.Equal(0, mincore(At, Page, &there), "Linux says which pages are in memory");
            return (there & 1) != 0;
        }
    }

    /// <summary>Another page that nothing has reached.</summary>
    public void Renew() {
        Dispose();
        At = Native.Memory.Allocate(Page);
    }

    public void Dispose() => Native.Memory.Free(At, Page);

    [StructLayout(LayoutKind.Sequential)]
    struct WorkingSet {
        public nint Address;
        public nuint Attributes;
    }

    [LibraryImport("kernel32")] private static partial int K32QueryWorkingSetEx(nint process, WorkingSet* pages, uint bytes);
    [LibraryImport("libc")] private static partial int mincore(nint address, nuint length, byte* pages);
}
