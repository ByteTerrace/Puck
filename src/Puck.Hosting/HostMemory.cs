using System.Globalization;
using System.Runtime.InteropServices;
using Puck.Abstractions.Memory;

namespace Puck.Hosting;

/// <summary>
/// Reads how much physical memory the machine has free now and how much it has installed, and how much of its commit
/// limit is charged: on Windows the memory status, on Linux <c>/proc/meminfo</c>. A cheap operating-system query, so a
/// scheduler may ask before each piece of work it starts.
/// </summary>
public static partial class HostMemory {
    [StructLayout(layoutKind: LayoutKind.Sequential)]
    private struct MemoryStatusEx {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhysical;
        public ulong AvailablePhysical;
        public ulong TotalPageFile;
        public ulong AvailablePageFile;
        public ulong TotalVirtual;
        public ulong AvailableVirtual;
        public ulong AvailableExtendedVirtual;
    }

    [LibraryImport(libraryName: "kernel32.dll")]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool GlobalMemoryStatusEx(ref MemoryStatusEx status);
    // A /proc/meminfo field in bytes, or null when the file or the field cannot be read.
    private static long? MemInfoBytes(ReadOnlySpan<byte> field, string path = "/proc/meminfo") {
        try {
            using var file = new ProcFile(path: path, buffer: stackalloc byte[4096]);

            while (file.Read(row: out var line)) {
                if (line.StartsWith(value: field) && ProcFile.TryBytes(row: line[field.Length..], bytes: out var bytes)) { return bytes; }
            }
            return null;
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return null;
        }
    }
    // The memory status, or null when it cannot be read.
    private static MemoryStatusEx? Status() {
        var status = new MemoryStatusEx { Length = ((uint)Marshal.SizeOf<MemoryStatusEx>()) };

        return (GlobalMemoryStatusEx(status: ref status) ? status : null);
    }

    private const uint ProcessQueryLimitedInformation = 0x1000;

    [LibraryImport(libraryName: "kernel32.dll")]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool CloseHandle(nint handle);
    [LibraryImport(libraryName: "kernel32.dll", SetLastError = true)]
    private static partial nint OpenProcess(uint access, [MarshalAs(unmanagedType: UnmanagedType.Bool)] bool inherit, uint processId);
    [LibraryImport(libraryName: "kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool GetProcessMemoryInfo(nint process, ref ProcessMemoryCountersEx2 counters, uint size);

    // PROCESS_MEMORY_COUNTERS_EX2 (psapi.h): the documented counters through PrivateUsage, then the private working set and
    // the shared commit. A system that predates the structure refuses its size, which reads as no answer.
    [StructLayout(layoutKind: LayoutKind.Sequential)]
    private struct ProcessMemoryCountersEx2 {
        public uint Size;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
        public nuint PrivateUsage;
        public nuint PrivateWorkingSetSize;
        public ulong SharedCommitUsage;
    }

    /// <summary>Reads how much of a process's working set is its own private memory: the pages no other process shares
    /// and the system cannot drop without writing them out. On Windows it is the private working set
    /// (<c>PROCESS_MEMORY_COUNTERS_EX2.PrivateWorkingSetSize</c>), which counts every resident page of a private region, a
    /// graphics driver's write-combined host views included, and leaves out commit no page backs yet (a driver's
    /// device-memory mirror, a collector's or allocator's committed reserve) and mapped files and images, whose clean pages
    /// the system shares between processes and reclaims under pressure (NVIDIA's Direct3D 12 shader disk cache is about a
    /// gibibyte of a windowed World's working set). On Linux it is <c>/proc/&lt;pid&gt;/status</c>'s <c>RssAnon</c> plus
    /// <c>RssShmem</c>: shared memory is swap-backed, not a clean file page. What a process holds as its own
    /// (<see cref="HeldBytes"/>) adds the sections it maps on Windows.</summary>
    /// <param name="processId">The process to inspect.</param>
    /// <returns>The bytes, or <see langword="null"/> when they cannot be read (the process exited, belongs to another user,
    /// the system predates the counter, or the host is neither Windows nor Linux).</returns>
    public static long? PrivateResidentBytes(int processId) {
        if (OperatingSystem.IsLinux()) { return LinuxResidentBytes(processId: processId); }

        return ((Counters(processId: processId) is { } counters) ? long.CreateSaturating(value: counters.PrivateWorkingSetSize) : null);
    }
    /// <summary>Reads how much physical memory a process holds as its own: its private resident bytes
    /// (<see cref="PrivateResidentBytes"/>) and the resident pages of the sections the paging file backs that it maps,
    /// which the system cannot drop without writing them out either. A graphics driver's host views of a device's memory
    /// are such sections on some drivers, so a private working set alone leaves them out. On Windows the sections' part
    /// is at most both the commit of the sections the process maps
    /// (<c>PROCESS_MEMORY_COUNTERS_EX2.SharedCommitUsage</c>) and the part of its working set that is not private, which
    /// also holds its images and mapped files; on Linux <see cref="PrivateResidentBytes"/> already counts shared memory.
    /// The host memory account reads it for the bytes the process holds beyond its owners
    /// (<see cref="Jobs.MemoryAdmissionReading.PrivateBeyondHeld"/>), which its host bar
    /// (<see cref="Jobs.MemoryAccount.SetHostBar"/>) presses on.</summary>
    /// <param name="processId">The process to inspect.</param>
    /// <returns>The bytes, or <see langword="null"/> when they cannot be read (the process exited, belongs to another user,
    /// the system predates the counter, or the host is neither Windows nor Linux).</returns>
    public static long? HeldBytes(int processId) => ProcessUsage(processId)?.Held;

    // Keep resident holdings and private commit on the same counter sample. PrivateUsage
    // includes nonresident private pages, while Held also includes resident shared sections.
    internal static (long Held, long? PrivateCommit)? ProcessUsage(int processId) {
        if (OperatingSystem.IsLinux()) {
            return LinuxResidentBytes(processId) is { } held ? (held, null) : null;
        }
        if (Counters(processId: processId) is not { } counters) { return null; }

        var privateResident = long.CreateSaturating(value: counters.PrivateWorkingSetSize);
        var shareable = Math.Max(val1: 0L, val2: (long.CreateSaturating(value: counters.WorkingSetSize) - privateResident));

        return (privateResident + Math.Min(val1: shareable, val2: long.CreateSaturating(value: counters.SharedCommitUsage)),
            long.CreateSaturating(counters.PrivateUsage));
    }
    /// <summary>Reads the commit of the sections the paging file backs that a process maps
    /// (<c>PROCESS_MEMORY_COUNTERS_EX2.SharedCommitUsage</c>), resident or not.</summary>
    /// <param name="processId">The process to inspect.</param>
    /// <returns>The bytes, or <see langword="null"/> when they cannot be read or the host is not Windows.</returns>
    public static long? SharedCommitBytes(int processId) => ((Counters(processId: processId) is { } counters) ? long.CreateSaturating(value: counters.SharedCommitUsage) : null);

    // /proc/<pid>/status's RssAnon plus RssShmem, or null when it cannot be read.
    private static long? LinuxResidentBytes(int processId) {
        var status = ((processId == Environment.ProcessId)
            ? "/proc/self/status"
            : $"/proc/{processId.ToString(provider: CultureInfo.InvariantCulture)}/status");

        return ((MemInfoBytes(field: "RssAnon:"u8, path: status) is { } anonymous) ? (anonymous + (MemInfoBytes(field: "RssShmem:"u8, path: status) ?? 0L)) : null);
    }
    // A Windows process's memory counters, or null off Windows or when they cannot be read.
    private static ProcessMemoryCountersEx2? Counters(int processId) {
        if (!OperatingSystem.IsWindows()) {
            return null;
        }

        var process = OpenProcess(access: ProcessQueryLimitedInformation, inherit: false, processId: ((uint)processId));

        if (process == 0) {
            return null;
        }

        try {
            var counters = new ProcessMemoryCountersEx2 { Size = ((uint)Marshal.SizeOf<ProcessMemoryCountersEx2>()) };

            return (GetProcessMemoryInfo(counters: ref counters, process: process, size: counters.Size) ? counters : null);
        } finally {
            _ = CloseHandle(handle: process);
        }
    }
    /// <summary>Returns the physical memory free now, in bytes.</summary>
    /// <returns>The bytes, or <see langword="null"/> when this platform or this moment cannot say.</returns>
    public static long? AvailablePhysicalBytes() {
        if (OperatingSystem.IsWindows()) {
            return ((Status() is { } status) ? ((long)Math.Min(val1: status.AvailablePhysical, val2: long.MaxValue)) : null);
        }
        if (OperatingSystem.IsLinux()) {
            return MemInfoBytes(field: "MemAvailable:"u8);
        }

        return null;
    }
    /// <summary>Returns how much more memory the process could take now, in bytes: the free physical memory
    /// (<see cref="AvailablePhysicalBytes"/>), or what is left of the commit limit (<see cref="CommitBytes"/>) where the
    /// platform enforces one and that is smaller, since an allocation fails at the limit whatever physical memory is
    /// free.</summary>
    /// <returns>The bytes, or <see langword="null"/> when this platform or this moment cannot say how much is free.</returns>
    public static long? AdmissibleBytes() {
        if (AvailablePhysicalBytes() is not { } available) { return null; }

        return ((CommitBytes() is { } commit) ? Math.Min(val1: available, val2: Math.Max(val1: 0L, val2: (commit.Limit - commit.Charge))) : available);
    }
    [LibraryImport(libraryName: "kernel32.dll")]
    private static partial nint CreateMemoryResourceNotification(int notificationType);
    [LibraryImport(libraryName: "kernel32.dll")]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool QueryMemoryResourceNotification(nint handle, [MarshalAs(unmanagedType: UnmanagedType.Bool)] out bool state);

    // The system's low-memory notification (LowMemoryResourceNotification, 0), opened once and kept for the process's
    // life; zero off Windows or where the system refused it.
    private static readonly Lazy<nint> LowMemoryNotification = new(valueFactory: static () => (OperatingSystem.IsWindows() ? CreateMemoryResourceNotification(notificationType: 0) : 0));

    /// <summary>Returns whether the operating system says its available physical memory is running low: on Windows the
    /// system-wide low-memory resource notification, which every process sees at once; on Linux the kernel's pressure stall
    /// information (<c>/proc/pressure/memory</c>, the kernel's <c>psi</c> documentation): the <c>some</c> line's
    /// <c>avg10</c>, the share of the last ten seconds in which some task stalled for memory, at or over
    /// <see cref="PressureStallPercent"/>. Work that can wait gives its room back while it stands.</summary>
    /// <returns>Whether the signal is set; false where the system publishes none.</returns>
    public static bool LowMemorySignaled() {
        if (OperatingSystem.IsLinux()) { return (MemoryStallPercent() >= PressureStallPercent); }

        return ((LowMemoryNotification.Value != 0) && QueryMemoryResourceNotification(handle: LowMemoryNotification.Value, state: out var low) && low);
    }

    /// <summary>The share of the last ten seconds, in percent, in which some task stalled for memory that
    /// <see cref="LowMemorySignaled"/> reads as low on Linux.</summary>
    public const double PressureStallPercent = 10d;

    // The some line's avg10 of /proc/pressure/memory ("some avg10=0.00 avg60=0.00 avg300=0.00 total=0"), in percent; zero
    // when the file is absent (no PSI in the kernel) or unreadable.
    private static double MemoryStallPercent(string path = "/proc/pressure/memory") {
        try {
            using var file = new ProcFile(path: path, buffer: stackalloc byte[512]);

            while (file.Read(row: out var line)) {
                if (!ProcFile.Field(ref line).SequenceEqual("some"u8)) { continue; }
                while (!line.IsEmpty) {
                    var field = ProcFile.Field(ref line);

                    if (field.StartsWith("avg10="u8)) {
                        return (double.TryParse(utf8Text: field[6..], style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var percent) ? percent : 0d);
                    }
                }
            }
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return 0d;
        }

        return 0d;
    }
    /// <summary>Returns the physical memory the machine has installed and the operating system can use, in bytes: on
    /// Windows the memory status's total physical bytes, on Linux <c>/proc/meminfo</c>'s <c>MemTotal</c>. Firmware and
    /// device reservations make it slightly less than the nominal size.</summary>
    /// <returns>The bytes, or <see langword="null"/> when this platform cannot say.</returns>
    public static long? InstalledPhysicalBytes() {
        if (OperatingSystem.IsWindows()) {
            return ((Status() is { } status) ? ((long)Math.Min(val1: status.TotalPhysical, val2: long.MaxValue)) : null);
        }
        if (OperatingSystem.IsLinux()) {
            return MemInfoBytes(field: "MemTotal:"u8);
        }

        return null;
    }
    /// <summary>Returns the system's commit charge and commit limit, in bytes. Allocations fail at the limit whatever
    /// physical memory is free, so this is the reading that says whether another process can start. On Windows it is the
    /// memory status's page-file total (the commit limit) and what is left of it; on Linux <c>/proc/meminfo</c>'s
    /// <c>Committed_AS</c> and <c>CommitLimit</c>, and only under strict overcommit (<c>vm.overcommit_memory</c> 2),
    /// since the kernel enforces no limit otherwise and a charge over it is ordinary there.</summary>
    /// <returns>The charge and the limit, or <see langword="null"/> when this platform or this moment cannot say, or the
    /// platform enforces no commit limit.</returns>
    public static (long Charge, long Limit)? CommitBytes() {
        if (OperatingSystem.IsWindows()) {
            return (((Status() is { } status) && (status.TotalPageFile > 0) && (status.AvailablePageFile <= status.TotalPageFile))
                ? (((long)Math.Min(val1: (status.TotalPageFile - status.AvailablePageFile), val2: long.MaxValue)), ((long)Math.Min(val1: status.TotalPageFile, val2: long.MaxValue)))
                : null);
        }
        if (OperatingSystem.IsLinux()) {
            try {
                using var stream = new FileStream(path: "/proc/sys/vm/overcommit_memory", mode: FileMode.Open, access: FileAccess.Read, share: FileShare.ReadWrite, bufferSize: 1);
                Span<byte> overcommit = stackalloc byte[16];
                var read = stream.Read(buffer: overcommit);
                ReadOnlySpan<byte> trimmed = overcommit[..read];

                while (!trimmed.IsEmpty && ((trimmed[0] == ((byte)' ')) || (trimmed[0] == ((byte)'\t')) || (trimmed[0] == ((byte)'\r')) || (trimmed[0] == ((byte)'\n')))) { trimmed = trimmed[1..]; }
                while (!trimmed.IsEmpty && ((trimmed[^1] == ((byte)' ')) || (trimmed[^1] == ((byte)'\t')) || (trimmed[^1] == ((byte)'\r')) || (trimmed[^1] == ((byte)'\n')))) { trimmed = trimmed[..^1]; }
                if (!trimmed.SequenceEqual(other: "2"u8)) { return null; }
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                return null;
            }

            return (((MemInfoBytes(field: "Committed_AS:"u8) is { } charge) && (MemInfoBytes(field: "CommitLimit:"u8) is { } limit) && (limit > 0)) ? (charge, limit) : null);
        }

        return null;
    }

    [StructLayout(layoutKind: LayoutKind.Sequential)]
    private struct MemoryBasicInformation {
        public nint BaseAddress;
        public nint AllocationBase;
        public uint AllocationProtect;
        public ushort PartitionId;
        public nuint RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    private const uint MemCommit = 0x1000;
    private const uint MemFree = 0x10000;
    // The most private allocations a walk names, by resident bytes.
    private const int LargestPrivateCount = 8;

    [StructLayout(layoutKind: LayoutKind.Sequential)]
    private struct HeapSummaryInformation {
        public uint Size;
        public nuint Allocated;
        public nuint Committed;
        public nuint Reserved;
        public nuint MaximumReserve;
    }

    [LibraryImport(libraryName: "kernel32.dll")]
    private static unsafe partial uint GetProcessHeaps(uint count, nint* heaps);
    [LibraryImport(libraryName: "kernel32.dll")]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static partial bool HeapSummary(nint heap, uint flags, ref HeapSummaryInformation summary);

    // The process's NT heaps (the CRT's, the loader's, every native library's that allocates through HeapAlloc) summed:
    // how many, and the bytes they hold allocated and committed.
    private static unsafe NativeHeapReading ReadNativeHeaps() {
        var count = GetProcessHeaps(count: 0, heaps: null);
        var heaps = new nint[(count + 16)];
        long allocated = 0, committed = 0;

        fixed (nint* first = heaps) { count = Math.Min(val1: GetProcessHeaps(count: ((uint)heaps.Length), heaps: first), val2: ((uint)heaps.Length)); }
        for (var index = 0; (index < count); index++) {
            var summary = new HeapSummaryInformation { Size = ((uint)sizeof(HeapSummaryInformation)) };

            if (!HeapSummary(flags: 0, heap: heaps[index], summary: ref summary)) { continue; }
            allocated += ((long)summary.Allocated);
            committed += ((long)summary.Committed);
        }

        return new NativeHeapReading(Allocated: allocated, Committed: committed, Count: ((int)count));
    }
    private const uint MemImage = 0x1000000;
    private const uint MemMapped = 0x40000;
    private const uint MemPrivate = 0x20000;
    // The protection modifiers a graphics driver maps its allocations with for the host to write: uncached and
    // write-combined. Ordinary heaps, stacks and the collector's regions carry neither.
    private const uint PageNoCache = 0x200;
    private const uint PageWriteCombine = 0x400;
    // PAGE_EXECUTE, PAGE_EXECUTE_READ, PAGE_EXECUTE_READWRITE and PAGE_EXECUTE_WRITECOPY.
    private const uint PageExecuteAny = 0xF0;

    [StructLayout(layoutKind: LayoutKind.Sequential)]
    private struct WorkingSetExInformation {
        public nint VirtualAddress;
        public nuint VirtualAttributes;
    }

    [LibraryImport(libraryName: "kernel32.dll")]
    private static partial nuint VirtualQuery(nint address, out MemoryBasicInformation buffer, nuint length);
    [LibraryImport(libraryName: "kernel32.dll", EntryPoint = "K32QueryWorkingSetEx")]
    [return: MarshalAs(unmanagedType: UnmanagedType.Bool)]
    private static unsafe partial bool QueryWorkingSetEx(nint process, WorkingSetExInformation* buffer, uint length);
    [LibraryImport(libraryName: "kernel32.dll", EntryPoint = "K32GetMappedFileNameW")]
    private static unsafe partial uint GetMappedFileName(nint process, nint address, char* name, uint size);

    // The pages QueryWorkingSetEx answers in one call: a quarter of a gibibyte of address space, in a 1 MiB buffer.
    private const int ResidencyBatch = 65536;
    // PSAPI_WORKING_SET_EX_BLOCK: bit 0 Valid (the page is in the working set), bits 1 to 3 ShareCount (the processes
    // whose working sets hold it, at most seven) and bit 22 Locked (locked in memory, as a graphics driver locks the host
    // pages a device reads or writes).
    private const nuint PageValid = 1;
    private const int ShareCountShift = 1;
    private const nuint ShareCountMask = 7;
    private const nuint PageLocked = (((nuint)1) << 22);

    // A committed region's bytes in the process's working set, and of them the bytes locked there and the bytes another
    // process's working set holds too.
    private readonly record struct PageCounts(long Resident, long Locked, long Shared);

    // Reads a committed region's pages from QueryWorkingSetEx a batch at a time; null once the system refuses the query, so
    // a reading never passes a guess for a count.
    private static unsafe PageCounts? Pages(nint start, long length, WorkingSetExInformation* batch, long pageSize) {
        var pages = (length / pageSize);
        long resident = 0, locked = 0, shared = 0;

        for (var first = 0L; (first < pages); first += ResidencyBatch) {
            var count = ((int)Math.Min(val1: ResidencyBatch, val2: (pages - first)));

            for (var index = 0; (index < count); index++) {
                batch[index] = new WorkingSetExInformation { VirtualAddress = (start + ((nint)((first + index) * pageSize))) };
            }
            if (!QueryWorkingSetEx(buffer: batch, length: ((uint)(count * sizeof(WorkingSetExInformation))), process: -1)) { return null; }
            for (var index = 0; (index < count); index++) {
                var attributes = batch[index].VirtualAttributes;

                if ((attributes & PageValid) == 0) { continue; }
                resident += pageSize;
                if ((attributes & PageLocked) != 0) { locked += pageSize; }
                if (((attributes >> ShareCountShift) & ShareCountMask) > 1) { shared += pageSize; }
            }
        }

        return new PageCounts(Locked: locked, Resident: resident, Shared: shared);
    }

    private static bool DriverMapping(in MemoryBasicInformation region) =>
        region.Type == MemPrivate && (region.Protect & (PageNoCache | PageWriteCombine)) != 0;

    /// <summary>Reads nonresident private graphics commitment for a census without paging through unrelated
    /// mappings or collecting the full process walk. Run on the diagnostic worker.</summary>
    /// <returns>Bytes committed outside the working set, or null when the platform cannot report them.</returns>
    public static unsafe long? DriverNonresidentBytes() {
        if (!OperatingSystem.IsWindows()) { return null; }

        var address = (nint)0;
        var pageSize = (long)Environment.SystemPageSize;
        var batch = (WorkingSetExInformation*)NativeMemory.Alloc(byteCount: (nuint)(ResidencyBatch * sizeof(WorkingSetExInformation)));
        long total = 0;
        try {
            while (VirtualQuery(address: address, buffer: out var region, length: (nuint)sizeof(MemoryBasicInformation)) != 0) {
                if (region.State == MemCommit && DriverMapping(in region)) {
                    var bytes = (long)region.RegionSize;
                    if (Pages(batch: batch, length: bytes, pageSize: pageSize, start: region.BaseAddress) is not { } pages) { return null; }
                    total += bytes - pages.Resident;
                }
                var next = region.BaseAddress + (nint)region.RegionSize;
                if (next <= address) { break; }
                address = next;
            }
            return total;
        } finally {
            NativeMemory.Free(ptr: batch);
        }
    }
    // The file a view maps, as its last segments of the system's device path (a directory, a file), or null for a view of
    // a section the paging file backs.
    private static unsafe string? MappedFile(nint address) {
        const int Capacity = 1024;
        var name = stackalloc char[Capacity];
        var length = ((int)GetMappedFileName(address: address, name: name, process: -1, size: Capacity));

        return ((length == 0) ? null : TrailingSegments(path: new string(value: name, startIndex: 0, length: length), count: 3));
    }
    // A path's last segments, joined by slashes: enough to name the program or cache that owns a file without the user's
    // directories before it.
    private static string TrailingSegments(string path, int count) {
        var segments = path.Split(separator: '\\', options: StringSplitOptions.RemoveEmptyEntries);

        return string.Join(separator: '/', value: segments, startIndex: Math.Max(val1: 0, val2: (segments.Length - count)), count: Math.Min(val1: count, val2: segments.Length));
    }
    // The name of the engine's view (HostMappedViews) lying in an allocation's address range, or null where none does: the
    // view holding the most bytes, marked with a trailing plus where views of several names share the allocation.
    private static string? OwnerOf(HostMappedView[] views, nint start, long reserved) {
        var low = 0;
        var high = views.Length;

        while (low < high) {
            var middle = ((low + high) >>> 1);

            if (views[middle].Address < start) { low = (middle + 1); } else { high = middle; }
        }

        var end = (start + ((nint)reserved));
        string? owner = null;
        var largest = -1L;
        var several = false;

        for (var index = low; ((index < views.Length) && (views[index].Address < end)); index++) {
            var view = views[index];

            several |= ((owner is not null) && !string.Equals(a: owner, b: view.Name, comparisonType: StringComparison.Ordinal));
            if (view.Bytes > largest) { (owner, largest) = (view.Name, view.Bytes); }
        }

        return ((owner is null) ? null : (several ? (owner + "+") : owner));
    }

    /// <summary>Walks this process's address space and sums its memory by kind: on Windows every committed region's bytes
    /// by its type (private, a mapped section, an image), with the private regions a driver mapped write-combined or
    /// uncached apart, and how much of each kind is in the working set, read with <c>VirtualQuery</c> and
    /// <c>QueryWorkingSetEx</c> over the whole address space; each mapped view by what it holds (a file, named by
    /// <c>GetMappedFileNameW</c>, or a section the paging file backs, by its protection), with its pages locked in memory
    /// and those another process holds too; and each allocation or view holding a view the engine's backends mapped
    /// (<see cref="HostMappedViews"/>) by that view's name; on Linux <c>/proc/self/smaps_rollup</c>'s resident anonymous
    /// memory and swap as the private bytes and its other resident bytes as the mapped ones, since Linux commits anonymous
    /// memory as it is touched, and, given the allocator, <c>/proc/self/smaps</c> for the mappings its pages lie in. The
    /// walk reads the address space as each region is reached while the process runs on, so
    /// regions that change during it are read at different instants. It costs a system call per region (thousands) and one
    /// per quarter gibibyte committed, so it is taken on request, never per frame.</summary>
    /// <param name="allocatorOwns">Whether the engine's native allocator manages an address (its arenas), which names
    /// the private allocations it holds by their pages; <see langword="null"/> names none.</param>
    /// <returns>The walk, or <see langword="null"/> when this platform cannot be walked.</returns>
    public static unsafe ProcessMemoryWalk? WalkProcess(Func<nint, bool>? allocatorOwns = null) {
        if (OperatingSystem.IsWindows()) {
            long privateBytes = 0, driverBytes = 0, mappedBytes = 0, imageBytes = 0;
            long? privateResident = 0, driverResident = 0, mappedResident = 0, imageResident = 0;
            var regions = 0;
            var address = ((nint)0);
            var size = ((nuint)Marshal.SizeOf<MemoryBasicInformation>());
            var pageSize = ((long)Environment.SystemPageSize);
            var batch = ((WorkingSetExInformation*)NativeMemory.Alloc(byteCount: ((nuint)(ResidencyBatch * sizeof(WorkingSetExInformation)))));
            // The private memory of each allocation, which VirtualQuery reads as consecutive regions sharing an allocation
            // base, and the address range each reserves; and each mapped view alike.
            var allocations = new List<PrivateAllocation>();
            var current = default(PrivateAllocation);
            var views = new List<MappedView>();
            var view = default(MappedView);

            try {
                while (VirtualQuery(address: address, buffer: out var region, length: size) != 0) {
                    regions++;
                    if ((region.Type == MemPrivate) && (region.State != MemFree)) {
                        if (current.Base != region.AllocationBase) {
                            if ((current.Committed + current.DriverCommitted) > 0) { allocations.Add(item: current); }
                            current = new PrivateAllocation(Base: region.AllocationBase, Committed: 0, Reserved: 0, Resident: 0);
                        }
                        current = (current with { Reserved = (current.Reserved + ((long)region.RegionSize)) });
                    }
                    if ((region.Type == MemMapped) && (region.State != MemFree)) {
                        if (view.Base != region.AllocationBase) {
                            if (view.Committed > 0) { views.Add(item: view); }
                            view = new MappedView(Base: region.AllocationBase);
                        }
                        view = (view with { Reserved = (view.Reserved + ((long)region.RegionSize)) });
                    }
                    if (region.State == MemCommit) {
                        var bytes = ((long)region.RegionSize);
                        var pages = Pages(batch: batch, length: bytes, pageSize: pageSize, start: region.BaseAddress);
                        var resident = pages?.Resident;

                        switch (region.Type) {
                            case MemPrivate when DriverMapping(in region):
                                driverBytes += bytes;
                                driverResident += resident;
                                current = (current with { DriverCommitted = (current.DriverCommitted + bytes), DriverResident = (current.DriverResident + (resident ?? 0L)) });
                                break;
                            case MemPrivate:
                                privateBytes += bytes;
                                privateResident += resident;
                                // mimalloc answers for addresses inside its pages, not for an arena's own header at its
                                // base, so any committed region of the allocation names it.
                                current = (current with {
                                    Allocator = (current.Allocator || (allocatorOwns?.Invoke(arg: region.BaseAddress) ?? false)),
                                    Committed = (current.Committed + bytes),
                                    Resident = (current.Resident + (resident ?? 0L)),
                                });
                                break;
                            case MemMapped:
                                mappedBytes += bytes;
                                mappedResident += resident;
                                view = (view with {
                                    Committed = (view.Committed + bytes),
                                    Executable = (view.Executable || ((region.Protect & PageExecuteAny) != 0)),
                                    Graphics = (view.Graphics || ((region.Protect & (PageNoCache | PageWriteCombine)) != 0)),
                                    Locked = (view.Locked + (pages?.Locked ?? 0L)),
                                    Resident = (view.Resident + (resident ?? 0L)),
                                    Shared = (view.Shared + (pages?.Shared ?? 0L)),
                                });
                                break;
                            case MemImage: imageBytes += bytes; imageResident += resident; break;
                        }
                    }

                    var next = (region.BaseAddress + ((nint)region.RegionSize));

                    if (next <= address) { break; }
                    address = next;
                }
                if ((current.Committed + current.DriverCommitted) > 0) { allocations.Add(item: current); }
                if (view.Committed > 0) { views.Add(item: view); }
            } finally {
                NativeMemory.Free(ptr: batch);
            }

            // Each allocation and view is named by the engine's view in it, and each view by the file it maps.
            var listed = HostMappedViews.Read();

            for (var index = 0; (index < allocations.Count); index++) {
                allocations[index] = (allocations[index] with { Owner = OwnerOf(reserved: allocations[index].Reserved, start: allocations[index].Base, views: listed) });
            }
            for (var index = 0; (index < views.Count); index++) {
                views[index] = (views[index] with { File = MappedFile(address: views[index].Base), Owner = OwnerOf(reserved: views[index].Reserved, start: views[index].Base, views: listed) });
            }

            var ordinary = allocations.Where(predicate: static allocation => (allocation.Committed > 0)).ToArray();

            return new(ImageBytes: imageBytes, MappedBytes: mappedBytes, PrivateBytes: (privateBytes + driverBytes), PrivateCommitted: true, Regions: regions) {
                DriverMappedBytes = driverBytes,
                DriverMappedResident = driverResident,
                ImageResident = imageResident,
                MappedResident = mappedResident,
                PrivateResident = (privateResident + driverResident),
                PrivateBySize = PrivateSizeClass.Of(allocations: ordinary),
                LargestPrivate = [.. ordinary.OrderByDescending(keySelector: static allocation => allocation.Resident).Take(count: LargestPrivateCount)],
                NativeHeaps = ReadNativeHeaps(),
                AllocatorCommitted = ((allocatorOwns is null) ? null : ordinary.Where(predicate: static allocation => allocation.Allocator).Sum(selector: static allocation => allocation.Committed)),
                AllocatorResident = ((allocatorOwns is null) ? null : ordinary.Where(predicate: static allocation => allocation.Allocator).Sum(selector: static allocation => allocation.Resident)),
                MappedByKind = MappedKindReading.Of(views: views),
                LargestMapped = [.. views.OrderByDescending(keySelector: static each => each.Resident).Take(count: LargestPrivateCount)],
                MappedDirectories = MappedDirectoryReading.Of(count: LargestPrivateCount, views: views),
                Owned = OwnedViewReading.Of(allocations: allocations, views: views),
            };
        }
        if (OperatingSystem.IsLinux()) {
            try {
                long rss = 0, anonymous = 0, swap = 0;

                using var rollup = new ProcFile(path: "/proc/self/smaps_rollup", buffer: stackalloc byte[4096]);

                while (rollup.Read(row: out var line)) {
                    var field = ProcFile.Field(ref line);

                    if (!ProcFile.TryBytes(row: line, bytes: out var bytes)) { continue; }
                    if (field.SequenceEqual("Rss:"u8)) { rss = bytes; }
                    else if (field.SequenceEqual("Anonymous:"u8)) { anonymous = bytes; }
                    else if (field.SequenceEqual("Swap:"u8)) { swap = bytes; }
                }

                return new(ImageBytes: 0, MappedBytes: Math.Max(val1: 0, val2: (rss - anonymous)), PrivateBytes: (anonymous + swap), PrivateCommitted: false, Regions: 0) {
                    MappedResident = Math.Max(val1: 0, val2: (rss - anonymous)),
                    PrivateResident = anonymous,
                    AllocatorResident = ((allocatorOwns is null) ? null : AllocatorResidentOnLinux(allocatorOwns: allocatorOwns)),
                };
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                return null;
            }
        }

        return null;
    }

    // The span between the addresses a walk asks the allocator about inside a mapping: mimalloc's arena slice
    // (MI_ARENA_SLICE_SIZE, 64 KiB on a 64-bit build), the finest unit it hands pages out in, so a mapping holding any of
    // its pages answers at one of them.
    private const long AllocatorProbeStride = (64L << 10);

    // The resident bytes of the private anonymous mappings the allocator's pages lie in, from /proc/self/smaps: each
    // writable private anonymous mapping with resident pages is asked about at every AllocatorProbeStride until one
    // address answers, and counted whole if one does. The kernel merges adjacent anonymous mappings of one protection,
    // so an arena merged with a neighbour counts the neighbour's resident pages too.
    private static long AllocatorResidentOnLinux(Func<nint, bool> allocatorOwns) {
        var resident = 0L;
        var (start, end, anonymous) = (0L, 0L, false);

        using var mappings = new ProcFile(path: "/proc/self/smaps");

        while (mappings.Read(row: out var line)) {
            if (line.IsEmpty) { continue; }
            if (line[0] is (>= (byte)'0' and <= (byte)'9') or (>= (byte)'a' and <= (byte)'f')) {
                // A mapping's header starts with a lowercase hexadecimal range. A property such as "AnonHugePages:"
                // or "VmFlags:" starts with a capital letter. Only a header can change the current mapping.
                var range = ProcFile.Field(ref line);
                var dash = range.IndexOf((byte)'-');

                if (dash < 0) { continue; }
                var perms = ProcFile.Field(ref line);
                _ = ProcFile.Field(ref line); // offset
                _ = ProcFile.Field(ref line); // device
                anonymous = ((perms.Length == 4) && perms.StartsWith("rw"u8) && (perms[3] == (byte)'p') && ProcFile.Field(ref line).SequenceEqual("0"u8)
                    && long.TryParse(utf8Text: range[..dash], provider: CultureInfo.InvariantCulture, result: out start, style: NumberStyles.AllowHexSpecifier)
                    && long.TryParse(utf8Text: range[(dash + 1)..], provider: CultureInfo.InvariantCulture, result: out end, style: NumberStyles.AllowHexSpecifier));
                continue;
            }
            if (!anonymous || !line.StartsWith("Rss:"u8) || !ProcFile.TryBytes(row: line[4..], bytes: out var bytes) || (bytes == 0L)) { continue; }
            for (var address = ((start + (AllocatorProbeStride - 1L)) & ~(AllocatorProbeStride - 1L)); (address < end); address += AllocatorProbeStride) {
                if (allocatorOwns(arg: ((nint)address))) {
                    resident += bytes;
                    break;
                }
            }
        }

        return resident;
    }
}
/// <summary>One walk of a process's address space (<see cref="HostMemory.WalkProcess"/>), in bytes.</summary>
/// <param name="PrivateBytes">The process's private memory: on Windows its committed private regions (the managed heap,
/// every native heap, stacks, the runtime's code and loader heaps, and the driver's private allocations); on Linux its
/// resident anonymous memory and swap.</param>
/// <param name="MappedBytes">Committed mapped sections on Windows; resident file-backed and shared memory on
/// Linux.</param>
/// <param name="ImageBytes">Committed image regions (loaded modules) on Windows; zero on Linux, whose images are part of
/// <paramref name="MappedBytes"/>.</param>
/// <param name="PrivateCommitted">Whether <paramref name="PrivateBytes"/> is committed memory (Windows) rather than
/// resident memory (Linux).</param>
/// <param name="Regions">The regions the walk read; zero on Linux, whose kernel sums them.</param>
public sealed record ProcessMemoryWalk(long PrivateBytes, long MappedBytes, long ImageBytes, bool PrivateCommitted, int Regions) {
    /// <summary>Gets the part of <see cref="PrivateBytes"/> mapped write-combined or uncached: the host's views of
    /// graphics allocations (upload and readback heaps, and on a driver that maps device memory into the process, its
    /// device-local blocks), which the backend's ledgers already count as device blocks. Zero where the platform cannot
    /// tell (Linux).</summary>
    public long DriverMappedBytes { get; init; }
    /// <summary>Gets how much of <see cref="PrivateBytes"/> is in the working set, or <see langword="null"/> when the
    /// system refused the query.</summary>
    public long? PrivateResident { get; init; }
    /// <summary>Gets how much of <see cref="DriverMappedBytes"/> is in the working set, or <see langword="null"/> when
    /// the system refused the query. Device memory a driver maps is never in it.</summary>
    public long? DriverMappedResident { get; init; }
    /// <summary>Gets how much of <see cref="MappedBytes"/> is in the working set, or <see langword="null"/> when the
    /// system refused the query.</summary>
    public long? MappedResident { get; init; }
    /// <summary>Gets how much of <see cref="ImageBytes"/> is in the working set, or <see langword="null"/> when the
    /// system refused the query.</summary>
    public long? ImageResident { get; init; }
    /// <summary>Gets the ordinary private memory (not a driver's view) summed by the size of the address range each
    /// allocation reserves, smallest class first: the shape of what holds it (the collector's and the allocator's arenas
    /// reserve gibibytes, heap segments and thread stacks a few mebibytes, a driver's own blocks their own sizes). Empty
    /// where the platform cannot tell (Linux).</summary>
    public IReadOnlyList<PrivateSizeClass> PrivateBySize { get; init; } = [];
    /// <summary>Gets the private allocations (not a driver's view) holding the most resident bytes, most first. Empty
    /// where the platform cannot tell (Linux).</summary>
    public IReadOnlyList<PrivateAllocation> LargestPrivate { get; init; } = [];
    /// <summary>Gets the process's NT heaps summed, or <see langword="null"/> where the platform has none.</summary>
    public NativeHeapReading? NativeHeaps { get; init; }
    /// <summary>Gets the committed private bytes of the allocations the engine's native allocator manages, read from its
    /// arenas' pages, or <see langword="null"/> when the walk was given no allocator or the platform cannot tell (Linux,
    /// which commits anonymous memory as it is touched).</summary>
    public long? AllocatorCommitted { get; init; }
    /// <summary>Gets the resident bytes of the allocations the engine's native allocator manages: on Windows the working-set
    /// pages of its arenas' committed regions; on Linux the resident pages of the private anonymous mappings its pages lie
    /// in, from <c>/proc/self/smaps</c>. <see langword="null"/> when the walk was given no allocator.</summary>
    public long? AllocatorResident { get; init; }
    /// <summary>Gets the mapped views summed by what they hold (<see cref="MappedViewKind"/>), the kinds holding any.
    /// Empty where the platform cannot tell (Linux).</summary>
    public IReadOnlyList<MappedKindReading> MappedByKind { get; init; } = [];
    /// <summary>Gets the mapped views holding the most resident bytes, most first. Empty where the platform cannot tell
    /// (Linux).</summary>
    public IReadOnlyList<MappedView> LargestMapped { get; init; } = [];
    /// <summary>Gets the mapped files summed by the directory each lies in, most resident first. Empty where the platform
    /// cannot tell (Linux).</summary>
    public IReadOnlyList<MappedDirectoryReading> MappedDirectories { get; init; } = [];
    /// <summary>Gets the allocations and views holding a view the engine's backends mapped
    /// (<see cref="HostMappedViews"/>), summed by the view's name and the kind of memory they lie in, most resident first:
    /// the part of the walk a device ledger already charges. Empty where the platform cannot tell (Linux).</summary>
    public IReadOnlyList<OwnedViewReading> Owned { get; init; } = [];

    /// <summary>Gets the resident bytes of the walk's mapped views no engine backend mapped: sections and files the
    /// runtime, the drivers and other libraries map, which no owner charges; <see langword="null"/> when the system refused
    /// the query.</summary>
    public long? MappedUnownedResident => (MappedResident - OwnedResidentIn(memory: HostViewMemory.Mapped));
    /// <summary>Gets the resident bytes of the walk's ordinary private allocations (not a driver's write-combined or
    /// uncached view) holding a view an engine backend mapped, such as a cached readback heap: device blocks a ledger
    /// already charges.</summary>
    public long OwnedPrivateResident => OwnedResidentIn(memory: HostViewMemory.Private);

    private long OwnedResidentIn(HostViewMemory memory) {
        var resident = 0L;

        foreach (var each in Owned) {
            if (each.Memory == memory) { resident += each.Resident; }
        }
        return resident;
    }
}
/// <summary>One private allocation of a process walk, in bytes: the regions sharing one allocation base.</summary>
/// <param name="Base">The allocation's base address.</param>
/// <param name="Reserved">The address range it reserves, committed or not.</param>
/// <param name="Committed">Its committed ordinary private bytes.</param>
/// <param name="Resident">How much of <paramref name="Committed"/> is in the working set.</param>
public readonly record struct PrivateAllocation(nint Base, long Reserved, long Committed, long Resident) {
    /// <summary>Gets whether the engine's native allocator manages the allocation (one of its arenas).</summary>
    public bool Allocator { get; init; }
    /// <summary>Gets its committed bytes a driver mapped write-combined or uncached.</summary>
    public long DriverCommitted { get; init; }
    /// <summary>Gets how much of <see cref="DriverCommitted"/> is in the working set.</summary>
    public long DriverResident { get; init; }
    /// <summary>Gets the name of the engine's mapped view lying in it (<see cref="HostMappedViews"/>), with a trailing
    /// plus where views of several names do; <see langword="null"/> where none does.</summary>
    public string? Owner { get; init; }
}
/// <summary>What a mapped view of a process walk holds.</summary>
public enum MappedViewKind {
    /// <summary>A file's contents: a cache, a database or a library's data the system can drop and read again.</summary>
    File,
    /// <summary>A section the paging file backs, mapped write-combined or uncached: a graphics driver's host view of
    /// memory a device reads or writes.</summary>
    Graphics,
    /// <summary>A section the paging file backs, mapped executable: code a runtime writes through a second view and runs
    /// through this one.</summary>
    Executable,
    /// <summary>Any other section the paging file backs: shared memory, which the system writes out before it reuses a
    /// page.</summary>
    Section,
}
/// <summary>Which kind of a walk's memory an engine view lies in.</summary>
public enum HostViewMemory {
    /// <summary>Ordinary private memory, cached as the heaps are.</summary>
    Private,
    /// <summary>Private memory a driver mapped write-combined or uncached.</summary>
    DriverMapped,
    /// <summary>A mapped view of a section.</summary>
    Mapped,
}
/// <summary>One mapped view of a process walk, in bytes: the regions sharing one allocation base.</summary>
/// <param name="Base">The view's base address.</param>
public readonly record struct MappedView(nint Base) {
    /// <summary>Gets the address range it reserves, committed or not.</summary>
    public long Reserved { get; init; }
    /// <summary>Gets its committed bytes.</summary>
    public long Committed { get; init; }
    /// <summary>Gets how much of <see cref="Committed"/> is in the working set.</summary>
    public long Resident { get; init; }
    /// <summary>Gets how much of <see cref="Resident"/> is locked in memory, as a graphics driver locks the pages a device
    /// reads or writes.</summary>
    public long Locked { get; init; }
    /// <summary>Gets how much of <see cref="Resident"/> another process's working set holds too.</summary>
    public long Shared { get; init; }
    /// <summary>Gets whether a committed region of it is mapped write-combined or uncached.</summary>
    public bool Graphics { get; init; }
    /// <summary>Gets whether a committed region of it is mapped executable.</summary>
    public bool Executable { get; init; }
    /// <summary>Gets the file it maps, as the last segments of its path, or <see langword="null"/> for a section the paging
    /// file backs.</summary>
    public string? File { get; init; }
    /// <summary>Gets the name of the engine's mapped view lying in it (<see cref="HostMappedViews"/>), with a trailing plus
    /// where views of several names do; <see langword="null"/> where none does.</summary>
    public string? Owner { get; init; }
    /// <summary>Gets what it holds: a file, else a graphics view, else executable code, else a section.</summary>
    public MappedViewKind Kind => ((File is not null)
        ? MappedViewKind.File
        : (Graphics ? MappedViewKind.Graphics : (Executable ? MappedViewKind.Executable : MappedViewKind.Section)));
}
/// <summary>A walk's mapped views of one kind summed, in bytes.</summary>
/// <param name="Kind">What they hold.</param>
/// <param name="Views">The views.</param>
/// <param name="Committed">Their committed bytes.</param>
/// <param name="Resident">How much of <paramref name="Committed"/> is in the working set.</param>
/// <param name="Locked">How much of <paramref name="Resident"/> is locked in memory.</param>
/// <param name="Shared">How much of <paramref name="Resident"/> another process's working set holds too.</param>
/// <param name="Owned">How much of <paramref name="Resident"/> lies in views holding one the engine's backends
/// mapped.</param>
public readonly record struct MappedKindReading(MappedViewKind Kind, int Views, long Committed, long Resident, long Locked, long Shared, long Owned) {
    /// <summary>Sums views by kind.</summary>
    /// <param name="views">The views.</param>
    /// <returns>The kinds holding any view, in the order <see cref="MappedViewKind"/> declares them.</returns>
    public static IReadOnlyList<MappedKindReading> Of(IReadOnlyList<MappedView> views) {
        var kinds = new MappedKindReading[(((int)MappedViewKind.Section) + 1)];

        for (var index = 0; (index < kinds.Length); index++) { kinds[index] = new MappedKindReading(Committed: 0, Kind: ((MappedViewKind)index), Locked: 0, Owned: 0, Resident: 0, Shared: 0, Views: 0); }
        foreach (var view in views) {
            var held = kinds[((int)view.Kind)];

            kinds[((int)view.Kind)] = (held with {
                Committed = (held.Committed + view.Committed),
                Locked = (held.Locked + view.Locked),
                Owned = (held.Owned + ((view.Owner is null) ? 0L : view.Resident)),
                Resident = (held.Resident + view.Resident),
                Shared = (held.Shared + view.Shared),
                Views = (held.Views + 1),
            });
        }

        return [.. kinds.Where(predicate: static each => (each.Views > 0))];
    }
}
/// <summary>A walk's views of the files in one directory summed, in bytes.</summary>
/// <param name="Directory">The directory, as the last segments of its path.</param>
/// <param name="Views">The views.</param>
/// <param name="Committed">Their committed bytes.</param>
/// <param name="Resident">How much of <paramref name="Committed"/> is in the working set.</param>
public readonly record struct MappedDirectoryReading(string Directory, int Views, long Committed, long Resident) {
    /// <summary>Sums the views of files by the directory each file lies in.</summary>
    /// <param name="views">The views; those of no file are passed over.</param>
    /// <param name="count">The most directories to return.</param>
    /// <returns>The directories holding the most resident bytes, most first.</returns>
    public static IReadOnlyList<MappedDirectoryReading> Of(IReadOnlyList<MappedView> views, int count) {
        var directories = new Dictionary<string, MappedDirectoryReading>(comparer: StringComparer.OrdinalIgnoreCase);

        foreach (var view in views) {
            if (view.File is not { } file) { continue; }

            var slash = file.LastIndexOf(value: '/');
            var directory = ((slash < 0) ? "." : file[..slash]);
            var held = directories.GetValueOrDefault(key: directory, defaultValue: new MappedDirectoryReading(Committed: 0, Directory: directory, Resident: 0, Views: 0));

            directories[directory] = (held with { Committed = (held.Committed + view.Committed), Resident = (held.Resident + view.Resident), Views = (held.Views + 1) });
        }

        return [.. directories.Values.OrderByDescending(keySelector: static each => each.Resident).Take(count: count)];
    }
}
/// <summary>A walk's allocations or views holding the engine's views of one name, in one kind of memory, summed, in
/// bytes.</summary>
/// <param name="Name">The views' name (<see cref="HostMappedViews"/>): a memory family, with a trailing plus where
/// views of several names share an allocation.</param>
/// <param name="Memory">The kind of memory they lie in.</param>
/// <param name="Allocations">The allocations or views.</param>
/// <param name="Committed">Their committed bytes of that kind.</param>
/// <param name="Resident">How much of <paramref name="Committed"/> is in the working set.</param>
public readonly record struct OwnedViewReading(string Name, HostViewMemory Memory, int Allocations, long Committed, long Resident) {
    /// <summary>Sums the allocations and views a walk named by the engine's views in them.</summary>
    /// <param name="allocations">The private allocations; their ordinary and driver-mapped parts are summed apart.</param>
    /// <param name="views">The mapped views.</param>
    /// <returns>The sums, most resident first.</returns>
    public static IReadOnlyList<OwnedViewReading> Of(IReadOnlyList<PrivateAllocation> allocations, IReadOnlyList<MappedView> views) {
        var owned = new Dictionary<(string, HostViewMemory), OwnedViewReading>();

        void Add(string? name, HostViewMemory memory, long committed, long resident) {
            if ((name is null) || (committed == 0L)) { return; }

            var held = owned.GetValueOrDefault(key: (name, memory), defaultValue: new OwnedViewReading(Allocations: 0, Committed: 0, Memory: memory, Name: name, Resident: 0));

            owned[(name, memory)] = (held with { Allocations = (held.Allocations + 1), Committed = (held.Committed + committed), Resident = (held.Resident + resident) });
        }

        foreach (var allocation in allocations) {
            Add(committed: allocation.Committed, memory: HostViewMemory.Private, name: allocation.Owner, resident: allocation.Resident);
            Add(committed: allocation.DriverCommitted, memory: HostViewMemory.DriverMapped, name: allocation.Owner, resident: allocation.DriverResident);
        }
        foreach (var view in views) { Add(committed: view.Committed, memory: HostViewMemory.Mapped, name: view.Owner, resident: view.Resident); }

        return [.. owned.Values.OrderByDescending(keySelector: static each => each.Resident)];
    }
}
/// <summary>The private allocations of one reservation-size class, in bytes.</summary>
/// <param name="ReservedAtMost">The largest reservation the class holds: a power of four, or <see cref="long.MaxValue"/>
/// for the last.</param>
/// <param name="Allocations">The allocations in the class.</param>
/// <param name="Committed">Their committed bytes.</param>
/// <param name="Resident">How much of <paramref name="Committed"/> is in the working set.</param>
public readonly record struct PrivateSizeClass(long ReservedAtMost, int Allocations, long Committed, long Resident) {
    // The classes' upper bounds: 64 KiB to 1 GiB by fours, then everything larger.
    private static readonly long[] Bounds = [(64L << 10), (256L << 10), (1L << 20), (4L << 20), (16L << 20), (64L << 20), (256L << 20), (1L << 30), long.MaxValue];

    /// <summary>Sums allocations into the classes, dropping the empty ones.</summary>
    /// <param name="allocations">The allocations.</param>
    /// <returns>The classes holding any allocation, smallest first.</returns>
    public static IReadOnlyList<PrivateSizeClass> Of(IReadOnlyList<PrivateAllocation> allocations) {
        var classes = new PrivateSizeClass[Bounds.Length];

        for (var index = 0; (index < Bounds.Length); index++) { classes[index] = new PrivateSizeClass(Allocations: 0, Committed: 0, ReservedAtMost: Bounds[index], Resident: 0); }
        foreach (var allocation in allocations) {
            var index = Array.FindIndex(array: Bounds, match: bound => (allocation.Reserved <= bound));
            var held = classes[index];

            classes[index] = (held with { Allocations = (held.Allocations + 1), Committed = (held.Committed + allocation.Committed), Resident = (held.Resident + allocation.Resident) });
        }

        return [.. classes.Where(predicate: static each => (each.Allocations > 0))];
    }
}
/// <summary>A process's NT heaps summed, in bytes.</summary>
/// <param name="Count">The heaps.</param>
/// <param name="Allocated">The bytes their live blocks hold.</param>
/// <param name="Committed">The bytes they hold committed.</param>
public readonly record struct NativeHeapReading(int Count, long Allocated, long Committed);
