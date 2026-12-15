using System.Numerics;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.SdfVm;

public sealed partial class SdfMeshIrradiance {
    // An explicit world.probe read checks the runtime's cached output against one further CPU-reference relight.
    // The local term, the sky light and visibility must agree to float precision; the varying term also includes the
    // convergence residual (ConvergedShare). This diagnostic does no work during presentation.
    private string DescribeRelightReference(ProbeData probe, Vector3 origin, SdfMeshIrradianceScene scene, Layout layout, Lighting lighting,
        (int X, int Y, int Z)[] lows, ReadOnlySpan<uint> hits, ReadOnlySpan<FeedbackRead> readback, DiagnosticRays rays) {
        Span<Vector3> radiance = stackalloc Vector3[6];
        Span<Vector3> local = stackalloc Vector3[6];
        Span<Vector3> sky = stackalloc Vector3[6];
        Span<uint> visibility = stackalloc uint[SdfMeshIrradianceProbe.LightWords];
        using var hold = m_blocks.Enter();
        Relight(origin, hits, layout, lighting, lows, scene, lighting.Feedback && layout.Bounce,
            radiance, local, sky, false, visibility, in hold, readback: readback, receiverReach: 0f, countOverflow: false, rays: rays);
        if (!rays.Ready) { return string.Empty; }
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
    // Whether the device shows a generation of the current publication: a publish step of it has run (NotePublished). A
    // camera sample and a record read wait for it, since a table no step has written holds nothing to read. Under the gate.
    private bool DeviceShows => (m_shown > 0L);
    // The trace run's GPU scratch for the calls it waits out before it goes on (a selection, a placement's traces), grown
    // and kept across its batches; a relight's rows are its batch's own (BatchState), since a relight may wait on the device
    // while later batches build theirs. Only the run touches it, one thread at a time (m_traceHolder), and a run starts
    // only once the last one ended, so it takes no gate.
    private Vector4[] m_gpuOrigins = [];
    private uint[] m_gpuInput = [];
    private SdfMeshProbeGpuWork.Answers? m_gpuAnswer;
    // The native buffers a batch's selections, traces and relights answer into, and the ring the probe service's parts
    // answer into: sized at a listing's first call, freed as the run leaves the listing (TryFinishAhead) and disposed only
    // once the run has stopped (ReleaseScene), so no client's retirement frees a buffer the run reads; a run the volume's
    // disposal stops with parts in flight hands them to the probe service (AbandonTrace).
    private SdfMeshProbeGpuWork.Answers GpuAnswer => (m_gpuAnswer ??= new SdfMeshProbeGpuWork.Answers(allocator: m_allocator));
    private uint[] m_gpuFresh = [];
    // The candidate each row of a selection answers for (BeginSelectBatch), and the rows the selection in flight asked.
    private int[] m_gpuSelectRows = [];
    private int m_gpuSelections;
    // The selection's header and change rows (SelectionRows), rewritten in place while their length holds.
    private Vector4[] m_gpuSelectionRows = [];
    private (int Geometry, ChangeTree? Tree)[]? m_packedChanges;
    private Layout m_packedLayout;
    private int m_packedGeometry;

    /// <summary>Gets whether the volume was handed a new probe service (new tables: a device loss's or a park's wake) and
    /// the device does not yet show a generation of the publication begun for it.</summary>
    public bool Republishing {
        get { lock (m_gate) { return (m_gpuReattach || ((m_gpuTrace is not null) && !DeviceShows)); } }
    }

    // Allocation tokens never repeat. A probe's cell owns its hit slot only from the acceptance of the trace that filled
    // it (Accept), and the slots and their owners are one publication's: the worker's listing starts them empty for a
    // publication it has not listed under (FitGpuHits), so no owner names hits of a device, a table or a layout that went
    // with an earlier one. The worker's alone.
    // The device hit cache holds GpuHitCapacity slots: every window cell's owner, plus two fresh slots for each probe a
    // batch places (its first trace and the trial it keeps, PlaceBatch), so it follows the published tier. A placement
    // round's other trials borrow free slots only until the round lands, and never more than are free. A slot is taken
    // and given back in a few word steps whatever the capacity (SlotAllocator), so an acceptance that adopts a batch's
    // slots under the gate costs what the batch holds, never what the cache does. Nothing reads which slot a probe gets.
    private SlotAllocator m_hitSlots = new(size: 1);
    private readonly Dictionary<(int Level, (int X, int Y, int Z) Cell), (uint Slot, ulong Token)> m_hitOwners = [];
    private int m_hitsPublication = -1;
    private ulong m_hitToken;
    internal uint GpuHitCapacity => ((uint)m_hitSlots.Size);
    private static uint HitCapacityOf(Layout layout) => checked((uint)(layout.TotalCount + (2 * DrainBatchProbes)));

    // Starts the hit slots and their owners empty, at the layout's size, for a publication the worker has not listed
    // under. An owner holds one slot, so the owners never number more than the slots, and the map is given room for them
    // all here: adopting a slot (AdoptGpuHits) then allocates nothing, and cannot fail inside an acceptance.
    private void FitGpuHits(Layout layout, int publication) {
        var capacity = HitCapacityOf(layout: layout);

        if ((m_hitsPublication == publication) && (m_hitSlots.Size == capacity)) { return; }
        m_hitsPublication = publication;
        m_hitOwners.Clear();
        _ = m_hitOwners.EnsureCapacity(capacity: checked((int)capacity));
        m_hitSlots = new SlotAllocator(size: checked((int)capacity));
    }

    // Releases the owners outside the windows once more owners are held than the windows have cells, or whenever
    // `force`; selection has no use for their hits, and a later visit retraces them. A dictionary's Remove leaves its
    // enumeration valid, so an owner goes as it is visited.
    private void TrimGpuHits(Layout layout, (int X, int Y, int Z)[] lows, bool force = false) {
        if (!force && m_hitOwners.Count <= layout.TotalCount) { return; }
        foreach (var (key, owner) in m_hitOwners) {
            var (level, cell) = key;
            var low = lows[level]; var dims = layout.DimsOf(level);
            if (cell.X < low.X || cell.Y < low.Y || cell.Z < low.Z || cell.X >= low.X + dims.X || cell.Y >= low.Y + dims.Y || cell.Z >= low.Z + dims.Z) {
                m_hitSlots.Free(slot: (int)owner.Slot);
                _ = m_hitOwners.Remove(key: key);
            }
        }
    }

    // A fresh slot the trace writes a placed probe's hits into; the probe's acceptance adopts it (AdoptGpuHits).
    private uint AllocateGpuHits(Layout layout, (int X, int Y, int Z)[] lows) {
        if (m_hitSlots.FreeCount == 0) { TrimGpuHits(layout: layout, lows: lows, force: true); }
        return ((uint)m_hitSlots.Allocate());
    }

    // Makes an accepted trace's fresh slot its cell's owner under the token its relight stamped into the slot, freeing the
    // slot the cell owned before. Only Accept calls it, under the gate.
    private void AdoptGpuHits(Candidate candidate, uint slot, ulong token) {
        var key = (candidate.Level, candidate.Cell);
        if (m_hitOwners.TryGetValue(key, out var previous) && previous.Slot != slot) { m_hitSlots.Free(slot: (int)previous.Slot); }
        m_hitOwners[key] = (slot, token);
    }

    // Frees each fresh slot a batch placed whose relight never adopted it (a dropped or cancelled batch).
    private void FreeUnadoptedGpuHits(List<Candidate> candidates, int first, ReadOnlySpan<uint> fresh) {
        for (var i = 0; i < fresh.Length; i++) {
            if (fresh[i] == NoGpuHits) { continue; }
            var candidate = candidates[first + i];
            if (m_hitOwners.TryGetValue((candidate.Level, candidate.Cell), out var owner) && owner.Slot == fresh[i]) { continue; }
            m_hitSlots.Free(slot: (int)fresh[i]);
        }
    }
    private const uint NoGpuHits = uint.MaxValue;

    // Begins asking the device whether a batch's check entries (ClassifyHits) keep their hits, for the batch granted time to
    // land: the selection's call, which EndSelectBatch takes once it has finished, or null where no entry needs the device.
    // `traces` receives the entries turned into traces before the call (those whose hits no longer stand).
    private SdfMeshProbeGpuWork.Call? BeginSelectBatch(BatchState batch, out int traces) {
        var (candidates, first, count) = (batch.Candidates!, batch.First, batch.Count);
        ref readonly var snapshot = ref batch.Snapshot;
        ref readonly var hold = ref batch.Hold;
        var origins = ArrayCapacity.EnsureScratch(ref m_gpuOrigins, count);
        var input = ArrayCapacity.EnsureScratch(ref m_gpuInput, count * SdfMeshProbeRelight.SelectionInputWords);
        var indices = ArrayCapacity.EnsureScratch(ref m_gpuSelectRows, count);
        var selections = 0;

        traces = 0;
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
        m_gpuSelections = selections;
        if (selections == 0) { return null; }
        if (!ReferenceEquals(m_packedChanges, snapshot.Changes) || m_packedLayout != snapshot.Layout || m_packedGeometry != snapshot.Geometry) {
            m_gpuSelectionRows = SelectionRows(snapshot.Geometry, snapshot.Changes, snapshot.Layout, m_gpuSelectionRows);
            m_packedChanges = snapshot.Changes;
            m_packedLayout = snapshot.Layout;
            m_packedGeometry = snapshot.Geometry;
        }
        return GpuTrace!.BeginSelect(snapshot.Scene, origins.AsMemory(0, selections),
            input.AsMemory(0, selections * SdfMeshProbeRelight.SelectionInputWords), m_gpuSelectionRows, GpuHitCapacity,
            publication: snapshot.Publication, answer: GpuAnswer);
    }
    // Takes a selection BeginSelectBatch began, once it has finished: each check entry it asked about becomes a trace or a
    // relight. Answers the traces it made, `traces` (those made before the call) included, which the caller charges to the
    // trace bank (ChargeTraces).
    private int EndSelectBatch(BatchState batch, SdfMeshProbeGpuWork.Call call, int traces) {
        var candidates = batch.Candidates!;
        ref readonly var snapshot = ref batch.Snapshot;
        var selected = GpuTrace!.Answered(call: call);

        // An answer read under a publication since ended decides nothing: the batch stops here, and the charge for what the
        // answer turned into traces tests the publication again in the hold that debits it (ChargeTraces).
        lock (m_gate) {
            if (!PublicationStands(publication: snapshot.Publication, era: EraOf(epoch: snapshot.Lighting.Epoch))) { throw new OperationCanceledException(); }
        }
        for (var i = 0; i < m_gpuSelections; i++) {
            var index = m_gpuSelectRows[i];
            candidates[index] = candidates[index] with { Trace = selected[i] != 0, ValidateHits = false };
            if (selected[i] != 0) { traces++; }
        }
        return traces;
    }
    // The batch keeps the backing array and passes its active rows to the job.
    private static ReadOnlyMemory<Vector4> LightingRows(Lighting lighting, in Snapshot snapshot, bool feedback, ref Vector4[]? rows) {
        var length = SdfMeshProbeRelight.HeaderRows + (lighting.Materials.Length + 1) * SdfMeshProbeRelight.MaterialRows +
            (lighting.Lights.Length + lighting.Points.Length) * SdfMeshProbeRelight.LightRows + lighting.Emitters.Length * SdfMeshProbeRelight.EmitterRows;

        // A relight owns its rows until the device answers. Keep capacity across changes
        // in emitter count, passing only the active prefix to the upload.
        if (rows is null || rows.Length < length) { rows = new Vector4[length]; }
        else { Array.Clear(rows, 0, length); }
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
        return rows.AsMemory(0, length);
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
    // The rays a valid probe's shading of its hits costs as much as, which RelightRays prices beside the rays it traces:
    // every hit's material, light tests and bounce gather run whatever the probe traces. On the RTX 2060 (ray queries) a
    // reused probe that traced about a ray took about 8 µs and a fresh one of about 550 rays about 27 µs, about 35 ns a
    // ray either way once a probe's shading counts as 1.6 rays a hit; priced by its rays alone, a job of 8,192 reused
    // probes was charged 6.2 ms and ran 66.8 ms.
    private const long ShadedProbeRays = ((SdfMeshProbeDepth.HitCount * 8L) / 5L);
    private uint m_relightRevision;

    // Begins a batch's relight on the GPU, into the batch's stage, where no reader sees it: the rows for the whole batch are
    // composed once, in the batch's own arrays, and handed to the probe service in one call, which cuts them into jobs
    // whose predicted rays fit the live frame allowance at the relight's measured rate (SdfMeshProbeGpuWork.Relight) and
    // keeps several in flight. Every probe of the batch reads the bounce the volume showed as the batch was begun, as the
    // CPU reference's batch does. The run waits it out (TryCall), EndRelightGpu takes it, and Accept publishes what it
    // accepts of the answer. False, with nothing begun, when the publication no longer stands before the batch is handed
    // over.
    private bool BeginRelightGpu(BatchState batch, Lighting lighting, bool feedback) {
        var (candidates, first, count, probes) = (batch.Candidates!, batch.First, batch.Count, batch.Results);
        ref readonly var snapshot = ref batch.Snapshot;
        ref readonly var hold = ref batch.Hold;
        var lightingRows = LightingRows(lighting, in snapshot, feedback, rows: ref batch.LightingRows);
        var inputWords = (count * SdfMeshProbeRelight.InputWords);
        var origins = ArrayCapacity.EnsureScratch(ref batch.Origins, count);
        // Each in-flight batch owns its input until the device consumes it.
        // Retain only the high-water row count of this stage.
        if (batch.Input.Length < inputWords) { batch.Input = GC.AllocateUninitializedArray<uint>(inputWords); }
        var input = batch.Input;
        var relightRays = ArrayCapacity.EnsureScratch(ref batch.Rays, count);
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
                // The trace already wrote this probe's hits into its fresh device slot (PlaceBatch), which no cell owns; the
                // relight's cache pass stamps the slot with a new token before anything reads it. The cell's owner stays
                // the slot it held until Accept takes this one.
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
                relightRays[i] = RelightRays(lighting: lighting, origin: probeOrigin, reach: probe.Reach, reuses: reuses, kept: kept, sampled: probe.Sampled, centreRays: centreRays);
                if (kept != 0u) { Counters.Add(kind: VisibilityKept, amount: BitOperations.PopCount(value: kept)); }
            }
        }
        lock (m_gate) {
            if (!PublicationStands(publication: snapshot.Publication, era: batch.Era)) { return false; }
            batch.VolumeWords = m_volume.Length;
        }
        // What the batch's publish step will need (Accept), fixed as the relight is begun: the hit cache's size and the
        // tables its masks are keyed under.
        batch.HitCapacity = GpuHitCapacity;
        batch.LightTables = LightTablesOf(lighting: lighting, layout: snapshot.Layout, lows: snapshot.Lows);

        var service = (batch.Service = GpuTrace!);

        batch.Call = service.Relight(snapshot.Scene, origins.AsMemory(0, count), input.AsMemory(0, inputWords), lightingRows,
            batch.VolumeWords, batch.HitCapacity, rays: relightRays.AsMemory(0, count), publication: snapshot.Publication, stage: batch.Index,
            rows: GpuAnswer.BatchRows(index: batch.Index), answer: GpuAnswer);
        return true;
    }
    // Takes a batch's relight (BeginRelightGpu) once the run has waited it out (TryCall): each probe's answer; throws where
    // a job of it did not run. Whether the answer is accepted is Accept's to decide. A relight that does not answer (a job
    // cancelled with its publication, or failed) lands no row: each is counted refused (NoteRefused), so its deadline holds
    // the readiness verdict until a listing lists it again and a drain's pass with it certifies nothing, before the failure
    // goes on.
    private void EndRelightGpu(BatchState batch) {
        var call = batch.Call!;

        batch.Call = null;

        ReadOnlySpan<uint> words;

        try {
            words = batch.Service!.Answered(call: call);
        } catch {
            NoteRefused(deadline: batch.Deadline, rows: batch.Count);
            throw;
        }
        var (probes, lights) = (batch.Results, batch.Lights!);

        // The bounded batch answer carries convergence only. Lighting and geometry remain on the device; cache entries
        // hold scheduling metadata and cannot retain either batch block.
        for (var i = 0; i < batch.Count; i++) {
            if (probes[i].Geometry == 0) { continue; }
            words.Slice(i * SdfMeshProbeRelight.ResultWords + SdfMeshProbeRelight.LightsOutputWord, SdfMeshIrradianceProbe.LightWords).CopyTo(lights.Lights(i));
            probes[i] = probes[i] with { HitsBlock = 0,
                Moved = words[i * SdfMeshProbeRelight.ResultWords + SdfMeshProbeRelight.MovedWord] != 0 };
        }
    }
    // The rays one probe's relight traces (sdfProbeShade, sdfProbeEmitters): each casting directional's shadow ray from
    // every hit but the kept ones (KeptLights), the quarter's jittered rays (SdfMeshProbeDepth.QuarterCount) and their
    // shadow rays toward every casting directional, `centreRays` toward its selected traced lights, and unless it reuses
    // its local cube, a shadow ray from every hit toward each point light whose range reaches a hit, and one toward each
    // emitting patch in range of its centre. The shader tests a point light's range at each hit, and every hit lies
    // within the probe's recorded reach of its origin (ProbeData.Reach), so a light within its range plus that reach of
    // the origin is priced: a price never falls short of the rays the shader traces. Beside its rays a probe shades every
    // hit, whatever it traces (its materials, light tests and bounce gather), priced at ShadedProbeRays.
    private static long RelightRays(Lighting lighting, Vector3 origin, float reach, bool reuses, uint kept, bool sampled, int centreRays) {
        var lights = 0L;
        foreach (var light in lighting.Lights) { if (light.CastsShadow) { lights++; } }
        var rays = (ShadedProbeRays + (((lights - BitOperations.PopCount(value: kept)) * SdfMeshProbeDepth.HitCount) + (sampled ? ((1L + lights) * SdfMeshProbeDepth.QuarterCount) : 0L)) + centreRays);
        if (!reuses) {
            foreach (var point in lighting.Points) {
                var covered = (point.Range + reach);

                if ((point.Range > 0f) && (Vector3.DistanceSquared(point.Position, origin) < (covered * covered))) {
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
