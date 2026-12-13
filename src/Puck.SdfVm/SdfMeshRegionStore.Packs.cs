using Puck.Abstractions.Jobs;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

public sealed partial class SdfMeshRegionStore {
    // The packs of the store's landing and replacement jobs run as background jobs of the bake's class on the pool the
    // first residency to start one handed (SdfWorldTables.Jobs), or the process's offline pool: one owner, in submission
    // order, and one channel the store drains under its gate where a pack's words are taken (LandPacks), so a pack that
    // settled before a take is taken by it. Both are made with the first pack, on the pool it runs on then, which they keep.
    private JobPool? m_packPool;
    private JobOwner? m_packOwner;
    private JobChannel<LandingJob>? m_packs;
    // The most packs the channel holds: the landing's one, and a client's replacements up to its upload slots for a few
    // clients at once; a pack that settles past it parks until the store's next drain.
    private const int PackCapacity = (1 + (4 * UploadSlots));

    // Starts packing a job's words on the store's pool. Under the gate.
    private void SubmitPack(LandingJob job, JobPool? jobs) {
        if ((m_packPool is not { } pool) || (m_packOwner is not { } owner) || (m_packs is not { } packs)) {
            pool = (jobs ?? SdfMeshJobs.Offline);
            // A landing's words are what a baked group waits on to be drawn: awaited, never behind the bake's backlog.
            owner = pool.CreateOwner(jobClass: JobClass.Bake, name: "sdf-mesh-region", urgency: JobUrgency.Awaited);
            packs = pool.CreateChannel<LandingJob>(capacity: PackCapacity, discard: static job => job.Dropped = true, name: "sdf-mesh-region");
            (m_packPool, m_packOwner, m_packs) = (pool, owner, packs);
        }
        job.Submitted = true;
        pool.Submit(channel: packs, job: job, owner: owner);
    }
    // Takes every pack that settled since the last drain: its words are ready to land, or its fault to answer. Under the
    // gate, on whichever thread takes, one at a time, so the channel's reading is handed on as each drain ends.
    private void LandPacks() {
        if (m_packs is not { } packs) { return; }
        try {
            while (packs.TryRead(result: out var result)) {
                result.Job.Packed = true;
                result.Job.PackFault = result.Fault;
            }
        } finally {
            packs.ReleaseReader();
        }
    }
    // Retires the store's packs as it goes: every job is cancelled, and what the channel holds is dropped. Each job the
    // store still holds is stopped by its own release (LandingJob.Stop). Under the gate.
    private void RetirePacks() {
        m_packOwner?.Dispose();
        m_packs?.Dispose();
        (m_packPool, m_packOwner, m_packs) = (null, null, null);
    }
}
