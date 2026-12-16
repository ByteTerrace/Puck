using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Puck.Cli.Profile;

// Only the managed runtime knows which ranges are generation 3. Query the page state
// in those ranges alone. OpenProcess needs query information, never memory read access.
[SupportedOSPlatform("windows")]
internal static partial class LargeHeapCommit {
    private const uint QueryInformation = 0x0400;
    private const uint Committed = 0x1000;
    private const uint Free = 0x10000;

    [StructLayout(LayoutKind.Sequential)]
    private struct Region {
        public nuint BaseAddress;
        public nuint AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [LibraryImport("kernel32.dll")]
    private static partial SafeProcessHandle OpenProcess(uint access, int inherit, int processId);

    [LibraryImport("kernel32.dll")]
    private static partial nuint VirtualQueryEx(SafeProcessHandle process, nuint address, out Region buffer, nuint length);

    internal static long? Read(int processId, List<(ulong Start, ulong Length)> ranges) {
        if (ranges.Count == 0 || !Environment.Is64BitProcess) { return null; }
        using var process = OpenProcess(QueryInformation, 0, processId);
        if (process.IsInvalid) { return null; }

        ranges.Sort();
        var mask = (ulong)Environment.SystemPageSize - 1;
        var size = (nuint)Marshal.SizeOf<Region>();
        ulong covered = 0;
        long total = 0;
        foreach (var (start, length) in ranges) {
            if (start > (ulong)long.MaxValue - mask || length > (ulong)long.MaxValue - start - mask) { return null; }
            if (length == 0) { continue; }
            // The first object can start part way into a page. Count each touched page
            // once even if the runtime split two ranges within it.
            var at = Math.Max(covered, start & ~mask);
            var end = (start + length + mask) & ~mask;
            while (at < end) {
                if (VirtualQueryEx(process, (nuint)at, out var region, size) != size || region.State == Free) { return null; }
                var next = Math.Min(end, (ulong)region.BaseAddress + region.RegionSize);
                if (next <= at) { return null; }
                if (region.State == Committed) { total += (long)(next - at); }
                at = next;
            }
            covered = at;
        }
        return total;
    }
}
