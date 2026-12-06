using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

public sealed partial class SdfMeshRegionStore {
    internal readonly record struct ExchangeRelease(SdfMesh Mesh, SdfMeshRows.Run Rows, bool GivesFloor);

    private sealed class Exchange(SdfWorldTables client, object previous, object next, LandingJob upload) {
        public readonly SdfWorldTables Client = client;
        public readonly object Previous = previous;
        public readonly object Next = next;
        public readonly LandingJob Upload = upload;
    }

    private Exchange? m_exchange;
    private readonly List<SdfMesh> m_exchangeLeaving = [];
    private readonly List<SdfMesh> m_exchangeArriving = [];
    private readonly List<int> m_exchangeOffsets = [];
    private readonly List<GpuBufferPages.Lease> m_exchangePages = [];

    // The frame thread calls this after the client's frame passed pipeline admission and before it packs new rows.
    // The trial can reclaim only that client's replaced rows. The one frame queue orders all earlier reads before the
    // copy, and the client's row publication fence comes after it. Nothing publishes the replacement on a partial fit.
    internal bool TryExchange(SdfWorldTables client, object previous, object next,
        IReadOnlyList<ExchangeRelease> releases, IReadOnlyList<SdfMesh> successors, List<(SdfMesh Mesh, bool Product)> ahead) {
        lock (m_gate) {
            if (m_disposed || m_unsubmitted != 0 || m_region.OwesMoves || m_region.OwesCarry || m_region.OwesGathers) { return false; }
            if (m_exchange is { } held && (!ReferenceEquals(held.Client, client) ||
                !ReferenceEquals(held.Previous, previous) || !ReferenceEquals(held.Next, next))) { return false; }
            if (m_exchangeCanceled || m_exchange is { Upload.Pack.IsCompleted: false }) { return false; }

            m_exchangeLeaving.Clear();
            m_exchangeArriving.Clear();
            m_exchangePages.Clear();
            foreach (var (previousMesh, rows, givesFloor) in releases) {
                for (var piece = 0; piece < previousMesh.PieceCount; piece++) {
                    var mesh = previousMesh.Piece(piece);
                    if (!StandsOne(mesh) || !m_uses.TryGetValue(mesh, out var use) || use.Count != 1 ||
                        !ReferenceEquals(use.Clients[0], client) || !client.ReplacesMeshRows(mesh, rows, use.Rows[0])) { continue; }
                    var names = m_arena.AheadNamesOf(mesh);
                    if (names > 0 && !(names == 1 && givesFloor && ahead.Contains((mesh, false)))) { continue; }
                    if (!m_exchangeLeaving.Contains(mesh)) { m_exchangeLeaving.Add(mesh); }
                }
            }
            if (m_exchangeLeaving.Count == 0) { return false; }
            foreach (var successor in successors) {
                for (var piece = 0; piece < successor.PieceCount; piece++) {
                    var mesh = successor.Piece(piece);
                    if (!Add(mesh) || (mesh.GeometrySource is { } source && !Add(source))) { return false; }
                }
            }
            if (m_exchangeArriving.Count is 0 or > GpuRegion.MaxCopyRuns) { return false; }
            var ranges = m_arena.PlanExchange(m_exchangeLeaving, m_exchangeArriving, m_exchangeOffsets, Backed);
            if (ranges is null) { return false; }
            if (m_exchange is null) {
                BeginExchange(client, previous, next);
                return false;
            }

            var upload = m_exchange.Upload;
            if (upload.Pack is not { IsCompletedSuccessfully: true } || upload.Failures is { Count: > 0 }) {
                return false;
            }
            // The arena could have placed some pieces while the worker packed. Only copy the pieces that still need it.
            if (m_exchangeArriving.Any(mesh => !upload.Claimed.Contains(mesh))) {
                FinishCanceledExchange();
                return false;
            }
            if (!m_freeUploadSlots.TryPop(out var slot)) { return false; }
            var services = m_device.Services;
            var commands = new GpuCommandSlot(new GpuObjectName(owner: SdfWorldTables.ObjectOwner, part: "mesh-exchange"));
            try {
                commands.Record(services, this, (recorder, commandBuffer, store) => {
                    for (var index = 0; index < store.m_exchangeArriving.Count; index++) {
                        var mesh = store.m_exchangeArriving[index];
                        var slice = upload.Slices.Find(slice => ReferenceEquals(slice.Mesh, mesh));
                        if (!store.m_region.TryOweGather(upload.Buffer!, slice.Source,
                            (long)store.m_exchangeOffsets[index] * sizeof(uint), slice.Count)) {
                            throw new InvalidOperationException("The admitted mesh exchange could not record its copy.");
                        }
                    }
                    store.m_region.Flush(slot);
                    GpuRegionCopyRecording.RecordFlushed(recorder, Readers, commandBuffer, store.m_region, slot);
                });
                commands.Submit(services);
            } catch (Exception error) when (error is GpuMemoryRefusedException or GpuCreationFaultException or
                GpuRecordingFaultException or GpuSubmissionAbandonedException) {
                m_region.CancelGathers(upload.Buffer!);
                return false;
            } finally {
                m_retired.Hold(commands);
                m_retired.Hold(new UploadSlot(this, slot));
            }
            ReturnLandingBuffer(upload.Buffer, used: true, retire: true);
            ReleasePackClaims(upload);
            m_exchange = null;

            foreach (var mesh in m_exchangeLeaving) {
                if (ahead.Remove((mesh, false))) { m_arena.UnnameAhead(mesh, product: false); }
            }
            m_arena.CommitExchange(ranges, m_exchangeLeaving, m_exchangeArriving, m_exchangeOffsets);
            m_version++;
            ForgetArenaMeshes(planner: client);
            for (var index = 0; index < m_exchangeArriving.Count; index++) {
                var mesh = m_exchangeArriving[index];
                // Keep the new range through the pack that replaces the old rows. The next ahead publication
                // removes this name after the draw rows have acquired theirs.
                m_arena.NameAhead(mesh, product: false);
                ahead.Add((mesh, false));
                Recompose(mesh);
                m_pages[mesh] = m_exchangePages[index];
                _ = m_owed.Remove(mesh);
                ForgetLanding(mesh);
                Notify(mesh, except: client);
            }
            m_exchangeLeaving.Clear();
            m_exchangeArriving.Clear();
            m_exchangePages.Clear();
            return true;
        }

        bool Add(SdfMesh mesh) {
            if (StandsOne(mesh) || m_exchangeArriving.Contains(mesh)) { return true; }
            if (mesh.Lost) { return false; }
            if (!RefusesAheadOne(mesh) || m_arena.NamesDraw(mesh)) { return false; }
            if (m_arena.Placements.ContainsKey(mesh)) { m_exchangeLeaving.Add(mesh); }
            m_exchangeArriving.Add(mesh);
            return true;
        }
        bool Backed(int offset, int words) {
            if (m_region.TryLease((long)offset * sizeof(uint), (long)words * sizeof(uint)) is not { } lease) { return false; }
            m_exchangePages.Add(lease);
            return true;
        }
    }

    private void BeginExchange(SdfWorldTables client, object previous, object next) {
        var upload = new LandingJob(this) { Packer = new MeshWords() };
        try {
            foreach (var mesh in m_exchangeArriving) {
                if (!mesh.TryAcquire(cached: false)) { return; }
                upload.Claimed.Add(mesh);
                var words = SdfMeshRegion.PlacedWordsOf(mesh);
                upload.Slices.Add(new LandingSlice(mesh, new LandingProgress(words), Word: 0, Count: words, Source: upload.Words, Own: 0));
                upload.Words = checked(upload.Words + words);
            }
            upload.Buffer = TakeLandingBuffer((ulong)upload.Words * sizeof(uint));
            upload.PackedSlices = new bool[upload.Slices.Count];
            Array.Fill(upload.PackedSlices, true);
            upload.Pack = Task.Run(upload.PackWords);
            m_exchange = new Exchange(client, previous, next, upload);
        } catch (Exception error) when (error is GpuMemoryRefusedException or HostMemoryRefusedException) {
            // The group will accept its coarser tier if storage remains tight.
        } finally {
            if (upload.Pack is null) {
                ReleasePackClaims(upload);
                ReturnLandingBuffer(upload.Buffer, used: false);
            }
        }
    }

    internal void CancelExchange(SdfWorldTables client, object? previous = null, object? next = null) {
        lock (m_gate) {
            if (m_exchange is not { } held || !ReferenceEquals(held.Client, client) ||
                (ReferenceEquals(held.Previous, previous) && ReferenceEquals(held.Next, next))) { return; }
            if (held.Upload.Pack is { IsCompleted: true }) { FinishCanceledExchange(); }
            else { m_exchangeCanceled = true; }
        }
    }

    private bool m_exchangeCanceled;

    private void FinishCanceledExchange() {
        if (m_exchange is not { } held) { return; }
        try {
            held.Upload.Pack?.GetAwaiter().GetResult();
        } catch (Exception error) {
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine($"[sdf.mesh-region] replacement packing failed: {error.Message}");
        } finally {
            ReleasePackClaims(held.Upload);
            ReturnLandingBuffer(held.Upload.Buffer, used: false);
            m_exchange = null;
            m_exchangeCanceled = false;
        }
    }
}
