using System.Buffers.Binary;
using System.IO.Hashing;
using System.Runtime.InteropServices;

using Puck.Abstractions;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.SignedDistance.Baking;
using BakeGate = Puck.SdfVm.SdfMeshBakeReport.Gate;
using BakeStage = Puck.SdfVm.SdfMeshBakeReport.Stage;

namespace Puck.SdfVm;

public sealed partial class SdfMeshPathBake {
    // The key a group's stage checkpoints (its contour and simplified meshes) are kept under: its sealed geometry, tier
    // included, with the numeric palette and poses (GroupInput). The drawn product can use the group's canonical geometry.
    private static SdfMeshGeometry CheckpointInput(Group group) => GroupInput(group, geometry: group.Sealed.Hash);

    // What a group's samples depend on beside each lattice's own row: its shape (SdfMeshBakeGroup.Shape, its geometry
    // before the tier and the operands' poses join it) and what GroupInput adds, whose pose rows hold every slot pose the
    // kernel reads, a skin member's and an operand's included. Everything a tier changes in what a lattice samples reaches
    // the kernel through those rows (an operand's pose snapped to the tier's cell) or the lattice's row (its spacing, a
    // glyph's cell), so a detail tier takes its floor's coarse search and final slabs from the store when they sample
    // alike, and no sample set of another field is ever taken.
    private static SdfMeshGeometry SampleFieldInput(Group group) => GroupInput(group, geometry: group.Shape);

    // A group's geometry hash with what the bake reads beside it: the group's numeric palette and the pose rows its
    // lattices read, from the first slot they hold. The closure is the group's own. The geometry (SdfMeshGeometryBuilder)
    // keys every row, side-table value, bound, pose role, staged pose row and per-shape Lipschitz clamp the group's walk
    // reads; the walk reads no other instance (the lattice's mask selects the group's own instances, SdfMeshBakeSelection)
    // and no program-wide value (the program's step scale clamps a march, never a bake sample, and the bake's walk takes no
    // whole-program skip, SDF_GROUP_LOCAL_WALK). So an edit keys again only the groups that read what it changed, and one
    // canonical field (SdfFieldGraph) keys alike in every program that schedules it, wherever it stands there.
    private static SdfMeshGeometry GroupInput(Group group, UInt128 geometry) {
        var hash = new XxHash128();
        Span<byte> header = stackalloc byte[28];
        BinaryPrimitives.WriteUInt128LittleEndian(header, geometry);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], group.MaterialOrder.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header[20..], group.PoseRows.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], group.PoseFirst);
        hash.Append(header);
        hash.Append(MemoryMarshal.AsBytes(group.MaterialOrder.AsSpan()));
        hash.Append(MemoryMarshal.AsBytes(group.PoseRows.AsSpan()));
        return new SdfMeshGeometry(Dynamic: group.Dynamic, Hash: hash.GetCurrentHashAsUInt128());
    }

    /// <summary>Where a group's dispatched lattices keep their samples and what their key reads beside each lattice's own
    /// row and points: the store and sampling identity the group checkpoints to, its sample input
    /// (<c>SampleFieldInput</c>'s hash) and the first slot and row count of the pose rows its dispatch packs. Part of the
    /// group's <see cref="CheckpointKeys"/>; immutable, and holding no group, so a reader that keeps a lattice's samples
    /// after the take reads nothing the bake moves on.</summary>
    internal sealed record SampleKeys(SdfMeshStore Store, UInt128 Sampling, UInt128 Geometry, int PoseFirst, int PoseRowCount);

    /// <summary>Everything a group's checkpoints are kept and found under, taken from one program: the bake identity whose
    /// stage keys name its contour and simplified meshes, the count of the field the group's instructions were placed under
    /// (<c>Group.FieldCount</c>), the geometry key those meshes are kept under and the keys its sample sets are kept under. Immutable and replaced whole (<c>KeyCheckpoints</c>), so a worker reading a group's keys
    /// off the gate reads one consistent set, never a field from one and a geometry key from another. It names the field by
    /// its count rather than holding the program, since every group of a bake holds a set and a program's tables run to
    /// tens of megabytes.</summary>
    internal sealed record CheckpointKeys(SdfMeshBakeIdentity Identity, long Field, SdfMeshGeometry Geometry, SampleKeys Samples);

    // Under the gate: keys a group's checkpoints under the bake's identity and the field its instructions were placed under,
    // kept in a store. Begin keys a group as it begins; a group a new program keeps mid-bake (Place) is keyed again under
    // that program, so its later stages and lattices are kept where a later bake of that program finds them, and a group a
    // program's change set leaves untouched keeps its keys (Group.FieldCount).
    private void KeyCheckpoints(Group group, SdfMeshStore store) {
        PlaceField(group: group);
        group.Checkpoints = new CheckpointKeys(
            Geometry: CheckpointInput(group),
            Field: group.FieldCount,
            Identity: group.Generation.Identity,
            Samples: new SampleKeys(Store: store, Sampling: group.Generation.Identity.Sampling, Geometry: SampleFieldInput(group).Hash, PoseFirst: group.PoseFirst, PoseRowCount: group.PoseRows.Length)
        );
    }

    // The one key a lattice's samples are kept and probed by: a probe (LoadSamples) and a write (Receive's KeepSamples)
    // both call it with the keys the take recorded for the request, so a hit restores the samples the same request
    // dispatched. It reads the request's points: its caller holds the request (Complete and ProbeSamples state who), and
    // it is never called under the bake's gate, since a request holds up to LatticeTaps points.
    private static UInt128 SampleInput(SampleKeys keys, in SdfMeshBakeRequest request) {
        var hash = new XxHash128();
        Span<byte> geometry = stackalloc byte[16];
        BinaryPrimitives.WriteUInt128LittleEndian(destination: geometry, value: keys.Geometry);
        hash.Append(geometry);
        Span<byte> row = stackalloc byte[SdfMeshBakeBlock.LatticeBytes];
        // The same packer that writes the dispatch: offsets into a batch are rebased to the start of this request, and the
        // selected instances, which name instances by their places in the program, are written as none, since the geometry
        // keys the selected instances' own instructions in order (SdfMeshBakeGroup.Selection is the list it hashed).
        var placeless = (request.SamplesWorld ? request : (request with { Selection = SdfMeshBakeSelection.None }));
        SdfMeshBakeBlock.WriteLattice(row, in placeless, first: 0, poseBase: 0, poseFirst: keys.PoseFirst, poseRowCount: keys.PoseRowCount, selectionBase: 0);
        hash.Append(row);
        hash.Append(MemoryMarshal.AsBytes(request.TableRows.Span));
        hash.Append(MemoryMarshal.AsBytes(request.Edges.Span));
        return hash.GetCurrentHashAsUInt128();
    }

    // Under the gate, from the take: the keys the group's next lattice keeps its samples under, or null when the group
    // keeps none. The take records them beside the lattice (SdfMeshBakeBatch.Keeps), so whether and where its samples are
    // kept is decided once, with the dispatch, never by the reader from a program or identity bound since.
    private SampleKeys? SampleKeysOf(Group group) => CurrentCheckpoints(group)?.Samples;

    // A group's checkpoint keys while they key what the bake now meshes: taken under the bake's current code and identity,
    // under the field the group's instructions still stand at (Group.Stands, which no retired group passes); null
    // otherwise, and for a group that keeps none. Read once by each caller, off the gate or under it: the keys are one
    // immutable set (CheckpointKeys).
    private CheckpointKeys? CurrentCheckpoints(Group group) =>
        ((group.Checkpoints is { } keys) && CodeCurrent(keys.Identity) && group.Stands(field: keys.Field) ? keys : null);

    private bool StageCodeCurrent(Group group) => group.Generation == m_generation && (group.Checkpoints is not { } keys || CodeCurrent(keys.Identity));

    private bool CodeCurrent(SdfMeshBakeIdentity identity) => ((identity.CodeRevision == CodeRevision.Current) && (identity.Value == Identity.Value));

    // Whether the store may hold a checkpoint of the group: from its known entries, never a file read, since the start of a
    // group runs on the frame's thread under the gate. A checkpoint the answer misses is baked again; one it names that is
    // gone fails its load, which falls back to the bake.
    private bool MayHoldCheckpoint(Group group) {
        if (CurrentCheckpoints(group) is not { } keys) { return false; }
        var store = keys.Samples.Store;
        return store.MayHoldCheckpoint(keys.Identity.Simplification, keys.Geometry)
            || store.MayHoldCheckpoint(keys.Identity.Contouring, keys.Geometry);
    }

    // The latest checkpoint that survives is the earliest work the group still owes.
    private void ResumeCheckpoint(Group group, Action<bool> complete) {
        if (CurrentCheckpoints(group) is not { Samples.Store: var store } current) { complete(false); return; }
        var keys = current.Identity;
        Read(keys.Simplification, simplified: true);

        void Read(UInt128 identity, bool simplified) {
            if (!store.MayHoldCheckpoint(identity, current.Geometry)) { LandRead(simplified, false, null); return; }
            var read = store.OpenCheckpoint(identity, current.Geometry, group.MeshProducts);
            Advance(read, () => {
                using (read) { LandRead(simplified, read.Found, read.Mesh); }
            }, read.Dispose);
        }

        void LandRead(bool simplified, bool found, SdfMesh? mesh) {
            if (simplified) {
                if (!found) {
                    Resume(() => Read(keys.Contouring, simplified: false));
                    return;
                }
                // Start can dispatch this read before BeginAccounts clears the previous tally.
                // Publish the counters under the same gate as the result, before it can settle.
                Publish(group: group, site: BakeGate.Checkpoint, apply: () => m_accounts.SimplifyHits++);
                if (mesh is not null) { group.DiagnosticCell = mesh.BakeCell; }
                PublishMesh(group, mesh, merged: 0);
            } else {
                Publish(group: group, site: BakeGate.Checkpoint, apply: () => {
                    m_accounts.SimplifyMisses++;
                    if (found) { m_accounts.ContourHits++; }
                    else { m_accounts.ContourMisses++; }
                    group.CheckedCheckpoints = true;
                });
                if (found) {
                    if (mesh is not null) { group.DiagnosticCell = mesh.BakeCell; }
                    else { group.FoundNoSurface(how: ", as stored before simplification"); }
                    Land(group, mesh);
                }
            }
            complete(found);
        }
    }

    private void KeepCheckpoint(Group group, SdfMesh? mesh, bool simplified) {
        if (CurrentCheckpoints(group) is not { } keys) { return; }
        keys.Samples.Store.WriteCheckpoint(simplified ? keys.Identity.Simplification : keys.Identity.Contouring, keys.Geometry, mesh);
    }

    private void StoreEmpty(Group group) {
        KeepCheckpoint(group, mesh: null, simplified: false);
        if (StageCodeCurrent(group)) { Library.StoreEmpty(geometry: group.Sealed, identity: group.Identity, persist: true); }
    }

    // The simplifier consumes all shape inputs through these calls. The contour closure stops at this type, and the
    // simplifier closure starts at every method of it. Calling another simplification routine upstream makes it part of the
    // contour closure.
    // Each stage is resumable work (IResumableWork), which a bake's stage runs across its units from its resume points
    // (SdfMeshPathBake.Advance).
    internal static class SimplificationStage {
        // The cut of a static mesh into the pieces it is levelled in apart (SdfMeshChunks.Splitting, its merge first), each
        // levelled once (BeginLevel) and then joined (Join); null for a mesh simplified whole (BeginMerge, BeginCollapse).
        internal static SdfMeshChunks.Splitting? BeginSplit(SdfMesh mesh, bool dynamic, bool glass, int instances, IAllocationObserver? owner, IAllocator? allocator, bool surfaceOnly) =>
            ((!surfaceOnly && !dynamic && !glass && ((instances > 1) || (mesh.TriangleCount >= SdfMeshChunks.WholeTriangles))) ? SdfMeshChunks.BeginSplit(allocator: allocator, mesh: mesh, owner: owner) : null);
        // A piece's levels, written in its slot.
        internal static SdfMeshChunks.PieceLevelling BeginLevel(SdfMeshChunks.Pieces pieces, int part, bool preserveFeatures, IAllocationObserver? owner, IAllocator? allocator) =>
            pieces.BeginLevel(allocator: allocator, owner: owner, part: part, preserveFeatures: preserveFeatures);
        internal static IEnumerable<bool> Join(SdfMeshChunks.Pieces pieces, Action<SdfMesh> complete) => pieces.JoinSteps(complete);
        // The merge of a mesh simplified whole, the first half of its simplification: a glass mesh's flattening, then the
        // merge (Merging).
        internal static Merging BeginMerge(SdfMesh mesh, bool glass, bool preserveFeatures, IAllocationObserver? owner, IAllocator? allocator) => new(allocator: allocator, glass: glass, mesh: mesh, owner: owner, preserveFeatures: preserveFeatures);
        // The levels of a merged mesh simplified whole, the second half; null where the merged mesh is kept as it is:
        // glass, and a surface-only library.
        internal static SdfMeshCollapse.Levelling? BeginCollapse(SdfMesh merged, bool glass, bool preserveFeatures, IAllocationObserver? owner, IAllocator? allocator, bool surfaceOnly) =>
            ((glass || surfaceOnly) ? null : SdfMeshCollapse.BeginLevels(allocator: allocator, mesh: merged, owner: owner, preserveFeatures: preserveFeatures));

        // Merge as resumable work: a glass mesh's flattening (SdfMeshPlanarMerge.Flattening), then the merge of what it
        // left (SdfMeshPlanarMerge.Merging), each from its own resume points.
        internal sealed class Merging(SdfMesh mesh, bool glass, bool preserveFeatures, IAllocationObserver? owner, IAllocator? allocator) : Puck.Abstractions.Jobs.IResumableWork, IDisposable {
            private SdfMeshPlanarMerge.Flattening? m_flattening;
            private SdfMeshPlanarMerge.Merging? m_merging;
            private float m_tolerance;
            private bool m_begun;
            private SdfMesh? m_merged;

            public bool Advance(Puck.Abstractions.Jobs.WorkBudget budget) {
                if (m_merged is not null) { return true; }
                if (!m_begun) {
                    m_begun = true;
                    // Glass draws only its base mesh, with no cull or depth test, so every crease vertex's slivers are
                    // drawn. It shades and measures thickness from that mesh: near-coplanar faces are fitted, and straight
                    // creases straightened, within half the smallest contour cell and the silhouette budget, so normal
                    // noise cannot keep their grid.
                    m_tolerance = ((glass && !preserveFeatures) ? MathF.Min(x: (0.5f * VectorFunctions.MinComponent(value: mesh.BakeCell)), y: SdfSampledLattice.SilhouetteError) : 0f);
                    if (m_tolerance > 0f) {
                        m_flattening = SdfMeshPlanarMerge.BeginFlatten(degrees: SdfMeshCollapse.NormalDegrees[0], distance: m_tolerance, mesh: mesh);
                    } else {
                        m_merging = SdfMeshPlanarMerge.BeginMerge(allocator: allocator, creaseTolerance: m_tolerance, mesh: mesh, owner: owner);
                    }
                }
                if (m_flattening is { } flattening) {
                    if (!flattening.Advance(budget: budget)) { return false; }

                    var flattened = flattening.Take();

                    flattening.Dispose();
                    m_flattening = null;
                    m_merging = SdfMeshPlanarMerge.BeginMerge(allocator: allocator, creaseTolerance: m_tolerance, mesh: flattened, owner: owner);
                    if (budget.Spent) { return false; }
                }
                if (!m_merging!.Advance(budget: budget)) { return false; }
                m_merged = m_merging.Take();
                m_merging.Dispose();
                m_merging = null;
                return true;
            }
            // The merged mesh, once the work has ended.
            public SdfMesh Take() => (m_merged ?? throw new InvalidOperationException(message: "The merge has not ended."));
            public void Dispose() {
                m_flattening?.Dispose();
                m_flattening = null;
                m_merging?.Dispose();
                m_merging = null;
            }
        }
    }

    // Whether a take hands a group's next lattice to the store instead of dispatching it; under the gate, from the take,
    // which dispatches the lattice when this answers false. A group owns one request at a time. Only identity-sized work
    // runs here, since a request holds up to LatticeTaps points: a lattice whose sampling identity the store is known to
    // hold no set of (SdfMeshStore.MayHoldSamples, no file read; on a cold store, every lattice) dispatches in this take.
    // Any other is probed on the bake's pool ahead of every queued stage, an answer's place (LoadSamples), which hashes
    // its points; a miss there hands it back to the next take, which dispatches it unprobed. A probe is never a stage
    // (Schedule), so a group stays awaiting its stage (SdfMeshBakeBacklog) from its admission to its first real stage. An
    // answered probe never consumes GPU dispatch budget.
    private bool ProbeSamples(Group group, in SdfMeshBakeRequest request, SampleKeys? keys) {
        if (keys is null) { return false; }
        if (!group.CheckedCheckpoints) {
            group.CheckedCheckpoints = true;
            m_accounts.SimplifyMisses++;
            m_accounts.ContourMisses++;
        }

        var missed = group.ProbeMissed;

        group.ProbeMissed = false;
        if (missed || !keys.Store.MayHoldSamples(keys.Sampling)) {
            m_accounts.SampleMisses++;
            return false;
        }
        // A retired group takes no lattice: its bake no longer plans it.
        if (!group.QueueWork()) { return true; }

        // The probe holds the group until LoadSamples hands it on, so no stage runs and nothing rewrites the request's
        // points (the group's workspace) while the probe hashes them: the request belongs to its holder, as a
        // dispatched one belongs to its ticket's (Complete).
        group.Contouring = true;
        QueueSampleLoad(group, request, keys);
        return true;
    }
    // Its own method, so a probe that returns early above allocates no closure.
    // The load is granted the lattice's output bytes of readback, as a dispatch of it would be (ReadbackBytes), which its
    // read holds until it ends, or which it gives back unread should the pool discard it.
    private void QueueSampleLoad(Group group, in SdfMeshBakeRequest request, SampleKeys keys) {
        var pending = request;
        var granted = request.OutputBytes;

        GrantReadback(bytes: granted);
        // The readback grant and the group's queued-work reference cover
        // the fetch. Only decoding the answer needs a bake worker.
        keys.Store.ReadSamples(() => {
            AnsweredSamples? samples = null;
            bool read;
            try {
                samples = new AnsweredSamples(bake: this, granted: granted);
                var started = SdfMeshBakeReport.StageStart.Now();
                var key = SampleInput(keys, in pending);
                read = !group.Retired && keys.Store.MayHoldSamples(keys.Sampling, key) &&
                    keys.Store.TryReadSamples(keys.Sampling, key, granted, samples.Storage);
                Account(since: started, stage: BakeStage.Load);
            } catch (Exception exception) {
                if (samples is null) { ReleaseReadback(bytes: granted); } else { samples.Release(); }
                EnqueueStage(group, () => Fail(exception: exception, group: group), urgent: true);
                return;
            }
            EnqueueStage(group, () => LoadSamples(group, pending, samples, read), urgent: true, dropped: samples.Release);
        });
    }

    private void LoadSamples(Group group, SdfMeshBakeRequest request, AnsweredSamples samples, bool read) {
        try {
            if (group.Retired) { return; }
            if (read) {
                // The read samples answer the group as a dispatch's would, the group in flight and holding no lattice
                // from the moment its probe is published; the answer's own publication follows it.
                using var answer = new Answer(samples, 0, in request);

                Publish(group: group, site: BakeGate.Checkpoint, apply: () => {
                    if (!GroupList.Holds(group: group)) { return; }
                    group.Contouring = false;
                    group.InFlight = true;
                    group.Next = null;
                    m_accounts.SampleHits++;
                });
                AnswerGroup(group, in request, answer);
                return;
            }

            Publish(group: group, site: BakeGate.Checkpoint, apply: () => {
                group.Contouring = false;
                group.ProbeMissed = true;
            });
        } finally {
            samples.Release();
        }
    }

    // Keeps a dispatched lattice's samples for a later bake under the keys its take recorded, copied now and written on
    // the store's writer; the answer does not wait for the write. The key is taken here, from the request's points, which
    // are its group's workspace: its caller holds the request (Receive).
    private static void KeepSamples(SampleKeys keys, in SdfMeshBakeRequest request, ReadOnlySpan<byte> samples) =>
        keys.Store.KeepSamples(keys.Sampling, samples, key: SampleInput(keys, in request));
}
