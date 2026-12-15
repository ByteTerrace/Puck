using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

public sealed partial class SdfMeshRegionStore {
    // A mesh an exchange may reclaim, the run of look entries that alone name it in the client, and whether it is the
    // floor its group gives up with it.
    internal readonly record struct ExchangeRelease(SdfMesh Mesh, SdfMeshRows.Run Entries, bool GivesFloor);

    private readonly record struct ExchangeKey(SdfWorldTables Client, object Previous, object Next);

    private readonly Dictionary<ExchangeKey, LandingJob> m_exchanges = [];
    private long m_exchangeRefusals;
    private long m_exchangeDeferrals;
    private long m_exchangeSubmissions;
    private readonly List<(SdfWorldTables Client, LandingJob Upload)> m_abandonedExchanges = [];
    private readonly List<ExchangeKey> m_finishedExchanges = [];
    private readonly List<SdfMesh> m_exchangeLeaving = [];
    private readonly List<SdfMesh> m_exchangeArriving = [];
    private readonly List<int> m_exchangeOffsets = [];
    private readonly List<GpuBufferPages.Lease> m_exchangePages = [];

    // The frame thread calls this after the client's frame passed pipeline admission and before it packs new rows.
    // The trial can reclaim only that client's replaced rows. The one frame queue orders all earlier reads before the
    // copy, and the client's row publication fence comes after it. Nothing publishes the replacement on a partial fit.
    // The install point of a replacement's pack: the store's packs are drained first, so one that settled before the
    // trial is taken by it.
    internal bool TryExchange(SdfWorldTables client, object previous, object next,
        IReadOnlyList<ExchangeRelease> releases, IReadOnlyList<SdfMesh> successors, List<(SdfMesh Mesh, bool Product)> ahead) {
        lock (m_gate) {
            if (m_disposed || m_unsubmitted != 0 || m_region.OwesMoves || m_region.OwesCarry || m_region.OwesGathers) { return false; }
            LandPacks();
            var key = new ExchangeKey(client, previous, next);
            m_exchanges.TryGetValue(key, out var upload);
            if (upload is { Submitted: false }) {
                // Provisioning held the attempt. Re-prove the ranges and ask for its buffer again.
                AbandonExchange(key);
                upload = null;
            }
            if (upload is { Settled: false }) { return false; }
            if (upload is null && ExchangePacksOf(client) >= UploadSlots) { return false; }
            if (upload is not null && (!upload.Packed || upload.Unreadable || upload.PackFault is not null || upload.Failures is { Count: > 0 })) {
                if (upload.PackFault?.SourceException is GpuMemoryRefusedException or HostMemoryRefusedException) { m_exchangeRefusals++; }
                AbandonExchange(key);
                return false;
            }

            m_exchangeLeaving.Clear();
            m_exchangeArriving.Clear();
            m_exchangePages.Clear();
            foreach (var (previousMesh, entries, givesFloor) in releases) {
                for (var piece = 0; piece < previousMesh.PieceCount; piece++) {
                    var mesh = previousMesh.Piece(piece);
                    if (!StandsOne(mesh) || !m_uses.TryGetValue(mesh, out var use) || use.Count != 1 ||
                        !ReferenceEquals(use.Clients[0], client) || !client.ReplacesMeshEntries(mesh, entries, use.Names[0].Count)) { continue; }
                    var names = m_arena.AheadNamesOf(mesh);
                    if (names > 0 && !(names == 1 && givesFloor && ahead.Contains((mesh, false)))) { continue; }
                    if (!m_exchangeLeaving.Contains(mesh)) { m_exchangeLeaving.Add(mesh); }
                }
            }
            foreach (var successor in successors) {
                for (var piece = 0; piece < successor.PieceCount; piece++) {
                    var mesh = successor.Piece(piece);
                    if (!Add(mesh) || (mesh.GeometrySource is { } source && !Add(source))) {
                        AbandonExchange(key);
                        return false;
                    }
                }
            }
            if (m_exchangeLeaving.Count == 0 || m_exchangeArriving.Count is 0 or > GpuRegion.MaxCopyRuns) {
                AbandonExchange(key);
                return false;
            }
            var ranges = m_arena.PlanExchange(m_exchangeLeaving, m_exchangeArriving, m_exchangeOffsets, Backed);
            if (ranges is null) {
                AbandonExchange(key);
                return false;
            }
            if (upload is null) {
                BeginExchange(key: key, jobs: client.Jobs);
                return false;
            }
            // The arena could have placed some pieces while the worker packed. Only copy the pieces that still need it.
            if (m_exchangeArriving.Any(mesh => !upload.Claimed.Contains(mesh))) {
                AbandonExchange(key);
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
                if (error is GpuMemoryRefusedException { Deferred: true }) {
                    m_exchangeDeferrals++;
                } else {
                    if (error is GpuMemoryRefusedException) { m_exchangeRefusals++; }
                    AbandonExchange(key);
                }
                return false;
            } finally {
                m_retired.Hold(commands);
                m_retired.Hold(new UploadSlot(this, slot));
            }
            ReturnLandingBuffer(upload.Buffer, used: true, retire: true);
            m_exchangeSubmissions++;
            ReleasePackClaims(upload);
            _ = m_exchanges.Remove(key);

            foreach (var mesh in m_exchangeLeaving) {
                if (ahead.Remove((mesh, false))) { m_arena.UnnameAhead(mesh, product: false); }
            }
            m_arena.CommitExchange(ranges, m_exchangeLeaving, m_exchangeArriving, m_exchangeOffsets);
            m_version++;
            ForgetArenaMeshes(except: client);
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
            if (StandsOne(mesh)) {
                // A successor that reuses geometry still reads its placement after the exchange.
                _ = m_exchangeLeaving.Remove(mesh);
                return true;
            }
            if (m_exchangeArriving.Contains(mesh)) { return true; }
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

    private void BeginExchange(ExchangeKey key, Puck.Hosting.Jobs.JobPool? jobs) {
        var upload = new LandingJob(this);
        var deferred = false;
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
            m_exchanges.Add(key, upload);
            SubmitPack(job: upload, jobs: jobs);
        } catch (GpuMemoryRefusedException error) when (error.Deferred) {
            // Provisioning is not a refusal. Keep the key visible to the bake through its next
            // observation, even when no work could be submitted to a worker yet.
            m_exchangeDeferrals++;
            m_exchanges[key] = upload;
            deferred = true;
        } catch (Exception error) when (error is GpuMemoryRefusedException or HostMemoryRefusedException) {
            // An exchange replaces every piece in one submission. It cannot land just a prefix.
            m_exchangeRefusals++;
        } finally {
            if (!upload.Submitted && !deferred) {
                _ = m_exchanges.Remove(key);
                ReleasePackClaims(upload);
                ReturnLandingBuffer(upload.Buffer, used: false);
            }
        }
    }

    // A settled pack can still wait for a command slot or earlier readers. Until submission or
    // explicit abandonment the bake must keep its predecessor drawable and the candidate alive.
    internal bool PacksExchange(SdfWorldTables client, object previous, object next) {
        lock (m_gate) {
            return m_exchanges.ContainsKey(new(client, previous, next));
        }
    }

    internal void CancelExchange(SdfWorldTables client, object previous, object next) {
        lock (m_gate) { AbandonExchange(new(client, previous, next)); }
    }

    internal void CancelFormExchanges(SdfWorldTables client, SdfMeshForm form) =>
        PruneFormExchanges(client, (before, after) => !ReferenceEquals(before, form) && !ReferenceEquals(after, form));

    internal void PruneFormExchanges(SdfWorldTables client, Func<SdfMeshForm, SdfMeshForm, bool> holds) {
        lock (m_gate) {
            foreach (var key in m_exchanges.Keys) {
                if (ReferenceEquals(key.Client, client) && key.Previous is SdfMeshForm before && key.Next is SdfMeshForm after &&
                    !holds(before, after)) { m_finishedExchanges.Add(key); }
            }
            FinishExchanges();
        }
    }

    // Lets go of a replacement: one whose pack has settled is released now; one still packing is cancelled and released
    // once its pack settles (ReapExchanges), since a unit may still write its buffer.
    private void AbandonExchange(ExchangeKey key) {
        if (!m_exchanges.Remove(key, out var upload)) { return; }
        if (!upload.Submitted || upload.Settled) { ReleaseExchange(upload); }
        else {
            upload.Cancel();
            m_abandonedExchanges.Add((key.Client, upload));
        }
    }

    private int ExchangePacksOf(SdfWorldTables client) {
        var count = 0;
        foreach (var key in m_exchanges.Keys) { if (ReferenceEquals(key.Client, client)) { count++; } }
        foreach (var (owner, _) in m_abandonedExchanges) { if (ReferenceEquals(owner, client)) { count++; } }
        return count;
    }

    private void PruneExchanges(SdfWorldTables client, List<(SdfMesh Mesh, bool Product)>? ahead) {
        foreach (var (key, upload) in m_exchanges) {
            if (!ReferenceEquals(key.Client, client)) { continue; }
            if (ahead is null || upload.Claimed.Any(mesh => !ahead.Contains((mesh, true)) && !ahead.Contains((mesh, false)))) {
                m_finishedExchanges.Add(key);
            }
        }
        FinishExchanges();
    }

    private void FinishExchanges() {
        foreach (var key in m_finishedExchanges) { AbandonExchange(key); }
        m_finishedExchanges.Clear();
    }

    private void ReapExchanges() {
        if (m_abandonedExchanges.Count == 0) { return; }
        LandPacks();
        for (var index = m_abandonedExchanges.Count - 1; index >= 0; index--) {
            var (_, upload) = m_abandonedExchanges[index];
            if (!upload.Settled) { continue; }
            m_abandonedExchanges.RemoveAt(index);
            ReleaseExchange(upload);
        }
    }

    private void DisposeExchanges() {
        foreach (var upload in m_exchanges.Values) { ReleaseExchange(upload); }
        foreach (var (_, upload) in m_abandonedExchanges) { ReleaseExchange(upload); }
        m_exchanges.Clear();
        m_abandonedExchanges.Clear();
    }

    // Releases a replacement's claims and buffer once its pack has settled, or stops a pack that has not, waiting for the
    // unit writing it at most (LandingJob.Stop), as the store goes.
    private void ReleaseExchange(LandingJob upload) {
        if (upload.Submitted && !upload.Settled) { upload.Stop(); }
        if (upload.PackFault is { } fault) {
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine($"[sdf.mesh-region] replacement packing failed: {fault.SourceException.Message}");
        }
        ReleasePackClaims(upload);
        ReturnLandingBuffer(upload.Buffer, used: false);
    }
}
