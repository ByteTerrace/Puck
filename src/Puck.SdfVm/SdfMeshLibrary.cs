using Puck.Abstractions;
using Puck.Abstractions.Counting;
using System.Collections.Concurrent;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;
using Puck.Assets;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

/// <summary>
/// The baked meshes every residency that holds the library shares, by the geometry each was baked from
/// (<see cref="SdfMeshGeometryBuilder"/>) and the identity of the bake that meshed it
/// (<see cref="SdfMeshStore.IdentityOf"/>), so a body that crosses into another world takes the mesh its first world baked
/// instead of baking it again, and a bake whose identity moved (an edit to its code or kernels) never takes a mesh an
/// earlier identity baked. A program numbers its palette as its emitters register materials, so one body's shapes
/// carry other material ids in another world's program; the geometry names each material by its place among the group's
/// own materials, and a mesh taken into a program whose group carries other ids has its triangle materials renumbered by
/// place.
/// <para>A library over a store (<see cref="Disk"/>) keeps what it bakes between runs: every mesh it stores is written
/// there under its bake's identity, and a bake takes a geometry the store holds from disk (<see cref="TryLoad"/>) instead
/// of baking it again.</para>
/// <para>The library retains meshes within <see cref="ByteBudget"/>, measured as the storage each retained mesh is
/// charged to the process account (<see cref="SdfMesh.StorageBytes"/>), evicting the oldest first. Its members are
/// thread-safe: a group's mesh lands from the thread pool.</para>
/// </summary>
/// <param name="store">The store the library keeps its meshes in between runs, or <see langword="null"/> to keep them for
/// the run alone.</param>
/// <param name="byteBudget">The retained byte budget, or null for the machine-derived default.</param>
/// <param name="allocator">The host allocator for published payloads; null keeps an offline library managed.</param>
/// <param name="surfaceOnly">Keep merged surfaces for offline consumers that use no coarser levels. Requires a memory-only library.</param>
/// <param name="account">Host storage account for a memory-only library. A disk-backed library uses its store's account.</param>
public sealed class SdfMeshLibrary(SdfMeshStore? store = null, long? byteBudget = null, IAllocator? allocator = null, bool surfaceOnly = false, MemoryAccount? account = null) : IDisposable {
    /// <summary>Gets the maximum retained bytes; live residencies retain their own in-use meshes independently.</summary>
    public long ByteBudget => Math.Max(val1: 0, val2: Math.Min(val1: (byteBudget ?? Account.CacheBudget), val2: (Account.Read().Budget / 16)));

    /// <summary>Gets the allocator supplied by the host, or null for a managed-only offline library.</summary>
    public IAllocator? Allocator { get; } = allocator;

    /// <summary>Gets the host account for the library and its residencies. Defaults to the process account.</summary>
    public MemoryAccount Account => Disk?.Account ?? account ?? MemoryAccount.Shared;

    private bool m_listening;

    /// <summary>Gets the storage bytes of the meshes the library retains.</summary>
    public long RetainedBytes { get { lock (m_gate) { return m_held.Weight; } } }

    private readonly Lock m_gate = new();
    // The geometries held, least recently taken first, each weighed by the storage of the meshes it holds. Every use is
    // under m_gate; an entry leaving it, by budget or removal, runs Release.
    private readonly ContentAddressedLruCache<(UInt128 Identity, SdfMeshGeometry Geometry), Held> m_held = new(
        capacity: int.MaxValue,
        getWeight: static held => held.Bytes,
        onEvicted: static held => held.Library.Release(held: held)
    );
    // The geometry the latest mesh of each dynamic form was held under, by bake identity (TryTakeForm).
    private readonly Dictionary<(UInt128 Identity, UInt128 Form), SdfMeshGeometry> m_forms = [];
    // The forms of m_forms each held geometry is the latest of, so Release drops them without scanning every form.
    private readonly Dictionary<(UInt128 Identity, SdfMeshGeometry Geometry), HashSet<UInt128>> m_formsOf = [];
    // Groups sharing geometry also share its disk decode (SharedRead); the variants below hold only material renumberings.
    private readonly ConcurrentDictionary<(UInt128 Identity, SdfMeshGeometry Geometry), SharedRead> m_reads = new();

    /// <summary>Gets the store the library keeps its meshes in between runs, or <see langword="null"/>.</summary>
    public SdfMeshStore? Disk { get; } = surfaceOnly && (store is not null)
        ? throw new ArgumentException("A surface-only library must be memory-only.", nameof(store))
        : store;

    internal bool SurfaceOnly { get; } = surfaceOnly;

    // The trace judge's verdicts every bake holding the library reads and gives, by bake identity and the two
    // geometries: a verdict is a function of the two meshes and the judge alone, so a floor one residency judged is
    // judged for every other, and the store keeps it between runs.
    private readonly ConcurrentDictionary<(UInt128 Identity, SdfMeshGeometry Floor, SdfMeshGeometry Finer, float Reach), bool> m_verdicts = new();

    /// <summary>Returns the trace judge's verdict on a floor and a finer mesh of one group, where a bake holding the
    /// library gave it in this run or the store kept it from an earlier one.</summary>
    /// <param name="identity">The identity of the bake that meshed both meshes.</param>
    /// <param name="floor">The floor's geometry.</param>
    /// <param name="finer">The finer mesh's geometry.</param>
    /// <param name="reach">The coverage tolerance in mesh units.</param>
    /// <returns>Whether the floor was admitted, or <see langword="null"/> when no verdict on the pair is known.</returns>
    /// <remarks>Reads the judge's code identity (<see cref="SdfMeshTraceJudge.CodeIdentity"/>), whose first read walks
    /// the running build's modules: call it off the frame's thread.</remarks>
    internal bool? TraceVerdict(UInt128 identity, SdfMeshGeometry floor, SdfMeshGeometry finer, float reach) {
        if (m_verdicts.TryGetValue(key: (identity, floor, finer, reach), value: out var known)) { return known; }
        if (Disk?.TraceVerdict(finer: finer, floor: floor, identity: identity, judge: JudgeAt(reach)) is not { } kept) { return null; }
        _ = m_verdicts.TryAdd(key: (identity, floor, finer, reach), value: kept);

        return kept;
    }
    /// <summary>Keeps the trace judge's verdict on a floor and a finer mesh for every bake holding the library, and in
    /// <see cref="Disk"/> between runs.</summary>
    /// <param name="identity">The identity of the bake that meshed both meshes.</param>
    /// <param name="floor">The floor's geometry.</param>
    /// <param name="finer">The finer mesh's geometry.</param>
    /// <param name="reach">The coverage tolerance in mesh units.</param>
    /// <param name="admitted">The verdict.</param>
    internal void KeepTraceVerdict(UInt128 identity, SdfMeshGeometry floor, SdfMeshGeometry finer, float reach, bool admitted) {
        if (m_verdicts.TryAdd(key: (identity, floor, finer, reach), value: admitted)) { Disk?.KeepTraceVerdict(admitted: admitted, finer: finer, floor: floor, identity: identity, judge: JudgeAt(reach)); }
    }
    // The same geometry can stand in for probes but miss the display tolerance.
    private static UInt128 JudgeAt(float reach) => SdfMeshTraceJudge.CodeIdentity ^ BitConverter.SingleToUInt32Bits(reach);

    /// <summary>Gets the counts of the groups planned again as a frame input moved (<see cref="SdfMeshInputs"/>) every bake
    /// holding the library counts into, so one source reads a presentation's residencies together.</summary>
    public WorkCounterSet Inputs { get; } = SdfMeshInputs.Counters();
    /// <summary>Gets the skinned meshes' counts (<see cref="SdfMeshSkin"/>) every bake holding the library counts into:
    /// each skinned mesh a group starts drawing, and its vertices by vertex-stage path.</summary>
    public WorkCounterSet Skins { get; } = SdfMeshSkin.Counters();
    /// <summary>Gets the counts of the groups that waited on a bake of their geometry another group already ran
    /// (<see cref="SdfMeshBakeShare"/>) every bake holding the library counts into: the groups joined, those that took
    /// the leader's mesh, the samples that saved, and those whose leader left them to start again.</summary>
    public WorkCounterSet Shares { get; } = SdfMeshBakeShare.Counters();
    /// <summary>Gets what every bake holding the library does about a rung its store lacks
    /// (<see cref="SdfMeshCachePolicy"/>); <see cref="SdfMeshCachePolicy.Demand"/> unless the host says otherwise.</summary>
    public SdfMeshCachePolicy Policy { get; init; }
    /// <summary>Gets the engine's job pool every bake holding the library runs its stages, its lattices' answers and its
    /// floor judgements on (<see cref="SdfMeshPathBake"/>), and its published meshes' restores from the store run on: the
    /// host's composed pool. <see langword="null"/> runs them on
    /// the process's offline pool, made the first time a bake asks for it, for a bake no host composed (a tool's, a
    /// law's).</summary>
    public JobPool? Jobs { get; init; }
    /// <summary>Gets the counts of what the bakes holding the library asked of its cache beyond a hit
    /// (<see cref="SdfMeshCache"/>): the lattices dispatched, the shapes baked, and the rungs missed, retried and
    /// filled.</summary>
    public WorkCounterSet Cache { get; } = SdfMeshCache.Counters();

    /// <summary>Returns whether the library or its store holds a geometry's mesh, or its empty result, under a bake's
    /// identity, as <see cref="SdfMeshStore.Holds"/> answers for the store: with no file read once the identity's
    /// entries are listed. A <see cref="SdfMeshCachePolicy.Ladder"/> or <see cref="SdfMeshCachePolicy.Stored"/> bake
    /// decides what to bake or draw from it.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <param name="geometry">The geometry.</param>
    /// <returns><see langword="true"/> when a take or a load of the geometry would find it.</returns>
    public bool Holds(UInt128 identity, SdfMeshGeometry geometry) => (HoldsAny(geometry: geometry, identity: identity) || (Disk?.Holds(geometry: geometry, identity: identity) ?? false));
    /// <summary>Returns the geometry a dynamic form's latest mesh is also stored under (<see cref="Store"/>), so a later
    /// run takes the mesh of the form at whatever pose its other slots stand in, as <see cref="TryTakeForm(UInt128, int[], out SdfMesh?, UInt128)"/> takes one
    /// this run holds.</summary>
    /// <param name="form">The form (<see cref="SdfMeshGeometryBuilder.Form"/>).</param>
    /// <returns>The geometry the store keys the form's mesh by.</returns>
    public static SdfMeshGeometry FormGeometry(UInt128 form) => new(Dynamic: true, Hash: form);
    /// <summary>Returns whether the library holds a mesh of a dynamic form, baked at any pose, or its store holds one
    /// (<see cref="FormGeometry"/>).</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <param name="form">The form.</param>
    /// <returns><see langword="true"/> when a group of the form would take or load a mesh.</returns>
    public bool HoldsForm(UInt128 identity, UInt128 form) {
        lock (m_gate) {
            if (m_forms.TryGetValue(key: (identity, form), value: out var latest) && HoldsAny(geometry: latest, identity: identity)) { return true; }
        }

        return (Disk?.Holds(geometry: FormGeometry(form: form), identity: identity) ?? false);
    }

    // The bake running each geometry under a bake identity, which a group of any bake holding the library waits on rather
    // than bake it again (Share). Under m_gate, which is also the one gate a share is joined, left and resolved under.
    // An entry remains until the leader resolves it and returns its queued work, even if every waiter leaves.
    private readonly Dictionary<(UInt128 Identity, SdfMeshGeometry Geometry), SdfMeshBakeShare> m_baking = [];

    /// <summary>Returns the bake of a geometry a group waits on, joining it, or opens one the group leads when no bake of
    /// the geometry runs under the identity: the one door a group starting a bake passes, so two residencies that plan
    /// the same geometry before either lands it bake it once. A geometry the library came to hold since the group last
    /// asked (a leader landed between) answers a share already resolved, which the group takes from at once.</summary>
    /// <param name="identity">The bake identity the group bakes under.</param>
    /// <param name="geometry">The group's sealed geometry.</param>
    /// <param name="bake">The group's bake.</param>
    /// <param name="group">The group.</param>
    /// <param name="waiter">The group's place among the share's waiters when it joins a running or landed bake, or
    /// <see langword="null"/> when it leads the share returned.</param>
    /// <param name="landed">Whether the share returned has already landed, so no leader hands the group back.</param>
    /// <returns>The share the group waits on or leads.</returns>
    internal SdfMeshBakeShare Share(UInt128 identity, SdfMeshGeometry geometry, SdfMeshPathBake bake, object group, out SdfMeshBakeShare.Waiter? waiter, out bool landed) {
        lock (m_gate) {
            landed = false;
            if (m_baking.TryGetValue(key: (identity, geometry), value: out var running)) {
                waiter = new SdfMeshBakeShare.Waiter(bake: bake, group: group);
                running.Waiters.Add(item: waiter);
                running.Recount();
                return running;
            }
            if (m_held.Contains(hash: (identity, geometry)) || Revive(key: (identity, geometry))) {
                waiter = new SdfMeshBakeShare.Waiter(bake: bake, group: group);
                landed = true;
                return new SdfMeshBakeShare(bake: bake, geometry: geometry, identity: identity) { Resolved = true };
            }

            var share = new SdfMeshBakeShare(bake: bake, geometry: geometry, identity: identity);

            m_baking.Add(key: (identity, geometry), value: share);
            waiter = null;
            return share;
        }
    }
    /// <summary>Resolves a share whose leader is done or retired: no group joins it after this, and every group that
    /// waited is handed back to take the leader's mesh from the library or start the geometry again.</summary>
    /// <param name="share">The share.</param>
    /// <param name="samples">The samples the leader dispatched for the geometry.</param>
    /// <param name="outcome">The attempt's CPU outcome.</param>
    /// <param name="roomPeak">The host room the leader's product was refused for, which each waiter then waits for, or
    /// zero.</param>
    /// <returns>The groups that waited, each exactly once; empty for a share resolved before.</returns>
    internal SdfMeshBakeShare.Waiter[] Resolve(SdfMeshBakeShare share, long samples, SdfProductOutcome outcome, long roomPeak) {
        lock (m_gate) {
            if (share.Resolved) { return []; }
            share.Resolved = true;
            share.Samples = samples;
            share.Outcome = outcome;
            share.RoomPeak = roomPeak;
            Unlist(share: share);

            var waiters = share.Waiters.ToArray();

            share.Waiters.Clear();
            share.Recount();
            return waiters;
        }
    }
    /// <summary>Removes a retired waiting group from the running attempt.</summary>
    /// <param name="share">The share.</param>
    /// <param name="waiter">The group's place among its waiters.</param>
    internal void Leave(SdfMeshBakeShare share, SdfMeshBakeShare.Waiter waiter) {
        lock (m_gate) {
            _ = share.Waiters.Remove(item: waiter);
            share.Recount();
        }
    }
    /// <summary>Returns the highest priority a share's waiters were last measured at, which its leader ranks by when that
    /// is higher than its own.</summary>
    /// <param name="share">The share.</param>
    /// <returns>The highest priority and whether any consumer still lacks coverage.</returns>
    internal (float Priority, bool Minimum) MostWanted(SdfMeshBakeShare share) {
        if (!share.HasWaiters) { return default; }
        lock (m_gate) {
            var most = 0f;
            var minimum = false;
            foreach (var waiter in share.Waiters) {
                most = MathF.Max(most, waiter.Priority);
                minimum |= waiter.NeedsCoverage;
            }
            return (most, minimum);
        }
    }
    // Removes a share from the registry while it is the one listed for its geometry, under the gate.
    private void Unlist(SdfMeshBakeShare share) {
        var key = (share.Identity, share.Geometry);

        if (m_baking.TryGetValue(key: key, value: out var listed) && ReferenceEquals(objA: listed, objB: share)) { _ = m_baking.Remove(key: key); }
    }

    /// <summary>Gets how many geometries the library holds.</summary>
    public int Count {
        get {
            lock (m_gate) { return m_held.Count; }
        }
    }

    /// <summary>Stores a group's mesh, baked from its geometry, with the material ids its group's shapes carry in the order
    /// the geometry numbers them, and writes it to <see cref="Disk"/> under the bake's identity; a geometry already held
    /// keeps its mesh.</summary>
    /// <param name="geometry">The geometry the mesh was baked from.</param>
    /// <param name="mesh">The mesh, whose triangle materials are ids of <paramref name="materials"/> or ids no shape of the
    /// group carries.</param>
    /// <param name="materials">The group's material ids, by their place in the geometry.</param>
    /// <param name="identity">The identity of the bake that meshed it (<see cref="SdfMeshStore.IdentityOf"/>).</param>
    /// <param name="workspace">The bake's owner for temporary encoding planes.</param>
    /// <param name="form">The form of the dynamic group the mesh was baked for (<see cref="SdfMeshGeometryBuilder.Form"/>),
    /// which <see cref="TryTakeForm(UInt128, int[], out SdfMesh?, UInt128)"/> then answers with it, or <see langword="null"/> for a group in world space.</param>
    /// <exception cref="ArgumentNullException"><paramref name="mesh"/> or <paramref name="materials"/> is
    /// <see langword="null"/>.</exception>
    /// <returns>An owned mesh claim. The caller releases it after its last borrowed view ends.</returns>
    /// <remarks>Every published mesh holds what its vertex grid decodes (positions coded on the grid, normals through
    /// their octahedral words, <see cref="SdfMeshVertexGrid"/>), which is what the store's entry holds and the mesh region
    /// draws, so a mesh baked in this run draws what a later run loads. A library with a native allocator and a store
    /// can let a written mesh's normals and coarser levels go and restore them from the entry
    /// (<see cref="SdfMesh.DescribeRestores"/>); the entry is written from the baked mesh and not read back. A mesh whose
    /// write the store refuses keeps them.</remarks>
    public SdfMesh Store(SdfMeshGeometry geometry, SdfMesh mesh, int[] materials, UInt128 identity = default, UInt128? form = null, IAllocationObserver? workspace = null) {
        ArgumentNullException.ThrowIfNull(argument: mesh);
        ArgumentNullException.ThrowIfNull(argument: materials);

        if (Allocator is not null && TryTake(geometry: geometry, identity: identity, materials: materials, mesh: out var existing)) {
            if (form is { } latest) { lock (m_gate) { SetForm(form: latest, geometry: geometry, identity: identity); } }
            return existing;
        }

        // Native storage needs a successful write before it may release its
        // planes. A refused write keeps them and is counted once, with no
        // second attempt against the same volume reading after Hold.
        var attempted = Allocator is not null && Disk is not null && !HoldsAny(geometry, identity);
        var written = attempted && Disk!.Write(geometry: geometry, identity: identity, materials: materials, workspace: workspace, mesh: mesh);

        // A published mesh restores its parts from its identity's set, which this process pins (a lease the store could not
        // open leaves a restore that misses to bake the group again).
        if (written) {
            _ = Disk!.Hold(identity: identity);
            // A dynamic group's geometry holds its other slots' poses, which no later run stands in again: its mesh is
            // stored under its form too, the latest replacing the one before.
            if ((form is { } shapes) && (FormGeometry(form: shapes) != geometry)) { _ = Disk.Write(geometry: FormGeometry(form: shapes), identity: identity, materials: materials, workspace: workspace, mesh: mesh); }
        }

        var owned = (written
            ? mesh.NativeCopy(Allocator, Account, restore: (this, identity, geometry, materials))
            : CopyUnstored(mesh));

        try {
            if (Hold(form: form, geometry: geometry, identity: identity, materials: materials, mesh: owned)) {
                if (!attempted) { _ = Disk?.Write(geometry: geometry, identity: identity, materials: materials, workspace: workspace, mesh: owned); }
            } else if (Allocator is not null && TryTake(geometry: geometry, identity: identity, materials: materials, mesh: out var winner)) {
                owned.Release();
                return winner;
            }
            return owned;
        } catch { owned.Release(); throw; }
    }

    // A caller-owned copy without a disk entry or a library claim.
    internal SdfMesh CopyUnstored(SdfMesh mesh) => mesh.NativeCopy(Allocator, Account);

    private bool HoldsAny(SdfMeshGeometry geometry, UInt128 identity) {
        lock (m_gate) { return (m_held.Contains(hash: (identity, geometry)) || Revive(key: (identity, geometry))); }
    }

    /// <summary>Takes the latest mesh the library holds of a dynamic group's form, baked at whatever pose its other slots
    /// stood in (<see cref="SdfMeshGeometryBuilder.Form"/>): the same shapes, which the mesh's skin carries through each
    /// member's slot (<see cref="SdfMesh.Members"/>), renumbered for the taking group's materials as
    /// <see cref="TryTake(SdfMeshGeometry, int[], out SdfMesh?, UInt128)"/> renumbers. A body crossing into another world mid-stride takes the mesh its other pose
    /// baked.</summary>
    /// <param name="form">The form.</param>
    /// <param name="materials">The taking group's material ids, by their place in the geometry.</param>
    /// <param name="mesh">The mesh, when this returns <see langword="true"/>.</param>
    /// <param name="identity">The taking bake's identity; only a mesh baked under it is taken.</param>
    /// <returns><see langword="true"/> when the library holds a mesh of the form.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="materials"/> is <see langword="null"/>.</exception>
    public bool TryTakeForm(UInt128 form, int[] materials, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfMesh? mesh, UInt128 identity = default) =>
        TryTakeForm(form: form, identity: identity, materials: materials, mesh: out mesh, refused: out _);
    // As the public TryTakeForm, also answering the refusal of a renumbered copy the account had no room for (TryTake).
    internal bool TryTakeForm(UInt128 form, int[] materials, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfMesh? mesh, out HostMemoryRefusedException? refused, UInt128 identity = default) {
        ArgumentNullException.ThrowIfNull(argument: materials);

        SdfMeshGeometry geometry;

        refused = null;
        lock (m_gate) {
            if (!m_forms.TryGetValue(key: (identity, form), value: out geometry)) {
                mesh = null;
                return false;
            }
        }

        return TryTake(geometry: geometry, identity: identity, materials: materials, mesh: out mesh, refused: out refused);
    }
    /// <summary>Records that a geometry's bake found no surface, so a later group of it under the same bake identity, in
    /// another program or residency, finishes with no mesh rather than baking again.</summary>
    /// <param name="geometry">The geometry that meshed nothing.</param>
    /// <param name="identity">The identity of the bake that found no surface.</param>
    /// <param name="persist">Whether the empty result is also written to <see cref="Disk"/> under
    /// <paramref name="identity"/>, to be kept between runs.</param>
    public void StoreEmpty(SdfMeshGeometry geometry, UInt128 identity = default, bool persist = false) {
        lock (m_gate) {
            if (HoldsAny(geometry: geometry, identity: identity)) { return; }

            Admit(held: new Held(geometry: geometry, identity: identity, library: this, variants: []));
        }
        if (persist) { _ = Disk?.Write(geometry: geometry, identity: identity, materials: [], mesh: null); }
    }
    /// <summary>Returns whether a geometry's bake under an identity found no surface (<see cref="StoreEmpty"/>).</summary>
    /// <param name="geometry">The geometry.</param>
    /// <param name="identity">The bake's identity.</param>
    /// <returns><see langword="true"/> when the library holds the geometry as one that meshes nothing.</returns>
    public bool HoldsEmpty(SdfMeshGeometry geometry, UInt128 identity = default) {
        lock (m_gate) { return (m_held.TryPeek(hash: (identity, geometry), value: out var held) && (held.Variants.Count == 0)); }
    }
    /// <summary>Returns whether <see cref="Disk"/> may hold a geometry's mesh under a bake's identity, as
    /// <see cref="SdfMeshStore.MayHold"/> answers it: from the store's known entries, with no file read.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <param name="geometry">The geometry.</param>
    /// <returns><see langword="false"/> when the store is known to hold no entry for it.</returns>
    public bool MayHold(UInt128 identity, SdfMeshGeometry geometry) => (Disk?.MayHold(geometry: geometry, identity: identity) ?? false);
    /// <summary>Takes a geometry's mesh from <see cref="Disk"/> for a group whose shapes carry <paramref name="materials"/>,
    /// holding it for the run as <see cref="Store"/> would, then taking it as <see cref="TryTake(SdfMeshGeometry, int[], out SdfMesh?, UInt128)"/> does. Groups share
    /// one decode per identity and geometry until the library empties; a failed read is retried next time.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <param name="geometry">The geometry.</param>
    /// <param name="materials">The taking group's material ids, by their place in the geometry.</param>
    /// <param name="mesh">The mesh, or null for a sound entry whose bake found no surface.</param>
    /// <param name="refusal">Why the store refused the entry it held, or <see langword="null"/>.</param>
    /// <param name="form">The form of the dynamic group loading it, as <see cref="Store"/> takes it, or
    /// <see langword="null"/>.</param>
    /// <param name="declined">Whether the store holds a sound entry the read did not take because the account had no
    /// room for its workspace or native planes. A later read may take it.</param>
    /// <returns><see langword="true"/> when the store held a sound entry.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="materials"/> is <see langword="null"/>.</exception>
    /// <remarks>Runs the resumable load (<see cref="BeginLoad"/>) to its end on the calling thread, waiting for another
    /// group's turn at a shared read.</remarks>
    public bool TryLoad(UInt128 identity, SdfMeshGeometry geometry, int[] materials, out SdfMesh? mesh, out string? refusal, out bool declined, UInt128? form = null) {
        using var load = BeginLoad(form: form, geometry: geometry, identity: identity, materials: materials);

        while (!load.Advance(budget: WorkBudget.Unbounded)) { }
        mesh = load.Mesh;
        refusal = load.Refusal;
        declined = load.Declined;
        return load.Found;
    }
    /// <summary>Begins taking a geometry's mesh from <see cref="Disk"/> as <see cref="TryLoad"/> takes it, as resumable
    /// work (<see cref="Load"/>) the caller advances a bounded step at a time and disposes: a bake's load spread over a
    /// job's units. Nothing is read until its first <see cref="Load.Advance"/>.</summary>
    /// <param name="identity">The bake's identity.</param>
    /// <param name="geometry">The geometry.</param>
    /// <param name="materials">The taking group's material ids, by their place in the geometry.</param>
    /// <param name="form">The form of the dynamic group loading it, as <see cref="Store"/> takes it, or
    /// <see langword="null"/>.</param>
    /// <returns>The load.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="materials"/> is <see langword="null"/>.</exception>
    internal Load BeginLoad(UInt128 identity, SdfMeshGeometry geometry, int[] materials, UInt128? form = null) {
        ArgumentNullException.ThrowIfNull(argument: materials);

        return new Load(form: form, geometry: geometry, identity: identity, library: this, materials: materials);
    }

    /// <summary>
    /// A load of a geometry's mesh from <see cref="Disk"/> (<see cref="TryLoad"/>) as resumable work
    /// (<see cref="IResumableWork"/>). Its first step serves a geometry the library already holds from memory; otherwise it
    /// shares the store read every group of the geometry and identity shares until one takes what it made (the decode is
    /// shared until the library evicts it, and the store is read again only for a geometry it does not hold), advancing that
    /// read whenever it holds the read's turn (<see cref="SdfMeshStore.EntryRead"/>, whose resume points are its own), then
    /// takes the mesh as <see cref="TryLoad"/> does. A load that finds another group's load advancing the shared read answers
    /// that more remains under a bounded budget (<see cref="Contended"/>), never waiting, and waits for that turn to end only
    /// under <see cref="WorkBudget.Unbounded"/>.
    /// <para>Once it has ended (<see cref="Ended"/>) its results are <see cref="TryLoad"/>'s outputs: <see cref="Found"/> its
    /// answer, <see cref="Mesh"/> (an owned claim the caller releases), <see cref="Refusal"/> and <see cref="Declined"/>.
    /// An exception the shared read met is thrown by the <see cref="Advance"/> of every load that shares it, which then
    /// ends. Disposing a load before its end lets go of its share: the last load to let go of a read that has not ended
    /// ends it, releasing its scratch and abandoning its storage. Calls never overlap; consecutive ones may run on different
    /// threads.</para>
    /// </summary>
    internal sealed class Load : IResumableWork, IDisposable {
        private readonly SdfMeshLibrary m_library;
        private readonly UInt128 m_identity;
        private readonly SdfMeshGeometry m_geometry;
        private readonly int[] m_materials;
        private readonly UInt128? m_form;
        // Whether the first step ran, and the shared read the load takes its mesh from.
        private bool m_started;
        private SharedRead? m_shared;

        internal Load(SdfMeshLibrary library, UInt128 identity, SdfMeshGeometry geometry, int[] materials, UInt128? form) {
            m_library = library;
            m_identity = identity;
            m_geometry = geometry;
            m_materials = materials;
            m_form = form;
        }

        /// <summary>Gets whether the load has ended.</summary>
        public bool Ended { get; private set; }
        /// <summary>Gets whether the store held a sound entry: <see cref="TryLoad"/>'s answer.</summary>
        public bool Found { get; private set; }
        /// <summary>Gets the mesh, or <see langword="null"/> for a sound entry whose bake found no surface or a load that
        /// found none.</summary>
        public SdfMesh? Mesh { get; private set; }
        /// <summary>Gets why the store refused the entry it held, or <see langword="null"/>.</summary>
        public string? Refusal { get; private set; }
        /// <summary>Gets whether the account refused the entry's workspace or native planes.
        /// A later load can take the same entry.</summary>
        public bool Declined { get; private set; }
        internal SdfMeshReadShortfall Shortfall { get; private set; }
        /// <summary>Gets whether the last <see cref="Advance"/> returned, its budget unspent, because another group's load
        /// held the shared read's turn: a caller may resume it once that load's unit has ended.</summary>
        public bool Contended { get; private set; }

        internal bool Park(Action available) => Contended && m_shared is { } shared && shared.Park(available);

        /// <inheritdoc/>
        public bool Advance(WorkBudget budget) {
            if (Ended) { return true; }
            Contended = false;
            if (!m_started) {
                m_started = true;
                if (Served()) { return true; }
            }
            while (true) {
                var shared = Share();
                StoredMesh? made;

                try {
                    made = shared.Advance(budget: budget, contended: out var contended);
                    Contended = contended;
                } catch {
                    LetGo(taken: true);
                    Ended = true;
                    throw;
                }
                if (made is null) { return false; }
                try {
                    if (Took(made: made)) { return true; }
                } catch {
                    Ended = true;
                    throw;
                } finally {
                    LetGo(taken: true);
                }
                if (budget.Spent) { return false; }
            }
        }
        /// <summary>Lets go of the load's share of a read it has not taken; the load ends unfound.</summary>
        public void Dispose() {
            if (Ended) { return; }
            LetGo(taken: false);
            Ended = true;
        }

        // The first step: a load with no store finds nothing, and a geometry the library holds under this identity is served
        // from memory. True once the load has ended.
        private bool Served() {
            if (m_library.Disk is null) { return End(found: false); }
            if (m_library.HoldsEmpty(geometry: m_geometry, identity: m_identity)) { return End(found: true); }
            if (!m_library.TryTake(geometry: m_geometry, identity: m_identity, materials: m_materials, mesh: out var held)) { return false; }
            Mesh = held;
            HoldForm();
            return End(found: true);
        }
        // The read the load shares: the one the library has under way for the geometry and identity, or one begun for this
        // load. A read its last load let go of as this one found it is forgotten, and another is begun.
        private SharedRead Share() {
            while (m_shared is null) {
                var shared = m_library.m_reads.GetOrAdd(factoryArgument: this, key: (m_identity, m_geometry), valueFactory: static (key, load) => new SharedRead(disk: load.m_library.Disk!, form: load.m_form, geometry: key.Geometry, identity: key.Identity, library: load.m_library, taking: load.m_materials));

                if (shared.TryAttach()) {
                    m_shared = shared;
                } else {
                    _ = m_library.m_reads.TryRemove(item: new KeyValuePair<(UInt128, SdfMeshGeometry), SharedRead>(key: (m_identity, m_geometry), value: shared));
                }
            }
            return m_shared;
        }
        // Takes what the shared read made, as every group that shared it does: true once the load has ended; false when the
        // library let go of the geometry and another load owns the decode's claim, when the load reads again.
        private bool Took(StoredMesh made) {
            Refusal = made.Refusal;
            Declined = made.Declined;
            Shortfall = made.Shortfall;
            if (!made.Found) { return End(found: false); }
            if (made.Mesh is null) {
                m_library.StoreEmpty(geometry: m_geometry, identity: m_identity);
                return End(found: true);
            }

            // The read already holds the mesh (SharedRead), so the groups that shared it take it from the library. One of
            // them owns the decode's claim and may use the mesh itself if the library let go of the geometry in between.
            var owns = made.TakeOwnership();

            try {
                if (m_library.TryTake(geometry: m_geometry, identity: m_identity, materials: m_materials, mesh: out var taken)) {
                    Mesh = taken;
                    HoldForm();
                    return End(found: true);
                }
                if (!owns) { return false; }
                // The library let go of the geometry between the hold and the take (a trim): use the decoded mesh, unless its
                // planes went and the store could not restore them, which is no entry read at all.
                if (made.Mesh.Lost) {
                    m_library.Cache.Count(kind: SdfMeshCache.TakesLost);
                    return End(found: false);
                }

                SdfMesh? mesh;

                if (made.Materials.AsSpan().SequenceEqual(other: m_materials)) {
                    mesh = made.Mesh.Acquire();
                } else if (!m_library.TryRenumber(from: made.Materials, mesh: made.Mesh, renumbered: out mesh, to: m_materials)) {
                    m_library.Cache.Count(kind: SdfMeshCache.TakesLost);
                    return End(found: false);
                }
                Mesh = mesh;
                HoldForm();
                return End(found: true);
            } finally { if (owns) { made.Mesh.Release(); } }
        }
        // Records the geometry a dynamic group's form now loads.
        private void HoldForm() {
            if (m_form is { } form) { lock (m_library.m_gate) { m_library.SetForm(form: form, geometry: m_geometry, identity: m_identity); } }
        }
        private bool End(bool found) {
            Found = found;
            Ended = true;
            return true;
        }
        // Lets go of the load's share of its read: one whose result it took (or whose exception it met) ends the attempt,
        // leaving any newer one alone, as each group that took it does.
        private void LetGo(bool taken) {
            if (m_shared is not { } shared) { return; }
            m_shared = null;
            if (taken) { _ = m_library.m_reads.TryRemove(item: new KeyValuePair<(UInt128, SdfMeshGeometry), SharedRead>(key: (m_identity, m_geometry), value: shared)); }
            shared.Detach();
        }
    }

    // One store read every group of a geometry shares until a load takes what it made: the read
    // (SdfMeshStore.EntryRead) of the geometry's entry into the storage its mesh keeps, with the first load's ids written in
    // it when the mesh can be renumbered back from them (SdfMeshStoreDecoder.TryDecode), advanced by whichever of the loads
    // holds its turn, which then holds the mesh for the run. The read's own claim outlives the hold, for the groups that
    // share it to take the mesh from (StoredMesh). An exception the read meets ends it, and every load that shares it
    // rethrows it.
    private sealed class SharedRead(SdfMeshLibrary library, SdfMeshStore disk, UInt128 identity, SdfMeshGeometry geometry, int[] taking, UInt128? form) {
        private readonly Lock m_gate = new();
        // Under the gate: the read while it runs, what it made or the exception it met, whether a load holds its turn and
        // the event a load waiting for the turn waits on, the loads that share it, and whether the last of them let it go
        // before it ended.
        private SdfMeshStore.EntryRead? m_read;
        private StoredMesh? m_made;
        private System.Runtime.ExceptionServices.ExceptionDispatchInfo? m_fault;
        private bool m_turn;
        private ManualResetEventSlim? m_turnEnded;
        private List<Action>? m_waiters;

        public bool Park(Action available) {
            lock (m_gate) {
                if (!m_turn) { return false; }
                (m_waiters ??= []).Add(available);
                return true;
            }
        }
        private int m_loads;
        private bool m_closed;

        // Counts a load that shares the read; false for a read its last load let go of.
        public bool TryAttach() {
            lock (m_gate) {
                if (m_closed) { return false; }
                m_loads++;
                return true;
            }
        }
        private static readonly Puck.Abstractions.Waiting.WaitReason TurnReason = new(Subsystem: "sdf", WaitsFor: "another load's turn on a shared mesh read");

        // Advances the read under its turn until the budget is spent or it ends: answers what it made once it has ended,
        // and null while more remains or, under a bounded budget, while another load holds the turn (`contended`). Under an
        // unbounded budget a load waits for another's turn to end, then takes it.
        public StoredMesh? Advance(WorkBudget budget, out bool contended) {
            contended = false;
            while (true) {
                ManualResetEventSlim? waits = null;
                System.Runtime.ExceptionServices.ExceptionDispatchInfo? met;

                lock (m_gate) {
                    met = m_fault;
                    if (met is null) {
                        if (m_made is { } made) { return made; }
                        if (!m_turn) {
                            m_turn = true;
                        } else if (budget.Bounded) {
                            contended = true;
                            return null;
                        } else {
                            waits = (m_turnEnded ??= new ManualResetEventSlim(initialState: false));
                            waits.Reset();
                        }
                    }
                }
                met?.Throw();
                if (waits is not null) {
                    // Another load's turn ends without the pool: an unbounded load settles for it through the door.
                    Puck.Abstractions.Waiting.HostWaits.Settle(reason: in TurnReason, signal: waits, source: "Puck.SdfVm");
                    continue;
                }

                StoredMesh? result = null;
                System.Runtime.ExceptionServices.ExceptionDispatchInfo? fault = null;

                try {
                    result = Step(budget: budget);
                } catch (Exception exception) {
                    fault = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(source: exception);
                }
                List<Action>? waiters;
                lock (m_gate) {
                    m_turn = false;
                    waiters = m_waiters;
                    m_waiters = null;
                    m_made = result;
                    m_fault = fault;
                    m_turnEnded?.Set();
                }
                if (waiters is not null) {
                    foreach (var wake in waiters) { wake(); }
                }
                fault?.Throw();
                return result;
            }
        }
        // Lets go of a load's share: the last load to let go of a read that has not ended ends it, releasing its scratch and
        // abandoning its storage, and the library forgets it.
        public void Detach() {
            SdfMeshStore.EntryRead? abandoned;

            lock (m_gate) {
                if ((--m_loads > 0) || (m_made is not null) || (m_fault is not null)) { return; }
                m_closed = true;
                abandoned = m_read;
                m_read = null;
            }
            _ = library.m_reads.TryRemove(item: new KeyValuePair<(UInt128, SdfMeshGeometry), SharedRead>(key: (identity, geometry), value: this));
            abandoned?.Dispose();
        }

        // Advances the read under the turn; once it has ended, holds the mesh it read for the run and answers what it made.
        private StoredMesh? Step(WorkBudget budget) {
            // A load can miss just before a previous read publishes and leaves the index. Check again
            // under the new read's turn before opening the entry, including across a cache trim.
            if (m_read is null && library.TryTake(geometry: geometry, identity: identity, materials: taking, mesh: out var held)) {
                return new StoredMesh(declined: false, found: true, materials: taking, mesh: held, refusal: null);
            }
            // A native mesh lets its parts go and restores them from this set, so the set stays while this process runs.
            m_read ??= disk.BeginRead(geometry: geometry, identity: identity, storage: ((library.Allocator is { } native) ? SdfMesh.Native(allocator: native, account: library.Account, restore: (library, identity, geometry)) : new SdfMeshPlaneStorage()), taking: taking);

            var read = m_read;

            try {
                if (!read.Advance(budget: budget)) { return null; }
            } catch {
                m_read = null;
                read.Dispose();
                throw;
            }
            m_read = null;
            read.Dispose();
            if (read.Found && (read.Mesh is { } mesh)) {
                if (library.Allocator is not null) { _ = disk.Hold(identity: identity); }
                if (!library.Hold(form: form, geometry: geometry, identity: identity, materials: read.Materials, mesh: mesh)) {
                    library.Cache.Count(kind: SdfMeshCache.DuplicateDecodes);
                }
            }
            return new StoredMesh(declined: read.Declined, found: read.Found, materials: read.Materials, mesh: read.Mesh, refusal: read.Refusal) { Shortfall = read.Shortfall };
        }
    }
    /// <summary>Takes the mesh of a geometry for a group whose shapes carry <paramref name="materials"/>: the stored mesh
    /// when its group carried the same ids, and otherwise the stored mesh with each triangle's material renumbered from the
    /// id its group carried at a place to the id <paramref name="materials"/> holds there, kept for the next group that
    /// carries the same ids.</summary>
    /// <param name="geometry">The geometry.</param>
    /// <param name="materials">The taking group's material ids, by their place in the geometry.</param>
    /// <param name="mesh">The mesh, when this returns <see langword="true"/>.</param>
    /// <param name="identity">The taking bake's identity; only a mesh baked under it is taken.</param>
    /// <returns><see langword="true"/> when the library holds the geometry under <paramref name="identity"/>; a renumbered
    /// copy the host memory account has no room for is a miss, and the taking group bakes or loads the geometry instead,
    /// as is a mesh whose store could not restore its planes (<see cref="LostRevision"/>, counted in
    /// <see cref="SdfMeshCache.TakesLost"/>).</returns>
    /// <remarks>A successful take returns an owned mesh claim; the consumer releases it after its last borrowed view ends.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="materials"/> is <see langword="null"/>.</exception>
    public bool TryTake(SdfMeshGeometry geometry, int[] materials, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfMesh? mesh, UInt128 identity = default) =>
        TryTake(geometry: geometry, identity: identity, materials: materials, mesh: out mesh, refused: out _);
    // As the public TryTake, also answering the refusal of a renumbered copy the account had no room for, which a caller
    // that would rather wait than bake the geometry again parks on (SdfMeshPathBake.TakeLanded).
    // Invariant: no take hands out a mesh whose store could not restore its planes (SdfMesh.Lost). Every take passes this
    // door (TryTakeForm and TryLoad included), and a geometry turns lost under it at any moment, since a restore runs on
    // whichever thread holds the mesh first and its Lose reaches the gate only after the mesh reads lost: so the held
    // meshes are judged under the gate, and a renumbering whose source turned lost since is a miss too.
    internal bool TryTake(SdfMeshGeometry geometry, int[] materials, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfMesh? mesh, out HostMemoryRefusedException? refused, UInt128 identity = default) {
        using var taking = BeginTake(geometry: geometry, identity: identity, materials: materials);

        while (!taking.Advance(budget: Puck.Abstractions.Jobs.WorkBudget.Unbounded)) { }
        refused = taking.Refused;
        return taking.TryTake(mesh: out mesh);
    }
    // The take TryTake makes, as resumable work (Taking): a bake's stage runs the renumbered copy across its units.
    internal Taking BeginTake(SdfMeshGeometry geometry, int[] materials, UInt128 identity = default) {
        ArgumentNullException.ThrowIfNull(argument: materials);

        return new Taking(geometry: geometry, identity: identity, library: this, materials: materials);
    }
    // As BeginTake, for the latest mesh of a dynamic group's form (TryTakeForm); a form the library holds no mesh of takes
    // nothing.
    internal Taking BeginTakeForm(UInt128 form, int[] materials, UInt128 identity = default) {
        ArgumentNullException.ThrowIfNull(argument: materials);

        SdfMeshGeometry? geometry = null;

        lock (m_gate) {
            if (m_forms.TryGetValue(key: (identity, form), value: out var held)) { geometry = held; }
        }
        return new Taking(geometry: geometry, identity: identity, library: this, materials: materials);
    }

    /// <summary>
    /// A take of a geometry's mesh for a group's material ids as resumable work (<see cref="Puck.Abstractions.Jobs.IResumableWork"/>):
    /// its first step takes the variant held for those ids, or claims the source a renumbered copy is made from; a native
    /// library's copy then runs from its own resume points (<see cref="SdfMesh.Renumbering"/>), outside the library's
    /// gate; its last step holds the copy as a variant, or takes the one another take held first for the same ids. The
    /// take is <see cref="SdfMeshLibrary.TryTake(SdfMeshGeometry, int[], out SdfMesh?, UInt128)"/>'s whatever budgets cut it. Disposing
    /// a take before its end lets go of its copy and its claim on the source.
    /// </summary>
    internal sealed class Taking : Puck.Abstractions.Jobs.IResumableWork, IDisposable {
        private readonly SdfMeshLibrary m_library;
        private readonly SdfMeshGeometry? m_geometry;
        private readonly UInt128 m_identity;
        private readonly int[] m_materials;
        private Variant? m_source;
        private SdfMesh.Renumbering? m_renumbering;
        private SdfMesh? m_mesh;
        private bool m_begun;
        private bool m_ended;

        internal Taking(SdfMeshLibrary library, SdfMeshGeometry? geometry, UInt128 identity, int[] materials) {
            m_library = library;
            m_geometry = geometry;
            m_identity = identity;
            m_materials = materials;
        }

        /// <summary>Gets the refusal of the renumbered copy the account had no room for, which a caller that would rather
        /// wait than bake the geometry again parks on; <see langword="null"/> otherwise.</summary>
        public HostMemoryRefusedException? Refused { get; private set; }

        /// <inheritdoc/>
        public bool Advance(Puck.Abstractions.Jobs.WorkBudget budget) {
            if (m_ended) { return true; }
            try {
                if (!m_begun) {
                    m_begun = true;
                    if (!Begin()) {
                        m_ended = true;
                        return true;
                    }
                    if (budget.Spent) { return false; }
                }
                if ((m_renumbering is { } renumbering) && !renumbering.Advance(budget: budget)) { return false; }
                End();
                m_ended = true;
                return true;
            } catch (HostMemoryRefusedException refusal) {
                Refused = refusal;
                Dispose();
                m_ended = true;
                return true;
            } catch {
                Dispose();
                throw;
            }
        }
        /// <summary>Takes the mesh once the take has ended.</summary>
        /// <param name="mesh">The mesh, an owned claim the caller releases.</param>
        /// <returns><see langword="true"/> when the library held a mesh of the geometry for the ids or made one.</returns>
        public bool TryTake([System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfMesh? mesh) {
            mesh = m_mesh;
            m_mesh = null;
            return (mesh is not null);
        }
        /// <summary>Lets go of a mesh not taken, a copy not finished and the claim on its source.</summary>
        public void Dispose() {
            m_renumbering?.Dispose();
            m_renumbering = null;
            if (!m_ended) {
                m_mesh?.Release();
                m_mesh = null;
            }
            ReleaseSource();
        }

        // The take's first step: the variant held for the ids, done, or the source a copy is made from, whose copy begins;
        // false once the take has ended.
        private bool Begin() {
            if (m_geometry is not { } geometry) { return false; }
            if (m_library.TakeHeld(carried: out _, claimSource: true, key: (m_identity, geometry), mesh: out m_mesh, shifts: false, source: out m_source, wanted: new SdfMeshNumbering(Order: m_materials, Closed: false)) || (m_source is null)) { return false; }
            if (m_library.Allocator is { } native) {
                m_renumbering = m_source.Mesh.BeginRenumberNative(account: m_library.Account, allocator: native, map: new SdfMeshMaterials.Remap(m_source.Materials, m_materials));
                return true;
            }
            m_mesh = RenumberManaged(mesh: m_source.Mesh, map: new SdfMeshMaterials.Remap(m_source.Materials, m_materials));
            return true;
        }
        // The take's last step: the copy held as a variant for the ids, or the variant another take held first.
        private void End() {
            if (m_renumbering is { } renumbering) {
                m_renumbering = null;
                if (!renumbering.TryTake(renumbered: out m_mesh)) {
                    if (m_source!.Mesh.Lost) { m_library.Cache.Count(kind: SdfMeshCache.TakesLost); }
                    renumbering.Dispose();
                    ReleaseSource();
                    return;
                }
                renumbering.Dispose();
            }
            ReleaseSource();
            if (m_mesh is not { } renumbered) { return; }
            lock (m_library.m_gate) {
                var key = (m_identity, m_geometry!.Value);
                var revived = !m_library.m_held.Contains(hash: key) && m_library.Reclaim(key: key);
                try {
                    if (!m_library.m_held.TryPeek(hash: key, value: out var held) || held.Variants.Count == 0) { return; }
                    foreach (var variant in held.Variants) {
                        if (!variant.Materials.AsSpan().SequenceEqual(other: m_materials)) { continue; }
                        m_mesh = variant.Mesh.Acquire();
                        renumbered.Release();
                        return;
                    }
                    held.Variants.Add(item: new Variant(Materials: m_materials, Mesh: renumbered.Acquire(cached: true)));
                    m_library.Grow(held: held, bytes: renumbered.StorageBytes);
                } finally {
                    if (revived) { m_library.m_held.TrimTo(weight: m_library.ByteBudget); }
                }
            }
        }
        private void ReleaseSource() {
            var source = m_source;

            m_source = null;
            source?.Mesh.Release();
        }
    }

    /// <summary>Takes the mesh of a geometry as the library holds it, the take that copies nothing: the variant held for
    /// exactly the wanted material ids, or one whose ids every place of the wanted order moved from alike
    /// (<see cref="SdfMeshNumbering.ShiftTo"/>), which the taker draws at that offset. A group whose materials stand at
    /// another run of ids than when its mesh was baked (a body admitted again at another seat of the program's materials)
    /// takes it so. A caller holding a gate the frame takes uses it, and sends a take that would renumber
    /// (<paramref name="renumbers"/>) to a worker, whose <see cref="TryTake(SdfMeshGeometry, int[], out SdfMesh?, out HostMemoryRefusedException?, UInt128)"/>
    /// makes the renumbered copy of arrays as large as the mesh.</summary>
    /// <param name="geometry">The geometry.</param>
    /// <param name="wanted">The taking group's numbering.</param>
    /// <param name="mesh">The mesh, when this returns <see langword="true"/>; an owned claim the consumer releases.</param>
    /// <param name="carried">The numbering the mesh's triangles carry, when this returns <see langword="true"/>:
    /// <paramref name="wanted"/>, or one that shifts onto it.</param>
    /// <param name="renumbers">Whether the library holds the geometry only under ids no offset carries onto the wanted
    /// ones, so a full take would answer with a renumbered copy.</param>
    /// <param name="identity">The taking bake's identity; only a mesh baked under it is taken.</param>
    /// <returns><see langword="true"/> when a held variant carries the wanted ids or shifts onto them.</returns>
    internal bool TryTakeCarried(SdfMeshGeometry geometry, SdfMeshNumbering wanted, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfMesh? mesh, out SdfMeshNumbering carried, out bool renumbers, UInt128 identity = default) {
        ArgumentNullException.ThrowIfNull(argument: wanted.Order);

        var taken = TakeHeld(carried: out carried, claimSource: false, key: (identity, geometry), mesh: out mesh, shifts: true, source: out var source, wanted: wanted);

        renumbers = (!taken && (source is not null));
        return taken;
    }
    /// <summary>Takes the latest mesh the library holds of a dynamic form as <see cref="TryTakeCarried"/> takes a
    /// geometry's, copying nothing.</summary>
    /// <param name="form">The form.</param>
    /// <param name="wanted">The taking group's numbering.</param>
    /// <param name="mesh">The mesh, when this returns <see langword="true"/>; an owned claim the consumer releases.</param>
    /// <param name="carried">The numbering the mesh's triangles carry, when this returns <see langword="true"/>.</param>
    /// <param name="renumbers">Whether a full take of the form would answer with a renumbered copy.</param>
    /// <param name="identity">The taking bake's identity.</param>
    /// <returns><see langword="true"/> when a held variant of the form's mesh carries the wanted ids or shifts onto them.</returns>
    internal bool TryTakeFormCarried(UInt128 form, SdfMeshNumbering wanted, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfMesh? mesh, out SdfMeshNumbering carried, out bool renumbers, UInt128 identity = default) {
        SdfMeshGeometry geometry;

        lock (m_gate) {
            if (!m_forms.TryGetValue(key: (identity, form), value: out geometry)) {
                mesh = null;
                carried = wanted;
                renumbers = false;
                return false;
            }
        }

        return TryTakeCarried(geometry: geometry, identity: identity, wanted: wanted, mesh: out mesh, carried: out carried, renumbers: out renumbers);
    }
    // The part of a take the gate covers: the held variant that carries the wanted materials, claimed (true), or with
    // `shifts` one whose ids an offset carries onto them (`carried`); otherwise the variant a renumbered copy would be
    // made from (claimed when asked), or none when the library holds no readable mesh of the geometry. Every variant
    // views the first one's restorable planes, so one lost is all lost.
    private bool TakeHeld((UInt128 Identity, SdfMeshGeometry Geometry) key, SdfMeshNumbering wanted, bool shifts, out SdfMesh? mesh, out SdfMeshNumbering carried, out Variant? source, bool claimSource) {
        lock (m_gate) {
            // The take must own its claim before the budget can trim this geometry again.
            // A zero budget still permits sharing all payloads another consumer holds.
            var revived = !m_held.Contains(hash: key) && Reclaim(key: key);
            try {
                return Select(out mesh, out carried, out source);
            } finally {
                if (revived) { m_held.TrimTo(weight: ByteBudget); }
            }
        }

        bool Select(out SdfMesh? mesh, out SdfMeshNumbering carried, out Variant? source) {
            mesh = null;
            carried = wanted;
            source = null;
            if (!m_held.TryGet(hash: key, value: out var held) || (held.Variants.Count == 0)) { return false; }
            if (held.Variants[0].Mesh.Lost) {
                Cache.Count(kind: SdfMeshCache.TakesLost);
                return false;
            }
            foreach (var variant in held.Variants) {
                if (variant.Materials.AsSpan().SequenceEqual(other: wanted.Order)) {
                    mesh = variant.Mesh.Acquire();
                    return true;
                }
            }
            if (shifts) {
                foreach (var variant in held.Variants) {
                    var numbering = (wanted with { Order = variant.Materials });

                    if (numbering.ShiftTo(to: wanted.Order) is not null) {
                        mesh = variant.Mesh.Acquire();
                        carried = numbering;
                        return true;
                    }
                }
            }
            source = held.Variants[0];
            if (claimSource) { _ = source.Mesh.Acquire(); }
            return false;
        }
    }
    // Holds a geometry's first mesh under a bake identity within the byte budget and makes it its form's latest under
    // that identity; false when it held one already.
    private bool Hold(SdfMeshGeometry geometry, UInt128 identity, SdfMesh mesh, int[] materials, UInt128? form) {
        var key = (identity, geometry);

        lock (m_gate) {
            if (form is { } shapes) { SetForm(form: shapes, geometry: geometry, identity: identity); }
            if (m_held.Contains(hash: key) || Revive(key: key)) { return false; }
            Admit(held: new Held(geometry: geometry, identity: identity, library: this, variants: [new Variant(Materials: materials, Mesh: mesh.Acquire(cached: true))]) { Bytes = mesh.StorageBytes });

            return true;
        }
    }
    // Holds a geometry within the byte budget, evicting the least recently taken geometries that exceed it, under the gate.
    private void Admit(Held held) {
        if (!m_listening) { Account.TrimRequested += Trim; m_listening = true; }
        m_held.Set(hash: (held.Identity, held.Geometry), value: held);
        m_held.TrimTo(weight: ByteBudget);
    }
    // Charges a held geometry for a mesh it gained, under the gate.
    private void Grow(Held held, long bytes) {
        _ = m_held.Reweigh(delta: bytes, hash: (held.Identity, held.Geometry));
        m_held.TrimTo(weight: ByteBudget);
    }
    // Drops the geometry's cache claims under the gate. Loads own the in-flight read independently.
    private void Evict((UInt128 Identity, SdfMeshGeometry Geometry) key) => m_held.Remove(hash: key);

    // An eviction to a standing floor must let the last live reader give the native planes back.
    // Release leaves the shared product discoverable until that reader leaves, just as a trim does.
    internal void YieldUnstored(SdfMeshGeometry geometry, UInt128 identity) {
        lock (m_gate) {
            var key = (identity, geometry);
            if (m_held.TryPeek(key, out var held) && held.Variants.Any(static variant => variant.Mesh.UnstoredBytes > 0)) {
                Evict(key);
            }
        }
    }

    // The geometries the cache let go of (its budget, or a trim) whose meshes a residency or the mesh region may still
    // hold, each with the meshes the cache held for it and no claim on any. Invariant: one geometry under one bake
    // identity has one mesh in the process for as long as anything holds it. The cache's budget bounds what the library
    // itself keeps alive, never what it knows: a take of a geometry it let go of finds the living mesh here (Revive)
    // instead of decoding the store's entry into a second one, which a second residency of the same world would then
    // hold beside the first's, in host memory and in the mesh region. Revive is the one door, which every answer about
    // whether the library holds a geometry passes (TryTake, HoldsAny, Share, Hold). Under m_gate.
    private readonly Dictionary<(UInt128 Identity, SdfMeshGeometry Geometry), Held> m_let = [];
    // Whether a geometry is leaving because its store entry is lost (Lose), so no later take may find its meshes.
    private bool m_losing;
    private long m_revived;

    /// <summary>Gets how many times a take found the living mesh of a geometry the cache had let go of, in place of
    /// decoding the store's entry again.</summary>
    public long Revived => Interlocked.Read(location: ref m_revived);

    // Takes a geometry the cache let go of back into it, when the first mesh it held for the geometry still lives: that
    // mesh and each renumbered mesh still living are claimed again. False when the cache never held it, or its first
    // mesh has gone, and the caller reads the store. Under m_gate.
    private bool Revive((UInt128 Identity, SdfMeshGeometry Geometry) key) {
        if (!Reclaim(key: key)) { return false; }
        m_held.TrimTo(weight: ByteBudget);
        return true;
    }

    private bool Reclaim((UInt128 Identity, SdfMeshGeometry Geometry) key) {
        if (!m_let.Remove(key: key, value: out var let)) { return false; }
        if (m_held.Contains(hash: key)) { return true; }
        // A mesh whose store could not restore its planes is left for its Lose, never claimed again.
        if (let.Variants[0].Mesh.Lost || !let.Variants[0].Mesh.TryAcquire(cached: true)) {
            ForgetForms(key: key);
            return false;
        }

        var variants = new List<Variant>(capacity: let.Variants.Count) { let.Variants[0] };
        var bytes = let.Variants[0].Mesh.StorageBytes;

        for (var index = 1; (index < let.Variants.Count); index++) {
            if (!let.Variants[index].Mesh.TryAcquire(cached: true)) { continue; }
            variants.Add(item: let.Variants[index]);
            bytes += let.Variants[index].Mesh.StorageBytes;
        }
        _ = Interlocked.Increment(location: ref m_revived);
        m_held.Set(hash: key, value: new Held(geometry: key.Geometry, identity: key.Identity, library: this, variants: variants) { Bytes = bytes });
        return true;
    }
    // What leaving the cache takes with a geometry, run by the cache under the gate.
    private void Release(Held held) {
        var key = (held.Identity, held.Geometry);

        foreach (var variant in held.Variants) { variant.Mesh.Release(cached: true); }
        // Only a mesh whose native storage its claims own can be known to live (SdfMesh.OwnsNativeStorage): a managed mesh
        // has no claims to count, so remembering it would hold it alive for good and the budget would free nothing.
        if (!m_losing && (held.Variants.Count > 0) && held.Variants[0].Mesh.OwnsNativeStorage && !held.Variants[0].Mesh.IsReleased) {
            m_let[key] = held;
            // The meshes nothing holds any more leave the table once it has grown well past what the cache holds.
            if (m_let.Count > ((4 * m_held.Count) + 4096)) {
                foreach (var (gone, entry) in m_let) {
                    if (!entry.Variants[0].Mesh.IsReleased) { continue; }
                    _ = m_let.Remove(key: gone);
                    ForgetForms(key: gone);
                }
            }
            return;
        }
        ForgetForms(key: key);
    }
    private void ForgetForms((UInt128 Identity, SdfMeshGeometry Geometry) key) {
        if (m_formsOf.Remove(key: key, value: out var forms)) {
            foreach (var form in forms) { _ = m_forms.Remove(key: (key.Identity, form)); }
        }
    }
    // Makes a geometry the latest of a form under an identity, keeping m_formsOf its exact inverse, under the gate.
    private void SetForm(UInt128 form, SdfMeshGeometry geometry, UInt128 identity) {
        if (m_forms.TryGetValue(key: (identity, form), value: out var previous)) {
            if (previous.Equals(other: geometry)) { return; }
            if (m_formsOf.TryGetValue(key: (identity, previous), value: out var siblings) && siblings.Remove(item: form) && (siblings.Count == 0)) {
                _ = m_formsOf.Remove(key: (identity, previous));
            }
        }
        m_forms[(identity, form)] = geometry;
        if (!m_formsOf.TryGetValue(key: (identity, geometry), value: out var forms)) {
            m_formsOf.Add(key: (identity, geometry), value: forms = []);
        }
        _ = forms.Add(item: form);
    }
    /// <summary>Gets a count that moves each time a published mesh's store entry could not restore its normals and
    /// levels (<see cref="Lose"/>): a bake holding the library restarts when it moves, baking again each group whose
    /// mesh is lost.</summary>
    public long LostRevision => Interlocked.Read(location: ref m_lostRevision);

    private long m_lostRevision;

    /// <summary>Forgets a geometry whose store entry could not restore a published mesh's normals and levels, so the
    /// next group of it misses the library and the store and bakes, and moves <see cref="LostRevision"/>.</summary>
    /// <param name="geometry">The geometry.</param>
    /// <param name="identity">The bake identity it was held under.</param>
    /// <param name="reason">Why the restore failed, for the log.</param>
    internal void Lose(SdfMeshGeometry geometry, UInt128 identity, string reason) {
        lock (m_gate) {
            m_losing = true;
            try { Evict(key: (identity, geometry)); } finally { m_losing = false; }
            _ = m_let.Remove(key: (identity, geometry));
            ForgetForms(key: (identity, geometry));
        }
        var lost = Interlocked.Increment(location: ref m_lostRevision);

        // An evicted set loses every geometry it held at once: the first and each doubling are named.
        if ((lost & (lost - 1)) == 0) {
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[sdf.mesh-bake] lost identity={identity:x32} geometry={geometry.Hash:x32} lost={lost}: the store could not restore its normals and levels ({reason}); its groups bake again");
        }
    }

    /// <summary>Evicts cache claims; live residency and scene claims keep their payloads.</summary>
    public void Dispose() {
        lock (m_gate) {
            if (m_listening) { Account.TrimRequested -= Trim; m_listening = false; }
            Trim();
        }
    }

    // Releases every cache claim the library holds, as the account's trim requests; live residency and scene claims keep
    // their payloads, and the store keeps its entries.
    private void Trim() {
        lock (m_gate) {
            m_held.Clear();
        }
    }
    // The mesh with each triangle material that `from` holds at a place renumbered to what `to` holds there; one neither
    // list reaches keeps its id. The geometry's equality makes the two lists the same length. False for a mesh whose store
    // could not restore its planes (SdfMesh.Lost), which has nothing to renumber.
    private bool TryRenumber(SdfMesh mesh, int[] from, int[] to, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out SdfMesh? renumbered) {
        var map = new SdfMeshMaterials.Remap(from, to);

        if (Allocator is { } native) { return mesh.TryRenumberNative(map, native, Account, out renumbered); }
        renumbered = RenumberManaged(mesh, map);
        return true;
    }
    // A managed mesh renumbered into new managed arrays: an offline library's variants, and a decode before its native copy.
    private static SdfMesh RenumberManaged(SdfMesh mesh, SdfMeshMaterials.Remap map) {
        if (mesh.Chunks.Count != 0) { return SdfMeshChunks.Join(chunks: mesh.Chunks.Select(selector: chunk => RenumberManaged(chunk, map)).ToArray()); }
        // A managed mesh's planes are its arrays, which the renumbered mesh shares.
        using var held = mesh.Hold();
        var levels = new SdfMeshLevel[mesh.Levels.Count];

        for (var level = 0; (level < levels.Length); level++) {
            levels[level] = new SdfMeshLevel(Error: mesh.Levels[level].Error, Indices: held.LevelIndices(level: (level + 1)), TriangleMaterials: Renumbered(source: held.LevelMaterials(level: (level + 1)).Span, map: map));
        }

        return new SdfMesh(indices: held.Indices, members: mesh.Members, normals: held.Normals, positions: held.Positions, triangleMaterials: Renumbered(source: held.TriangleMaterials.Span, map: map), vertexMembers: mesh.VertexMembers, influences: mesh.Influences) { BakeCell = mesh.BakeCell, Clusters = mesh.Clusters, Levels = levels, VertexGrid = mesh.VertexGrid };
    }
    private static uint[] Renumbered(ReadOnlySpan<uint> source, SdfMeshMaterials.Remap map) {
        var renumbered = new uint[source.Length];

        for (var triangle = 0; (triangle < source.Length); triangle++) {
            renumbered[triangle] = map.Renumber(source[triangle]);
        }

        return renumbered;
    }

    private sealed record Variant(int[] Materials, SdfMesh Mesh);
    // A geometry the library holds under a bake identity: its meshes, one per material numbering taken, and the storage
    // they are charged. None for a geometry whose bake found no surface.
    private sealed class Held(SdfMeshGeometry geometry, UInt128 identity, SdfMeshLibrary library, List<Variant> variants) {
        public long Bytes { get; init; }
        public SdfMeshGeometry Geometry { get; } = geometry;
        public UInt128 Identity { get; } = identity;
        public SdfMeshLibrary Library { get; } = library;
        public List<Variant> Variants { get; } = variants;
    }
    // One decode every group of a geometry shares. Its mesh carries the decode's own claim, which exactly one of them takes
    // over and releases (TakeOwnership).
    private sealed class StoredMesh(bool found, SdfMesh? mesh, int[] materials, string? refusal, bool declined) {
        private int m_owned;

        public bool Declined { get; } = declined;
        public SdfMeshReadShortfall Shortfall { get; init; }
        public bool Found { get; } = found;
        public int[] Materials { get; } = materials;
        public SdfMesh? Mesh { get; } = mesh;
        public string? Refusal { get; } = refusal;

        public bool TakeOwnership() => (Interlocked.Exchange(location1: ref m_owned, value: 1) == 0);
    }
}
