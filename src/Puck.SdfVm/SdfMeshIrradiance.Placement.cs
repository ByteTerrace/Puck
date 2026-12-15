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

    // One placement algorithm for the CPU reference and GPU runtime, run as stages of the trace run's batch (PlaceBegin,
    // PlaceStep). An origin stands clear when its own trace says so (StandsClear): the trace that lights a probe is the one
    // measurement of where it stands, so no second query of the geometry judges a trial. A probe its first trace leaves
    // unclear tries the offsets in order (the pushed one, then Candidates), skipping those outside its cell and the lattice
    // trials its centre's ray toward them finds closed (SdfMeshProbeDepth.OpenToward), and keeps the first whose trace
    // leaves it clear. Each round traces every unresolved probe's next trials together, and the run parks once per round,
    // never once per ray, trial or worker thread. A probe's trials after the one it keeps are traced and discarded, so the
    // offset kept does not depend on how many a round traces.
    // On the GPU each placed probe's traces also land in the device hit cache: its first trace in one fresh slot, each
    // trial in a slot of its own. The batch's fresh array (m_gpuFresh) receives the slot holding the hits the probe keeps,
    // which also rides its ProbeData (GpuSlot) for its relight to adopt (AdoptGpuHits); every other slot is freed here.
    // The answer is the run's placement scratch (PlacementScratch.Result), valid until its next batch: the batch's relights
    // read it before it places another.

    // Begins placing a batch's traced probes into its hit block. Its saved hits are rented before the first slot is taken,
    // so past here nothing but a stage may fail, and a stage's failure frees what the placement took (PlaceFailed).
    private void PlaceBegin(BatchState batch) {
        var scratch = (m_placement ??= new PlacementScratch());
        var (candidates, first, count) = (batch.Candidates!, batch.First, batch.Count);
        var layout = batch.Snapshot.Layout;
        var fresh = m_gpuFresh;

        scratch.Take(count: count);
        // A probe's saved words are written in Nearest before the result stage reads them, so the scratch keeps stale words
        // only for probes that read none. Rented for the batch alone and returned once its results are read.
        scratch.SavedHits = OwnedBuffer<uint>.OfLength(allocator: m_allocator, clear: false, length: (count * SdfMeshProbeDepth.HitWords));
        scratch.Service = m_batchService;
        Array.Fill(fresh, NoGpuHits, 0, count);
        Array.Fill(scratch.TrialSlots, NoGpuHits, 0, count);
        Array.Fill(scratch.Next, -1, 0, count);
        for (var i = 0; i < count; i++) {
            var candidate = candidates[first + i];
            if (!candidate.Trace) { continue; }
            scratch.Spacings[i] = layout.SpacingOf(candidate.Level);
            scratch.Sheets[i] = layout.Levels[candidate.Level].Sheets;
            scratch.Centres[i] = new Vector3(candidate.Cell.X + 0.5f, candidate.Cell.Y + 0.5f, candidate.Cell.Z + 0.5f) * scratch.Spacings[i];
            scratch.Indices.Add(i);
        }
        scratch.Stage = PlaceStage.First;
        scratch.At = 0;
    }
    // Runs the stage the placement stands at: its first traces, the nearest surface of each probe they leave unclear, its
    // rounds of trials, and its results, which hand the batch to its relights (BatchStage.Process). Parks while a trace waits
    // on the device; a CPU trace stops at the slice's bound between runs of PlaceRun probes and resumes at the next.
    private TraceStep? PlaceStep(BatchState batch, in TraceSlice slice) {
        var scratch = m_placement!;
        var trace = scratch.Service;
        var block = batch.Hits!;
        var layout = batch.Snapshot.Layout;
        var scene = batch.Snapshot.Scene;
        var lows = batch.Snapshot.Lows;
        var count = batch.Count;
        var fresh = m_gpuFresh;
        var indices = scratch.Indices;
        var centres = scratch.Centres;
        var inside = scratch.Inside;

        switch (scratch.Stage) {
            case PlaceStage.First: {
                if (indices.Count == 0) {
                    scratch.Stage = PlaceStage.Nearest;
                    return null;
                }

                var traced = indices.Count;

                if (trace is not null) {
                    var origins = scratch.Origins(count: traced);
                    var slots = scratch.Slots(count: traced);

                    var placement = scratch.Placement(traced);
                    for (var j = 0; j < traced; j++) {
                        origins[j] = new Vector4(centres[indices[j]], layout.Reach);
                        placement[j] = scratch.Parameters(indices[j], trial: false);
                    }
                    for (var j = 0; j < traced; j++) {
                        slots[j] = fresh[indices[j]] = AllocateGpuHits(layout: layout, lows: lows);
                    }
                    m_batchCall = trace.BeginTrace(scene, origins.AsMemory(0, traced), placement.AsMemory(0, traced), slots.AsMemory(0, traced), GpuHitCapacity, answer: GpuAnswer);
                    scratch.Stage = PlaceStage.FirstWait;
                    return null;
                }
                while (scratch.At < traced) {
                    var start = scratch.At;
                    var run = Math.Min(val1: PlaceRun, val2: (traced - start));

                    slice.Fork.For(count: run, least: 1, body: j => {
                        var i = indices[(start + j)];
                        TraceHits(centres[i], layout, scene, block.Hits(i), block.Sky(i), out inside[i]);
                    });
                    scratch.At += run;
                    if ((scratch.At < traced) && slice.Spent) { return TraceStep.Spent; }
                }
                scratch.Stage = PlaceStage.Nearest;
                return null;
            }
            case PlaceStage.FirstWait: {
                if (!TryCall(call: m_batchCall!, service: trace!)) { return TraceStep.Parked; }

                var call = m_batchCall!;

                m_batchCall = null;

                var hits = trace!.Answered(call: call);

                for (var j = 0; j < indices.Count; j++) {
                    var i = indices[j];
                    var row = hits.Slice(j * SdfMeshProbeTrace.PlacementWords, SdfMeshProbeTrace.PlacementWords);
                    row[..SdfMeshProbeDepth.HitWords].CopyTo(block.Hits(i));
                    row[SdfMeshProbeDepth.HitWords..^4].CopyTo(block.Depth(i));
                    scratch.Pending[i] = row[^1] != 0;
                    scratch.Pushed[i] = new Vector3(BitConverter.UInt32BitsToSingle(row[^4]),
                        BitConverter.UInt32BitsToSingle(row[^3]), BitConverter.UInt32BitsToSingle(row[^2]));
                    SummarizeHits(block.Hits(i), block.Sky(i), out inside[i]);
                }
                scratch.Stage = PlaceStage.Nearest;
                return null;
            }
            case PlaceStage.Nearest:
                PlaceNearest(block: block, scene: scene, scratch: scratch, fork: slice.Fork);
                scratch.Trials = ((trace is null) ? 1 : FirstPlacementTrials);
                scratch.Stage = PlaceStage.Round;
                return null;
            case PlaceStage.Round:
                PlaceRound(block: block, count: count, layout: layout, lows: lows, scene: scene, scratch: scratch, fork: slice.Fork);
                return null;
            case PlaceStage.RoundWait: {
                if (!TryCall(call: m_batchCall!, service: trace!)) { return TraceStep.Parked; }

                var call = m_batchCall!;

                m_batchCall = null;
                PlaceTrials(block: block, hits: trace!.Answered(call: call), scratch: scratch);
                scratch.Trials = Math.Min(val1: (2 * scratch.Trials), val2: MostPlacementTrials);
                scratch.Stage = PlaceStage.Round;
                return null;
            }
            default:
                m_batchPrepared = PlaceResults(block: block, count: count, batch: batch, scratch: scratch);
                m_batchStage = BatchStage.Process;
                return null;
        }
    }
    // A probe whose own trace leaves it clear stays at its centre. Any other asks the hierarchy once for the nearest surface
    // within its cell's reach, which places its pushed trial past that surface by the clearance and says whether any trial
    // could free it; probes are independent, so they ask in parallel, on the run's fork.
    private static void PlaceNearest(ProbeBlock block, SdfMeshIrradianceScene scene, PlacementScratch scratch, ForkTarget fork) {
        var (indices, centres, spacings, pushed, pending, valid, inside, savedHits) = (scratch.Indices, scratch.Centres, scratch.Spacings, scratch.Pushed, scratch.Pending, scratch.Valid, scratch.Inside, scratch.SavedHits!);
        var clearance = SdfMeshIrradianceProbe.Clearance;

        fork.For(count: indices.Count, least: ForkProbes, body: j => {
            var i = indices[j];
            var hits = block.Hits(i);

            hits.CopyTo(savedHits.GetSpan().Slice(i * SdfMeshProbeDepth.HitWords));
            valid[i] = StandsClear(hits: hits, inside: inside[i]);
            if (valid[i] || scratch.Service is not null) { return; }
            pending[i] = scene.TryNearestSurface(centres[i], (0.5f * spacings[i]).Length() + clearance, out var surface, out var normal, out _);
            pushed[i] = surface + normal * (1.25f * clearance) - centres[i];
        });
    }
    // One round of trials: each unresolved probe's next ones, up to the round's trials. A round with none ends the
    // placement; on the CPU a round traces one trial a probe straight into its block and the next round follows; on the GPU
    // it begins the round's trace, which PlaceStep waits for.
    private void PlaceRound(ProbeBlock block, int count, Layout layout, (int X, int Y, int Z)[] lows, SdfMeshIrradianceScene scene, PlacementScratch scratch, ForkTarget fork) {
        var trace = scratch.Service;
        var trials = scratch.Trials;
        var (trialProbes, trialOffsets, pending, valid, next, pushed, spacings, centres, offsets, inside, savedHits) =
            (scratch.TrialProbes, scratch.TrialOffsets, scratch.Pending, scratch.Valid, scratch.Next, scratch.Pushed, scratch.Spacings, scratch.Centres, scratch.Offsets, scratch.Inside, scratch.SavedHits!);
        var clearance = SdfMeshIrradianceProbe.Clearance;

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
        if (trialProbes.Count == 0) {
            scratch.Stage = PlaceStage.Results;
            return;
        }
        Counters.Add(amount: trialProbes.Count, kind: PlacementTrials);
        if (trace is null) {
            // One trial a probe a round: it traces straight into the probe's block, as the first trace did.
            fork.For(count: trialProbes.Count, least: 1, body: j => {
                var i = trialProbes[j];
                offsets[i] = trialOffsets[j];
                TraceHits(centres[i] + offsets[i], layout, scene, block.Hits(i), block.Sky(i), out inside[i]);
            });
            foreach (var i in trialProbes) { valid[i] = StandsClear(hits: block.Hits(i), inside: inside[i]); }
            scratch.Trials = Math.Min(val1: (2 * trials), val2: MostPlacementTrials);
            return;
        }

        var round = trialProbes.Count;
        var origins = scratch.Origins(count: round);
        var placement = scratch.Placement(round);
        var slots = scratch.Slots(count: round);
        var roundSlots = scratch.RoundSlots;

        roundSlots.Clear();
        // The list holds every slot the round takes before the first is taken, so adding one never fails after its
        // slot is allocated, where the failure that frees the round's slots (PlaceFailed) could not find it.
        _ = roundSlots.EnsureCapacity(capacity: round);
        for (var j = 0; j < round; j++) {
            origins[j] = new Vector4(centres[trialProbes[j]] + trialOffsets[j], layout.Reach);
            placement[j] = scratch.Parameters(trialProbes[j], trial: true);
            roundSlots.Add(AllocateGpuHits(layout: layout, lows: lows));
            slots[j] = roundSlots[j];
        }
        m_batchCall = trace.BeginTrace(scene, origins.AsMemory(0, round), placement.AsMemory(0, round), slots.AsMemory(0, round), GpuHitCapacity, answer: GpuAnswer);
        scratch.Stage = PlaceStage.RoundWait;
    }
    // Keeps, for each probe of an answered round, its first trial the trace leaves outside geometry, with its hits and its
    // cache slot; the round's other slots are freed.
    private void PlaceTrials(ProbeBlock block, ReadOnlySpan<uint> hits, PlacementScratch scratch) {
        var (trialProbes, trialOffsets, roundSlots, valid, inside, offsets, trialSlots, trialSky) = (scratch.TrialProbes, scratch.TrialOffsets, scratch.RoundSlots, scratch.Valid, scratch.Inside, scratch.Offsets, scratch.TrialSlots, scratch.TrialSky);

        for (var j = 0; j < trialProbes.Count; j++) {
            var i = trialProbes[j];
            var row = hits.Slice(j * SdfMeshProbeTrace.PlacementWords, SdfMeshProbeTrace.PlacementWords);
            var answer = row[..SdfMeshProbeDepth.HitWords];
            if (!valid[i]) {
                _ = SummarizeHits(answer, trialSky, out var trialInside);
                if (StandsClear(hits: answer, inside: trialInside)) {
                    answer.CopyTo(block.Hits(i));
                    row[SdfMeshProbeDepth.HitWords..^4].CopyTo(block.Depth(i));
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
    // The placement's results: a probe left unclear keeps its first trace's hits at its centre; a probe valid after a trial
    // keeps its trial's slot, any other its first trace's. Nothing here may fail, since the slots it moves are freed by no
    // one else once the placement has ended.
    private ProbeData[] PlaceResults(ProbeBlock block, int count, BatchState batch, PlacementScratch scratch) {
        var (candidates, first, geometry, layout) = (batch.Candidates!, batch.First, batch.Snapshot.Geometry, batch.Snapshot.Layout);
        var (valid, inside, offsets, trialSlots, result) = (scratch.Valid, scratch.Inside, scratch.Offsets, scratch.TrialSlots, scratch.Result);
        var savedHits = scratch.SavedHits!;
        var fresh = m_gpuFresh;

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
        scratch.SavedHits = null;
        savedHits.Dispose();
        return result;
    }
    // Gives back what a placement a failure stopped holds, once its trace in flight has answered (TryEndFailedBatch): on the
    // device, every fresh, trial and round slot it took, the fresh array then naming none, unless it had reached its
    // results; and its saved hits.
    private void PlaceFailed(int count) {
        if (m_placement is not { } scratch) { return; }
        if ((scratch.Service is not null) && (scratch.Stage != PlaceStage.Results)) {
            var fresh = m_gpuFresh;

            for (var i = 0; i < count; i++) {
                if (fresh[i] != NoGpuHits) { m_hitSlots.Free(slot: (int)fresh[i]); }
                if (scratch.TrialSlots[i] != NoGpuHits) { m_hitSlots.Free(slot: (int)scratch.TrialSlots[i]); }
            }
            foreach (var slot in scratch.RoundSlots) { m_hitSlots.Free(slot: (int)slot); }
            scratch.RoundSlots.Clear();
            Array.Fill(fresh, NoGpuHits, 0, count);
        }
        scratch.SavedHits?.Dispose();
        scratch.SavedHits = null;
    }

    // Whether an origin's own trace leaves it in the open: at most InsideShare of its rays met back faces, and no ray met
    // a surface within Clearance of it. The one test for a centre and every trial, on the CPU and the GPU alike.
    private static bool StandsClear(ReadOnlySpan<uint> hits, float inside) =>
        ((inside <= SdfMeshIrradianceProbe.InsideShare) && (SdfMeshProbeDepth.NearestHit(hits: hits) >= SdfMeshIrradianceProbe.Clearance));

    // The run's placement scratch, kept from batch to batch as m_gpuFresh is: the run places one batch at a time.
    private PlacementScratch? m_placement;

    // Where a placement stands: its first traces and their answer, the nearest surfaces, a round of trials and its answer,
    // and its results.
    private enum PlaceStage { First, FirstWait, Nearest, Round, RoundWait, Results }

    // What a placement fills for one batch: each array holds at least the batch's probes, its first `count` entries cleared
    // by Take as a fresh array's would be, and the lists emptied. The trace origins and slots are sized per trace. Beside
    // them, where the placement stands: its stage, the probes its CPU first trace has traced, its round's trials, the
    // service it traces on (none on the CPU) and the saved hits it rents for the batch.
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
        public bool[] Sheets = [];
        private Vector4[] m_placement = [];
        public Vector4[] Placement(int count) => ArrayCapacity.EnsureScratch(ref m_placement, count);
        public Vector4 Parameters(int index, bool trial) => new(
            SurfaceReachOf(Spacings[index]), Sheets[index] ? 1f : 0f,
            trial ? 0f : (0.5f * Spacings[index]).Length() + SdfMeshIrradianceProbe.Clearance, 0f);
        public ProbeData[] Result = [];
        public readonly List<int> Indices = [];
        public readonly List<int> TrialProbes = [];
        public readonly List<Vector3> TrialOffsets = [];
        public readonly List<uint> RoundSlots = [];
        public readonly float[] TrialSky = new float[6];
        public PlaceStage Stage;
        public int At;
        public int Trials;
        public SdfMeshProbeGpuWork? Service;
        public OwnedBuffer<uint>? SavedHits;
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
            Cleared(array: ref Sheets, count: count);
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
