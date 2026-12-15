using System.Runtime.ExceptionServices;
using Puck.Abstractions.Memory;
using Puck.Hosting.Jobs;

namespace Puck.SdfVm;

// The volume's upkeep, two kinds of job of the volume's (UpkeepJob): the refill of the windows a move left holding
// other cells' probes (Refill), which a lighting-converged frame runs itself where no job of it runs (AwaitRefill), and
// the probe caches' retention, growth and release (Upkeep), which no frame waits for. Each job runs rounds, a unit
// ending at the first round's end past the pool's unit bound, until none is owed.
//
// Invariant: no hold of the gate either takes spans a scan of a window or a table, so a frame's staging, which takes
// the same gate, never waits on one. Enforced here and in ProbeCache: a refill lists its cells outside the gate,
// reading the volume's words under a hold of the reader epochs as the worker's listing does (List), and writes what
// it composed RefillStepCells cells a hold; a cache's upkeep visits ProbeCache.StepSlots slots a hold and allocates its
// tables outside the gate (ProbeCache.Upkeep).
public sealed partial class SdfMeshIrradiance {
    // The cells one hold of the gate writes at most as a refill commits.
    private const int RefillStepCells = 1024;
    // The refill and the caches' upkeep in flight as jobs of the volume's, until a staging lands them or the channel
    // drops them, and the caches' upkeep's completion, which a drain that stopped for room parks on (AwaitRoom). Under
    // the gate.
    private UpkeepJob? m_refillJob;
    private UpkeepJob? m_upkeepJob;
    private Task? m_cacheUpkeep;

    // Owes the refill of the windows the volume just moved, and starts it unless it runs. A lighting-converged frame runs
    // it itself where no job of it runs (AwaitRefill). Under the gate.
    private void OweRefill() {
        m_windowVersion++;
        m_refillOwed = true;
        foreach (var level in m_levels) { level.Unwritten = (m_layout.Measures(level: level.Index) ? m_layout.CountOf(level: level.Index) : 0); }
        if (m_refillRunning || m_disposed) { return; }
        m_refillRunning = true;

        var job = (m_refillJob = new UpkeepJob(refill: true, volume: this));

        m_refill = job.Ended.Task;
        Submit(job: job);
    }
    // The window slots' unwritten count (Level.Unwritten) has one door each way. A refill round's scan reads the slots
    // outside the gate and sets the count at its commit; a landing that writes a slot its cell lacked (NoteLanded) takes one
    // off, unless a scan runs, when it records the slot and the commit takes it off only if the scan counted it. So a
    // landing is never counted twice. The scan's bits (m_refillScan, by volume slot) are the refill's alone; the flag and
    // the landings it holds are under the gate.
    private bool m_refillScanning;
    private readonly List<(int Level, int Slot)> m_landedDuringScan = [];
    private ulong[] m_refillScan = [];
    // Counts a landing into a slot its cell lacked; under the gate.
    private void NoteLanded(int level, int slot) {
        if (m_refillScanning) { m_landedDuringScan.Add(item: (level, slot)); } else { m_levels[level].Unwritten--; }
    }
    // Starts the caches' upkeep unless it runs, nothing is owed or the volume is released. Under the gate.
    private void OweUpkeep() {
        if (m_upkeepRunning || m_disposed || !CachesOwe()) { return; }
        m_upkeepRunning = true;

        var job = (m_upkeepJob = new UpkeepJob(refill: false, volume: this));

        m_cacheUpkeep = job.Ended.Task;
        Submit(job: job);
    }
    // Whether any level's probe cache owes the upkeep work. Under the gate.
    private bool CachesOwe() {
        foreach (var level in m_levels) {
            if (level.Cache.Owes) { return true; }
        }
        // A hold can outlast the final landing. The next staging after it closes can release the retired blocks
        // even when no cache changed. A pinned bucket on its own never keeps a job running.
        return OwesCompaction || m_blocks.CanReclaim;
    }
    // Refills until no refill is owed or, `bounded`, until the first round's end past the unit's bound; answers whether a
    // refill is still owed. A refill that faults leaves its refill owed, so Settling holds a converging frame, which
    // reports the fault (AwaitRefill); the next window move starts it again. Outside the gate.
    private bool Refill(JobUnit unit, bool bounded) {
        try {
            while (true) {
                lock (m_gate) {
                    if (!m_refillOwed || m_disposed) {
                        m_refillRunning = false;
                        return false;
                    }
                }
                RefillRound();
                if (bounded && unit.Spent) { return true; }
            }
        } catch {
            lock (m_gate) { m_refillRunning = false; }
            throw;
        }
    }
    // Runs the caches' rounds until none owes work or the unit's bound has passed; answers whether a cache still owes
    // work. A round that faults ends the upkeep, which the next window move or landing starts again. Outside the gate.
    private bool Upkeep(JobUnit unit) {
        try {
            while (true) {
                lock (m_gate) {
                    if (m_disposed || !CachesOwe()) {
                        m_upkeepRunning = false;
                        return false;
                    }
                }
                foreach (var level in m_levels) { level.Cache.Upkeep(gate: m_gate); }
                CompactCache();
                // One pass per volume, with the compactor's own hold closed and the gate open.
                _ = m_blocks.Reclaim(release: static item => item.Reclaim());
                if (unit.Spent) { return true; }
            }
        } catch {
            lock (m_gate) { m_upkeepRunning = false; }
            throw;
        }
    }

    // A refill (Refill) or a run of the caches' upkeep (Upkeep), as a job of the volume's. Ended completes as the job ends
    // its work (a fault with it), or as it is dropped unrun, so whoever waits on it (a disposal, a drain that stopped for
    // room, a converging frame that reports a refill's fault) never waits on a job that will not run; a trace run parked
    // on it is woken as it completes (WakeTrace).
    private sealed class UpkeepJob(SdfMeshIrradiance volume, bool refill) : VolumeJob(rank: (refill ? RefillRank : UpkeepRank), volume: volume) {
        public TaskCompletionSource Ended { get; } = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

        protected override JobStep RunUnit(JobUnit unit) {
            try {
                if (!CancellationRequested && (refill ? Volume.Refill(bounded: true, unit: unit) : Volume.Upkeep(unit: unit))) { return JobStep.Continue; }
            } catch (Exception exception) {
                _ = Ended.TrySetException(exception: exception);
                Volume.WakeTrace();
                return JobStep.Done;
            }
            _ = Ended.TrySetResult();
            Volume.WakeTrace();
            return JobStep.Done;
        }
        public override void Land(ExceptionDispatchInfo? fault) => Drop();
        // Under the gate: a job that ran its work to its end has nothing to give back; one dropped unrun no longer runs,
        // so the next owing starts another.
        public override void Drop() {
            var volume = Volume;

            if (refill) {
                if (ReferenceEquals(objA: volume.m_refillJob, objB: this)) {
                    volume.m_refillJob = null;
                    volume.m_refillRunning = false;
                }
            } else if (ReferenceEquals(objA: volume.m_upkeepJob, objB: this)) {
                volume.m_upkeepJob = null;
                volume.m_upkeepRunning = false;
            }
            _ = Ended.TrySetResult();
            volume.WakeTrace();
        }
    }
    // One refill of the moved windows. It lists, outside the gate, each window's cells whose slots hold another cell's
    // probe, reading the words the volume published at the listing under a hold of the reader epochs, and composes the
    // cached ones; then it writes them RefillStepCells cells a hold, each only if its slot still lacks its cell, unless a
    // window moved meanwhile, when the next round lists the new windows. A probe that lands in between stores itself and
    // is left as it stands.
    private void RefillRound() {
        int version;
        Layout layout;
        (int X, int Y, int Z)[] lows;
        VolumeWords volume;
        bool device;
        Span<int> unwritten = stackalloc int[SdfMeshIrradianceProbe.Levels];

        using (var hold = m_blocks.Enter()) {
            lock (m_gate) {
                if (!m_refillOwed) { return; }
                version = m_windowVersion;
                layout = m_layout;
                lows = Lows();
                volume = m_volume;
                device = (GpuTrace is not null);
                m_refillScanning = true;
                m_landedDuringScan.Clear();
            }

            var cells = 0L;

            m_refillCells.Clear();
            ArrayCapacity.EnsureScratch(ref m_refillScan, ((layout.TotalCount + 63) >> 6));
            Array.Clear(array: m_refillScan);
            for (var level = 0; (level < m_levels.Length); level++) {
                unwritten[level] = 0;
                if (!layout.Measures(level: level)) { continue; }

                var low = lows[level];
                var dims = layout.DimsOf(level: level);
                var offset = layout.OffsetOf(level: level);
                var cache = m_levels[level].Cache;

                for (var z = low.Z; (z < (low.Z + dims.Z)); z++) {
                    for (var y = low.Y; (y < (low.Y + dims.Y)); y++) {
                        for (var x = low.X; (x < (low.X + dims.X)); x++) {
                            var slot = offset + SlotOf(dims: dims, x: x, y: y, z: z);

                            cells++;
                            if (volume.Holds(slot, (x, y, z))) { continue; }
                            unwritten[level]++;
                            m_refillScan[slot >> 6] |= (1UL << (slot & 63));
                            // GPU records are restored by a selected relight and its guarded device commit.
                            if (!device && cache.ContainsKey(key: (x, y, z))) { m_refillCells.Add(item: (level, (x, y, z))); }
                        }
                    }
                }
            }
            Counters.Add(amount: cells, kind: RefillCells);
        }

        // Native, for this round alone: a window that jumps far composes every slot, and the words are written before
        // the round ends, so none of a volume's size stays held between refills.
        using var composedWords = OwnedBuffer<uint>.OfLength(allocator: m_allocator, clear: false, length: (m_refillCells.Count * SdfMeshIrradianceProbe.ProbeWords));
        var composed = ComposeCells(cells: m_refillCells, words: composedWords);
        var index = 0;
        var first = true;

        while (true) {
            lock (m_gate) {
                if (version != m_windowVersion) { return; }
                if (first) {
                    // Within one window version a slot only comes to hold its cell. A landing while the scan ran recorded
                    // its slot rather than counting it (NoteLanded), and only one the scan counted unwritten is taken off.
                    foreach (var (level, slot) in m_landedDuringScan) {
                        if ((m_refillScan[slot >> 6] & (1UL << (slot & 63))) != 0UL) { unwritten[level]--; }
                    }
                    for (var level = 0; (level < m_levels.Length); level++) { m_levels[level].Unwritten = unwritten[level]; }
                    m_refillScanning = false;
                    m_landedDuringScan.Clear();
                    first = false;
                }

                var end = Math.Min(val1: composed, val2: (index + RefillStepCells));

                for (; (index < end); index++) {
                    var (level, cell) = m_refillCells[index];

                    if (Holds(cell: cell, level: level)) { continue; }
                    composedWords.AsSpan(length: SdfMeshIrradianceProbe.ProbeWords, start: (index * SdfMeshIrradianceProbe.ProbeWords))
                        .CopyTo(destination: SlotWords(cell: cell, level: level));
                    m_levels[level].Unwritten--;
                }
                Counters.Count(kind: RefillSteps);
                if (index >= composed) {
                    m_refillOwed = false;
                    SettleGeometryPayments();
                    return;
                }
            }
        }
    }
}
