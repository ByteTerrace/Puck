using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions;
using Puck.Abstractions.Gpu;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfWorldTables {
    private int m_packedTransformCount;
    // Whether the latest packed frame wrote its slots' update tiers (PackSlotRateCodes).
    private bool m_slotRateCodesPacked;

    private void EnsureDynamicTransformCapacity(int count) {
        if (count > m_dynamicTransformCapacity) { GrowDynamicTransforms(count: count); }
    }
    // Prepares both grown tables before publishing their capacity or retiring any buffer. A failed allocation leaves
    // the previous tables usable, so the next frame can retry the same growth.
    private void GrowDynamicTransforms(int count) {
        if (count > (SdfProgram.MaxDynamicTransformSlot + 1)) { throw new InvalidOperationException(message: $"The frame needs {count} transform slots, beyond the packed slot representation."); }
        var capacity = ((int)GpuCapacity.Grown(m_dynamicTransformCapacity, count, (SdfProgram.MaxDynamicTransformSlot + 1), divisor: 1));
        var bytes = (((long)capacity) * DynamicTransformByteLength);

        // Neither retirement allocates after the region has grown.
        m_retired.Reserve(count: 2);
        m_previousDynamicTransforms.Fit(bytes: ((ulong)bytes), retirePrevious: previous => {
            Retire(replaced: m_dynamicTransformRegion.Grow(byteCount: bytes), carryingRegion: m_dynamicTransformRegion);
            Retire(previous);
        });
        m_dynamicTransformCapacity = capacity;
        m_seedDynamicHistory = true;
        m_dynamicTransformsPacked = false;
        m_bindingRevision++;
    }
    // Packs the rows the frame's moved set owes into the dynamic-transform region — 3 float4 per slot: position.xyz
    // (+ the tier views' code, PackSlotRateCodes), the orientation quaternion (xyzw), then the lanes — the table
    // SDF_OP_TRANSFORM_DYNAMIC indexes by slot; the region owes the words of each packed row that changed. The packed
    // rows are the ones the producer's SdfMovedTransforms recorded since the last frame this engine consumed from it; a
    // frame with no moved set declares its table static and packs nothing past the first frame that carries that
    // table. Every row is packed on this engine's first frame, for a frame from another producer or another static
    // table, and when the last consumed frame has left the producer's history; no unpacked row is compared. An empty
    // list is only valid for a program with no dynamic slots (Pack throws otherwise); it still packs the one
    // always-present slot as identity so the binding stays valid. Returns whether the active row count or any packed
    // row changed.
    private bool PackDynamicTransforms(SdfFrame frame) {
        var transforms = frame.DynamicTransforms;
        var moved = frame.MovedTransforms;

        var count = transforms.Count;

        EnsureDynamicTransformCapacity(count: count);
        var everything = m_dynamicCursor.Collect(moved?.Changes, frame.MovedTransformsSerial, transforms, count, 0,
            m_owedTransforms, m_reseatedTransforms, force: !m_dynamicTransformsPacked);

        Span<float> floats = stackalloc float[DynamicTransformWordCount];
        var changed = (!m_dynamicTransformsPacked || (m_packedTransformCount != count));

        m_packedTransformCount = count;

        if (everything) {
            // Which owners changed is unknown when every row is owed, so every previous row is seeded.
            m_seedDynamicHistory = true;

            if (count == 0) {
                floats.Clear();
                floats[7] = 1f; // identity quaternion
                changed |= WriteDynamicTransform(
                    floats: floats,
                    slot: 0
                );
            }

            for (var index = 0; (index < count); index++) {
                PackDynamicTransform(
                    floats: floats,
                    transform: transforms[index]
                );
                changed |= WriteDynamicTransform(
                    floats: floats,
                    slot: index
                );
            }

            m_dynamicTransformsPacked = true;
            m_dynamicCursor.Commit();
            if (changed) { m_dynamicTransformRevision++; }

            return changed;
        }

        for (var run = 0; (run < m_owedTransforms.Count); run++) {
            var start = m_owedTransforms.Start(index: run);
            var end = Math.Min(
                val1: (start + m_owedTransforms.Length(index: run)),
                val2: count
            );

            for (var index = start; (index < end); index++) {
                PackDynamicTransform(
                    floats: floats,
                    transform: transforms[index]
                );
                changed |= WriteDynamicTransform(
                    floats: floats,
                    slot: index
                );
            }
        }

        if (changed) {
            m_dynamicTransformRevision++;
        }

        m_dynamicCursor.Commit();
        return changed;
    }
    // Writes each packed slot's update tier into its position row's fourth component while a tier view shows
    // (SdfUpdateRateCode), and zero into every one once on the frame it stops showing, so no frame outside a tier view
    // carries a code. A slot the frame repacked has had that component zeroed, and the region owes only what differs.
    private void PackSlotRateCodes(SdfFrame frame) {
        var shows = DebugViewModes.ShowsRates(mode: DebugMode);

        if (!shows && !m_slotRateCodesPacked) {
            return;
        }

        var codes = frame.SlotRateCodes.Span;
        var changed = false;

        for (var slot = 0; (slot < m_packedTransformCount); slot++) {
            var code = ((shows && (slot < codes.Length)) ? ((float)codes[slot]) : 0f);

            if (m_dynamicTransformRegion.Write(bytes: MemoryMarshal.AsBytes(span: new ReadOnlySpan<float>(reference: in code)), offset: ((slot * DynamicTransformByteLength) + (3 * sizeof(float))))) {
                m_changedTransforms.Add(length: 1, start: slot);
                changed = true;
            }
        }

        if (changed) {
            m_dynamicTransformRevision++;
        }

        m_slotRateCodesPacked = shows;
    }
    // Writes one packed slot into the dynamic-transform region, which owes the words of it that changed.
    private bool WriteDynamicTransform(ReadOnlySpan<float> floats, int slot) {
        var read = TryReadReaderSlot(held: out var held, slot: slot);

        if (m_dynamicTransformRegion.Write(bytes: MemoryMarshal.AsBytes(span: floats), offset: (slot * DynamicTransformByteLength))) {
            if (read) { NoteReaderSlotWritten(held: in held, slot: slot); }
            m_changedTransforms.Add(length: 1, start: slot);
            return true;
        }
        return false;
    }

    // The lanes row is what an op evaluating under this slot (SDF_OP_LANE_ERODE, shade-volumes.hlsli's selected intensity
    // lane) reads through sdfDynamicTransforms[(3*slot)+2]; a shape under no slot reads zero. position.w packs zero here;
    // PackSlotRateCodes writes it while a tier view shows.
    /// <summary>Packs a transform into the world table's three float4 rows: position, orientation, then render
    /// lanes.</summary>
    /// <param name="floats">The destination, with at least twelve elements.</param>
    /// <param name="transform">The frame's posed transform.</param>
    /// <exception cref="IndexOutOfRangeException">The destination has fewer than twelve elements.</exception>
    public static void PackDynamicTransform(Span<float> floats, in DynamicTransform transform) {
        floats[0] = transform.Position.X; floats[1] = transform.Position.Y; floats[2] = transform.Position.Z; floats[3] = transform.MaterialScale;
        floats[4] = transform.Orientation.X; floats[5] = transform.Orientation.Y; floats[6] = transform.Orientation.Z; floats[7] = transform.Orientation.W;
        floats[8] = transform.Lanes.X; floats[9] = transform.Lanes.Y; floats[10] = transform.Lanes.Z; floats[11] = transform.Lanes.W;
    }

    // SdfVolume.VectorsPerEntry float4 rows, paired with shade-volumes.hlsli's sdfLoadVolume. Unused trailing slots carry zero bounds.
    /// <summary>Gets the revision of the bounded media's table, which moves whenever a pack changes a medium's words (its
    /// advection and pulse integrate from the frame's clock).</summary>
    public long VolumeContentRevision => m_volumeRegion.ContentRevision;

    // The volume table as the frame before packed it, which names the bounded media that moved (SdfCadenceMoves).
    private byte[] m_ledgerVolumes = [];

    // Names each bounded medium whose packed entry differs from the frame before's.
    private void NoteVolumeMoves(int count) {
        if (m_ledgerVolumes.Length == m_volumeScratch.Length) {
            for (var index = 0; (index < count); index++) {
                var entry = (index * VolumeByteLength);

                if (!m_volumeScratch.AsSpan(length: VolumeByteLength, start: entry).SequenceEqual(other: m_ledgerVolumes.AsSpan(length: VolumeByteLength, start: entry))) {
                    m_cadenceMoves.Note(input: $"volume[{index}]");
                }
            }
        } else {
            m_ledgerVolumes = new byte[m_volumeScratch.Length];
        }
        m_volumeScratch.CopyTo(array: m_ledgerVolumes, index: 0);
    }
    // The gain a medium's lane gives it in the frame, as shade-volumes.hlsli reads it (sdfVolumeIntensityScale): one for a
    // medium with no lane, else the lane's value, never below zero. A slot lane reads the riding slot's lanes, and zero
    // for a medium that rides none; a world lane reads the frame's world lanes.
    private static float VolumeGainOf(SdfFrame frame, in SdfVolume volume) {
        if (volume.IntensityLane is not { } lane) { return 1f; }
        if (lane >= SdfLanes.FirstWorld) { return MathF.Max(x: frame.WorldLanes[(lane - SdfLanes.FirstWorld)], y: 0f); }
        if (((uint)volume.DynamicSlot) >= ((uint)frame.DynamicTransforms.Count)) { return 0f; }

        return MathF.Max(x: frame.DynamicTransforms[volume.DynamicSlot].Lanes[lane], y: 0f);
    }
    // Whether any bounded medium in `frame` carries positive lane gain, positive emission or extinction, and a posed
    // world box intersecting `view`'s frustum (SdfMeshCull.Of). When false, shadeVolumes is a no-op for the view and
    // SdfSkyRecorder can dispatch the spill-free SdfKernel.CompositeFinal.
    internal static bool HasActiveVolumesForView(SdfFrame frame, in SdfViewSnapshot view, uint width, uint height) {
        var volumes = frame.Volumes;

        if (volumes.Count == 0) { return false; }
        SdfMeshCull? cull = null;

        for (var index = 0; (index < volumes.Count); index++) {
            var volume = volumes[index];

            if (((volume.Intensity <= 0f) && (volume.Extinction <= 0f)) || (VolumeGainOf(frame: frame, volume: in volume) <= 0f)) {
                continue;
            }
            if (volume.PosedBy(transforms: frame.DynamicTransforms) is not { } posed) {
                continue;
            }
            var box = SdfMeshBox.Turned(center: Vector3.Zero, half: volume.HalfExtent, offset: posed.Center, turn: Quaternion.Normalize(value: posed.Rotation));

            if (cull is null) {
                var camera = view.Camera;

                cull = SdfMeshCull.Of(camera: in camera, far: view.FarDistanceOf(sceneDistance: frame.FarDistance), height: height, width: width);
            }
            if (cull.Value.Keeps(box: box)) {
                return true;
            }
        }
        return false;
    }
    private void PackVolumes(SdfFrame frame) {
        Array.Clear(array: m_volumeScratch);

        var floats = MemoryMarshal.Cast<byte, float>(span: m_volumeScratch.AsSpan());
        var volumes = frame.Volumes;

        if (volumes.Count > MaxVolumes) {
            throw new ArgumentOutOfRangeException(
                nameof(frame),
                "Too many bounded volumes."
            );
        }
        var count = volumes.Count;

        for (var index = 0; (index < count); index++) {
            var volume = volumes[index];

            volume.Validate(dynamicTransformCount: frame.DynamicTransforms.Count);
            var b = ((index * SdfVolume.VectorsPerEntry) * 4);
            var rotation = Quaternion.Normalize(value: volume.Rotation);

            floats[(b + 0)] = volume.Position.X; floats[(b + 1)] = volume.Position.Y; floats[(b + 2)] = volume.Position.Z; floats[(b + 3)] = volume.DynamicSlot;
            floats[(b + 4)] = rotation.X; floats[(b + 5)] = rotation.Y; floats[(b + 6)] = rotation.Z; floats[(b + 7)] = rotation.W;
            floats[(b + 8)] = volume.HalfExtent.X; floats[(b + 9)] = volume.HalfExtent.Y; floats[(b + 10)] = volume.HalfExtent.Z; floats[(b + 11)] = volume.Axis;
            // A medium whose lane gain is zero is not there (shade-volumes.hlsli): its noise and pulse are not packed moving,
            // so its entry stands while it idles instead of moving the media table every frame.
            var motion = ((VolumeGainOf(frame: frame, volume: in volume) > 0f)
                ? SdfVolumeMotion.At(clock: frame.Clock, volume: volume)
                : new SdfVolumeMotion(Advection: 0f, AdvectionZ: 0f, Pulse: 1f)
            );

            floats[(b + 12)] = volume.Width; floats[(b + 13)] = motion.Advection;
            floats[(b + 14)] = BitConverter.UInt32BitsToSingle(value: volume.Seed); floats[(b + 15)] = volume.Steps;
            floats[(b + 16)] = volume.Intensity; floats[(b + 17)] = volume.Extinction;
            floats[(b + 18)] = motion.Pulse;
            floats[(b + 20)] = (volume.IntensityLane ?? -1); floats[(b + 21)] = volume.Ramp.Count;
            floats[(b + 22)] = ((float)volume.Kind); floats[(b + 23)] = motion.AdvectionZ;
            floats[(b + 40)] = volume.Coverage; floats[(b + 41)] = volume.Softness; floats[(b + 42)] = volume.Scatter; floats[(b + 43)] = volume.Phase;
            floats[(b + 44)] = volume.Spread; floats[(b + 45)] = volume.Fade; floats[(b + 46)] = volume.NoiseCell; floats[(b + 47)] = volume.NoiseDepth;
            // Rows 12 to 14: the scene's light about the medium (SdfVolumeLight.RowsOf), zero until it is sampled.
            if (VolumeLight is { } volumeLight) {
                MemoryMarshal.Cast<Vector4, float>(span: volumeLight.RowsOf(index: index)).CopyTo(destination: floats.Slice(length: 12, start: (b + 48)));
            }
            for (var stop = 0; (stop < volume.Ramp.Count); stop++) {
                var row = ((b + 24) + (stop * 4));
                var value = volume.Ramp[stop];

                floats[row] = value.Color.X; floats[(row + 1)] = value.Color.Y;
                floats[(row + 2)] = value.Color.Z; floats[(row + 3)] = value.Density;
            }
        }
    }

    /// <summary>Gets or sets the scene's light about each bounded medium, which the volume table packs beside it; none packs
    /// every medium unlit by the scene, showing only its emission.</summary>
    public SdfVolumeLight? VolumeLight { get; set; }
    /// <summary>Gets or sets the SDF debug view mode every pass block carries; 0 renders the final lit image.</summary>
    public int DebugMode { get; set; }

    /// <summary>Gets or sets what the debug view reads beside its mode, which every pass block carries.</summary>
    public DebugViewOptions DebugOptions { get; set; } = DebugViewOptions.Default;

    /// <summary>Gets or sets the exposures of the views of the latest packed frame, which their pass blocks carry; none
    /// exposes every view by one.</summary>
    public SdfViewExposures? ViewExposures { get; set; }
    /// <summary>Gets what every pass block of the latest packed frame takes from the tables: the bound screens, the
    /// instance-mask width, the mesh draws (the bound of the mesh hit door, zero on a frame <see cref="ForceHitBound"/>
    /// armed), the debug view mode, the views' exposures, the field views, the lights the residency shades
    /// (<see cref="Lights"/>) and the vertices a pose set holds (<see cref="PosedVertices"/>).</summary>
    public SdfPassValues PassValues => new(
        DebugMode: DebugMode,
        DebugOptions: DebugOptions,
        Exposures: ViewExposures,
        Field: m_fieldValues,
        FrameLightCount: ((uint)m_faceLightBase),
        InstanceMaskWordCount: InstanceMaskWordCount,
        Lights: m_shadedLights,
        MeshDraws: (m_hitBoundForced ? 0u : MeshDrawCount),
        PosedVertices: m_posedVertices,
        ScreenCount: BoundScreenCount(),
        ShadeDefaultFirst: m_shadeDefaultFirst,
        ShadeDefaultReady: m_shadeDefaultReady,
        ShadeViews: m_shadeViewFirsts,
        ShadeGlosses: m_shadeGlossFirsts
    );

    // Frames still to prepare with the hit door's bound forced to zero, and whether the frame being prepared is one.
    private int m_hitBoundArmed;
    private bool m_hitBoundForced;

    /// <summary>Arms the next <paramref name="frames"/> prepared frames to give every pass block a mesh draw count of
    /// zero while the mesh and glass passes still draw into their targets, so each hit a pass reads is rejected by the
    /// mesh hit door and counted (<see cref="Puck.Abstractions.Gpu.GpuWork.MeshHitsRejected"/>) and shades as a miss. A
    /// diagnostic lever: it proves the door rejects and counts. Safe to call from any thread.</summary>
    /// <param name="frames">The prepared frames to force, at least one.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="frames"/> is below one.</exception>
    public void ForceHitBound(int frames) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: frames, other: 1);
        Volatile.Write(location: ref m_hitBoundArmed, value: frames);
    }

    /// <summary>Gets the prepared frames <see cref="ForceHitBound"/> still forces.</summary>
    public int HitBoundArmed => Volatile.Read(location: ref m_hitBoundArmed);

    // Takes one armed frame for the frame being prepared, on the frame thread, once a preparation.
    internal void AdvanceHitBound() {
        var armed = Volatile.Read(location: ref m_hitBoundArmed);

        m_hitBoundForced = false;
        while (armed > 0) {
            var replaced = Interlocked.CompareExchange(comparand: armed, location1: ref m_hitBoundArmed, value: (armed - 1));

            if (replaced == armed) { m_hitBoundForced = true; break; }
            armed = replaced;
        }
    }

    /// <summary>Gets the live program's instance-mask width, which every pass block carries.</summary>
    public uint InstanceMaskWordCount => ((uint)m_liveInstanceMaskWordCount);

    /// <summary>Packs a frame into the tables host-side: validates it, writes the dynamic transforms it moved, and packs
    /// the screen lights, the lights and the sky, the volumes
    /// and the mesh draws. Each region
    /// owes only the words that changed; the frame's upload sends them (<see cref="SubmitUpload"/>). The frame's values
    /// reach the passes through each pass block (<see cref="SdfFrameBlock"/>), not the tables.</summary>
    /// <param name="frame">The frame.</param>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">The tables are disposed.</exception>
    /// <exception cref="ArgumentException">The frame has no view, its views carry more distinct pose overlays than
    /// <see cref="MostPoseSets"/> sets hold, it supplies fewer dynamic transforms than the program requires, or a far
    /// distance that is not finite and positive.</exception>
    public void Pack(SdfFrame frame) {
        ArgumentNullException.ThrowIfNull(frame);
        ObjectDisposedException.ThrowIf(
            condition: m_disposed,
            instance: this
        );
        ForgetViewInputs();

        if (frame.Views.Count == 0) {
            throw new ArgumentException(
                message: "A frame renders at least one view.",
                paramName: nameof(frame)
            );
        }
        if (SdfPoseOverlay.SetCount(views: frame.Views) > MostPoseSets) {
            throw new ArgumentException(
                message: $"A frame's views carry at most {(MostPoseSets - 1)} distinct pose overlays.",
                paramName: nameof(frame)
            );
        }
        m_shadowFrame = frame;
        PackShadePrograms(frame: frame);

        if (frame.DynamicTransforms.Count < m_requiredDynamicTransformCapacity) {
            throw new ArgumentException(
                message: $"The uploaded SDF program requires {m_requiredDynamicTransformCapacity} dynamic-transform slots; the frame supplies {frame.DynamicTransforms.Count}.",
                paramName: nameof(frame)
            );
        }

        // The far distance is read by every marching kernel as the depth each march ends at; a non-finite or
        // non-positive value would make every cone proof and far exit meaningless, so it is refused here rather than
        // guarded per kernel (the world validator refuses the authored value by name long before it reaches a frame).
        if (
            !float.IsFinite(f: frame.FarDistance) ||
            (frame.FarDistance <= 0f)
        ) {
            throw new ArgumentException(
                message: $"The frame's far distance must be finite and positive; got {frame.FarDistance}.",
                paramName: nameof(frame)
            );
        }

        Span<long> marks = stackalloc long[(PackSteps.Length + 1)];

        marks[0] = Stopwatch.GetTimestamp();
        PackScreenReaches(frame: frame);
        PackFaceLights(frame: frame);
        PackOpeningLights();
        marks[1] = Stopwatch.GetTimestamp();
        BeginMotionStaging(frame: frame);
        CollectReaders(frame: frame);
        _ = PackDynamicTransforms(frame: frame);
        PackSlotRateCodes(frame: frame);
        marks[2] = Stopwatch.GetTimestamp();

        // The volume table is packed every frame; UploadProgram seeds the screen-surface table and
        // SetScreenSurface patches it, and SetScreenDecal/ClearScreenDecal patch the decal table.
        PackLightsAndSky(frame: frame);
        PackVolumes(frame: frame);
        NoteVolumeMoves(count: frame.Volumes.Count);
        _ = m_volumeRegion.Write(
            bytes: m_volumeScratch,
            offset: 0
        );
        marks[3] = Stopwatch.GetTimestamp();
        PackFrameSampled(frame: frame);
        marks[4] = Stopwatch.GetTimestamp();
        StageMeshRegion(frame: frame);
        marks[5] = Stopwatch.GetTimestamp();
        PackFormBandRows();
        marks[6] = Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: PackSteps, source: "Puck.SdfVm", tag: "[sdf.pack] long");
    }

    // The steps a pack's diagnostic line names, in the order Pack runs them.
    private static readonly string[] PackSteps = ["screens", "transforms", "lights", "sampled", "meshes", "forms"];
}
