using System.Numerics;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradiance {
    // An explicit world.probe read checks the runtime's cached output against one further CPU-reference relight.
    // The local term, the sky light and visibility must agree to float precision; the varying term also includes the
    // convergence residual (ConvergedShare). This diagnostic does no work during presentation.
    private string DescribeRelightReference(ProbeData probe, Vector3 origin, SdfMeshIrradianceScene scene, Layout layout, Lighting lighting,
        (int X, int Y, int Z)[] lows, ReadOnlySpan<uint> hits, ReadOnlySpan<FeedbackRead> readback) {
        Span<Vector3> radiance = stackalloc Vector3[6];
        Span<Vector3> local = stackalloc Vector3[6];
        Span<Vector3> sky = stackalloc Vector3[6];
        Span<uint> visibility = stackalloc uint[SdfMeshIrradianceProbe.LightWords];
        using var hold = m_blocks.Enter();
        Relight(origin, hits, layout, lighting, lows, scene, lighting.Feedback && layout.Bounce,
            radiance, local, sky, false, visibility, in hold, readback: readback, receiverReach: 0f, countOverflow: false);
        var localError = 0f;
        var relightError = 0f;
        var skyError = 0f;
        var worstFace = 0;
        var bits = 0;
        for (var i = 0; i < 6; i++) {
            for (var c = 0; c < 3; c++) {
                localError = MathF.Max(localError, MathF.Abs(local[i][c] - probe.Local[i][c]) / MathF.Max(1, MathF.Abs(local[i][c])));
                var faceError = MathF.Abs(radiance[i][c] - probe.Radiance[i][c]) / MathF.Max(1, MathF.Abs(radiance[i][c]));
                if (faceError > relightError) { relightError = faceError; worstFace = i; }
                skyError = MathF.Max(skyError, MathF.Abs(sky[i][c] - probe.SkyLight[i][c]) / MathF.Max(1, MathF.Abs(sky[i][c])));
            }
        }
        for (var i = 0; i < visibility.Length; i++) {
            if (visibility[i] != probe.Lights[i]) { bits++; }
        }
        // The face the relights disagree on most, as each measured it: the cube face (+X, -X, +Y, -Y, +Z, -Z), the
        // probe's published radiance and the CPU reference's, so a disagreement names its direction and colour.
        var gpu = probe.Radiance[worstFace];
        var cpu = radiance[worstFace];
        // The material the reference's hits along that face weigh most in, its share of the face's weight and its albedo:
        // what the relight reads the surfaces there as.
        var directions = SdfMeshProbeDepth.RayDirections;
        var weights = SdfMeshProbeDepth.RayWeights;
        var shares = new Dictionary<int, float>();
        var faceWeight = 0f;
        for (var texel = 0; texel < SdfMeshProbeDepth.HitCount; texel++) {
            var weight = weights[texel] * MathF.Max(0f, Vector3.Dot(directions[texel], Axes[worstFace]));
            if (weight <= 0f) { continue; }
            faceWeight += weight;
            if (!SdfMeshProbeDepth.TryHit(hits, texel, out _, out _, out var material, out var back) || back) { continue; }
            shares[material] = shares.GetValueOrDefault(material) + weight;
        }
        var dominant = -1;
        var dominantShare = 0f;
        foreach (var (material, share) in shares) {
            if (share > dominantShare) { dominant = material; dominantShare = share; }
        }
        var albedo = (dominant >= 0) ? lighting.MaterialAt(index: dominant).Albedo : Vector3.Zero;
        return FormattableString.Invariant($" reference-local-error={localError:G5} reference-relight-error={relightError:G5} reference-sky-error={skyError:G5} reference-visibility-errors={bits} reference-worst-face={worstFace} published={new VectorText(decimals: 2, value: gpu)} reference={new VectorText(decimals: 2, value: cpu)} reference-face-material={dominant} share={((faceWeight > 0f) ? (dominantShare / faceWeight) : 0f):0.##} albedo={new VectorText(decimals: 3, value: albedo)}");
    }
    // The last host key table whose device feedback received a completed relight batch.
    private VolumeWords? m_gpuVolume;
    // The worker's GPU scratch for the calls it waits out before it goes on (a selection, a placement's traces), grown and
    // kept across its batches; a relight's rows are its batch's own (BatchState), since a relight may wait on the device
    // while later batches build theirs. Only the worker task's body touches it, and a worker starts only once the last one
    // completed, so it takes no gate.
    private Vector4[] m_gpuOrigins = [];
    private uint[] m_gpuInput = [];
    private SdfMeshProbeGpuWork.Answers? m_gpuAnswer;
    // The native buffers a batch's selections, traces and relights answer into, and the ring the probe service's parts
    // answer into: sized at a listing's first call, freed as the worker leaves the listing (FinishAhead) and disposed only
    // once the worker has stopped (ReleaseScene), so no client's retirement frees a buffer the worker reads.
    private SdfMeshProbeGpuWork.Answers GpuAnswer => (m_gpuAnswer ??= new SdfMeshProbeGpuWork.Answers(allocator: m_allocator));
    private uint[] m_gpuFresh = [];
    // The candidate each row of a selection answers for (ListGpu).
    private int[] m_gpuSelectRows = [];
    // The selection's header and change rows (SelectionRows), rewritten in place while their length holds.
    private Vector4[] m_gpuSelectionRows = [];
    private (int Geometry, ChangeTree? Tree)[]? m_packedChanges;
    private Layout m_packedLayout;
    private int m_packedGeometry;
    // Set by a device reattach; cleared once a completed batch populated its new feedback.
    private bool m_republishOwed;

    /// <summary>Gets whether the volume was handed a new probe service (new tables: a device loss's or a park's wake) and
    /// has not yet completed its first replacement batch into the new service's feedback.</summary>
    public bool Republishing {
        get { lock (m_gate) { return (m_gpuReattach || m_republishOwed); } }
    }

    // Allocation tokens never repeat. A published probe names its token only after the committing device job
    // completed. Reclaim, resize and device reattachment invalidate that ownership before the worker can reuse it.
    // The device hit cache holds GpuHitCapacity slots: every window cell's owner, plus two fresh slots for each probe a
    // batch places (its first trace and the trial it keeps, PlaceBatch), so it follows the published tier. A placement
    // round's other trials borrow free slots only until the round lands, and never more than are free.
    private GpuRangeAllocator m_hitSlots = new(size: 1u, maxRanges: 1);
    private Dictionary<(int Level, (int X, int Y, int Z) Cell), (uint Slot, ulong Token)> m_hitOwners = [];
    private ulong m_hitToken;
    internal uint GpuHitCapacity => ((uint)m_hitSlots.Size);
    private static uint HitCapacityOf(Layout layout) => checked((uint)(layout.TotalCount + (2 * DrainBatchProbes)));

    // A new tier's probes are all new, so its cache starts empty at its own size.
    private void FitGpuHits(Layout layout) {
        var capacity = HitCapacityOf(layout: layout);
        if (m_hitSlots.Size == capacity) { return; }
        m_hitOwners.Clear();
        m_hitSlots = new GpuRangeAllocator(size: capacity, maxRanges: (int)capacity);
    }

    // Releases the owners outside the windows once more owners are held than the windows have cells, or whenever
    // `force`; selection has no use for their hits, and a later visit retraces them.
    private void TrimGpuHits(Layout layout, (int X, int Y, int Z)[] lows, bool force = false) {
        if (!force && m_hitOwners.Count <= layout.TotalCount) { return; }
        var dropped = m_droppedHits;

        dropped.Clear();
        foreach (var (key, owner) in m_hitOwners) {
            var (level, cell) = key;
            var low = lows[level]; var dims = layout.DimsOf(level);
            if (cell.X < low.X || cell.Y < low.Y || cell.Z < low.Z || cell.X >= low.X + dims.X || cell.Y >= low.Y + dims.Y || cell.Z >= low.Z + dims.Z) { dropped.Add((owner.Slot, key)); }
        }
        // Freed from the highest slot down, as the range allocator merges them.
        System.Runtime.InteropServices.CollectionsMarshal.AsSpan(dropped).Sort(comparer: default(SlotsDescending));
        foreach (var (slot, key) in dropped) { m_hitSlots.Free(slot); m_hitOwners.Remove(key); }
        dropped.Clear();
    }
    private readonly List<(uint Slot, (int Level, (int X, int Y, int Z) Cell) Key)> m_droppedHits = [];
    private readonly struct SlotsDescending : IComparer<(uint Slot, (int Level, (int X, int Y, int Z) Cell) Key)> {
        public int Compare((uint Slot, (int Level, (int X, int Y, int Z) Cell) Key) x, (uint Slot, (int Level, (int X, int Y, int Z) Cell) Key) y) => y.Slot.CompareTo(x.Slot);
    }

    // A fresh slot the trace writes a placed probe's hits into; the probe's acceptance adopts it (AdoptGpuHits).
    private uint AllocateGpuHits(Layout layout, (int X, int Y, int Z)[] lows) {
        if (m_hitSlots.FreeCount == 0) { TrimGpuHits(layout: layout, lows: lows, force: true); }
        return ((uint)m_hitSlots.Allocate(count: 1));
    }

    // Makes an accepted trace's fresh slot its cell's owner under the token its relight stamped into the slot, freeing the
    // slot the cell owned before. Only Accept calls it, under the gate.
    private void AdoptGpuHits(Candidate candidate, uint slot, ulong token) {
        var key = (candidate.Level, candidate.Cell);
        if (m_hitOwners.TryGetValue(key, out var previous) && previous.Slot != slot) { m_hitSlots.Free(start: previous.Slot); }
        m_hitOwners[key] = (slot, token);
    }

    // Frees each fresh slot a batch placed whose relight never adopted it (a dropped or cancelled batch).
    private void FreeUnadoptedGpuHits(List<Candidate> candidates, int first, ReadOnlySpan<uint> fresh) {
        for (var i = 0; i < fresh.Length; i++) {
            if (fresh[i] == NoGpuHits) { continue; }
            var candidate = candidates[first + i];
            if (m_hitOwners.TryGetValue((candidate.Level, candidate.Cell), out var owner) && owner.Slot == fresh[i]) { continue; }
            m_hitSlots.Free(start: fresh[i]);
        }
    }
    private const uint NoGpuHits = uint.MaxValue;

    private bool ListGpu(in Snapshot snapshot, bool all, List<Candidate> candidates, bool interleave) {
        var layout = snapshot.Layout;
        using var hold = m_blocks.Enter();
        VolumeWords records;
        lock (m_gate) {
            if (!Stands(in snapshot)) { throw new OperationCanceledException(); }
            records = m_volume;
        }
        FitGpuHits(layout: layout);
        TrimGpuHits(layout: layout, lows: snapshot.Lows);
        var now = Time.GetTimestamp();
        candidates.Clear();
        var deferred = false;
        var placements = 0;
        var untouched = 0;
        // Only a probe published into the current slot can carry its hits into a relight.
        for (var level = layout.Finest; level < m_levels.Length; level++) {
            var low = snapshot.Lows[level];
            var dims = layout.DimsOf(level);
            var spacing = layout.SpacingOf(level);
            for (var z = low.Z; z < low.Z + dims.Z; z++) {
                for (var y = low.Y; y < low.Y + dims.Y; y++) {
                    for (var x = low.X; x < low.X + dims.X; x++) {
                        var present = m_levels[level].Cache.TryGetValue((x, y, z), out var probe, hold: in hold);
                        var center = new Vector3(x + .5f, y + .5f, z + .5f) * spacing;
                        var slot = layout.OffsetOf(level) + SlotOf(x, y, z, dims);
                        var written = records.Holds(slot, (x, y, z));
                        var phase = ProbePhase(x, y, z);
                        var token = written && m_hitOwners.TryGetValue((level, (x, y, z)), out var owner) && owner.Token == probe.GpuToken ? probe.GpuToken : 0;
                        var change = ChangeOf(in probe, snapshot.Lighting, spacing, center, snapshot.Scene, m_inputChanges);
                        var age = !present || change == InputChange.None ? 0 : (float)Time.GetElapsedTime(StaleSince(probe.Lighting, in snapshot), now).TotalSeconds;
                        var bound = SdfMeshProbeRelight.AgeBoundOf(level, snapshot.AgeTarget);
                        var (visible, read) = Readable(cell: (x, y, z), center: center, level: level, snapshot: in snapshot, spacing: spacing);
                        var deadline = (read ? DeadlineOf(changed: (change != InputChange.None), level: level, lighting: probe.Lighting, present: present, snapshot: in snapshot) : long.MaxValue);
                        var required = !written || token == 0 || probe.Geometry != snapshot.Geometry;
                        var owed = !all && OwedAfterJump(in probe, present, center, spacing, in snapshot);
                        if (!required && !owed && !OwesRelight(in probe, change, in snapshot, all, interleave, level, age, bound, phase, now, ref deferred)) {
                            NoteDeferred(deadline: deadline);
                            continue;
                        }
                        if (DefersUnread(all: all, read: read)) { continue; }
                        var priority = ProbePriority((x, y, z), low, center, snapshot.Camera, spacing);
                        var (trace, check) = ClassifyHits(center: center, placements: ref placements, present: present, probe: in probe, snapshot: in snapshot, spacing: spacing, token: token, untouched: ref untouched);
                        candidates.Add(new Candidate(Cell: (x, y, z), Band: priority.Band, Morton: priority.Morton, Level: level, LitAt: present ? probe.LitAt : 0, Trace: trace, ValidateHits: check,
                            Overdue: bound > 0 && age >= bound, Stale: present && change != InputChange.None, Urgency: AgePriority(age, bound, visible, probe.Moved), Visible: visible,
                            Seen: owed, Unread: !read, Deadline: deadline));
                    }
                }
            }
        }
        Counters.Add(kind: ChangedPlacements, amount: placements);
        Counters.Add(kind: UnchangedReach, amount: untouched);
        OrderCandidates(candidates, all);
        return deferred;
    }
    // Classifies a listed cell's hits before anything is charged for it (the device half of Affected): a trace where it has
    // no hits it can use (no probe, or no owned hit slot) or a change since its geometry meets the region its placement
    // searches; a relight where its hits are current, or no change since reaches their recorded reach; otherwise a check,
    // which a relight batch's device selection answers (SelectBatch) and which is priced as a relight until it answers.
    private static (bool Trace, bool Check) ClassifyHits(bool present, ulong token, in ProbeData probe, Vector3 center, Vector3 spacing, in Snapshot snapshot, ref int placements, ref int untouched) {
        if (!present || (token == 0UL)) { return (true, false); }
        if (probe.Geometry == snapshot.Geometry) { return (false, false); }

        var placement = ((1.5f * spacing) + new Vector3(value: SdfMeshIrradianceProbe.Clearance));

        if (MeetsChange(changes: snapshot.Changes, high: (center + placement), low: (center - placement), since: probe.Geometry)) {
            placements++;
            return (true, false);
        }

        var origin = (center + probe.Offset);
        var reach = new Vector3(value: Extended(reach: probe.Reach));

        if (!MeetsChange(changes: snapshot.Changes, high: (origin + reach), low: (origin - reach), since: probe.Geometry)) {
            untouched++;
            return (false, false);
        }
        return (false, true);
    }

    // Asks the device whether a batch's check entries (ClassifyHits) keep their hits, for the batch granted time to land,
    // and answers how many it turned into traces, which the caller charges to the trace bank (ChargeTraces).
    private int SelectBatch(List<Candidate> candidates, int first, int count, in Snapshot snapshot, in ReaderEpochs<Reclaimable>.Hold hold) {
        var origins = ArrayCapacity.EnsureScratch(ref m_gpuOrigins, count);
        var input = ArrayCapacity.EnsureScratch(ref m_gpuInput, count * SdfMeshProbeRelight.SelectionInputWords);
        var indices = ArrayCapacity.EnsureScratch(ref m_gpuSelectRows, count);
        var selections = 0;
        var traces = 0;
        for (var index = first; index < first + count; index++) {
            var candidate = candidates[index];
            if (!candidate.ValidateHits) { continue; }
            var cell = candidate.Cell;
            var level = candidate.Level;
            if (!m_levels[level].Cache.TryGetValue(cell, out var probe, hold: in hold) ||
                !m_hitOwners.TryGetValue((level, cell), out var owner) || owner.Token != probe.GpuToken) {
                candidates[index] = candidate with { Trace = true, ValidateHits = false };
                traces++;
                continue;
            }
            var center = new Vector3(cell.X + .5f, cell.Y + .5f, cell.Z + .5f) * snapshot.Layout.SpacingOf(level);
            var geometry = probe.Geometry;
            indices[selections] = index;
            origins[selections] = new(center, probe.Reach);
            var row = input.AsSpan(selections++ * SdfMeshProbeRelight.SelectionInputWords, SdfMeshProbeRelight.SelectionInputWords);
            row[0] = (uint)geometry;
            row[1] = (uint)level;
            row[2] = BitConverter.SingleToUInt32Bits(probe.Offset.X);
            row[3] = BitConverter.SingleToUInt32Bits(probe.Offset.Y);
            row[4] = BitConverter.SingleToUInt32Bits(probe.Offset.Z);
            row[5] = probe.GpuSlot;
            row[6] = PackedIntPair.Low(value: owner.Token);
            row[7] = PackedIntPair.High(value: owner.Token);
        }
        if (selections == 0) { return traces; }
        if (!ReferenceEquals(m_packedChanges, snapshot.Changes) || m_packedLayout != snapshot.Layout || m_packedGeometry != snapshot.Geometry) {
            m_gpuSelectionRows = SelectionRows(snapshot.Geometry, snapshot.Changes, snapshot.Layout, m_gpuSelectionRows);
            m_packedChanges = snapshot.Changes;
            m_packedLayout = snapshot.Layout;
            m_packedGeometry = snapshot.Geometry;
        }
        var selected = GpuTrace!.Select(snapshot.Scene, origins.AsMemory(0, selections),
            input.AsMemory(0, selections * SdfMeshProbeRelight.SelectionInputWords), m_gpuSelectionRows, GpuHitCapacity,
            publication: snapshot.Publication, answer: GpuAnswer);
        for (var i = 0; i < selections; i++) {
            var index = indices[i];
            candidates[index] = candidates[index] with { Trace = selected[i] != 0, ValidateHits = false };
            if (selected[i] != 0) { traces++; }
        }
        return traces;
    }
    // The relight's lighting rows, exactly sized: the array `rows` holds is rewritten and returned when it already has
    // the length, so batches under one lighting share one array. A null `rows` always allocates; a caller that keeps the
    // returned array owns it and passes it back.
    private static Vector4[] LightingRows(Lighting lighting, in Snapshot snapshot, bool feedback, Vector4[]? rows = null) {
        var length = SdfMeshProbeRelight.HeaderRows + (lighting.Materials.Length + 1) * SdfMeshProbeRelight.MaterialRows +
            (lighting.Lights.Length + lighting.Points.Length) * SdfMeshProbeRelight.LightRows + lighting.Emitters.Length * SdfMeshProbeRelight.EmitterRows;

        if (rows is null || (rows.Length != length)) { rows = new Vector4[length]; }
        else { Array.Clear(rows); }
        rows[0] = new(lighting.Materials.Length + 1, lighting.Lights.Length, lighting.Points.Length, snapshot.Layout.Reach);
        rows[1] = new(lighting.Direct ? 1 : 0, lighting.Emission ? 1 : 0, feedback ? 1 : 0, lighting.Sky ? 1 : 0);
        rows[2] = new(lighting.Gains.Lights, lighting.Gains.Emission, lighting.Gains.Feedback, lighting.Gains.Sky);
        for (var level = 0; level < SdfMeshIrradianceProbe.Levels; level++) {
            var low = snapshot.Lows[level];
            var dims = snapshot.Layout.StoredDimsOf(level);
            rows[3 + 2 * level] = new(low.X, low.Y, low.Z, dims.X | (dims.Y << 10) | (dims.Z << 20));
            // A level the volume does not measure reads as unpublished, as the views read it (PublishedOf).
            rows[4 + 2 * level] = new(snapshot.Layout.Measures(level) ? snapshot.Layout.SpacingOf(level) : Vector3.Zero, 0);
        }
        // The views' floor, which the probe kernels' reads of a written probe take as the views' do (SdfMeshProbeRelight.FloorRow,
        // sdfMeshIrradianceFloor); at most 2^20, exact in a float lane.
        rows[SdfMeshProbeRelight.FloorRow].W = snapshot.Floor;
        rows[9] = new(AxisTotals[0], AxisTotals[1], AxisTotals[2], AxisTotals[3]);
        rows[SdfMeshProbeRelight.EpochRow] = new(AxisTotals[4], AxisTotals[5], (uint)lighting.Epoch & SdfMeshIrradianceProbe.EpochMask, lighting.Emitters.Length);
        for (var i = 0; i < lighting.SkyTexels.Length; i++) { rows[SdfMeshProbeRelight.SkyRow + i] = new(lighting.SkyTexels[i], 0); }
        var cursor = SdfMeshProbeRelight.HeaderRows;
        for (var i = 0; i <= lighting.Materials.Length; i++) {
            var material = lighting.MaterialAt(i);
            var bleed = material.Bleed ?? Vector3.One;
            rows[cursor++] = new(material.Albedo * (1 - material.Metal) * bleed, material.Wrap);
        }
        for (var i = 0; i < lighting.Lights.Length; i++) {
            var light = lighting.Lights[i];
            rows[cursor++] = new(light.Direction, 0);
            rows[cursor++] = new(light.Color, light.Weight);
            rows[cursor++] = default;
            rows[cursor++] = new(light.Bounce, lighting.LightIndices[i], light.CastsShadow ? 1 : 0, 0);
        }
        foreach (var light in lighting.Points) {
            rows[cursor++] = new(light.Position, light.Range);
            rows[cursor++] = new(light.Color, light.Weight);
            rows[cursor++] = new(light.SpotAxis, light.SpotOffset);
            rows[cursor++] = new(light.Bounce, light.Index, 1, 1);
        }
        foreach (var emitter in lighting.Emitters) {
            rows[cursor++] = new(emitter.Patch.Centroid, emitter.Range);
            rows[cursor++] = new(emitter.Patch.Normal, emitter.Patch.Area);
            rows[cursor++] = new(emitter.Radiance, 0);
        }
        return rows;
    }

    // The predicted rays one relight job carries at most before the relight's timestamps have measured its rate
    // (RelightRays), and on a queue without timestamps. A relight shades every hit texel of each probe toward every
    // shadowing light that reaches it (sdfProbeShade): a probe that reuses its local cube traces toward the directional
    // lights alone, a fresh one toward every point light in range as well, so one batch's cost spans two orders of
    // magnitude for one probe count. A batch with many shadowing lights per probe must be split before dispatch to
    // stay inside the device timeout.
    internal const long RelightRaysPerJob = 1L << 17;
    // The predicted rays one relight job carries at most once the rate is measured: the measured rate cuts a job to the
    // live frame allowance below it, so this bounds only a job whose rays cost far more than the rate's recent jobs,
    // well inside the device's timeout. It sits above what one arrival batch (DrainBatchProbes) predicts for a lab, so
    // a batch is one job and one round trip through the probe service rather than one a million rays; a ceiling at a
    // million rays cut every such batch into several and paced the arrival's relight by those round trips.
    internal const long RelightRaysCeiling = 1L << 23;
    private uint m_relightRevision;

    // Begins a batch's relight on the GPU, which commits each probe's published record into the feedback volume: the rows
    // for the whole batch are composed once, in the batch's own arrays, and handed to the probe service in one call, which
    // cuts them into jobs whose predicted rays fit the live frame allowance at the relight's measured rate
    // (SdfMeshProbeGpuWork.Relight), keeps several in flight, and commits the whole batch after its last relight, so
    // every probe of the batch reads the bounce the volume held before the batch, as the CPU reference's batch does.
    // EndRelightGpu waits it out. False, with nothing begun, when the snapshot no longer stands before the batch is handed
    // over.
    private bool BeginRelightGpu(BatchState batch, Lighting lighting, bool feedback) {
        var (candidates, first, count, probes) = (batch.Candidates!, batch.First, batch.Count, batch.Results);
        ref readonly var snapshot = ref batch.Snapshot;
        ref readonly var hold = ref batch.Hold;
        var lightingRows = (batch.LightingRows = LightingRows(lighting, in snapshot, feedback, rows: batch.LightingRows));
        var inputWords = (count * SdfMeshProbeRelight.InputWords);
        var origins = ArrayCapacity.EnsureScratch(ref batch.Origins, count);
        var input = ArrayCapacity.EnsureScratch(ref batch.Input, inputWords);
        var relightRays = ArrayCapacity.EnsureScratch(ref batch.Rays, count);
        var destinations = ArrayCapacity.EnsureScratch(ref batch.Destinations, count);
        var revision = unchecked(++m_relightRevision);
        // A probe without hits leaves its row and origin untouched, and Compose and the row writes below skip words, so
        // the batch starts from zeros as a new array would.
        Array.Clear(array: origins, index: 0, length: count);
        Array.Clear(array: input, index: 0, length: inputWords);
        for (var i = 0; i < count; i++) {
            relightRays[i] = 0;
            var candidate = candidates[first + i];
            var probe = probes[i];
            if (probe.Geometry == 0) { continue; }
            var cell = candidate.Cell;
            origins[i] = new(new Vector3(cell.X + .5f, cell.Y + .5f, cell.Z + .5f) * snapshot.Layout.SpacingOf(candidate.Level) + probe.Offset, snapshot.Layout.Reach);
            var row = input.AsSpan(i * SdfMeshProbeRelight.InputWords, SdfMeshProbeRelight.InputWords);
            row[SdfMeshProbeRelight.RevisionInputWord] = revision;
            // Process decided the correction's clear (a trace, a drain's first pass or a lighting jump) and blend.
            row[0] = (probe.Invalid ? 0u : 1u) | 8u | (probe.ClearsCorrection ? SdfMeshProbeRelight.ClearCorrectionFlag : 0u) | ((uint)probe.Blend << SdfMeshProbeRelight.HistoryShift) | (probe.Draws << SdfMeshProbeRelight.DrawShift);
            if (candidate.Trace) {
                // The trace already wrote this probe's hits into its fresh device slot (PlaceBatch); the relight's cache
                // pass stamps the slot with a new token before anything reads it. The cell's owner stays the slot it held
                // until Accept takes this one.
                probe = probe with { GpuToken = checked(++m_hitToken) };
                probes[i] = probe;
                row[0] |= 4;
            }
            row[1] = PackedIntPair.Low(value: probe.GpuToken);
            row[2] = PackedIntPair.High(value: probe.GpuToken);
            row[3] = probe.GpuSlot;
            row[SdfMeshProbeRelight.PreviousWord] = (uint)(snapshot.Layout.OffsetOf(candidate.Level) + SlotOf(candidate.Cell.X, candidate.Cell.Y, candidate.Cell.Z, snapshot.Layout.DimsOf(candidate.Level)));
            var record = row.Slice(start: SdfMeshProbeRelight.RecordInputWord, length: SdfMeshIrradianceProbe.ProbeWords);
            if (candidate.Trace) { Compose(in probe, candidate.Cell, record); }
            record[0] = SdfMeshIrradianceProbe.WrittenFlag | (probe.Invalid ? SdfMeshIrradianceProbe.InvalidFlag : 0u) | ((uint)probe.Epoch & SdfMeshIrradianceProbe.EpochMask);
            record[SdfMeshIrradianceProbe.CellWord] = (uint)candidate.Cell.X;
            record[SdfMeshIrradianceProbe.CellWord + 1] = (uint)candidate.Cell.Y;
            record[SdfMeshIrradianceProbe.CellWord + 2] = (uint)candidate.Cell.Z;
            var reuses = false;
            var kept = 0u;
            var probeOrigin = new Vector3(origins[i].X, origins[i].Y, origins[i].Z);
            if (!candidate.Trace && m_levels[candidate.Level].Cache.TryGetValue(candidate.Cell, out var previous, hold: in hold)) {
                row[SdfMeshProbeRelight.PreviousRevisionInputWord] = previous.RelightRevision;
                if (ReusesLocal(changes: snapshot.Changes, geometry: snapshot.Geometry, lighting: lighting, origin: probeOrigin, previous: in previous, trace: false)) {
                    row[0] |= 2;
                    reuses = true;
                    if (previous.Geometry != snapshot.Geometry) { Counters.Count(kind: LocalKept); }
                }
                kept = KeptLights(changes: snapshot.Changes, geometry: snapshot.Geometry, lighting: lighting, origin: probeOrigin, previous: in previous, rayReach: snapshot.Layout.Reach);
                row[SdfMeshProbeRelight.KeptInputWord] = kept;
            }
            probes[i] = probe with { RelightRevision = revision };
            if (!probe.Invalid) {
                var selected = row.Slice(start: SdfMeshProbeRelight.SelectedLightsWord, length: SdfMeshIrradianceProbe.LightWords);
                var receiverReach = SurfaceReachOf(spacing: snapshot.Layout.SpacingOf(level: candidate.Level));
                var centreRays = SelectProbeLights(lighting: lighting, origin: probeOrigin, receiverReach: receiverReach, reuseLocal: reuses, selectedRows: selected);
                relightRays[i] = RelightRays(lighting: lighting, origin: probeOrigin, reuses: reuses, kept: kept, sampled: probe.Sampled, centreRays: centreRays);
                if (kept != 0u) { Counters.Add(kind: VisibilityKept, amount: BitOperations.PopCount(value: kept)); }
            }
        }
        int volumeWords;
        lock (m_gate) {
            if (!PublicationStands(publication: snapshot.Publication, era: batch.Era)) { return false; }
            // A cell a window move has already left commits nothing: its slot is another cell's (Accept refuses it too).
            for (var i = 0; i < count; i++) {
                var candidate = candidates[first + i];
                destinations[i] = ((probes[i].Geometry == 0) || !InWindow(level: candidate.Level, cell: candidate.Cell)) ? -1 : VolumeSlot(candidate.Level, candidate.Cell);
            }
            volumeWords = m_volume.Length;
        }
        var service = (batch.Service = GpuTrace!);
        batch.Call = service.Relight(snapshot.Scene, origins.AsMemory(0, count), input.AsMemory(0, inputWords), lightingRows,
            volumeWords, GpuHitCapacity, rays: relightRays.AsMemory(0, count), destinations: destinations.AsMemory(0, count),
            publication: snapshot.Publication, rows: GpuAnswer.BatchRows(index: batch.Index), answer: GpuAnswer,
            lightTables: LightTablesOf(lighting: lighting, layout: snapshot.Layout, lows: snapshot.Lows), era: batch.Era);
        return true;
    }
    // Waits out a batch's relight (BeginRelightGpu) and takes each probe's answer: false when what it wrote into no longer
    // stands (PublicationStands) as the batch lands; throws where a job of it did not run.
    private bool EndRelightGpu(BatchState batch) {
        var call = batch.Call!;
        ref readonly var snapshot = ref batch.Snapshot;

        batch.Call = null;

        var words = batch.Service!.Answer(call: call);
        var (probes, lights) = (batch.Results, batch.Lights!);

        lock (m_gate) {
            if (!PublicationStands(publication: snapshot.Publication, era: batch.Era)) { return false; }
            m_gpuVolume = m_volume;
            if (m_republishOwed) { m_republishOwed = false; }
        }
        // The bounded batch answer carries convergence only. Lighting and geometry remain on the device; cache entries
        // hold scheduling metadata and cannot retain either batch block.
        for (var i = 0; i < batch.Count; i++) {
            if (probes[i].Geometry == 0) { continue; }
            words.Slice(i * SdfMeshProbeRelight.ResultWords + SdfMeshProbeRelight.LightsOutputWord, SdfMeshIrradianceProbe.LightWords).CopyTo(lights.Lights(i));
            probes[i] = probes[i] with { HitsBlock = 0,
                Moved = words[i * SdfMeshProbeRelight.ResultWords + SdfMeshProbeRelight.MovedWord] != 0 };
        }
        return true;
    }
    // The rays a relight traces from one valid probe: sdfProbeShade's for each cached hit at most, one toward each
    // shadowing directional light, and unless the probe reuses its local cube, one toward each point light whose range
    // reaches the probe's origin (a hit's own distance is not known before the trace answers); where it samples its
    // correction, for each jittered ray of its quarter (SdfMeshProbeDepth.QuarterCount), its closest hit and one toward each shadowing
    // directional light from it; then `centreRays` toward the probe's selected traced lights, and one toward each
    // emitting patch in range of its centre (sdfProbeEmitters).
    // The rays one probe's relight traces: each casting directional's shadow ray from every hit but the kept ones
    // (KeptLights), the quarter's jittered rays and their shadow rays toward every casting directional, its centre's rays,
    // and unless it reuses its local cube, a shadow ray from every hit toward each point light in range and one toward
    // each emitting patch in range.
    private static long RelightRays(Lighting lighting, Vector3 origin, bool reuses, uint kept, bool sampled, int centreRays) {
        var lights = 0L;
        foreach (var light in lighting.Lights) { if (light.CastsShadow) { lights++; } }
        var rays = ((((lights - BitOperations.PopCount(value: kept)) * SdfMeshProbeDepth.HitCount) + (sampled ? ((1L + lights) * SdfMeshProbeDepth.QuarterCount) : 0L)) + centreRays);
        if (!reuses) {
            foreach (var point in lighting.Points) {
                if (Vector3.DistanceSquared(point.Position, origin) < (point.Range * point.Range)) {
                    rays += SdfMeshProbeDepth.HitCount;
                }
            }
            foreach (var emitter in lighting.Emitters) {
                if (Vector3.DistanceSquared(emitter.Patch.Centroid, origin) < (emitter.Range * emitter.Range)) { rays++; }
            }
        }
        return rays;
    }
}
