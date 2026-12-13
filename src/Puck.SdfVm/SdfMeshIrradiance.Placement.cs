using System.Numerics;
using Puck.Abstractions.Jobs;
using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradiance {
    // The trials a probe still unresolved traces in one round on the GPU, at first and at most: each round doubles them,
    // so a probe that resolves at its n-th trial costs fewer than 2n trial traces and about log2(n) rounds, where a round
    // a trial would cost a round trip each. The CPU reference traces one a round; the chosen trial is the same.
    private const int FirstPlacementTrials = 4;
    private const int MostPlacementTrials = 32;

    // One placement algorithm for the CPU reference and GPU runtime. An origin stands clear when its own trace says so
    // (StandsClear): the trace that lights a probe is the one measurement of where it stands, so no second query of the
    // geometry judges a trial. A probe its first trace leaves unclear tries the offsets in order (the pushed one, then
    // Candidates), skipping those outside its cell and the lattice trials its centre's ray toward them finds closed
    // (SdfMeshProbeDepth.OpenToward), and keeps the first whose trace leaves it clear. Each round traces every unresolved
    // probe's next trials together, and the coordinator waits once per round, never once per ray, trial or worker thread. A probe's trials
    // after the one it keeps are traced and discarded, so the offset kept does not depend on how many a round traces.
    // On the GPU each placed probe's traces also land in the device hit cache: its first trace in one fresh slot, each
    // trial in a slot of its own. `fresh` receives the slot holding the hits the probe keeps, which also rides its
    // ProbeData (GpuSlot) for its relight to adopt (AdoptGpuHits); every other slot is freed here.
    // The answer is the worker's placement scratch (PlacementScratch.Result), valid until its next batch: BatchTraced
    // reads it before it places another.
    private ProbeData[] PlaceBatch(List<Candidate> candidates, int first, int count, Layout layout, (int X, int Y, int Z)[] lows,
        SdfMeshIrradianceScene scene, int geometry, ProbeBlock block, ForkTarget fork, uint[] fresh) {
        var scratch = (m_placement ??= new PlacementScratch());

        // Allocated before the first slot is taken: past the catch below nothing may fail, since the slots it frees would
        // then be freed by no one (the caller frees only what its fresh array names once this returns).
        scratch.Take(count: count);
        var centres = scratch.Centres;
        var spacings = scratch.Spacings;
        var pushed = scratch.Pushed;
        var offsets = scratch.Offsets;
        var pending = scratch.Pending;
        var valid = scratch.Valid;
        var inside = scratch.Inside;
        // The next offset each unresolved probe tries: -1 the pushed one, then each candidate's index.
        var next = scratch.Next;
        // A probe's saved words are written in Place before the result loop reads them, so the scratch keeps stale words
        // only for probes that read none. Rented for the batch alone and returned once its results are read.
        using var savedHits = OwnedBuffer<uint>.OfLength(allocator: m_allocator, clear: false, length: (count * SdfMeshProbeDepth.HitWords));
        var indices = scratch.Indices;
        var clearance = SdfMeshIrradianceProbe.Clearance;
        var trace = GpuTrace;
        var trialSlots = scratch.TrialSlots;
        // A round's trials: each one's probe and offset, in each probe's order, and on the GPU the cache slot it traces into.
        var trialProbes = scratch.TrialProbes;
        var trialOffsets = scratch.TrialOffsets;
        var roundSlots = scratch.RoundSlots;
        var trialSky = scratch.TrialSky;
        var result = scratch.Result;

        Array.Fill(fresh, NoGpuHits, 0, count);
        Array.Fill(trialSlots, NoGpuHits, 0, count);
        Array.Fill(next, -1, 0, count);
        for (var i = 0; i < count; i++) {
            var candidate = candidates[first + i];
            if (!candidate.Trace) { continue; }
            spacings[i] = layout.SpacingOf(candidate.Level);
            centres[i] = new Vector3(candidate.Cell.X + 0.5f, candidate.Cell.Y + 0.5f, candidate.Cell.Z + 0.5f) * spacings[i];
            indices.Add(i);
        }

        try {
            TraceFirst();
            Place();
        } catch {
            if (trace is not null) {
                for (var i = 0; i < count; i++) {
                    if (fresh[i] != NoGpuHits) { m_hitSlots.Free(slot: (int)fresh[i]); }
                    if (trialSlots[i] != NoGpuHits) { m_hitSlots.Free(slot: (int)trialSlots[i]); }
                }
                foreach (var slot in roundSlots) { m_hitSlots.Free(slot: (int)slot); }
                Array.Fill(fresh, NoGpuHits, 0, count);
            }
            throw;
        }
        for (var i = 0; i < count; i++) {
            if (!candidates[first + i].Trace) { continue; }
            if (!valid[i]) {
                savedHits.GetSpan().Slice(i * SdfMeshProbeDepth.HitWords, SdfMeshProbeDepth.HitWords).CopyTo(block.Hits(i));
                SummarizeHits(block.Hits(i), block.Sky(i), out inside[i]);
                offsets[i] = Vector3.Zero;
            }
            // A probe valid after a trial keeps its trial's slot; any other keeps its first trace's.
            if (trialSlots[i] != NoGpuHits) {
                m_hitSlots.Free(slot: (int)fresh[i]);
                fresh[i] = trialSlots[i];
            }
            result[i] = new ProbeData(Geometry: geometry, HitsBlock: block.Index, HitIndex: i, Inside: inside[i], Invalid: !valid[i], Offset: offsets[i],
                GpuSlot: (fresh[i] == NoGpuHits) ? 0u : fresh[i], Reach: FarthestHit(hits: block.Hits(i), limit: layout.Reach, out var frontHit, out var openSkyGroups), ReceivesSurface: valid[i] && frontHit, OpenSkyGroups: openSkyGroups);
        }
        return result;

        // A probe whose own trace leaves it clear stays at its centre. Any other asks the hierarchy once for the
        // nearest surface within its cell's reach, which places its pushed trial past that surface by the clearance and
        // says whether any trial could free it; probes are independent, so they ask in parallel, on the volume's pool.
        void Place() {
            fork.For(count: indices.Count, least: ForkProbes, body: j => {
                var i = indices[j];
                var hits = block.Hits(i);

                hits.CopyTo(savedHits.GetSpan().Slice(i * SdfMeshProbeDepth.HitWords));
                valid[i] = StandsClear(hits: hits, inside: inside[i]);
                if (valid[i]) { return; }
                pending[i] = scene.TryNearestSurface(centres[i], (0.5f * spacings[i]).Length() + clearance, out var surface, out var normal, out _);
                pushed[i] = surface + normal * (1.25f * clearance) - centres[i];
            });
            for (var trials = ((trace is null) ? 1 : FirstPlacementTrials); ; trials = Math.Min(val1: (2 * trials), val2: MostPlacementTrials)) {
                trialProbes.Clear();
                trialOffsets.Clear();
                // Each round's trials hold cache slots until it lands, so a round takes no more than the cache has free, and
                // at least one, whose slot AllocateGpuHits finds by trimming as any trace's.
                var room = (trace is null) ? int.MaxValue : Math.Max(val1: m_hitSlots.FreeCount, val2: 1);
                for (var i = 0; i < count; i++) {
                    if (!pending[i] || valid[i]) { continue; }
                    var centreHits = savedHits.GetSpan().Slice(start: (i * SdfMeshProbeDepth.HitWords), length: SdfMeshProbeDepth.HitWords);

                    for (var taken = 0; (taken < trials) && (trialProbes.Count < room) && (next[i] < Candidates.Length); next[i]++) {
                        var trial = next[i] < 0 ? pushed[i] : Candidates[next[i]] * spacings[i];
                        var reach = 0.5f * spacings[i];
                        if (MathF.Abs(trial.X) > reach.X || MathF.Abs(trial.Y) > reach.Y || MathF.Abs(trial.Z) > reach.Z) { continue; }
                        // The pushed trial stands where the exact nearest surface puts it; a lattice trial is traced only
                        // where the centre's own ray toward it finds open air, so a buried or hugging one costs no trace.
                        if ((next[i] >= 0) && !SdfMeshProbeDepth.OpenToward(clearance: clearance, hits: centreHits, offset: trial)) { continue; }
                        trialProbes.Add(i);
                        trialOffsets.Add(trial);
                        taken++;
                    }
                }
                if (trialProbes.Count == 0) { return; }
                Counters.Add(amount: trialProbes.Count, kind: PlacementTrials);
                TraceTrials();
            }
        }

        void TraceFirst() {
            if (indices.Count == 0) { return; }
            var traced = indices.Count;
            var origins = scratch.Origins(count: traced);

            for (var j = 0; j < traced; j++) { origins[j] = new Vector4(centres[indices[j]], layout.Reach); }
            if (trace is not null) {
                var slots = scratch.Slots(count: traced);
                for (var j = 0; j < traced; j++) {
                    slots[j] = fresh[indices[j]] = AllocateGpuHits(layout: layout, lows: lows);
                }
                var hits = trace.Trace(scene, origins.AsMemory(start: 0, length: traced), slots.AsMemory(start: 0, length: traced), GpuHitCapacity, answer: GpuAnswer);
                for (var j = 0; j < indices.Count; j++) {
                    var i = indices[j];
                    hits.Slice(j * SdfMeshProbeDepth.HitWords, SdfMeshProbeDepth.HitWords).CopyTo(block.Hits(i));
                    SummarizeHits(block.Hits(i), block.Sky(i), out inside[i]);
                }
            } else {
                fork.For(count: indices.Count, least: 1, body: j => {
                    var i = indices[j];
                    TraceHits(centres[i], layout, scene, block.Hits(i), block.Sky(i), out inside[i]);
                });
            }
        }

        // Traces the round's trials and keeps, for each probe, its first trial the trace leaves outside geometry, with its
        // hits and, on the GPU, its cache slot; the round's other slots are freed.
        void TraceTrials() {
            if (trace is null) {
                // One trial a probe a round: it traces straight into the probe's block, as the first trace did.
                fork.For(count: trialProbes.Count, least: 1, body: j => {
                    var i = trialProbes[j];
                    offsets[i] = trialOffsets[j];
                    TraceHits(centres[i] + offsets[i], layout, scene, block.Hits(i), block.Sky(i), out inside[i]);
                });
                foreach (var i in trialProbes) { valid[i] = StandsClear(hits: block.Hits(i), inside: inside[i]); }
                return;
            }
            var round = trialProbes.Count;
            var origins = scratch.Origins(count: round);
            var slots = scratch.Slots(count: round);

            roundSlots.Clear();
            // The list holds every slot the round takes before the first is taken, so adding one never fails after its
            // slot is allocated, where the catch that frees the round's slots could not find it.
            _ = roundSlots.EnsureCapacity(capacity: round);
            for (var j = 0; j < round; j++) {
                origins[j] = new Vector4(centres[trialProbes[j]] + trialOffsets[j], layout.Reach);
                roundSlots.Add(AllocateGpuHits(layout: layout, lows: lows));
                slots[j] = roundSlots[j];
            }
            var hits = trace.Trace(scene, origins.AsMemory(start: 0, length: round), slots.AsMemory(start: 0, length: round), GpuHitCapacity, answer: GpuAnswer);
            for (var j = 0; j < round; j++) {
                var i = trialProbes[j];
                var answer = hits.Slice(j * SdfMeshProbeDepth.HitWords, SdfMeshProbeDepth.HitWords);
                if (!valid[i]) {
                    _ = SummarizeHits(answer, trialSky, out var trialInside);
                    if (StandsClear(hits: answer, inside: trialInside)) {
                        answer.CopyTo(block.Hits(i));
                        SummarizeHits(block.Hits(i), block.Sky(i), out inside[i]);
                        offsets[i] = trialOffsets[j];
                        valid[i] = true;
                        trialSlots[i] = roundSlots[j];
                        continue;
                    }
                }
                m_hitSlots.Free(slot: (int)roundSlots[j]);
            }
            roundSlots.Clear();
        }
    }

    // Whether an origin's own trace leaves it in the open: at most InsideShare of its rays met back faces, and no ray met
    // a surface within Clearance of it. The one test for a centre and every trial, on the CPU and the GPU alike.
    private static bool StandsClear(ReadOnlySpan<uint> hits, float inside) =>
        ((inside <= SdfMeshIrradianceProbe.InsideShare) && (SdfMeshProbeDepth.NearestHit(hits: hits) >= SdfMeshIrradianceProbe.Clearance));

    // The worker's placement scratch, kept from batch to batch as m_gpuFresh is: PlaceBatch runs on the volume's one
    // worker, one batch at a time.
    private PlacementScratch? m_placement;

    // What PlaceBatch fills for one batch: each array holds at least the batch's probes, its first `count` entries cleared
    // by Take as a fresh array's would be, and the lists emptied. The trace origins and slots are sized per trace.
    private sealed class PlacementScratch {
        public Vector3[] Centres = [];
        public Vector3[] Spacings = [];
        public Vector3[] Pushed = [];
        public Vector3[] Offsets = [];
        public bool[] Pending = [];
        public bool[] Valid = [];
        public float[] Inside = [];
        public int[] Next = [];
        public uint[] TrialSlots = [];
        public ProbeData[] Result = [];
        public readonly List<int> Indices = [];
        public readonly List<int> TrialProbes = [];
        public readonly List<Vector3> TrialOffsets = [];
        public readonly List<uint> RoundSlots = [];
        public readonly float[] TrialSky = new float[6];
        private Vector4[] m_origins = [];
        private uint[] m_slots = [];

        public void Take(int count) {
            Cleared(array: ref Centres, count: count);
            Cleared(array: ref Spacings, count: count);
            Cleared(array: ref Pushed, count: count);
            Cleared(array: ref Offsets, count: count);
            Cleared(array: ref Pending, count: count);
            Cleared(array: ref Valid, count: count);
            Cleared(array: ref Inside, count: count);
            Cleared(array: ref Next, count: count);
            Cleared(array: ref TrialSlots, count: count);
            Cleared(array: ref Result, count: count);
            Indices.Clear();
            TrialProbes.Clear();
            TrialOffsets.Clear();
            RoundSlots.Clear();
            Array.Clear(array: TrialSky);
        }
        public Vector4[] Origins(int count) => ArrayCapacity.EnsureScratch(array: ref m_origins, required: count);
        public uint[] Slots(int count) => ArrayCapacity.EnsureScratch(array: ref m_slots, required: count);
        private static void Cleared<T>(ref T[] array, int count) {
            if (array.Length >= count) {
                Array.Clear(array: array, index: 0, length: count);
            } else {
                _ = ArrayCapacity.EnsureScratch(array: ref array, required: count);
            }
        }
    }
}
