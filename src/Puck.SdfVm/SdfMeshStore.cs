using System.Buffers.Binary;
using System.IO.Hashing;
using Puck.Abstractions;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Hosting;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

/// <summary>
/// The baked meshes a machine keeps between runs, one file an entry under <see cref="Directory"/>, so a World that boots
/// a program it baked before takes each group's mesh from disk instead of baking it again
/// (<see cref="SdfMeshLibrary.TryLoad"/>), and a changed creation bakes only its own groups. Presentation alone reads it:
/// a mesh is drawn, never simulated, so nothing a run computes depends on what the store holds.
/// <para>An entry is keyed by the bake's identity (<see cref="IdentityOf"/>: the bake kernels' bytecode and the code that
/// samples, contours and meshes them, <see cref="SdfMeshBakeClosure"/>) and the group's geometry
/// (<see cref="SdfMeshGeometryBuilder"/>), so a change to either reads no entry the other made. An entry names its key and
/// ends with a checksum of its bytes; one that is truncated, damaged, another key's or not a mesh
/// (<see cref="SdfMesh"/> refuses it) is refused by name and deleted, and its group bakes. Writes replace an entry
/// atomically, so concurrent Worlds may share a directory, and without a flush to stable storage, since the checksum
/// refuses whatever a power loss leaves behind a name. The writes no bake waits for (a stage's checkpoint, a lattice's
/// samples, a bound's enforcement) run on the store's writer, beside the bake rather than ahead of it, holding at most
/// <see cref="MostPendingWriteBytes"/>.</para>
/// <para>Each identity's entries are one set, kept in a directory named for the identity, and the store holds its sets
/// under Puck's one cache retention (<see cref="Puck.Abstractions.CacheRetention.EnforceSetsOnWrite"/>): a read stamps
/// an entry, a set's last use is its most recently used entry's, and a write that passes the bound removes whole sets,
/// least recently used first, down to an eighth below it (<see cref="Puck.Abstractions.CacheBound.LowWater"/>).
/// Invariant: no enforcement, in any process, removes the writer's own set, a set a running process pins
/// (<see cref="Hold"/>), or one of the <see cref="RetainedSets"/> most recently used sets, whatever their bytes; the
/// byte bound (<see cref="CapacityBytes"/>) decides only among the sets older than those. So the build a machine
/// booted last finds its set at its next boot however large another build's bake has since grown, and what bounds the
/// store is what it serves, a count of builds, with its bytes a share of the volume it lies on
/// (<see cref="CapacityOf"/>) rather than a figure a larger world outgrows. The one place that enforces it is the bound
/// <c>Enforce</c> hands the retention. Where it stops: a set older than the retained ones goes when the bytes ask, and
/// a store on a volume that runs short of free space (<see cref="ReserveOf"/>) writes nothing new and gives back its
/// older sets, never the retained ones. One process's
/// writes leave the store over its bound only until its writer enforces it after each, which a process that ends waits
/// for; Worlds writing it at once count one another's writes only at their next
/// listing, at least once a minute while they write. A file directly in the directory, which no identity's set holds,
/// is a set of its own and ages out first once nothing reads it. A bake's intermediates (its stage checkpoints and
/// sample sets, which let a later bake resume past a stage whose code did not change) are kept apart, in
/// <see cref="IntermediateDirectory"/> under their own bound (<see cref="IntermediateCapacityBytes"/>), so a bake that
/// writes gibibytes of samples never evicts another identity's finished meshes, and a store shipped to a consumer holds
/// meshes alone. An installed player reads finished entries from its own store first, then the immutable
/// <see cref="PackageDirectory"/>. Retention, leases, stamps and repairs touch only the writable directory.
/// The identity records beside the sets
/// (<see cref="IdentityExtension"/>) are bounded apart, by count (<see cref="RecordedIdentities"/>), and are not counted
/// in <see cref="CapacityBytes"/>. Its members are thread-safe.</para>
/// </summary>
public sealed class SdfMeshStore {
    /// <summary>The least byte bound a store derives (<see cref="CapacityOf"/>), on a volume too small for its share to
    /// reach it or one that cannot be read: eight gibibytes.</summary>
    public const long LeastCapacityBytes = (8L << 30);
    /// <summary>The share of its volume a store's finished meshes may hold, as a divisor: an eighth. One per-user store
    /// serves every World and worktree of a machine, each build and backend a set of its own, so its room follows the
    /// disk it was given as the host budget follows the installed memory.</summary>
    public const int VolumeShare = 8;
    /// <summary>The sets a store keeps whole whatever their bytes unless its owner names another count: the four most
    /// recently used, which is the build a machine runs and the build it ran before, each on two backends.</summary>
    public const int DefaultRetainedSets = 4;
    /// <summary>The bytes a store's intermediates hold at most unless its owner names another bound: eight gibibytes,
    /// counted apart from the finished meshes (<see cref="CapacityBytes"/>).</summary>
    public const long DefaultIntermediateCapacityBytes = (8L << 30);

    /// <summary>Returns the byte bound a store derives from the volume it lies on: the volume's
    /// <see cref="VolumeShare"/>, and at least <see cref="LeastCapacityBytes"/>.</summary>
    /// <param name="volume">The volume's reading, or <see langword="null"/> when it cannot be read.</param>
    /// <returns>The bound, in bytes.</returns>
    public static long CapacityOf(HostVolumeReading? volume) => Math.Max(val1: LeastCapacityBytes, val2: ((volume?.TotalBytes ?? 0L) / VolumeShare));
    /// <summary>Returns the free space a store leaves its volume: a sixteenth of the volume and at most sixteen
    /// gibibytes. A store whose volume has less free writes nothing new, since a cache is the one tenant of a disk that
    /// can always do without, and gives back its sets past the retained ones.</summary>
    /// <param name="volume">The volume's reading.</param>
    /// <returns>The reserve, in bytes.</returns>
    public static long ReserveOf(HostVolumeReading volume) => Math.Min(val1: (16L << 30), val2: (volume.TotalBytes / 16));
    /// <summary>The suffix that names the intermediates' directory beside <see cref="Directory"/>.</summary>
    public const string IntermediateSuffix = "-intermediates";
    /// <summary>The extension of an entry's file.</summary>
    public const string Extension = ".mesh";
    private const string CheckpointExtension = ".bake";
    private const string SampleExtension = ".samples";
    // The trace judge's verdicts on a floor and a finer mesh (SdfMeshTraceJudge), one one-byte entry a pair beside the
    // meshes in their bake identity's set, its kind the verdict, so a listing of the set answers every pair with no
    // file read and a verdict leaves the store with the meshes it is about.
    private const string AdmittedExtension = ".admitted";
    private const string DeclinedExtension = ".declined";

    private const int ChecksumBytes = 16;
    private const int HeaderBytes = SdfMeshStoreCodec.HeaderBytes;
    private const ulong Magic = SdfMeshStoreCodec.Magic;
    // The most sets a store keeps, past any machine's builds many times over: its bytes bound it first.
    private const int MaxSets = 4_096;

    private readonly IAllocator? m_allocator;

    /// <summary>Initializes a new instance of the <see cref="SdfMeshStore"/> class. Nothing is created until an entry is
    /// written.</summary>
    /// <param name="directory">The directory the entries are kept in, made absolute here.</param>
    /// <param name="capacityBytes">The bytes the entries past the retained sets hold at most, or
    /// <see langword="null"/> for the bound the directory's volume gives (<see cref="CapacityOf"/>), under which the
    /// store also leaves the volume its reserve (<see cref="ReserveOf"/>).</param>
    /// <param name="allocator">The host allocator for decode scratch, or null for managed offline decoding.</param>
    /// <param name="intermediateCapacityBytes">The bytes the intermediates hold at most.</param>
    /// <param name="readVolume">Reads free space on the cache volume. Defaults to the host volume query.</param>
    /// <param name="time">The monotonic clock for refreshing the volume reading.</param>
    /// <param name="packageDirectory">A read-only source of finished meshes, disjoint from both writable stores.</param>
    /// <exception cref="ArgumentException"><paramref name="directory"/> is <see langword="null"/>, empty or white
    /// space.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="capacityBytes"/> or
    /// <paramref name="intermediateCapacityBytes"/> is not positive.</exception>
    public SdfMeshStore(string directory, long? capacityBytes = null, IAllocator? allocator = null, long intermediateCapacityBytes = DefaultIntermediateCapacityBytes,
        Func<string, HostVolumeReading?>? readVolume = null, TimeProvider? time = null, string? packageDirectory = null) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: directory);
        if (capacityBytes is { } named) { ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: named, paramName: nameof(capacityBytes)); }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: intermediateCapacityBytes);

        IntermediateCapacityBytes = intermediateCapacityBytes;
        Directory = Path.GetFullPath(path: directory);
        IntermediateDirectory = (Path.TrimEndingDirectorySeparator(path: Directory) + IntermediateSuffix);
        if (packageDirectory is not null) {
            PackageDirectory = Path.GetFullPath(packageDirectory);
            if (PuckPaths.IsWithin(Directory, PackageDirectory) || PuckPaths.IsWithin(PackageDirectory, Directory) ||
                PuckPaths.IsWithin(IntermediateDirectory, PackageDirectory) || PuckPaths.IsWithin(PackageDirectory, IntermediateDirectory)) {
                throw new ArgumentException("The package meshes must be separate from both writable stores.", nameof(packageDirectory));
            }
        }
        m_followsVolume = (capacityBytes is null);
        m_readVolume = readVolume ?? HostVolume.Read;
        m_time = time ?? TimeProvider.System;
        CapacityBytes = capacityBytes ?? CapacityOf(m_readVolume(Directory));
        m_allocator = allocator;
    }

    // Whether the store sizes itself from its volume: its byte bound is the volume's share and it keeps the volume's
    // reserve free (Shortfall). A store whose owner named its bytes reads no volume.
    private readonly bool m_followsVolume;
    // Publish one coherent reading. Concurrent writer threads may race to
    // sample it, but only the publisher announces a change in writability.
    private sealed record Space(long At, long Available, long Reserve) {
        public long Shortfall => Math.Max(0L, Reserve - Available);
    }

    private readonly Func<string, HostVolumeReading?> m_readVolume;
    private readonly TimeProvider m_time;
    private Space? m_space;
    private long m_relievedMeshesAt = long.MinValue;
    private long m_relievedIntermediatesAt = long.MinValue;
    private static readonly TimeSpan VolumeInterval = TimeSpan.FromSeconds(2);

    private long Shortfall() {
        if (!m_followsVolume) { return 0L; }

        var now = m_time.GetTimestamp();
        var last = Volatile.Read(ref m_space);
        if (last is not null && m_time.GetElapsedTime(last.At, now) < VolumeInterval) { return last.Shortfall; }
        var next = m_readVolume(Directory) is { } volume
            ? new Space(now, volume.AvailableBytes, ReserveOf(volume))
            : new Space(now, last?.Available ?? 0L, last?.Reserve ?? 0L);
        var published = Interlocked.CompareExchange(ref m_space, next, last);
        if (!ReferenceEquals(published, last)) { return published!.Shortfall; }

        if ((next.Shortfall > 0) != (last is { Shortfall: > 0 })) {
            var action = next.Shortfall > 0 ? "writes paused below the free-space reserve" : "writes resumed";
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(
                $"[sdf.mesh-store] {action} directory={Directory} available={next.Available}B reserve={next.Reserve}B shortfall={next.Shortfall}B");
        }
        return next.Shortfall;
    }

    /// <summary>Gets the sets the store keeps whole whatever their bytes: the most recently used, the writer's own and
    /// the pinned among them (<see cref="DefaultRetainedSets"/> unless its owner names another count).</summary>
    public int RetainedSets { get; init; } = DefaultRetainedSets;

    /// <summary>Gets the account a read reserves its workspace in before it allocates it: the process's.</summary>
    public MemoryAccount Account { get; init; } = MemoryAccount.Shared;
    /// <summary>Gets how long a read waits for <see cref="Account"/> to have room for its workspace before it declines
    /// the entry (<see cref="DefaultWorkspacePatience"/>).</summary>
    public TimeSpan WorkspacePatience { get; init; } = DefaultWorkspacePatience;

    /// <summary>Gets the bytes the entries hold at most, the retained sets (<see cref="RetainedSets"/>) kept whatever
    /// it says.</summary>
    public long CapacityBytes { get; }
    /// <summary>Gets the bytes the intermediates hold at most, counted apart from <see cref="CapacityBytes"/>.</summary>
    public long IntermediateCapacityBytes { get; }
    /// <summary>Gets the absolute directory the entries are kept in.</summary>
    public string Directory { get; }
    /// <summary>The player package's immutable mesh sets, if supplied.</summary>
    public string? PackageDirectory { get; }
    /// <summary>Gets the absolute directory a bake's intermediates (stage checkpoints and sample sets) are kept in, beside
    /// <see cref="Directory"/>: its name with <see cref="IntermediateSuffix"/>. A store shipped to a consumer is
    /// <see cref="Directory"/> alone.</summary>
    public string IntermediateDirectory { get; }

    /// <summary>Gets the entry format's eight-byte version tag (<see cref="SdfMeshStoreCodec.Magic"/>). The identity folds it
    /// (<see cref="BuildIdentityOf"/>), so a bump starts a new set while the decode refuses any entry of another tag;
    /// <see cref="Record"/> writes it beside the identity's parts so <see cref="ExplainMisses"/> can name the bump.</summary>
    public static string EntryVersion { get; } = VersionText(magic: Magic);

    internal static string VersionText(ulong magic) {
        Span<byte> bytes = stackalloc byte[sizeof(ulong)];

        BinaryPrimitives.WriteUInt64LittleEndian(destination: bytes, value: magic);

        return System.Text.Encoding.ASCII.GetString(bytes: bytes);
    }

    /// <summary>Returns the identity of this process's bake on a kernel set: the code it runs
    /// (<see cref="SdfMeshBakeClosure.Current"/>, with any hot-reload update applied to it) and its bake kernels'
    /// bytecode.</summary>
    /// <param name="kernels">The kernel set the bake dispatches.</param>
    /// <returns>The identity.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="kernels"/> is <see langword="null"/>.</exception>
    public static SdfMeshBakeIdentity IdentityOf(SdfKernelSet kernels) => SdfMeshBakeIdentity.Of(code: SdfMeshBakeClosure.Current, kernels: kernels);
    /// <summary>Returns an identity's value from its parts, as <see cref="SdfMeshBakeIdentity.Of"/> combines them.</summary>
    /// <param name="code">The code identity (<see cref="SdfMeshBakeClosure.Hash"/>).</param>
    /// <param name="maskKernel">The hash of the mask kernel's bytecode.</param>
    /// <param name="bakeKernel">The hash of the bake kernel's bytecode.</param>
    /// <param name="entryVersion">The entry format's version tag the walked build's codec writes and reads
    /// (<see cref="EntryVersion"/>), eight ASCII characters.</param>
    /// <returns>The identity's value.</returns>
    /// <exception cref="ArgumentException"><paramref name="entryVersion"/> is not eight ASCII characters.</exception>
    public static UInt128 BuildIdentityOf(UInt128 code, UInt128 maskKernel, UInt128 bakeKernel, string entryVersion) {
        if ((entryVersion?.Length != sizeof(ulong)) || !System.Text.Ascii.IsValid(value: entryVersion)) {
            throw new ArgumentException(message: "An entry version is eight ASCII characters.", paramName: nameof(entryVersion));
        }
        Span<byte> bytes = stackalloc byte[56];

        BinaryPrimitives.WriteUInt128LittleEndian(destination: bytes, value: code);
        BinaryPrimitives.WriteUInt128LittleEndian(destination: bytes[16..], value: maskKernel);
        BinaryPrimitives.WriteUInt128LittleEndian(destination: bytes[32..], value: bakeKernel);
        _ = System.Text.Encoding.ASCII.GetBytes(chars: entryVersion, bytes: bytes[48..]);

        return XxHash128.HashToUInt128(source: bytes);
    }
    /// <summary>Returns whether the store holds an entry for a geometry under a bake's identity, without reading it.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <param name="geometry">The group's geometry.</param>
    /// <returns><see langword="true"/> when an entry's file exists.</returns>
    public bool Contains(UInt128 identity, SdfMeshGeometry geometry) {
        var key = KeyOf(identity, geometry);
        return File.Exists(PathOf(identity, key)) || (PackageDirectory is not null && File.Exists(PathOf(identity, key, package: true)));
    }
    /// <summary>Returns whether the store may hold an entry for a geometry under a bake's identity, as
    /// <see cref="MayHoldSamples(UInt128, UInt128)"/> answers for a sample set: false only when the identity's directory
    /// has been listed (or found absent) and the entry is not in it nor written since by this process, with no file
    /// read. An entry another process wrote after the listing reads as absent, so its geometry bakes again; one the listing
    /// named that is gone reads as present, and its read misses. A caller that must know asks <see cref="Contains"/>.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <param name="geometry">The group's geometry.</param>
    /// <returns><see langword="false"/> when the entry is known to be absent.</returns>
    public bool MayHold(UInt128 identity, SdfMeshGeometry geometry) {
        var key = KeyOf(identity, geometry);
        return EntrySetOf(identity, Extension).MayHold(key) ||
            (PackageDirectory is not null && EntrySetOf(identity, Extension, package: true).MayHold(key));
    }
    /// <summary>Returns whether the store holds an entry for a geometry under a bake's identity, as this process knows
    /// it: the identity's listed entries with this process's writes and deletes once the listing stands, and the file
    /// system's own answer (<see cref="Contains"/>) until then. Unlike <see cref="MayHold"/> it never answers for an
    /// entry it has not seen, so a caller that decides what to draw from what is stored asks this.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <param name="geometry">The group's geometry.</param>
    /// <returns><see langword="true"/> when the store holds the entry.</returns>
    public bool Holds(UInt128 identity, SdfMeshGeometry geometry) {
        var key = KeyOf(identity, geometry);
        return Held(identity, key, package: false) || (PackageDirectory is not null && Held(identity, key, package: true));
    }

    private bool Held(UInt128 identity, UInt128 key, bool package) =>
        EntrySetOf(identity, Extension, package).Holds(key) ?? File.Exists(PathOf(identity, key, package: package));
    /// <summary>Reads a geometry's mesh under a bake's identity: the mesh and the material ids its group's shapes carried,
    /// in the order the geometry numbers them (<see cref="SdfMeshLibrary.Store"/>). An entry the store refuses is
    /// deleted from the writable store. A damaged package entry is ignored for this process.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <param name="geometry">The group's geometry.</param>
    /// <param name="mesh">The mesh, or null when a sound entry records that the bake found no surface.</param>
    /// <param name="materials">The stored canonical ids by material place; the library maps them into the taking group's palette.</param>
    /// <param name="refusal">Why a held entry was refused, or <see langword="null"/> when there was none to read.</param>
    /// <returns><see langword="true"/> when the store held a sound entry.</returns>
    public bool TryRead(UInt128 identity, SdfMeshGeometry geometry, out SdfMesh? mesh, out int[] materials, out string? refusal) =>
        TryReadInto(declined: out _, geometry: geometry, identity: identity, materials: out materials, mesh: out mesh, refusal: out refusal, storage: new SdfMeshPlaneStorage(), taking: null);

    // Reads a geometry's entry into a storage as TryRead does, its resumable read (EntryRead) run to its end in one call:
    // the entry is stamped when it is sound, and deleted when its bytes are refused. `taking` is the taking group's ids,
    // which the decode writes the triangle materials in when the mesh can be renumbered back by place
    // (SdfMeshStoreDecoder.TryDecode), or for a restore (`restoring`) the ids the mesh carries, which it writes every plane
    // in; `declined` is set for a sound entry the storage did not take.
    internal bool TryReadInto(UInt128 identity, SdfMeshGeometry geometry, SdfMeshStorage storage, int[]? taking, out SdfMesh? mesh, out int[] materials, out string? refusal, out bool declined, string extension = Extension, bool restoring = false) =>
        ReadToEnd(declined: out declined, materials: out materials, mesh: out mesh, read: BeginRead(extension: extension, geometry: geometry, identity: identity, restoring: restoring, storage: storage, taking: taking), refusal: out refusal);
    // Begins a read of a geometry's entry into a storage as TryReadInto reads it, as resumable work (EntryRead), which the
    // caller advances and disposes. A read that `tends` the store does what TryReadInto does to it (deletes an entry whose
    // bytes it refuses, stamps one it read or declined); one that does not leaves the store as it is (TryPeek), but for
    // forgetting an entry it finds gone.
    internal EntryRead BeginRead(UInt128 identity, SdfMeshGeometry geometry, SdfMeshStorage storage, int[]? taking, string extension = Extension, bool restoring = false, bool tends = true) =>
        new(extension: extension, geometry: geometry, identity: identity, restoring: restoring, storage: storage, store: this, taking: taking, tends: tends);
    // Runs a read to its end on the calling thread and answers its results, disposing it.
    private static bool ReadToEnd(EntryRead read, out SdfMesh? mesh, out int[] materials, out string? refusal, out bool declined) {
        using (read) {
            while (!read.Advance(budget: WorkBudget.Unbounded)) { }
            mesh = read.Mesh;
            materials = read.Materials;
            refusal = read.Refusal;
            declined = read.Declined;
            return read.Found;
        }
    }

    /// <summary>Reads a geometry's mesh under a bake's identity as <see cref="TryRead"/> does, leaving the store as it
    /// is: an entry it refuses stays, and a read stamps nothing, so a tool may read a store a running World owns.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <param name="geometry">The group's geometry.</param>
    /// <param name="mesh">The mesh, or null when a sound entry records that the bake found no surface.</param>
    /// <param name="materials">The stored canonical ids by material place; the library maps them into the taking group's palette.</param>
    /// <param name="refusal">Why a held entry was refused, or <see langword="null"/> when there was none to read.</param>
    /// <returns><see langword="true"/> when the store held a sound entry.</returns>
    public bool TryPeek(UInt128 identity, SdfMeshGeometry geometry, out SdfMesh? mesh, out int[] materials, out string? refusal) =>
        ReadToEnd(declined: out _, materials: out materials, mesh: out mesh, read: BeginRead(geometry: geometry, identity: identity, storage: new SdfMeshPlaneStorage(), taking: null, tends: false), refusal: out refusal);
    /// <summary>Returns the files of the entries the store holds, whatever bake identity wrote them, in ordinal order of
    /// their paths.</summary>
    /// <returns>The entries' paths; none when the directory does not exist.</returns>
    public IReadOnlyList<string> EntryPaths() {
        static string[] Files(string? root) => System.IO.Directory.Exists(root)
            ? System.IO.Directory.GetFiles(root, "*" + Extension, SearchOption.AllDirectories)
            : [];
        var paths = Files(Directory);
        if (PackageDirectory is not null) { paths = [.. paths, .. Files(PackageDirectory)]; }

        Array.Sort(array: paths, comparer: StringComparer.Ordinal);

        return paths;
    }
    /// <summary>Returns the directory an identity's set of entries is kept in: <see cref="Directory"/> and the identity
    /// as 32 hexadecimal digits.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <returns>The directory's absolute path; it exists only once the identity's first entry is written.</returns>
    public string SetDirectoryOf(UInt128 identity) => Path.Combine(path1: Directory, path2: SetNameOf(identity: identity));
    /// <summary>Returns the name of the directory an identity's set is kept in, relative to the store's directory: the
    /// identity as 32 hexadecimal digits. A player build's mesh store and its cache sets name sets the same way.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <returns>The directory's name.</returns>
    public static string SetNameOf(UInt128 identity) => identity.ToString(format: "x32", provider: System.Globalization.CultureInfo.InvariantCulture);
    /// <summary>Pins an identity's set against every process's eviction for the rest of this process
    /// (<see cref="Puck.Abstractions.CacheRetention.HoldSet"/>): a library that publishes meshes whose parts it restores
    /// from the set (<see cref="SdfMeshLibrary.TryLoad"/>) holds it, so another World's writes cannot evict what this one
    /// still reads. A successful pin is shared by later calls. A failed pin can be retried.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <returns><see langword="true"/> when the set is pinned; <see langword="false"/> when its lease could not be
    /// opened, in which case a restore that misses bakes the group again.</returns>
    public bool Hold(UInt128 identity) {
        if (m_holds.ContainsKey(key: identity)) { return true; }

        var hold = Puck.Abstractions.CacheRetention.HoldSet(setDirectory: SetDirectoryOf(identity: identity));

        if (hold is null) { return m_holds.ContainsKey(key: identity); }
        if (!m_holds.TryAdd(key: identity, value: hold)) { hold.Dispose(); }
        return true;
    }

    // The leases this process holds on the sets it publishes from, open until it ends.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<UInt128, FileStream> m_holds = new();

    /// <summary>Reads an entry's file under whatever key it names, leaving the store as it is: a tool that compares the
    /// meshes several builds stored for one geometry reads them this way, since no key reaches another build's
    /// entries.</summary>
    /// <param name="path">The entry's file (<see cref="EntryPaths"/>).</param>
    /// <param name="mesh">The mesh, or null when a sound entry records that the bake found no surface.</param>
    /// <param name="materials">The stored canonical ids by material place; the library maps them into the taking group's palette.</param>
    /// <returns><see langword="true"/> when the file holds a sound entry.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is <see langword="null"/>, empty or white
    /// space.</exception>
    public static bool TryReadFile(string path, out SdfMesh? mesh, out int[] materials) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: path);

        mesh = null;
        materials = [];

        var workspace = SdfMeshStoreWorkspace.Shared;
        using var owner = workspace.CreateOwner(name: "mesh-entry");
        using var entry = new OwnedBuffer<byte>(allocator: null, observer: owner);

        try {
            if (!TryReadEntryBytes(entry: entry, owner: owner, path: path, workspace: in workspace)) { return false; }
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            return false;
        }

        var bytes = entry.GetSpan();

        return ((bytes.Length >= (HeaderBytes + ChecksumBytes)) && SdfMeshStoreDecoder.TryDecode(bytes: entry.Memory, declined: out _, key: BinaryPrimitives.ReadUInt128LittleEndian(source: bytes[8..]), materials: out materials, mesh: out mesh, refusal: out _, storage: new SdfMeshPlaneStorage(), taking: null, owner: owner, workspace: in workspace));
    }

    /// <summary>How long a store read waits for its account to have room for its workspace before it declines the
    /// entry, unless a store says otherwise: two seconds. A read holds a worker while it waits, so the wait is
    /// bounded.</summary>
    public static TimeSpan DefaultWorkspacePatience { get; } = TimeSpan.FromSeconds(seconds: 2);

    /// <summary>Why a sound entry was declined when its account had no room for the workspace its read needs; the
    /// refusal a read reports ends with it.</summary>
    public const string WorkspaceRefusal = "waits for workspace memory";

    private SdfMeshStoreWorkspace Workspace => new(Account: Account, Patience: WorkspacePatience);

    // Reads a file's bytes into a buffer sized to it, reserved before it is allocated; false when the account had no
    // room for it, and nothing was read.
    private static bool TryReadEntryBytes(OwnedBuffer<byte> entry, MemoryAccount.Owner owner, string path, in SdfMeshStoreWorkspace workspace) {
        using var handle = File.OpenHandle(path: path, mode: FileMode.Open, access: FileAccess.Read, share: FileShare.Read, options: FileOptions.SequentialScan);
        var length = RandomAccess.GetLength(handle: handle);

        if (length > int.MaxValue) { throw new IOException(message: "The entry is larger than an array."); }
        if (!workspace.TryReserve(bytes: length, owner: owner)) { return false; }
        entry.Resize(clear: false, length: ((int)length), preserve: false);

        var bytes = entry.GetSpan();
        var read = 0;

        while (read < bytes.Length) {
            var count = RandomAccess.Read(handle: handle, buffer: bytes[read..], fileOffset: read);

            if (count == 0) { break; }
            read += count;
        }
        entry.Resize(clear: false, length: read, preserve: true);

        return true;
    }

    // The entries this store read, their file bytes, and the time its readers spent reading and decoding them, summed over
    // the threads that read.
    private long m_reads;
    private long m_readBytes;
    private long m_readTicks;
    private long m_decodeTicks;
    private long m_finishedWritten;
    private long m_finishedSkipped;
    private long m_finishedFailed;

    /// <summary>Describes the entries this store has read: their count, their file bytes, and the seconds its readers
    /// spent reading files and decoding them, each summed over the threads that read concurrently; and the bytes its
    /// writer holds for writes it has not finished, with the sample sets it kept none of for want of room
    /// (<see cref="MostPendingWriteBytes"/>).</summary>
    /// <returns>One line of <c>key=value</c> pairs.</returns>
    public string DescribeReads() {
        // The frame thread reports the writer's last reading without a volume query.
        var space = Volatile.Read(ref m_space);
        return string.Create(
            provider: System.Globalization.CultureInfo.InvariantCulture,
            handler: $"store-reads={Interlocked.Read(location: ref m_reads)} store-read-bytes={Interlocked.Read(location: ref m_readBytes)}B store-read-thread-seconds={(((double)Interlocked.Read(location: ref m_readTicks)) / System.Diagnostics.Stopwatch.Frequency):0.000}s store-decode-thread-seconds={(((double)Interlocked.Read(location: ref m_decodeTicks)) / System.Diagnostics.Stopwatch.Frequency):0.000}s store-writes-pending={Interlocked.Read(location: ref m_pendingWriteBytes)}B store-writes-dropped={Interlocked.Read(location: ref m_droppedWrites)} " +
                $"store-finished-written={Interlocked.Read(ref m_finishedWritten)} store-finished-skipped={Interlocked.Read(ref m_finishedSkipped)} store-finished-failed={Interlocked.Read(ref m_finishedFailed)} " +
                $"store-volume-available={space?.Available ?? 0L}B store-volume-reserve={space?.Reserve ?? 0L}B store-volume-shortfall={space?.Shortfall ?? 0L}B");
    }

    /// <summary>
    /// A read of one entry into a storage (<see cref="TryReadInto"/>) as resumable work (<see cref="IResumableWork"/>): the
    /// entry's file opened and measured, its bytes reserved in the store's account and read into owned scratch, then
    /// decoded from them (<see cref="SdfMeshStoreDecoder.EntryDecode"/>), as its expanded planes are, so nothing of them
    /// outlives the read. Each <see cref="Advance"/> runs it from where it stood until it ends or its budget is spent at a
    /// resume point: after the open, after the reservation, after each run of the file's bytes, and wherever the decode
    /// stops.
    /// <para>A restore fetches the bytes instead without a thread waiting on them (<see cref="Open"/>,
    /// <see cref="TryReserveEntry"/>, <see cref="FetchAsync"/>): the file opened for asynchronous reads, the reservation
    /// asked for without waiting (or admitted by the job pool), and the reads completing off every thread, after which
    /// <see cref="Advance"/> decodes. The synchronous steps also finish what an asynchronous open began: a read whose
    /// reservation was refused reserves again with the store's patience, and one opened for asynchronous reads reads
    /// synchronously.</para>
    /// <para>Once it ends its results are TryReadInto's outputs (<see cref="Found"/> its answer), and it has done what
    /// TryReadInto does to the store (a read that tends it) and counted what it read (<see cref="DescribeReads"/>), with
    /// <see cref="Damaged"/> for a held entry whose bytes were refused rather than unreadable or declined. Disposing it
    /// releases what it holds and the owner its scratch is charged to; a read disposed before its end abandons its storage as
    /// a failed decode does and leaves the store as it is. Calls never overlap; consecutive ones may run on different
    /// threads.</para>
    /// </summary>
    internal sealed class EntryRead : IResumableWork, IDisposable {
        // The file bytes one synchronous step reads.
        private const int FetchBytesPerStep = (1 << 20);

        private readonly SdfMeshStore m_store;
        private readonly UInt128 m_identity;
        private readonly UInt128 m_key;
        private readonly string m_extension;
        private string m_path;
        private bool m_package;
        private readonly SdfMeshStorage m_storage;
        private readonly int[]? m_taking;
        private readonly bool m_restoring;
        private readonly bool m_tends;
        private readonly SdfMeshStoreWorkspace m_workspace;
        private readonly long m_started;
        private readonly MemoryAccount.Owner m_owner;
        private readonly OwnedBuffer<byte> m_entry;
        // Guards the phase against a disposal while an asynchronous fetch writes into the entry's bytes.
        private readonly Lock m_gate = new();

        private Phase m_phase;
        private Microsoft.Win32.SafeHandles.SafeFileHandle? m_handle;
        private SdfMeshStoreDecoder.EntryDecode? m_decode;
        // The file's length, the bytes read of it, when they were all in, and the time the decode has run.
        private int m_length;
        private int m_fetched;
        private long m_read;
        private long m_decodeTicks;
        // An exception an asynchronous fetch met other than the file's own refusal, which the next Advance throws.
        private System.Runtime.ExceptionServices.ExceptionDispatchInfo? m_fault;
        private bool m_disposed;

        internal EntryRead(SdfMeshStore store, UInt128 identity, SdfMeshGeometry geometry, SdfMeshStorage storage, int[]? taking, string extension, bool restoring, bool tends) {
            m_store = store;
            m_identity = identity;
            m_key = KeyOf(geometry: geometry, identity: identity);
            m_extension = extension;
            m_path = store.PathOf(extension: extension, identity: identity, key: m_key);
            m_storage = storage;
            m_taking = taking;
            m_restoring = restoring;
            m_tends = tends;
            m_started = System.Diagnostics.Stopwatch.GetTimestamp();
            m_workspace = store.Workspace;
            m_owner = m_workspace.CreateOwner(name: "mesh-entry");
            m_entry = new OwnedBuffer<byte>(allocator: store.m_allocator, observer: m_owner);
        }

        /// <summary>Gets whether the read has ended.</summary>
        public bool Ended => (m_phase == Phase.Ended);
        /// <summary>Gets whether the store held a sound entry the storage took: TryReadInto's answer.</summary>
        public bool Found { get; private set; }
        /// <summary>Gets the mesh, or <see langword="null"/> when a sound entry records that the bake found no surface, a
        /// storage took parts of a mesh that exists already, or no entry was read.</summary>
        public SdfMesh? Mesh { get; private set; }
        /// <summary>Gets the material ids the read mesh carries; none until a sound entry was read.</summary>
        public int[] Materials { get; private set; } = [];
        /// <summary>Gets why a held entry was refused, or <see langword="null"/> when there was none to read.</summary>
        public string? Refusal { get; private set; }
        /// <summary>Gets whether the entry is sound but was not taken: its storage refused its shape, or the account had no
        /// room for its scratch or native planes.</summary>
        public bool Declined { get; private set; }
        /// <summary>Gets whether the read can retry when its scratch or destination planes fit.</summary>
        internal bool WaitsForMemory => Shortfall.Workspace > 0;
        internal SdfMeshReadShortfall Shortfall { get; private set; }
        /// <summary>Gets whether a held entry's bytes were refused, rather than unreadable or declined.</summary>
        public bool Damaged { get; private set; }

        /// <summary>Gets the owner the read's scratch is reserved under and charged to, until the read is disposed.</summary>
        internal MemoryAccount.Owner Owner => m_owner;
        /// <summary>Gets the entry file's bytes, once it is open.</summary>
        internal int EntryBytes => m_length;
        /// <summary>Gets the most bytes the decode's scratch holds at once once the entry's bytes are in: the entry and the
        /// payload its header states, which the decode reserves before it expands it.</summary>
        internal long DecodePeak => (((long)m_entry.Length) + SdfMeshStoreDecoder.StatedPayloadBytes(bytes: m_entry.GetSpan()));

        /// <inheritdoc/>
        /// <exception cref="InvalidOperationException">The entry's bytes are being fetched (<see cref="FetchAsync"/>).</exception>
        public bool Advance(WorkBudget budget) {
            if (m_phase == Phase.Ended) { return true; }
            if (m_phase == Phase.Fetching) { throw new InvalidOperationException(message: "A read whose bytes are being fetched advances once they are in."); }
            try {
                if (m_fault is { } fault) {
                    m_fault = null;
                    fault.Throw();
                }
                while (!Step(budget: budget)) {
                    if (budget.Spent) { return false; }
                }
                return true;
            } catch (OutOfMemoryException) when (m_extension == CheckpointExtension) {
                // The optional intermediate can always be regenerated from the earlier stage.
                Release();
                Found = false;
                return true;
            } catch {
                Release();
                throw;
            }
        }
        /// <summary>Opens the entry's file and measures it, as the read's first step does; a restore opens it for
        /// asynchronous reads (<see cref="FetchAsync"/>).</summary>
        /// <param name="asynchronous">Whether the file is opened for asynchronous reads.</param>
        /// <returns><see langword="true"/> when the read goes on; <see langword="false"/> once it has ended, the file gone
        /// or unreadable.</returns>
        internal bool Open(bool asynchronous) {
            try {
                // Resolve the layer on the worker that opens the file, including for asynchronous restores.
                // Checkpoints and samples are always local. A replacement in the install hides a bad package entry.
                if (m_extension == Extension && m_store.PackageDirectory is not null &&
                    !m_store.Held(m_identity, m_key, package: false) && m_store.Held(m_identity, m_key, package: true)) {
                    m_package = true;
                    m_path = m_store.PathOf(m_identity, m_key, package: true);
                }
                m_handle = File.OpenHandle(access: FileAccess.Read, mode: FileMode.Open, options: (asynchronous ? (FileOptions.Asynchronous | FileOptions.SequentialScan) : FileOptions.SequentialScan), path: m_path, share: FileShare.Read);

                var length = RandomAccess.GetLength(handle: m_handle);

                if (length > int.MaxValue) { throw new IOException(message: "The entry is larger than an array."); }
                m_length = ((int)length);
                m_phase = Phase.Reserve;
                return true;
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                Unread(exception: exception);
                return false;
            }
        }
        /// <summary>Reserves the entry's bytes in the store's account before they are allocated, waiting for room no
        /// longer than <paramref name="patience"/>, and sizes the scratch they are read into. A refusal leaves the read
        /// where it stood, for a reservation the caller has the job pool admit or for the synchronous step, which declines
        /// the entry when the store's patience runs out.</summary>
        /// <param name="patience">How long the reservation waits for room; a thread that never waits does not.</param>
        /// <returns><see langword="true"/> when the bytes are reserved and their scratch sized.</returns>
        /// <exception cref="HostMemoryRefusedException">The account refused the scratch's allocation.</exception>
        internal bool TryReserveEntry(TimeSpan patience) {
            if (!(m_workspace with { Patience = patience }).TryReserve(bytes: m_length, owner: m_owner)) { return false; }
            m_entry.Resize(clear: false, length: m_length, preserve: false);
            m_phase = Phase.Fetch;
            return true;
        }
        /// <summary>Reads the opened entry's bytes into its scratch with asynchronous reads (<see cref="Open"/> opened it
        /// for them, <see cref="TryReserveEntry"/> sized the scratch), so no thread waits on them: the task completes once
        /// they are in, when <see cref="Advance"/> decodes them, or once the file refused them, when the read has ended as a
        /// synchronous read ends unreadable. Nothing else touches the read until it completes; a disposal meanwhile
        /// takes effect then.</summary>
        /// <returns>The fetch, which never faults: an exception other than the file's own refusal is thrown by the next
        /// <see cref="Advance"/>.</returns>
        internal async Task FetchAsync() {
            lock (m_gate) { m_phase = Phase.Fetching; }

            Exception? failure = null;

            try {
                while (m_fetched < m_entry.Length) {
                    var count = await RandomAccess.ReadAsync(buffer: m_entry.Memory[m_fetched..], fileOffset: m_fetched, handle: m_handle!).ConfigureAwait(continueOnCapturedContext: false);

                    if (count == 0) { break; }
                    m_fetched += count;
                }
            } catch (Exception exception) {
                failure = exception;
            }

            bool disposed;

            lock (m_gate) {
                m_phase = Phase.Decode;
                disposed = m_disposed;
            }
            if (failure is IOException or UnauthorizedAccessException) {
                Unread(exception: failure);
            } else if (failure is not null) {
                m_fault = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(source: failure);
            } else {
                Fetched();
            }
            if (disposed) { Close(); }
        }
        /// <summary>Ends a read cut short before its end as a disposal does (its storage abandoned as a failed decode
        /// abandons it, its scratch and file released, the store left as it is), keeping the owner its scratch was charged
        /// to, and any reservation the job pool admitted under it, until it is disposed. Nothing for a read that has ended
        /// or whose bytes are being fetched.</summary>
        internal void Abandon() {
            lock (m_gate) {
                if (m_phase is Phase.Fetching or Phase.Ended) { return; }
            }
            Release();
        }
        /// <summary>Releases what the read holds and the owner its scratch is charged to. A read that has not ended
        /// abandons its storage as a failed decode does and leaves the store as it is; one whose bytes are being fetched is
        /// released once they are in.</summary>
        public void Dispose() {
            lock (m_gate) {
                if (m_disposed) { return; }
                m_disposed = true;
                if (m_phase == Phase.Fetching) { return; }
            }
            Close();
        }

        // Runs one step of the read; true once it has ended.
        private bool Step(WorkBudget budget) => m_phase switch {
            Phase.Open => !Open(asynchronous: false),
            Phase.Reserve => (!TryReserveEntry(patience: m_workspace.Patience) && Decline()),
            Phase.Fetch => Fetch(),
            _ => Decode(budget: budget),
        };
        // Ends a read whose account had no room for the entry's bytes: the entry is sound as far as the read knows, and
        // stays in the store for a later read.
        private bool Decline() {
            Refusal = $"{Path.GetFileName(path: m_path)} {WorkspaceRefusal}";
            Declined = true;
            Shortfall = new(m_length, 0);
            End();
            return true;
        }
        // Reads the next run of the file's bytes; a file shorter than it measured ends the bytes where it ends.
        private bool Fetch() {
            var bytes = m_entry.GetSpan();

            try {
                var count = ((m_fetched < bytes.Length) ? RandomAccess.Read(buffer: bytes[m_fetched..Math.Min(val1: (m_fetched + FetchBytesPerStep), val2: bytes.Length)], fileOffset: m_fetched, handle: m_handle!) : 0);

                m_fetched += count;
                if ((count != 0) && (m_fetched < bytes.Length)) { return false; }
            } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
                Unread(exception: exception);
                return true;
            }
            Fetched();
            return false;
        }
        // Ends the fetch with the bytes read: the file is closed and the decode is next.
        private void Fetched() {
            m_entry.Resize(clear: false, length: m_fetched, preserve: true);
            m_handle?.Dispose();
            m_handle = null;
            m_read = System.Diagnostics.Stopwatch.GetTimestamp();
            m_phase = Phase.Decode;
        }
        // Decodes the entry's bytes until the budget is spent or the decode ends, then counts the read and ends it.
        private bool Decode(WorkBudget budget) {
            m_decode ??= new SdfMeshStoreDecoder.EntryDecode(allocator: m_store.m_allocator, bytes: m_entry.Memory, key: m_key, owner: m_owner, restoring: m_restoring, storage: m_storage, taking: m_taking, workspace: m_workspace);

            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var ended = m_decode.Advance(budget: budget);

            m_decodeTicks += (System.Diagnostics.Stopwatch.GetTimestamp() - started);
            if (!ended) { return false; }
            _ = Interlocked.Increment(location: ref m_store.m_reads);
            _ = Interlocked.Add(location1: ref m_store.m_readBytes, value: m_entry.Length);
            _ = Interlocked.Add(location1: ref m_store.m_readTicks, value: (m_read - m_started));
            _ = Interlocked.Add(location1: ref m_store.m_decodeTicks, value: m_decodeTicks);
            Mesh = m_decode.Mesh;
            Materials = m_decode.Materials;
            Declined = m_decode.Declined;
            Shortfall = m_decode.Shortfall;
            if (m_decode.Decoded) {
                Found = true;
            } else {
                Refusal = $"{Path.GetFileName(path: m_path)} {m_decode.Refusal}";
                Damaged = !Declined;
            }
            End();
            return true;
        }
        // Ends a read whose file could not be read: a file gone is forgotten and missed, and any other refusal of the file
        // system leaves the entry where it is.
        private void Unread(Exception exception) {
            if (exception is FileNotFoundException or DirectoryNotFoundException) {
                m_store.Forget(m_identity, m_extension, m_key, m_package);
            } else {
                Refusal = $"cannot read {Path.GetFileName(path: m_path)}: {exception.Message}";
            }
            End();
        }
        // Ends the read: releases what it holds, then, for a read that tends the store, deletes an entry whose bytes it
        // refused and stamps one it read or declined.
        private void End() {
            Release();
            if (!m_tends) { return; }
            if (!Found && Damaged) {
                if (!m_package) { Delete(path: m_path); }
                m_store.Forget(m_identity, m_extension, m_key, m_package);
            }
            if (!m_package && (Found || Declined)) { Puck.Abstractions.CacheRetention.Stamp(path: m_path); }
        }
        // Releases the decode (abandoning what its storage holds unless it handed it on), the entry's bytes and the file.
        private void Release() {
            m_phase = Phase.Ended;
            m_decode?.Dispose();
            m_decode = null;
            m_entry.Dispose();
            m_handle?.Dispose();
            m_handle = null;
        }
        // Releases what the read holds and its owner.
        private void Close() {
            if (m_phase != Phase.Ended) { Release(); }
            m_owner.Dispose();
        }

        private enum Phase { Open, Reserve, Fetch, Fetching, Decode, Ended }
    }

    /// <summary>Writes a geometry's mesh into its identity's set (<see cref="SetDirectoryOf"/>), replacing any entry it
    /// had, then holds the store to <see cref="CapacityBytes"/> a set at a time, keeping this entry's set whole. A write
    /// the file system refuses leaves the store as it was: the store is a cache.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <param name="geometry">The group's geometry.</param>
    /// <param name="mesh">The mesh, or null for an empty bake.</param>
    /// <param name="materials">The group's material ids, in the order the geometry numbers them.</param>
    /// <param name="workspace">The bake's owner for temporary encoding planes.</param>
    /// <returns><see langword="true"/> when the entry was written.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="materials"/> is
    /// <see langword="null"/>.</exception>
    public bool Write(UInt128 identity, SdfMeshGeometry geometry, SdfMesh? mesh, int[] materials, IAllocationObserver? workspace = null) {
        ArgumentNullException.ThrowIfNull(argument: materials);
        if ((mesh is null) && (materials.Length != 0)) { throw new ArgumentException(message: "An empty bake carries no materials.", paramName: nameof(materials)); }

        var key = KeyOf(geometry: geometry, identity: identity);
        var path = PathOf(identity: identity, key: key);
        var written = WriteEntry(path, new MeshPayload(key, mesh, materials, m_allocator, workspace), static (output, entry) => SdfMeshStoreCodec.Encode(output, entry.Key, entry.Mesh, entry.Materials, entry.Allocator, entry.Workspace), queued: false);

        KeepIfWritten(written, identity, Extension, key);

        return written;
    }

    // Writes an entry's file, encoded straight into the temporary: atomically, so a reader finds the old entry or the
    // whole new one, and without a flush to stable storage, since every entry ends in a checksum its read refuses and the
    // store derives again on (the store is a cache). A finished mesh and an intermediate are bounded apart, each in its
    // own directory: PathOf puts every entry under the root its extension names, and Enforce, which every written entry
    // passes, is the one place either bound is enforced. A write the bake waits for (`queued` false, a finished mesh)
    // leaves the enforcement to the store's writer, so it never lists the directory; a write already on the writer
    // enforces at once.
    private bool WriteEntry<TState>(string path, TState state, Action<Stream, TState> encode, bool queued) where TState : allows ref struct {
        // A volume short of its reserve takes no new entry; the enforcement below gives back what the store can spare,
        // so the writes resume once the volume has its reserve again.
        var written = (Shortfall() <= 0L);

        if (written) {
            try {
                Puck.Confinement.AtomicFile.WriteVerifiedCache(path: path, state: state, write: encode);
                if (!queued) { _ = Interlocked.Increment(ref m_finishedWritten); }
            } catch (Exception exception) when (Refused(exception: exception)) {
                if (!queued && Interlocked.Increment(ref m_finishedFailed) == 1L) {
                    EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(
                        $"[sdf.mesh-store] finished mesh write failed path={path} reason={exception.Message}");
                }
                return false;
            }
        } else if (!queued) {
            _ = Interlocked.Increment(ref m_finishedSkipped);
        }
        if (queued) {
            Enforce(path: path);
        } else {
            _ = WriteLater(bytes: 0L, behind: Behind.Inline, write: () => Enforce(path: path));
        }
        return written;
    }
    private void Enforce(string path) {
        var finished = IsMeshEntry(name: path);

        _ = Puck.Abstractions.CacheRetention.EnforceSetsOnWrite(
            bound: new Puck.Abstractions.CacheBound(MaxBytes: (finished ? CapacityBytes : IntermediateCapacityBytes), MaxEntries: MaxSets) { MinEntries = (finished ? RetainedSets : 0) },
            directory: (finished ? Directory : IntermediateDirectory),
            inUse: path,
            isEntry: (finished ? IsMeshEntry : IsIntermediateEntry),
            relieve: Relief(at: ref (finished ? ref m_relievedMeshesAt : ref m_relievedIntermediatesAt))
        );
    }
    // The bytes an enforcement gives back for a volume short of its reserve: the shortfall, asked of each kind's
    // directory at most once every CacheRetention.EnforceInterval, since asking lists the directory whatever its tally.
    private long Relief(ref long at) {
        var shortfall = Shortfall();

        if (shortfall <= 0L) { return 0L; }

        var now = Environment.TickCount64;
        var last = Volatile.Read(location: ref at);

        if ((last != long.MinValue) && ((now - last) < ((long)Puck.Abstractions.CacheRetention.EnforceInterval.TotalMilliseconds))) { return 0L; }

        return ((Interlocked.CompareExchange(comparand: last, location1: ref at, value: now) == last) ? shortfall : 0L);
    }

    /// <summary>The bytes the store's writer holds at most for writes it has not finished (their samples and meshes);
    /// a write past them waits for no writer: a checkpoint or a bound's enforcement runs on its caller, and a sample set
    /// is not kept.</summary>
    public const long MostPendingWriteBytes = (512L << 20);
    // How long a process that is ending waits for the store's writer to finish what is queued.
    private static readonly TimeSpan ExitDrain = TimeSpan.FromSeconds(seconds: 10);

    /// <summary>Waits until every write the process's stores queued on their writer (checkpoints, sample sets, recorded
    /// identities, the account of a bake's misses and the bounds' enforcement) has finished, those queued meanwhile
    /// included, or the timeout passes: a tool that reads the store a bake just wrote, or holds it to its bound, waits
    /// here first. A process that ends waits by itself.</summary>
    /// <param name="timeout">The longest wait.</param>
    /// <returns><see langword="true"/> when no write is left unfinished.</returns>
    public static bool WaitForWrites(TimeSpan timeout) => Writes.WaitIdle(timeout: timeout);
    /// <summary>Runs work that reads or writes the store's directory (recording a bake's identity, accounting for its
    /// misses) on the store's writer, off the caller's thread, so <see cref="WaitForWrites"/> covers it. A writer that
    /// already holds its most pending bytes runs nothing, and the store, a cache, stays as it was.</summary>
    /// <param name="work">The work.</param>
    internal void OnWriter(Action work) => _ = WriteLater(behind: Behind.Drop, bytes: 0L, write: work);
    // The writes no bake waits for (checkpoints, sample sets and the bounds' enforcement), run off the bake's workers on
    // at most two pool items, in the order they came, for every store of the process.
    private static readonly BoundedWorkQueue<Action> Writes = BoundedWorkQueue<Action>.DrainedAtExit(concurrency: 2, exitDrain: ExitDrain, run: static write => write());

    // Completed groups already hold admission for the mesh and its encode
    // workspace. Keep that lease through the asynchronous write, even when
    // the discretionary checkpoint queue has spent its allowance.
    internal void FinishMesh(Action write) => Writes.Enqueue(write);

    private static readonly BoundedWorkQueue<Action> Reads = BoundedWorkQueue<Action>.DrainedAtExit(
        concurrency: 2, exitDrain: ExitDrain, run: static fetch => fetch());

    internal void ReadSamples(Action fetch) => Reads.Enqueue(fetch);

    private enum Behind { Inline, Drop }

    private long m_pendingWriteBytes;
    private long m_droppedWrites;
    // Runs a write on the store's writer, holding `bytes` while it waits; when the writer already holds
    // MostPendingWriteBytes, the write runs on the caller (Inline) or not at all (Drop), and false says it did not run.
    // A failing write leaves the store as it was: the store is a cache.
    private bool WriteLater(long bytes, Behind behind, Action write) {
        if (Interlocked.Add(location1: ref m_pendingWriteBytes, value: bytes) > MostPendingWriteBytes) {
            _ = Interlocked.Add(location1: ref m_pendingWriteBytes, value: -bytes);
            if (behind == Behind.Drop) {
                _ = Interlocked.Increment(location: ref m_droppedWrites);
                return false;
            }
            _ = Quietly(action: write);
            return true;
        }
        Writes.Enqueue(item: () => {
            try {
                _ = Quietly(action: write);
            } finally {
                _ = Interlocked.Add(location1: ref m_pendingWriteBytes, value: -bytes);
            }
        });
        return true;
    }
    private static bool IsMeshEntry(string name) => name.EndsWith(value: Extension, comparisonType: StringComparison.Ordinal);
    private static bool IsIntermediateEntry(string name) =>
        name.EndsWith(value: CheckpointExtension, comparisonType: StringComparison.Ordinal) || name.EndsWith(value: SampleExtension, comparisonType: StringComparison.Ordinal) ||
        name.EndsWith(value: ModelExtension, comparisonType: StringComparison.Ordinal);

    // A learned model's extension (ReadModel, KeepModel).
    private const string ModelExtension = ".model";
    /// <summary>Reads a learned model the store keeps (<see cref="KeepModel"/>): what a cost estimate learned on an
    /// earlier run, kept among the intermediates, so a later run starts from it as a warm prior. A miss, or an entry that
    /// is damaged or another key's (which is deleted), reads <see langword="null"/>, and the caller starts from its own
    /// prior.</summary>
    /// <param name="identity">The set the model lives in: what the model is a function of (the bake kernel's bytecode for
    /// its GPU cost).</param>
    /// <param name="key">The model's name within the set.</param>
    /// <returns>The model's bytes, or <see langword="null"/>.</returns>
    internal byte[]? ReadModel(UInt128 identity, UInt128 key) {
        var path = PathOf(identity, key, ModelExtension);

        try {
            if (!File.Exists(path: path)) { return null; }

            var entry = File.ReadAllBytes(path: path);

            if (!SdfMeshStoreDecoder.TryPayload(bytes: entry, compressed: out var compressed, key: key, length: out var length, refusal: out _)) {
                Delete(path);
                return null;
            }

            var model = new byte[length];

            if (!SdfMeshStoreDecoder.TryInflate(compressed: compressed, destination: model)) {
                Delete(path);
                return null;
            }
            Puck.Abstractions.CacheRetention.Stamp(path);
            return model;
        } catch (Exception exception) when (Refused(exception: exception)) {
            return null;
        }
    }
    /// <summary>Keeps a learned model (<see cref="ReadModel"/>) on the store's writer, replacing the one under its key
    /// atomically; a writer already holding its most pending bytes keeps nothing.</summary>
    /// <param name="identity">The set the model lives in.</param>
    /// <param name="key">The model's name within the set.</param>
    /// <param name="model">The model's bytes, which the store holds until written.</param>
    internal void KeepModel(UInt128 identity, UInt128 key, byte[] model) =>
        _ = WriteLater(behind: Behind.Drop, bytes: model.Length, write: () => _ = WriteEntry(PathOf(identity, key, ModelExtension), new SamplePayload(key, model), static (output, entry) => SdfMeshStoreCodec.EncodePayload(output, entry.Key, entry.Samples), queued: true));
    // Whether an entry kind lives in its bake identity's set of finished meshes, rather than among the intermediates.
    private static bool IsFinishedKind(string extension) =>
        (string.Equals(a: extension, b: Extension, comparisonType: StringComparison.Ordinal) || string.Equals(a: extension, b: AdmittedExtension, comparisonType: StringComparison.Ordinal) ||
        string.Equals(a: extension, b: DeclinedExtension, comparisonType: StringComparison.Ordinal));

    /// <summary>Returns the trace judge's kept verdict on a floor and a finer mesh of one group
    /// (<see cref="SdfMeshTraceJudge.Admits"/>), which is a function of the two meshes and the judge alone and so is
    /// derived once and kept, as a mesh is. Answered from the listing of the bake identity's set once it stands, and
    /// by one look at the file system until then.</summary>
    /// <param name="identity">The identity of the bake that meshed both meshes.</param>
    /// <param name="judge">The judge's code identity (<see cref="SdfMeshTraceJudge.CodeIdentity"/>).</param>
    /// <param name="floor">The floor's geometry.</param>
    /// <param name="finer">The finer mesh's geometry.</param>
    /// <returns>Whether the floor was admitted, or <see langword="null"/> when the store keeps no verdict on the pair.</returns>
    internal bool? TraceVerdict(UInt128 identity, UInt128 judge, SdfMeshGeometry floor, SdfMeshGeometry finer) {
        var key = VerdictKeyOf(finer: finer, floor: floor, judge: judge);

        if (HoldsEntry(extension: AdmittedExtension, identity: identity, key: key)) { return true; }
        return (HoldsEntry(extension: DeclinedExtension, identity: identity, key: key) ? false : null);
    }
    /// <summary>Keeps the trace judge's verdict on a floor and a finer mesh, on the store's writer; a writer with no room
    /// keeps nothing, and a later run judges the pair again.</summary>
    /// <param name="identity">The identity of the bake that meshed both meshes.</param>
    /// <param name="judge">The judge's code identity.</param>
    /// <param name="floor">The floor's geometry.</param>
    /// <param name="finer">The finer mesh's geometry.</param>
    /// <param name="admitted">The verdict.</param>
    internal void KeepTraceVerdict(UInt128 identity, UInt128 judge, SdfMeshGeometry floor, SdfMeshGeometry finer, bool admitted) {
        var key = VerdictKeyOf(finer: finer, floor: floor, judge: judge);
        var extension = (admitted ? AdmittedExtension : DeclinedExtension);

        _ = WriteLater(bytes: 0L, behind: Behind.Drop, write: () => KeepIfWritten(
            WriteEntry(PathOf(identity, key, extension), admitted, static (output, verdict) => output.WriteByte(value: ((byte)(verdict ? 1 : 0))), queued: true), identity, extension, key));
    }
    private bool HoldsEntry(UInt128 identity, UInt128 key, string extension) =>
        (EntrySetOf(identity, extension).Holds(key) ?? File.Exists(path: PathOf(identity, key, extension)));
    // The key of a verdict: the judge's code and the two geometries, floor first.
    private static UInt128 VerdictKeyOf(UInt128 judge, SdfMeshGeometry floor, SdfMeshGeometry finer) {
        Span<byte> key = stackalloc byte[50];

        BinaryPrimitives.WriteUInt128LittleEndian(destination: key, value: judge);
        BinaryPrimitives.WriteUInt128LittleEndian(destination: key[16..], value: floor.Hash);
        key[32] = ((byte)(floor.Dynamic ? 1 : 0));
        BinaryPrimitives.WriteUInt128LittleEndian(destination: key[33..], value: finer.Hash);
        key[49] = ((byte)(finer.Dynamic ? 1 : 0));

        return XxHash128.HashToUInt128(source: key);
    }

    internal bool MayHoldCheckpoint(UInt128 identity, SdfMeshGeometry geometry) => EntrySetOf(identity, CheckpointExtension).MayHold(KeyOf(identity, geometry));

    internal EntryRead OpenCheckpoint(UInt128 identity, SdfMeshGeometry geometry, RentedScope products) =>
        BeginRead(identity, geometry, new SdfMeshPlaneStorage(products), null, CheckpointExtension);

    internal void WriteCheckpoint(UInt128 identity, SdfMeshGeometry geometry, SdfMesh? mesh) {
        var (capacity, peak) = SdfMeshStoreCodec.PayloadSize(mesh, exact: true);
        KeepPayload(identity, KeyOf(identity, geometry), CheckpointExtension, capacity, peak, Behind.Inline, mesh,
            static (buffer, mesh, allocator, owner) => SdfMeshStoreCodec.EncodeExact(buffer, mesh, allocator, owner));
    }

    // Optional cache work buys its own bytes before copying. It must never wait on the worker that could free them.
    private SdfMeshStoreWorkspace CacheWorkspace => new(Account, TimeSpan.Zero);

    private void KeepPayload<T>(UInt128 identity, UInt128 key, string extension, int capacity, long peak,
        Behind behind, T state, Action<RentedMemoryStream, T, IAllocator?, IAllocationObserver> capture) where T : allows ref struct {
        var workspace = CacheWorkspace;
        var owner = workspace.CreateOwner("mesh-store-writes", MemoryAllowance.Authoring);
        RentedMemoryStream? payload = null;
        var transferred = false;
        try {
            if (!workspace.TryReserve(owner, peak)) {
                _ = Interlocked.Increment(ref m_droppedWrites);
                return;
            }
            payload = new RentedMemoryStream(capacity, owner, m_allocator);
            capture(payload, state, m_allocator, owner);
            owner.Narrow(owner.Bytes);
            transferred = WriteLater(owner.Bytes, behind, () => {
                using (owner)
                using (payload) {
                    var path = PathOf(identity, key, extension);
                    KeepIfWritten(WriteEntry(path, new SamplePayload(key, payload.Written),
                        static (output, entry) => SdfMeshStoreCodec.EncodePayload(output, entry.Key, entry.Samples), queued: true),
                        identity, extension, key);
                }
            });
        } catch (Exception exception) when (Refused(exception) || exception is HostMemoryRefusedException) {
            _ = Interlocked.Increment(ref m_droppedWrites);
        } finally {
            if (!transferred) {
                payload?.Dispose();
                owner.Dispose();
            }
        }
    }

    internal bool TryReadSamples(UInt128 identity, UInt128 key, int length, OwnedBuffer<byte> samples) {
        key = SampleKeyOf(identity, key);
        var path = PathOf(identity, key, SampleExtension);
        var workspace = CacheWorkspace;
        using var owner = workspace.CreateOwner(allowance: MemoryAllowance.Authoring, name: "mesh-bake-samples");
        using var entry = new OwnedBuffer<byte>(m_allocator, owner);
        try {
            if (!TryReadEntryBytes(entry, owner, path, in workspace)) { return false; }
            if (!SdfMeshStoreDecoder.TryPayload(entry.GetSpan(), key, out var compressed, out var storedLength, out _) || (storedLength != length)) {
                DeleteSamples(identity, key, path);
                return false;
            }
            // QueueSampleLoad already granted the entire output in the shared readback window.
            samples.Resize(length, clear: false, preserve: false);
            if (!SdfMeshStoreDecoder.TryInflate(compressed, samples.GetSpan())) {
                DeleteSamples(identity, key, path);
                return false;
            }
            Puck.Abstractions.CacheRetention.Stamp(path);
            return true;
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OutOfMemoryException) {
            // A file the listing named that is gone (evicted, or another World's set) is a miss like any other.
            Forget(identity, SampleExtension, key);
            return false;
        } catch (HostMemoryRefusedException) {
            // A read the host memory account has no room for is a miss; the entry stays known for a later probe.
            return false;
        }
    }

    // Keeps a lattice's samples, copied now while the caller's span lives, on the store's writer: `key` is the sample
    // input the probe asks by (SdfMeshPathBake.SampleInput), computed by the caller while it still holds the lattice's
    // request. A writer already holding MostPendingWriteBytes keeps nothing: a later bake samples that lattice again.
    internal void KeepSamples(UInt128 identity, ReadOnlySpan<byte> samples, UInt128 key) {
        if ((Interlocked.Read(location: ref m_pendingWriteBytes) + samples.Length) > MostPendingWriteBytes) {
            _ = Interlocked.Increment(location: ref m_droppedWrites);
            return;
        }

        KeepPayload<ReadOnlySpan<byte>>(identity, SampleKeyOf(identity, key), SampleExtension, samples.Length, samples.Length,
            Behind.Drop, samples, static (buffer, source, _, _) => buffer.Write(source));
    }

    /// <summary>Returns whether the store may hold a sample set under a sampling identity: false only when it knows the
    /// identity's directory holds none, which a store that has listed it, or found no directory, answers without reading
    /// a file.</summary>
    /// <param name="identity">The sampling stage's identity.</param>
    /// <returns><see langword="false"/> when no sample set of the identity is held.</returns>
    internal bool MayHoldSamples(UInt128 identity) => EntrySetOf(identity, SampleExtension).MayHoldAny;
    /// <summary>Returns whether the store may hold one sample set: false only when it has listed the identity's directory
    /// (or found none) and the set is not in it nor written since by this process. A set another World wrote after the
    /// listing reads as absent, and its lattice is sampled again; one the listing named that is gone reads as present,
    /// and its read misses.</summary>
    /// <param name="identity">The sampling stage's identity.</param>
    /// <param name="key">The sample input (<c>SdfMeshPathBake.SampleInput</c>).</param>
    /// <returns><see langword="false"/> when the set is known to be absent.</returns>
    internal bool MayHoldSamples(UInt128 identity, UInt128 key) => EntrySetOf(identity, SampleExtension).MayHold(SampleKeyOf(identity, key));

    // The entry keys this store knows, by identity and entry kind (a finished mesh's, a checkpoint's or a sample set's).
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(UInt128 Identity, string Extension, bool Package), EntrySet> m_entrySets = new();

    [OffPool(reason: OffPoolReason.Io)]
    private EntrySet EntrySetOf(UInt128 identity, string extension, bool package = false) {
        if (m_entrySets.TryGetValue((identity, extension, package), out var known)) { return known; }
        var set = new EntrySet();

        if (!m_entrySets.TryAdd((identity, extension, package), set)) { return m_entrySets[(identity, extension, package)]; }
        var directory = Path.Combine(RootOf(extension, package), SetNameOf(identity: identity));

        // A cold store has no directory, which one look settles; a directory is listed on the runtime's thread pool, as
        // I/O beside the job pool, and the set answers "may hold" until the listing stands.
        if (!System.IO.Directory.Exists(directory)) {
            set.Listed([]);
        } else {
            _ = ThreadPool.UnsafeQueueUserWorkItem(callBack: static state => state.Set.Listed(ListEntries(state.Directory, state.Extension)), preferLocal: false, state: (Set: set, Directory: directory, Extension: extension));
        }
        return set;
    }
    // Records an entry this process wrote in the known entries of its identity and kind, when they exist.
    private void KeepIfWritten(bool written, UInt128 identity, string extension, UInt128 key) {
        if (written) { m_entrySets.GetValueOrDefault((identity, extension, false))?.Add(key); }
    }
    // Records that an entry is gone or refused, so no start asks for it again.
    private void Forget(UInt128 identity, string extension, UInt128 key, bool package = false) =>
        m_entrySets.GetValueOrDefault((identity, extension, package))?.Remove(key);
    private static List<UInt128> ListEntries(string directory, string extension) {
        var keys = new List<UInt128>();

        try {
            foreach (var path in System.IO.Directory.EnumerateFiles(directory, "*" + extension)) {
                var name = Path.GetFileNameWithoutExtension(path.AsSpan());

                if ((name.Length == 32) && UInt128.TryParse(name, System.Globalization.NumberStyles.HexNumber, null, out var key)) { keys.Add(key); }
            }
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            // A directory that cannot be listed holds nothing this store knows of.
        }
        return keys;
    }
    private void DeleteSamples(UInt128 identity, UInt128 key, string path) {
        Forget(identity, SampleExtension, key);
        Delete(path);
    }
    // A sample set's file key: the sampling identity and the sample input, as a geometry's entry key is formed.
    private static UInt128 SampleKeyOf(UInt128 identity, UInt128 key) => KeyOf(identity, new SdfMeshGeometry(Dynamic: false, Hash: key));

    // The file keys of one identity's entries of one kind: those its directory held when listed, and those this process
    // wrote or deleted since. Until the listing stands, every entry may be held.
    private sealed class EntrySet {
        private readonly Lock m_gate = new();
        private readonly HashSet<UInt128> m_keys = [];
        private readonly HashSet<UInt128> m_removed = [];

        private bool m_listed;

        public bool MayHoldAny {
            get { lock (m_gate) { return (!m_listed || (m_keys.Count > 0)); } }
        }
        // The entries the set holds, or null until its listing stands.
        public int? Count {
            get { lock (m_gate) { return (m_listed ? m_keys.Count : null); } }
        }

        public bool MayHold(UInt128 key) {
            lock (m_gate) { return (m_listed ? m_keys.Contains(key) : !m_removed.Contains(key)); }
        }
        // Whether the set holds a key; null until the listing stands, when only the file system knows.
        public bool? Holds(UInt128 key) {
            lock (m_gate) { return (m_listed || m_removed.Contains(key) ? m_keys.Contains(key) : (m_keys.Contains(key) ? true : null)); }
        }
        public void Listed(List<UInt128> keys) {
            lock (m_gate) {
                foreach (var key in keys) {
                    if (!m_removed.Contains(key)) { _ = m_keys.Add(key); }
                }
                m_removed.Clear();
                m_listed = true;
            }
        }
        public void Add(UInt128 key) {
            lock (m_gate) {
                _ = m_keys.Add(key);
                _ = m_removed.Remove(key);
            }
        }
        public void Remove(UInt128 key) {
            lock (m_gate) {
                _ = m_keys.Remove(key);
                if (!m_listed) { _ = m_removed.Add(key); }
            }
        }
    }
    /// <summary>Records a bake's identity beside the entries: its parts and its code's members, written once
    /// (<see cref="IdentityExtension"/>) and stamped on each later record, so a later bake that misses can name what
    /// changed since (<see cref="ExplainMisses"/>). The most recent <see cref="RecordedIdentities"/> are kept. An identity
    /// that carries its value alone, or a write the file system refuses, records nothing.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <exception cref="ArgumentNullException"><paramref name="identity"/> is <see langword="null"/>.</exception>
    public void Record(SdfMeshBakeIdentity identity) {
        ArgumentNullException.ThrowIfNull(argument: identity);

        if (!identity.HasParts) { return; }

        var path = IdentityPathOf(value: identity.Value);

        if (File.Exists(path: path)) {
            Puck.Abstractions.CacheRetention.Stamp(path: path);
            return;
        }

        var text = new System.Text.StringBuilder();

        text.Append(value: IdentityFormat).Append(value: '\n');
        text.Append(value: "version ").Append(value: identity.EntryVersion).Append(value: '\n');
        text.Append(value: "code ").Append(value: identity.Code.ToString(format: "x32", provider: null)).Append(value: '\n');
        text.Append(value: "mask ").Append(value: identity.MaskKernel.ToString(format: "x32", provider: null)).Append(value: '\n');
        text.Append(value: "bake ").Append(value: identity.BakeKernel.ToString(format: "x32", provider: null)).Append(value: '\n');
        foreach (var (member, hash) in identity.Members) {
            text.Append(value: hash.ToString(format: "x32", provider: null)).Append(value: ' ').Append(value: member).Append(value: '\n');
        }
        if (!Quietly(action: () => Puck.Confinement.AtomicFile.WriteAllBytes(bytes: System.Text.Encoding.UTF8.GetBytes(s: text.ToString()), path: path))) { return; }
        _ = Puck.Abstractions.CacheRetention.Enforce(
            bound: Puck.Abstractions.CacheBound.Entries(maxEntries: RecordedIdentities),
            directory: Directory,
            inUse: path,
            isEntry: static name => name.EndsWith(comparisonType: StringComparison.Ordinal, value: IdentityExtension)
        );
    }
    /// <summary>Returns why a bake under an identity found no entry for some of its groups, in one line, and records the
    /// identity (<see cref="Record"/>). Under an identity the store recorded before, the groups' geometry is new to it, or
    /// its entries were evicted, and the line says how full the store is. Under a new identity, the line names the parts
    /// that differ from the nearest identity the store recorded (the one with the fewest parts changed, the most recently
    /// used among them): the entry version (<see cref="EntryVersion"/>), the mask or bake kernel's bytecode, or the code,
    /// with how many of its members changed in each assembly and the first of them by name.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <returns>The reason.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="identity"/> is <see langword="null"/>.</exception>
    public string ExplainMisses(SdfMeshBakeIdentity identity) {
        ArgumentNullException.ThrowIfNull(argument: identity);

        var value = identity.Value.ToString(format: "x32", provider: null);
        string reason;

        if (File.Exists(path: IdentityPathOf(value: identity.Value))) {
            // The set's own listing, which the store keeps as it reads and writes, answers without walking the store: a
            // bake restarts often while a world plays, and each start that misses asks.
            var own = EntrySetOf(identity: identity.Value, extension: Extension).Count;

            reason = own switch {
                null => $"identity {value} unchanged: geometry new to its set, which is still being listed",
                0 when Shortfall() is > 0 and var shortfall =>
                    $"identity {value} unchanged, no finished set and writes paused {shortfall}B below the volume reserve",
                0 => $"identity {value} unchanged: its set was evicted, or it never stored one (a store of {CapacityBytes} bytes that keeps its {RetainedSets} most recent sets whole)",
                _ => $"identity {value} unchanged: geometry new to its set of {own} entries (a store of {CapacityBytes} bytes that keeps its {RetainedSets} most recent sets whole)",
            };
        } else if (!identity.HasParts) {
            reason = $"identity {value} new, its parts unknown";
        } else if (NearestRecorded(identity: identity) is not { } nearest) {
            reason = $"identity {value} new: the store records no earlier identity";
        } else {
            var parts = new List<string>();

            if (nearest.Version != identity.EntryVersion) { parts.Add(item: $"the entry version ({nearest.Version} -> {identity.EntryVersion})"); }
            if (nearest.Mask != identity.MaskKernel) { parts.Add(item: "the mask kernel's bytecode"); }
            if (nearest.Bake != identity.BakeKernel) { parts.Add(item: "the bake kernel's bytecode"); }
            if (identity.Applied.Length > 0) { parts.Add(item: $"the code, by the hot-reload update {identity.Applied}"); }
            if (nearest.Code != identity.Code) {
                var changed = ChangedMembers(identity: identity, path: nearest.Path);

                if (nearest.Version != identity.EntryVersion) {
                    changed = [.. changed.Where(predicate: static member => !(member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SdfVm!Puck.SdfVm.SdfMeshStore.") || member.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.SdfVm!Puck.SdfVm.SdfMeshStoreCodec.")))];
                }
                if (changed.Count > 0) {
                    var byAssembly = changed.GroupBy(keySelector: static member => member[..Math.Max(val1: 0, val2: member.IndexOf(comparisonType: StringComparison.Ordinal, value: '!'))], comparer: StringComparer.Ordinal).Select(selector: static group => $"{group.Key} {group.Count()}");

                    parts.Add(item: $"the code, {changed.Count} member{((changed.Count == 1) ? string.Empty : "s")} ({string.Join(separator: ", ", values: byAssembly)}: {string.Join(separator: ", ", values: changed.Take(count: 3).Select(selector: static member => member[(member.IndexOf(comparisonType: StringComparison.Ordinal, value: '!') + 1)..].Split(separator: '`')[0]))}{((changed.Count > 3) ? ", ..." : string.Empty)})");
                }
            }
            reason = $"identity {value} new since {Path.GetFileNameWithoutExtension(path: nearest.Path)}: {string.Join(separator: "; ", values: parts)} changed";
        }

        Record(identity: identity);

        return reason;
    }

    /// <summary>The extension of a recorded identity's file (<see cref="Record"/>).</summary>
    public const string IdentityExtension = ".identity";
    /// <summary>The most recorded identities a store keeps, least recently used out.</summary>
    public const int RecordedIdentities = 64;

    // The first line of a recorded identity's file: its format.
    private const string IdentityFormat = "puck.mesh-identity.v1";

    private string IdentityPathOf(UInt128 value) => Path.Combine(path1: Directory, path2: (value.ToString(format: "x32", provider: null) + IdentityExtension));
    // The recorded identity other than this one with the fewest parts changed from it, the most recently used among them;
    // null when the store records none.
    private (string Path, string Version, UInt128 Code, UInt128 Mask, UInt128 Bake)? NearestRecorded(SdfMeshBakeIdentity identity) {
        if (!System.IO.Directory.Exists(path: Directory)) { return null; }

        var own = IdentityPathOf(value: identity.Value);
        (string Path, string Version, UInt128 Code, UInt128 Mask, UInt128 Bake)? nearest = null;
        var nearestChanged = int.MaxValue;
        var nearestUsed = DateTime.MinValue;

        foreach (var file in new DirectoryInfo(path: Directory).GetFiles(searchPattern: ("*" + IdentityExtension))) {
            if (string.Equals(a: file.FullName, b: own, comparisonType: StringComparison.OrdinalIgnoreCase) || (ReadParts(path: file.FullName) is not { } parts)) { continue; }

            var changed = (((((parts.Version != identity.EntryVersion) ? 1 : 0) + ((parts.Code != identity.Code) ? 1 : 0)) + ((parts.Mask != identity.MaskKernel) ? 1 : 0)) + ((parts.Bake != identity.BakeKernel) ? 1 : 0));

            if ((changed < nearestChanged) || ((changed == nearestChanged) && (file.LastWriteTimeUtc > nearestUsed))) {
                nearest = (file.FullName, parts.Version, parts.Code, parts.Mask, parts.Bake);
                nearestChanged = changed;
                nearestUsed = file.LastWriteTimeUtc;
            }
        }

        return nearest;
    }
    // A recorded identity's parts, from its file's first lines; null for a file of another format or none.
    private static (string Version, UInt128 Code, UInt128 Mask, UInt128 Bake)? ReadParts(string path) {
        string[] head = [];

        _ = Quietly(action: () => head = File.ReadLines(path: path).Take(count: 5).ToArray());

        return (((head.Length == 5) && (head[0] == IdentityFormat) && head[1].StartsWith(comparisonType: StringComparison.Ordinal, value: "version ") && (head[1].Length > "version ".Length) && TryPart(line: head[2], name: "code ", value: out var code) && TryPart(line: head[3], name: "mask ", value: out var mask) && TryPart(line: head[4], name: "bake ", value: out var bake)) ? (head[1]["version ".Length..], code, mask, bake) : null);
    }
    private static bool TryPart(string line, string name, out UInt128 value) {
        value = default;

        return (line.StartsWith(comparisonType: StringComparison.Ordinal, value: name) && UInt128.TryParse(s: line.AsSpan(start: name.Length), style: System.Globalization.NumberStyles.HexNumber, provider: null, result: out value));
    }
    // The code members an identity changed, added or removed against a recorded identity's file; every member when the
    // file is gone.
    private static IReadOnlyList<string> ChangedMembers(SdfMeshBakeIdentity identity, string path) {
        var earlier = new Dictionary<string, UInt128>(comparer: StringComparer.Ordinal);
        string[] lines = [];

        _ = Quietly(action: () => lines = File.ReadAllLines(path: path));
        foreach (var line in lines.Skip(count: 5)) {
            if ((line.Length > 33) && UInt128.TryParse(s: line.AsSpan(length: 32, start: 0), style: System.Globalization.NumberStyles.HexNumber, provider: null, result: out var hash)) { earlier[line[33..]] = hash; }
        }

        return SdfMeshBakeClosure.Changed(earlier: earlier, members: identity.Members);
    }
    // The key of an entry: the bake's identity and the geometry, its surface and frame.
    private static UInt128 KeyOf(UInt128 identity, SdfMeshGeometry geometry) {
        Span<byte> key = stackalloc byte[33];

        BinaryPrimitives.WriteUInt128LittleEndian(destination: key, value: identity);
        BinaryPrimitives.WriteUInt128LittleEndian(destination: key[16..], value: geometry.Hash);
        key[32] = ((byte)(geometry.Dynamic ? 1 : 0));

        return XxHash128.HashToUInt128(source: key);
    }
    // A finished mesh lives in its identity's set under Directory (the directory SetDirectoryOf names), an intermediate in
    // its stage identity's set under IntermediateDirectory.
    private string RootOf(string extension, bool package) =>
        package ? PackageDirectory! : (IsFinishedKind(extension) ? Directory : IntermediateDirectory);
    private string PathOf(UInt128 identity, UInt128 key, string extension = Extension, bool package = false) {
        Span<char> set = stackalloc char[32];
        Span<char> name = stackalloc char[32 + MaxExtensionLength];

        _ = identity.TryFormat(destination: set, charsWritten: out _, format: "x32", provider: null);
        _ = key.TryFormat(destination: name, charsWritten: out _, format: "x32", provider: null);
        extension.CopyTo(destination: name[32..]);

        return Path.Join(
            path1: RootOf(extension, package),
            path2: set,
            path3: name[..(32 + extension.Length)]);
    }
    // The longest extension an entry carries, which PathOf formats into a stack buffer.
    private const int MaxExtensionLength = 32;
    private readonly ref struct SamplePayload(UInt128 key, ReadOnlySpan<byte> samples) {
        public UInt128 Key { get; } = key;
        public ReadOnlySpan<byte> Samples { get; } = samples;
    }
    // A mesh entry's inputs.
    private readonly ref struct MeshPayload(UInt128 key, SdfMesh? mesh, int[] materials, IAllocator? allocator, IAllocationObserver? workspace) {
        public IAllocationObserver? Workspace { get; } = workspace;
        public IAllocator? Allocator { get; } = allocator;
        public UInt128 Key { get; } = key;
        public SdfMesh? Mesh { get; } = mesh;
        public int[] Materials { get; } = materials;
    }
    // Deletes a file the store owns, leaving one another World holds open for a later trim or refusal to remove.
    private static void Delete(string path) => _ = Quietly(action: () => File.Delete(path: path));
    // Runs a file-system action, or an entry's encode and write, answering whether it ran: one the file system refused,
    // or whose encode found no memory or overflowed an entry's counts, leaves the entry as it was, and a later bake
    // derives it again (the store is a cache).
    private static bool Quietly(Action action) {
        try {
            action();

            return true;
        } catch (Exception exception) when (Refused(exception: exception)) {
            return false;
        }
    }
    // The failures Quietly and WriteEntry answer as a refusal rather than throw.
    private static bool Refused(Exception exception) => (exception is IOException or UnauthorizedAccessException or OutOfMemoryException or OverflowException);
}

/// <summary>
/// How a store read gets the scratch it reads and expands an entry in: the account it is reserved in before it is
/// allocated, and how long the read waits for room (<see cref="MemoryAccount.Owner.TryReserveWithin"/>). A read that is
/// not admitted declines the entry, which stays in the store.
/// </summary>
/// <param name="Account">The account.</param>
/// <param name="Patience">The longest wait for room.</param>
internal readonly record struct SdfMeshStoreWorkspace(MemoryAccount Account, TimeSpan Patience) {
    /// <summary>Gets the process account at the default patience.</summary>
    public static SdfMeshStoreWorkspace Shared => new(Account: MemoryAccount.Shared, Patience: SdfMeshStore.DefaultWorkspacePatience);

    /// <summary>Creates the owner one read's scratch is counted under.</summary>
    /// <param name="name">The owner's name.</param>
    /// <param name="allowance">The allowance the read draws on: play for a read a player's boot makes, authoring for one
    /// only a bake makes.</param>
    /// <returns>The owner.</returns>
    public MemoryAccount.Owner CreateOwner(string name, MemoryAllowance allowance = MemoryAllowance.Play) => Account.CreateOwner(allowance: allowance, memoryClass: MemoryClass.Workspace, name: name);
    /// <summary>Reserves a read's scratch before it is allocated (<see cref="MemoryAccount.Owner.TryReserveWithin"/>):
    /// a play read is admitted when the host pool has room, or alone while no other owner holds a promise; a bake's read
    /// takes a slot of the authoring pool; and otherwise either waits for room no longer than the patience.</summary>
    /// <param name="owner">The read's owner.</param>
    /// <param name="bytes">The scratch's bytes.</param>
    /// <returns><see langword="false"/> when the read does without.</returns>
    public bool TryReserve(MemoryAccount.Owner owner, long bytes) =>
        owner.TryReserveWithin(patience: Patience, peak: bytes, reason: new Puck.Abstractions.Waiting.WaitReason(Subsystem: "mesh store", WaitsFor: "room in the memory account for a read's workspace"));
}

// A refused read needs the entry and its expanded bytes together. Once the decoder knows the
// shape, a destination refusal also names the native planes that must coexist with that scratch.
internal readonly record struct SdfMeshReadShortfall(long Workspace, long Destination);
