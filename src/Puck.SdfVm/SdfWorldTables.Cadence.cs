using Puck.Abstractions.Memory;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using Puck.Maths;
using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

// The cadence: whether a view's latest render stands for the frame the tables hold now. A view stands only when its
// signature equals the one it last rendered at and the cadence gate is on (SdfWorldResidency.IsUnchanged).
//
// The whole-view signature folds every packed table and the frame block. PassSignature partitions the same inputs:
// geometry owns the field and camera; shadow owns directions and the fitted cascades; lighting owns the screens' tables,
// colors, surface fog and analytic environment; visual owns sky and media. A generated offset table separates pass-block
// members without spelling HLSL offsets. Temporal sampling is the instance's, and graph versions check last writes.
// A pass signs with the revision of its motion scope (SdfMotionScope), which moves only for the draws and slots the pass
// can show, so a body moving where a pass draws nothing leaves that pass standing. The whole view signs with the
// revisions of every scope the tables hold for it in place of the residency's (m_dynamicTransformRevision,
// m_meshRevision), and with what it reads of the shared shadow layers (SdfWorldShadows.ContentRevisionOf), which moves
// when the distant map draws a changed static caster again: every pass of the view signs with one of those scopes or with
// the layers it reads, so no change a pass can show leaves the whole view standing. A view the tables hold no scope for
// yet signs with the residency's revisions. NoteEmission lights every shading scope the changed screens reach,
// so a reduction outside every scope leaves the view standing. The kept occluder records may move without
// changing their mask in the block, so both the lighting passes and the whole view sign with those records.
// Whole-view coverage:
//   - m_programRevision  : changed program words and every kernel reload. The geometry signature uses the separate
//                          m_programGeometryRevision, which excludes only palette values with identical bindings.
//   - the world values    : the bound screen count and the mesh draws' count.
//   - the pass block      : the view's camera basis, fov/aspect, off-axis offset, far distance and debug view mode, every
//                          lever, the light count, the shadow slots and the curvature shading (SdfFrameBlock), less the
//                          render extent, which the scheduler renders a view again for when it moves, and the cascade
//                          set the frame fits for the view, which stands for every input of the fit (InputsOf).
//   - m_lightRegion, m_skyRegion, m_skyLayerRegion : the lights, sky gains, layer stack and its clock bakes.
//   - shadow owner names : exact names invalidate shadow history even when replacement lights pack identical values.
//   - the flow clock     : a lighting value of the pass block, moved by the presented tick only for a program with a
//                          flow layer, so the shading passes render again as the flow moves while the geometry stands.
//   - m_volumeRegion     : the bounded media, whose advection and pulse are baked from the presented tick, so a view
//                          showing one renders again exactly when the presented tick moves it.
//   - m_dynamicTransformRevision : bumped when packed transform contents or the active row count changes, so the table
//                          is never re-hashed. The whole view's alone; a pass signs with its scope's revision.
//   - m_meshRevision     : the mesh draws the mesh and cascade passes rasterize. The whole view's alone, as above.
//   - m_frameSampledRevision : the heights the height fields' draws are displaced by, a geometry value.
//   - m_screenSurfaceRegion, m_screenMappingRegion : the screen-surface sampling table and the mapping and bound flag
//                          each screen is drawn from.
//   - m_fieldViewRevision : the field views' entries, plane and pointer (StageFieldView), which only the field pass and the
//                          composite read.
//   - m_decalRevision    : the glyph-decal buffer (the screens' cells and the surface texts' glyphs), revision-tracked
//                          rather than hashed each frame.
//   - m_meshIrradianceRevision : each publication of the irradiance volume, whose slots the probe service wrote into
//                          the table the World set binds; a lighting value too, so only the shading passes gather it
//                          again. A write the device makes between publications moves nothing a still view stands on.
// Not covered by any packed span: a screen's image, which its source updates in place behind the same handle. A pass
// that samples one folds the image's publication into its signature (SdfWorldPasses.ReadSignatureOf); the whole view
// stands only while each image it samples stands with the publication its latest render sampled (SdfWorldPasses.ReadsStand).
// The pass block's temporal values (jitter, previous view) and the previous transform tables belong to each instance's
// history, not the tables: SdfWorldPasses.IsUnchanged holds them through SdfTemporalHistory.Stands, by the poses of the
// instance's own scope (SdfMotionScope.Poses).
public sealed partial class SdfWorldTables {
    // The atmosphere occupies the packed tail; its flags precede the sky header and are hashed separately.
    private static readonly int AtmosphereOffset = Marshal.OffsetOf<SdfSkyBlock>(fieldName: nameof(SdfSkyBlock.AirLightCount)).ToInt32();
    private readonly byte[] m_signatureBlock = new byte[SdfFrameBlock.SizeBytes];

    private ulong m_tablesSignature;
    // The tables' signature without the residency's poses and draw records, which a view's scopes stand for instead.
    private ulong m_tablesStillSignature;
    private ulong m_geometrySignature;
    // What the shading passes read of the tables besides the lights table and its grid, which m_lightsRevision holds apart,
    // so a pass's identity can be compared with its lights left out (PassSignature's `lightless`).
    private ulong m_lightingSignature;
    private ulong m_lightsRevision;
    private ulong m_shadowSignature;
    // What the surface pass reads of the live program's material rows (SurfaceMaterialSignatureOf).
    private ulong m_surfaceMaterialSignature;
    private ulong m_shadowDensitySignature;
    private ulong m_visualSignature;

    private static readonly (int Offset, int Length)[] CompositeValues = Members(members: [
        SdfWorldPackage.GeometryOnly, SdfWorldPackage.FieldPlane, SdfWorldPackage.FieldStyle, SdfWorldPackage.FieldScope, SdfWorldPackage.DebugOptions,
    ]);
    private static readonly (int Offset, int Length)[] LightingValues = Members(members: [
        SdfWorldPackage.ShadePrograms, SdfWorldPackage.ShadeDefault, SdfWorldPackage.ShadeView, SdfWorldPackage.ShadeGloss, SdfWorldPackage.ShadeIdentity, SdfWorldPackage.ShadeDemand,
        SdfWorldPackage.StyleMode, SdfWorldPackage.DisplayPixels, SdfWorldPackage.InkEdges,
        SdfWorldPackage.ScreenStandby, SdfWorldPackage.AmbientObscurance,
        SdfWorldPackage.ViewBlendLights, SdfWorldPackage.ViewLightShares,
        SdfWorldPackage.LightCount, SdfWorldPackage.FrameLightCount, SdfWorldPackage.OccluderCount, SdfWorldPackage.OccluderMask, SdfWorldPackage.DirectionalLightMask, SdfWorldPackage.RangedLightMask, SdfWorldPackage.Exposure, SdfWorldPackage.ExposeShare, SdfWorldPackage.AirLight, SdfWorldPackage.MeterLuminance, SdfWorldPackage.MeterLight, SdfWorldPackage.LocalAdaptation, SdfWorldPackage.LocalReflectance, SdfWorldPackage.LocalAdaptationRange, SdfWorldPackage.SkyPeakLuminance, SdfWorldPackage.FlowClock, SdfWorldPackage.WorldLanes, SdfWorldPackage.IndirectSources,
        SdfWorldPackage.IndirectSourceGains, SdfWorldPackage.IndirectApply, SdfWorldPackage.IndirectContact,
        SdfWorldPackage.ViewsRate, SdfWorldPackage.ViewsRateBounds, SdfWorldPackage.GridFlags, SdfWorldPackage.GridLineWidth, SdfWorldPackage.GridPlaneY,
        SdfWorldPackage.GridWorldPitch, SdfWorldPackage.GridWorldOrigin, SdfWorldPackage.GridWorldFrame,
        SdfWorldPackage.GridObjectOrigin, SdfWorldPackage.GridObjectPitch, SdfWorldPackage.GridObjectFrame,
        SdfWorldPackage.GridObjectPatchRadius,
    ]);
    private static readonly (int Offset, int Length)[] ShadowValues = Members(members: [
        SdfWorldPackage.ShadowSlots, SdfWorldPackage.ShadowRoles, SdfWorldPackage.ShadowSlotCount, SdfWorldPackage.ShadowFadeCount,
        SdfWorldPackage.DisableSoftShadows, SdfWorldPackage.SurfaceQuality, SdfWorldPackage.MeshShadowCascades, SdfWorldPackage.MeshShadowCount,
        SdfWorldPackage.MeshShadowParameters, SdfWorldPackage.MeshShadowTexels, SdfWorldPackage.MeshShadowSlopes,
        SdfWorldPackage.MeshShadowRoles, SdfWorldPackage.MeshShadowCoverCamera, SdfWorldPackage.MeshShadowCoverTexels,
    ]);

    // A view's signature inputs, built once for each frame the view's passes read (InputsOf): its pass block
    // (SdfFrameBlock.Write) with the render extent left out and the world's cascade set as the view reads it written
    // (SdfWorldShadows.CascadesOf), folded into the hashes every pass group's signature takes of it. The set's cameras
    // stand for every input of the fit (the shadow coverage, the distant map's reach and texels, the world's shadow
    // resolution) without naming them, so an input a later fit reads cannot be left out of a signature.
    //
    // A memo stands only while every input the block reads is the one it was built from. The block reads the frame, the
    // view, the tables' pass values and the shadows' cameras. FitOf and InputsOf, the one door to the memo, hold each:
    //   - the frame object      : compared by reference on every read.
    //   - the frame's contents  : the frame and the objects it borrows (its view list, its lights, occluders and shadow slots) are
    //                             written by its producer's capture, so the epoch moves wherever one can change while
    //                             these tables hold a frame: the residency's frame start and capture (ForgetViewInputs),
    //                             Pack and UpdateTablesSignature.
    //   - the view              : the memo's index, clamped to the frame's views as the fit clamps it.
    //   - the pass values       : compared by value on every read (a record struct, so a value it gains is compared with
    //                             it), the exposures object among them by reference.
    //   - the exposures' values : compared by their revision (SdfViewExposures.Revision), which moves at every stage.
    //   - the shadows' cameras  : compared by the view's shadow revision (SdfWorldShadows.ContentRevisionOf), which moves
    //                             with every camera a completed layer the view reads changes.
    // Everything else a signature folds (the tables' group signatures, the environment publications, the material wraps,
    // the shading demand, the view's bloom and tone) is read afresh on every call, never memoized.
    private sealed class ViewInputs {
        public readonly byte[] Block = new byte[SdfFrameBlock.SizeBytes];
        // The block as the frame before built it, which names what moved (SdfCadenceMoves).
        public byte[] Previous = [];

        public bool PreviousValid;
        public SdfFrame? Frame;

        public long Epoch = -1;

        public SdfFrame? MaskFrame;

        public long MaskEpoch = -1;
        public float MaskExposure = float.NaN;
        public int[] SelectedLights = [];

        public int SelectedLightCount;
        public int SelectedFrameLightCount;
        public SdfViewLights Lights;

        // The occluders region's revision and the mask the kept records' signature was taken at (OccluderRecordsSignatureOf).
        public long OccluderRevision = -1;

        public UInt128 OccluderRecordsMask;
        public ulong OccluderRecords;
        public bool Built;
        public SdfPassValues Values;
        public long Exposures;

        public long Shadows = -1;

        public ulong Whole;
        public ulong Composite;
        public ulong Lighting;
        public ulong Shadow;
        public ulong Geometry;
        public ulong Owners;
    }

    private ViewInputs?[] m_viewInputs = [];

    private long m_viewInputsEpoch;

    // Forgets every view's signature inputs, cascade fits and light masks, so the next reader reads the frame afresh:
    // the residency calls it at each frame's start and capture, where the frames these tables render are written.
    internal void ForgetViewInputs() => m_viewInputsEpoch++;

    /// <summary>Returns the count of lights a view shades (<see cref="SdfLightSelection.Select(SdfLights, in Puck.Abstractions.Cameras.CameraSnapshot, float, float, ref int[])"/>)
    /// at the exposure its pass block carries, computed once a frame for each view and exposure; when <paramref name="glass"/>
    /// is <see langword="true"/>, excludes resident screen and emitter face lights at or past <see cref="FaceLightBase"/>.</summary>
    /// <param name="frame">The frame the tables hold.</param>
    /// <param name="view">The view's index in <see cref="SdfFrame.Views"/>, clamped to the frame's views.</param>
    /// <param name="glass"><see langword="true"/> to count only the frame's own lights.</param>
    /// <returns>The view's selected light count.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> is <see langword="null"/>.</exception>
    public int SelectedLightCountOf(SdfFrame frame, int view, bool glass = false) {
        ArgumentNullException.ThrowIfNull(argument: frame);

        if (frame.Views.Count == 0) {
            return (glass ? m_faceLightBase : m_shadedLights.Count);
        }

        var inputs = MasksOf(frame: frame, view: view);

        return (glass ? inputs.SelectedFrameLightCount : inputs.SelectedLightCount);
    }
    /// <summary>Returns what a view shades of the lights and occluders tables (<see cref="SdfLightSelection.SelectView"/>),
    /// selected once a frame for each view and exposure and shared by every pass block, signature and walk price that reads
    /// it (<see cref="SelectedLightCountOf"/>): the masks sit in the lighting signature's members, and the occluder records
    /// they keep in the view's lighting inputs.</summary>
    /// <param name="frame">The frame the tables hold.</param>
    /// <param name="view">The view's index in <see cref="SdfFrame.Views"/>, clamped to the frame's views.</param>
    /// <returns>The view's selection; every light and occluder of a frame with no view.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> is <see langword="null"/>.</exception>
    public SdfViewLights ViewLightsOf(SdfFrame frame, int view) {
        ArgumentNullException.ThrowIfNull(argument: frame);

        return ((frame.Views.Count == 0) ? SdfViewLights.Every(lights: m_shadedLights, occluderCount: frame.Occluders.Count) : MasksOf(frame: frame, view: view).Lights);
    }

    // A view's selected lights and occluders, selected together once for each frame, epoch and exposure: the exposure is the
    // one the view's pass block carries (SdfFrameBlock.Write), which the selection holds point lights to. It reads
    // m_shadedLights, the table the kernels read, which Pack writes (PackFaceLights) after moving the epoch at its start, so a
    // selection kept for the current epoch addresses the records the frame uploads.
    private ViewInputs MasksOf(SdfFrame frame, int view) {
        var index = frame.ViewIndex(view: view);
        var inputs = ViewInputsOf(index: index);
        var exposure = (PassValues.Exposures?.MultiplierOf(view: index) ?? 1f);

        if (!ReferenceEquals(objA: inputs.MaskFrame, objB: frame) || (inputs.MaskEpoch != m_viewInputsEpoch)
            || (BitConverter.SingleToUInt32Bits(value: inputs.MaskExposure) != BitConverter.SingleToUInt32Bits(value: exposure))) {
            SdfCadenceWork.ProcessWork.Count(kind: SdfCadenceWork.LightSelections);
            ref readonly var snapshot = ref frame.ViewAt(index);
            var camera = snapshot.Camera;
            var far = snapshot.FarDistanceOf(sceneDistance: frame.FarDistance);
            inputs.Lights = SdfLightSelection.SelectView(camera: in camera, count: out var count, exposure: exposure, far: far, lights: m_shadedLights, occluders: frame.Occluders, selected: ref inputs.SelectedLights);

            var frameCount = 0;

            while ((frameCount < count) && (inputs.SelectedLights[frameCount] < m_faceLightBase)) {
                frameCount++;
            }

            inputs.SelectedLightCount = count;
            inputs.SelectedFrameLightCount = frameCount;
            inputs.MaskFrame = frame;
            inputs.MaskEpoch = m_viewInputsEpoch;
            inputs.MaskExposure = exposure;
        }

        return inputs;
    }
    // The records of the occluders a view's mask keeps, which its shading reads: a view stands while every occluder it
    // shades stands, whatever the occluders it does not shade do.
    // The kept records are hashed again only when the occluders region's content revision (which moves when a write changes
    // its bytes) or the view's mask moved since the view last hashed them.
    private ulong OccluderRecordsSignatureOf(ViewInputs inputs, SdfOccluders occluders, UInt128 mask) {
        var revision = m_occluderRegion.ContentRevision;

        if ((inputs.OccluderRevision == revision) && (inputs.OccluderRecordsMask == mask)) {
            return inputs.OccluderRecords;
        }

        var hash = ProbeHash.Create();
        var records = occluders.Records;

        foreach (var index in BitWords.Members(mask: mask)) {
            if (index < records.Length) {
                hash.Add(values: MemoryMarshal.AsBytes(span: records.Slice(length: 1, start: index)));
            }
        }

        inputs.OccluderRevision = revision;
        inputs.OccluderRecordsMask = mask;
        inputs.OccluderRecords = hash.Value;

        return hash.Value;
    }

    /// <summary>Returns the world's cascade set as a view reads it (<see cref="SdfWorldShadows.CascadesOf"/>): every entry
    /// through the camera the world's shared layers were drawn from, or none for a view that skips shadows or while the
    /// pipelines the shadows draw with still build.</summary>
    /// <param name="frame">The frame the tables hold.</param>
    /// <param name="view">The view's index in <see cref="SdfFrame.Views"/>, clamped to the frame's views.</param>
    /// <returns>The cascade set.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="frame"/> is <see langword="null"/>.</exception>
    public SdfMeshShadowCascades CascadesOf(SdfFrame frame, int view) {
        ArgumentNullException.ThrowIfNull(argument: frame);

        return (Shadows?.CascadesOf(frame: frame, view: view) ?? default);
    }

    private ViewInputs ViewInputsOf(int index) {
        ArrayCapacity.EnsureLength(array: ref m_viewInputs, required: (index + 1));
        return (m_viewInputs[index] ??= new ViewInputs());
    }
    private ViewInputs FitOf(SdfFrame frame, int view) {
        ArgumentNullException.ThrowIfNull(argument: frame);

        var index = frame.ViewIndex(view: view);
        var inputs = ViewInputsOf(index: index);

        if (!ReferenceEquals(objA: inputs.Frame, objB: frame) || (inputs.Epoch != m_viewInputsEpoch)) {
            inputs.Frame = frame;
            inputs.Epoch = m_viewInputsEpoch;
            inputs.Built = false;
        }

        return inputs;
    }
    private ViewInputs InputsOf(SdfFrame frame, int view) {
        var inputs = FitOf(frame: frame, view: view);
        var values = PassValues;
        var exposures = (values.Exposures?.Revision ?? 0L);
        var clamped = frame.ViewIndex(view: view);
        // Read first: the shadows decide the frame's upload here, and the revision follows that decision.
        var cascades = CascadesOf(frame: frame, view: clamped);
        var shadows = ShadowContentRevisionOf(view: clamped);

        if (inputs.Built && (inputs.Values == values) && (inputs.Exposures == exposures) && (inputs.Shadows == shadows)) {
            return inputs;
        }

        var block = inputs.Block.AsSpan();

        block.Clear();
        // The draw count stands in a signature only as none or some: each row added or removed is judged by every scope
        // (NoteStagedRow, NoteUnnamedRow), so a list that grows where a pass draws nothing leaves the pass standing.
        var selection = ViewLightsOf(frame: frame, view: clamped);
        var occluderMask = selection.Occluders;

        SdfFrameBlock.Write(block: block, frame: frame, height: 0u, selection: selection, tables: (values with { MeshDraws = Math.Min(val1: values.MeshDraws, val2: 1u), MeshEntries = Math.Min(val1: values.MeshEntries, val2: 1u) }), view: clamped, width: 0u);
        SdfFrameBlock.WriteMeshShadows(block: block, cascades: in cascades);
        NoteBlockMoves(block: block, inputs: inputs);
        inputs.Whole = ProbeHash.Compute(values: block);

        var owners = ProbeHash.Create();

        AddShadowOwners(hash: ref owners, slots: frame.Lights.ShadowSlots);
        inputs.Owners = owners.Value;
        // Each group hashes what the groups before it leave of the block: composite, then lighting, then shadow, and
        // geometry what none of them claims.
        var scratch = m_signatureBlock.AsSpan();

        block.CopyTo(destination: scratch);
        var composite = ProbeHash.Create();

        AddMembers(block: scratch, hash: ref composite, members: CompositeValues);
        inputs.Composite = composite.Value;
        ClearMembers(block: scratch, members: CompositeValues);
        var lightingInputs = ProbeHash.Create();

        lightingInputs.Add(value: ProbeHash.Compute(values: scratch));
        lightingInputs.Add(value: OccluderRecordsSignatureOf(inputs: inputs, mask: occluderMask, occluders: frame.Occluders));
        inputs.Lighting = lightingInputs.Value;
        var shadow = ProbeHash.Create();

        AddMembers(block: scratch, hash: ref shadow, members: ShadowValues);
        inputs.Shadow = shadow.Value;
        ClearMembers(block: scratch, members: ShadowValues);
        ClearMembers(block: scratch, members: LightingValues);
        var geometry = ProbeHash.Create();

        geometry.Add(values: scratch);
        // A bent draw's shape reads its flow material's rows, so the program signs its geometry; the flow's own ticks reach
        // only the views whose scopes keep the bent casters (NoteBentFlow).
        if (frame.HasMeshBend) { geometry.Add(value: m_programRevision); }
        inputs.Geometry = geometry.Value;
        inputs.Values = values;
        inputs.Exposures = exposures;
        inputs.Shadows = shadows;
        inputs.Built = true;

        return inputs;
    }

    /// <summary>Returns the package-owned inputs of a pass group, independent of temporal sampling and graph versions.
    /// Geometry covers the field, the camera and the draws and poses the pass can show, shadow covers selected directions,
    /// reach and what the world's shared shadow layers hold, lighting covers hit shading, and visual covers the sky and bounded media. The graph also checks each
    /// input's last write.</summary>
    /// <param name="frame">The packed frame.</param>
    /// <param name="view">The view index.</param>
    /// <param name="part">The fragment pass name.</param>
    /// <param name="motion">The revision of the pass's motion scope (<see cref="ObserveMotion(SdfMotionScope, in SdfMeshCull, int)"/>),
    /// which stands for every draw record and transform slot the pass can show.</param>
    /// <param name="scopeLighting">The lighting revision of the pass's motion scope (<see cref="SdfMotionScope.Lighting"/>),
    /// which stands for the screens' emission the pass can show; folded by the passes that shade.</param>
    /// <returns>The pass group's input identity.</returns>
    public ulong PassSignature(SdfFrame frame, int view, string part, long motion, long scopeLighting = 0L) =>
        PassSignature(frame: frame, lightless: out _, motion: motion, motionless: out _, part: part, scopeLighting: scopeLighting, still: false, view: view);
    /// <summary>Returns a pass's input identity (<see cref="PassSignature(SdfFrame, int, string, long, long)"/>), the
    /// identity it would have with its motion scope's revision left out, equal across two frames whose only change the
    /// pass can show is a draw or slot its scope keeps moving, and the identity with the lights table left out too, equal
    /// across two frames whose only changes are those draws and the lights (a light that moved, or whose output changed).</summary>
    /// <param name="frame">The packed frame.</param>
    /// <param name="view">The view index.</param>
    /// <param name="part">The fragment pass name.</param>
    /// <param name="motion">The revision of the pass's motion scope.</param>
    /// <param name="scopeLighting">The lighting revision of the pass's motion scope.</param>
    /// <param name="motionless">Receives the identity without <paramref name="motion"/>.</param>
    /// <param name="lightless">Receives the identity without <paramref name="motion"/> and the lights table.</param>
    /// <returns>The pass group's input identity.</returns>
    public ulong PassSignature(SdfFrame frame, int view, string part, long motion, long scopeLighting, out ulong motionless, out ulong lightless) =>
        PassSignature(frame: frame, lightless: out lightless, motion: motion, motionless: out motionless, part: part, scopeLighting: scopeLighting, still: true, view: view);

    private ulong PassSignature(SdfFrame frame, int view, string part, long motion, long scopeLighting, out ulong motionless, out ulong lightless, bool still) {
        SdfCadenceWork.ProcessWork.Count(kind: SdfCadenceWork.Signatures);
        var inputs = InputsOf(frame: frame, view: view);
        var lighting = ProbeHash.Create();

        lighting.Add(value: m_lightingSignature);
        // Submit records the environment before signatures are read; a sub-code candidate keeps this revision. The screens'
        // emission lights the scopes its changed screens reach instead (NoteEmission), whose lighting revision is folded.
        lighting.Add(value: unchecked((ulong)m_skyEnvironment.Publication.Renders));
        lighting.Add(value: unchecked((ulong)scopeLighting));
        lighting.Add(value: m_shadowSignature);
        lighting.Add(value: inputs.Lighting);
        var unlit = lighting;

        lighting.Add(value: m_lightsRevision);
        var shadow = ProbeHash.Create();

        shadow.Add(value: m_shadowSignature);
        shadow.Add(value: inputs.Owners);
        shadow.Add(value: inputs.Shadow);
        // What the world's shared layers hold, which no pass of the view draws.
        shadow.Add(value: unchecked((ulong)inputs.Shadows));
        var geometry = ProbeHash.Create();

        geometry.Add(value: m_geometrySignature);
        geometry.Add(value: inputs.Geometry);
        var unmoved = geometry;

        geometry.Add(value: unchecked((ulong)motion));
        motionless = (still ? ComposeSignature(frame: frame, view: view, part: part, inputs: inputs, lighting: lighting.Value, shadow: shadow.Value, geometry: unmoved.Value) : 0UL);
        lightless = (still ? ComposeSignature(frame: frame, view: view, part: part, inputs: inputs, lighting: unlit.Value, shadow: shadow.Value, geometry: unmoved.Value) : 0UL);
        return ComposeSignature(frame: frame, view: view, part: part, inputs: inputs, lighting: lighting.Value, shadow: shadow.Value, geometry: geometry.Value);
    }
    // A pass's identity from its parts: the geometry first, then what the part reads of the shadows and the lighting.
    private ulong ComposeSignature(SdfFrame frame, int view, string part, in ViewInputs inputs, ulong lighting, ulong shadow, ulong geometry) {
        var hash = ProbeHash.Create();

        hash.Add(value: geometry);
        switch (part) {
            // The surface pass writes each pixel's shadow visibility from the world's shared cascades, which draw along
            // the shadowed lights.
            case SdfWorldPackage.Parts.Surface:
                hash.Add(value: shadow);
                // The surface pass queries the cascades wherever a material's wrap carries its light, so a palette's wraps
                // decide which pixels it measures, and its rate survey keeps a tile at full rate by its anchor material's
                // glossiest point.
                hash.Add(value: m_surfaceMaterialSignature);
                var obscurance = frame.Settings.AmbientObscurance;

                hash.AddBits(value: obscurance.Radius);
                hash.AddBits(value: obscurance.Strength);
                hash.AddBits(value: obscurance.DistanceShare);
                hash.Add(value: (frame.ShadePrograms ? 1u : 0u));
                if (frame.ShadePrograms && (frame.ShadeDefault is { } shade)) {
                    hash.AddBits(value: shade.Demand.MaxWrap);
                    hash.AddBits(value: shade.Demand.MaxTiltRadians);
                    hash.Add(value: (shade.Demand.EverySide ? 1u : 0u));
                    hash.Add(value: frame.Program.Appearance.GlossUnder(fallback: shade).Signature);
                }
                // A view that binds its materials a program of its own queries the cascades by that program's demand and
                // surveys by its envelopes.
                hash.Add(value: (frame.ShadeBindingsOf(view: view)?.SurfaceSignature ?? 0UL));
                break;
            // The glass shading pass lights the glass and reads the lit image; the clear and the glass raster are
            // geometry alone, one signature, so a standing raster never accumulates onto a clear it did not see. The glass
            // tiles pass writes the shading pass's arguments at its plan's widths, which follow the lighting, so it signs as
            // the shading pass does and records whenever the plan could change.
            // A binned view's filter and bins passes, the probe lookup and the reflection pass are views' own work and
            // stand or render with it: the lookup gathers the irradiance volume views would otherwise gather itself, and
            // the reflection pass reads the preceding frame's resolved light, which a standing view no longer changes.
            case SdfWorldPackage.Parts.ViewsProbes:
            case SdfWorldPackage.Parts.ViewsReflections:
            case SdfWorldPackage.Parts.Views:
            case SdfWorldPackage.Parts.ViewsFilter:
            case SdfWorldPackage.Parts.ViewsBins:
            case SdfWorldPackage.Parts.GlassTiles:
            case SdfWorldPackage.Parts.GlassProbes:
            case SdfWorldPackage.Parts.GlassShade:
            case SdfWorldPackage.Resolve:
                hash.Add(value: lighting);
                if (part == SdfWorldPackage.Resolve) {
                    hash.AddBits(value: frame.ViewAt(view).UpscaleSharpness);
                }
                if (part == SdfWorldPackage.Parts.ViewsReflections) {
                    hash.Add(value: ((uint)(frame.Settings.Reflections?.Steps ?? 0)));
                }
                break;
            case SdfWorldPackage.Parts.Sky:
            case SdfWorldPackage.Parts.CompositeSurvey:
            case SdfWorldPackage.Parts.Composite:
                hash.Add(value: lighting);
                hash.Add(value: m_visualSignature);
                if (part != SdfWorldPackage.Parts.Sky) {
                    hash.Add(value: inputs.Composite);
                    hash.Add(value: m_fieldViewRevision);
                }
                break;
            // The field pass evaluates the field the program and every live transform hold, in or out of the view's scope,
            // over the entries and plane it was staged with.
            case SdfWorldPackage.Parts.Field:
                hash.Add(value: m_fieldViewRevision);
                hash.Add(value: unchecked((ulong)m_dynamicTransformRevision));
                hash.Add(value: inputs.Composite);
                break;
        }
        // The optical tail's own values: the lens's scatter for the pyramid, and for the display pass the sharpen, the
        // fidelity and the world's tone curve as well. Its scene light is an input the graph checks itself.
        if ((part == SdfWorldPackage.Display) || part.StartsWith(comparisonType: StringComparison.Ordinal, value: "bloom-")) {
            ref readonly var snapshot = ref frame.ViewAt(view);
            var bloom = (snapshot.Bloom ?? default);

            hash.AddBits(value: bloom.Scatter);
            hash.AddBits(value: bloom.Radius);
            hash.AddBits(value: bloom.Cutoff);
            hash.AddBits(value: snapshot.ScreenFidelity);
            if (part == SdfWorldPackage.Display) {
                hash.Add(value: (snapshot.Quality.Temporal ? BitConverter.SingleToUInt32Bits(value: snapshot.UpscaleSharpness) : 0u));
                hash.AddBits(value: frame.Tone.Peak);
                hash.AddBits(value: frame.Tone.Contrast);
                hash.AddBits(value: frame.Tone.LinearStart);
                hash.AddBits(value: frame.Tone.LinearLength);
                hash.AddBits(value: frame.Tone.Toe);
            }
        }
        return hash.Value;
    }
    private static (int Offset, int Length)[] Members(string[] members) {
        var layout = SdfWorldInterfaces.WorldParameters;

        return [.. members.Select(selector: member => {
            var value = SdfWorldPackage.Values.Single(predicate: value => (value.Name == member));

            return (((int)layout.BlockOffsetOf(member: member)), checked((int)(value.Type!.Value.SizeBytes() * (value.Length ?? 1))));
        })];
    }
    private static void ClearMembers(Span<byte> block, (int Offset, int Length)[] members) {
        foreach (var member in members) { block.Slice(length: member.Length, start: member.Offset).Clear(); }
    }
    private static void AddMembers(ref ProbeHash hash, Span<byte> block, (int Offset, int Length)[] members) {
        foreach (var member in members) { hash.Add(values: block.Slice(length: member.Length, start: member.Offset)); }
    }

    // The sky environment publication a view of this frame samples, as a signature term: a publication the frame owes moves
    // it in the frame that records the publication, which the views of that frame record after (EnvironmentPublication),
    // and the submission that follows leaves it where it was. A candidate, and a change its decision finds below the
    // map's refresh threshold, publish nothing and move nothing.
    private ulong SkyEnvironmentTerm => unchecked((ulong)(m_skyEnvironment.Publication.Renders + (SkyEnvironmentPublishes ? 1 : 0)));

    /// <summary>Returns the 64-bit signature of what one view renders from in the frame the tables hold: the
    /// tables' signature (<see cref="UpdateTablesSignature"/>) folded with the view's pass block
    /// (<see cref="SdfFrameBlock"/>), written with no render extent and with the world's cascade set as the view reads it
    /// (<see cref="CascadesOf"/>), what it reads of the shared shadow layers (<see cref="SdfWorldShadows.ContentRevisionOf"/>), and
    /// its separate sky field fraction. A collision would need a
    /// 64-bit hash clash across two genuinely different input sets — negligible, and still only presentation, never
    /// simulation.</summary>
    /// <param name="frame">The frame the tables packed.</param>
    /// <param name="view">The view's index in <see cref="SdfFrame.Views"/>.</param>
    /// <returns>The signature.</returns>
    public ulong ViewSignature(SdfFrame frame, int view) {
        SdfCadenceWork.ProcessWork.Count(kind: SdfCadenceWork.Signatures);
        var hash = ProbeHash.Create();
        var inputs = InputsOf(frame: frame, view: view);
        var scopes = 0;
        var shades = false;

        foreach (var scope in m_motionScopes) {
            if (scope.View != view) { continue; }
            hash.Add(value: unchecked((ulong)scope.Revision));
            hash.Add(value: unchecked((ulong)scope.Lighting));
            shades |= (scope.Reader == SdfMotionReader.Shading);
            scopes++;
        }
        hash.Add(value: ((uint)scopes));
        hash.Add(value: ((scopes > 0) ? m_tablesStillSignature : m_tablesSignature));
        hash.Add(value: SkyEnvironmentTerm);
        if (!shades || (m_screenEmission.Publication.Submitted is null)) {
            hash.Add(value: unchecked((ulong)m_screenEmission.Publication.Renders));
        }
        hash.Add(value: inputs.Whole);
        hash.Add(value: inputs.OccluderRecords);
        hash.Add(value: unchecked((ulong)inputs.Shadows));
        hash.AddBits(value: frame.ViewAt(view).Quality.SkyFieldFraction);
        hash.AddBits(value: frame.ViewAt(view).FarDistance);
        var bloom = frame.ViewAt(view).Bloom;

        hash.AddBits(value: (bloom?.Scatter ?? 0f));
        hash.AddBits(value: (bloom?.Radius ?? 0f));
        hash.AddBits(value: (bloom?.Cutoff ?? 0f));
        hash.Add(value: ((uint)frame.ViewAt(view).BloomQuality));
        hash.Add(value: ((ulong)frame.MeshCull));
        hash.Add(value: ((ulong)frame.MeshDetail));
        hash.Add(value: inputs.Owners);

        return hash.Value;
    }

    private static void AddShadowOwners(ref ProbeHash hash, SdfShadowSlots slots) {
        Span<int> ownerLength = stackalloc int[1];

        for (var slot = 0; (slot < SdfShadowSlots.MaxSlots); slot++) {
            var owner = slots.Owner(slot: slot);

            ownerLength[0] = (owner?.Length ?? -1);
            hash.Add(values: MemoryMarshal.AsBytes(span: ownerLength));
            if (owner is not null) {
                hash.Add(values: MemoryMarshal.AsBytes(span: owner.AsSpan()));
            }
        }
    }

    // The inputs the tables' signature folds, in the order of its values (UpdateTablesSignature), and the sky environment's
    // render count, which the passes' signatures fold apart from it: what SdfCadenceMoves names a move by.
    private static readonly string[] SignatureInputs = [
        "tables.program", "tables.decals", "tables.dynamicTransforms", "tables.meshes", "tables.meshDraws", "tables.frameSampled",
        "tables.boundScreens", "tables.volumes", "tables.lights", "tables.lightGrid", "tables.skies", "tables.skyLayers",
        "tables.shadowHandoffs", "tables.screenSurfaces", "tables.screenMappings", "tables.meshIrradiance", "tables.fieldViews",
        "tables.skyEnvironmentRenders",
    ];
    private ulong[] m_movedValues = [];

    // Names each input the tables' signature folds that differs from the frame before.
    private void NoteMoves(ReadOnlySpan<ulong> values) {
        Span<ulong> now = stackalloc ulong[SignatureInputs.Length];

        values.CopyTo(destination: now);
        now[values.Length] = unchecked((ulong)m_skyEnvironment.Publication.Renders);
        if (m_movedValues.Length == now.Length) {
            for (var input = 0; (input < now.Length); input++) {
                if (m_movedValues[input] != now[input]) { m_cadenceMoves.Note(input: SignatureInputs[input]); }
            }
        } else {
            m_movedValues = new ulong[now.Length];
        }
        now.CopyTo(destination: m_movedValues);
    }

    // Every value of a view's pass block with where it lies, which a frame's block is compared with the frame before's by.
    private static readonly (string Name, int Offset, int Length)[] BlockInputs = [.. SdfWorldPackage.Values
        .Where(predicate: static value => (value.Type is not null))
        .Select(selector: static value => ($"block.{value.Name}", ((int)SdfWorldInterfaces.WorldParameters.BlockOffsetOf(member: value.Name)), checked((int)(value.Type!.Value.SizeBytes() * (value.Length ?? 1)))))];

    // Names each value of a view's pass block that differs from the frame before's.
    private void NoteBlockMoves(ViewInputs inputs, ReadOnlySpan<byte> block) {
        if (inputs.Previous.Length == block.Length) {
            if (inputs.PreviousValid) {
                foreach (var (name, offset, length) in BlockInputs) {
                    if (!block.Slice(length: length, start: offset).SequenceEqual(other: inputs.Previous.AsSpan(length: length, start: offset))) { m_cadenceMoves.Note(input: name); }
                }
            }
        } else {
            inputs.Previous = new byte[block.Length];
        }
        block.CopyTo(destination: inputs.Previous);
        inputs.PreviousValid = true;
    }

    /// <summary>Folds everything every view reads of the tables besides its pass block into the tables' signature, once
    /// the frame is packed and its screens are bound.</summary>
    public void UpdateTablesSignature() {
        ForgetViewInputs();
        m_cadenceMoves.EndFrame();
        // A region's write already compares its bytes with the host copy, so the signatures fold the revision that
        // comparison moves (GpuRegion.ContentRevision) rather than hashing the same bytes again.
        var volumes = unchecked((ulong)m_volumeRegion.ContentRevision);
        var lights = unchecked((ulong)m_lightRegion.ContentRevision);
        var lightGrid = unchecked((ulong)m_lightGridRegion.ContentRevision);
        var skies = unchecked((ulong)m_skyRegion.ContentRevision);
        var skyLayers = unchecked((ulong)m_skyLayerRegion.ContentRevision);
        var handoffs = XxHash3.HashToUInt64(source: MemoryMarshal.AsBytes(span: m_shadowHandoffs.AsSpan(length: m_shadowHandoffCount, start: 0)));
        var screenSurfaces = unchecked((ulong)m_screenSurfaceRegion.ContentRevision);
        var screenMappings = unchecked((ulong)m_screenMappingRegion.ContentRevision);
        var hash = ProbeHash.Create();

        Span<ulong> values = [
            m_programRevision,
            m_decalRevision,
            m_dynamicTransformRevision,
            unchecked((ulong)m_meshRevision),
            m_meshDrawCount,
            m_frameSampledRevision,
            BoundScreenCount(),
            volumes,
            lights,
            lightGrid,
            skies,
            skyLayers,
            handoffs,
            screenSurfaces,
            screenMappings,
            unchecked((ulong)m_meshIrradianceRevision),
            m_fieldViewRevision,
        ];

        NoteMoves(values: values);
        hash.Add(values: MemoryMarshal.AsBytes(span: values));
        m_tablesSignature = hash.Value;
        // As a pass signs, the draw count stands as none or some, and the poses and records as the view's scopes.
        values[2] = 0UL;
        values[3] = 0UL;
        values[4] = Math.Min(val1: m_meshDrawCount, val2: 1u);
        m_tablesStillSignature = ProbeHash.Compute(values: MemoryMarshal.AsBytes(span: values));

        var geometry = ProbeHash.Create();
        Span<ulong> geometryValues = [m_programGeometryRevision, m_frameSampledRevision];

        geometry.Add(values: MemoryMarshal.AsBytes(span: geometryValues));
        m_geometrySignature = geometry.Value;

        var lighting = ProbeHash.Create();
        ref var sky = ref m_skyRecord[0];

        lighting.Add(value: m_programRevision);
        lighting.Add(value: m_decalRevision);
        // Only shading reads the screens' tables (their surfaces, mappings, ripples and bound flags), so a ripple's
        // clock or a moving screen's frame renders the shading passes again while the geometry stands.
        lighting.Add(value: BoundScreenCount());
        lighting.Add(value: screenSurfaces);
        lighting.Add(value: screenMappings);
        lighting.Add(value: handoffs);
        // The views and glass shading gather the irradiance volume, which a publication rewrites behind one binding.
        lighting.Add(value: unchecked((ulong)m_meshIrradianceRevision));
        // They read the sky environment's map and coefficients behind one binding too (SkyEnvironmentTerm).
        lighting.Add(value: SkyEnvironmentTerm);
        Span<float> hitSky = [sky.Ambient, sky.Reflection];

        lighting.Add(values: MemoryMarshal.AsBytes(span: hitSky));
        lighting.Add(value: sky.AirFlags);
        lighting.Add(value: XxHash3.HashToUInt64(source: MemoryMarshal.AsBytes(span: MemoryMarshal.CreateReadOnlySpan(length: 1, reference: in sky))[AtmosphereOffset..]));
        // Reflections evaluate panels directly, even when their change is below the map's refresh threshold.
        var panels = false;

        foreach (ref readonly var layer in m_skyLayerRecords.AsSpan(length: ((int)sky.LayerCount), start: 0)) {
            if ((layer.Kind != SdfSkyLayerKind.Panel) || ((layer.Visibility & SdfSkyVisibility.Lighting) == 0)) { continue; }
            lighting.Add(value: XxHash3.HashToUInt64(source: MemoryMarshal.AsBytes(span: MemoryMarshal.CreateReadOnlySpan(length: 1, reference: in layer))));
            panels = true;
        }
        if (panels) {
            Span<float> axes = [sky.FrameRight.X, sky.FrameRight.Y, sky.FrameRight.Z, sky.FrameUp.X, sky.FrameUp.Y, sky.FrameUp.Z, sky.FrameForward.X, sky.FrameForward.Y, sky.FrameForward.Z];

            lighting.Add(values: MemoryMarshal.AsBytes(span: axes));
        }
        m_lightingSignature = lighting.Value;

        var lightTables = ProbeHash.Create();

        lightTables.Add(value: lights);
        lightTables.Add(value: lightGrid);
        m_lightsRevision = lightTables.Value;

        var shadow = ProbeHash.Create();

        shadow.Add(value: m_shadowDensitySignature);
        foreach (var light in m_lightRecords.AsSpan(start: 0, length: m_shadedLights.Count)) {
            if (!light.CastsShadow) { continue; }
            Span<float> direction = [light.Direction.X, light.Direction.Y, light.Direction.Z, light.Param];

            shadow.Add(values: MemoryMarshal.AsBytes(span: direction));
        }
        foreach (var handoff in m_shadowHandoffs.AsSpan(length: m_shadowHandoffCount, start: 0)) {
            shadow.Add(value: unchecked((uint)handoff.Outgoing));
            shadow.Add(value: unchecked((uint)handoff.Incoming));
            shadow.Add(value: unchecked((uint)handoff.Slot));
        }
        m_shadowSignature = shadow.Value;

        var visual = ProbeHash.Create();

        visual.Add(value: skies);
        visual.Add(value: skyLayers);
        visual.Add(value: volumes);
        m_visualSignature = visual.Value;
    }

    /// <summary>Returns the signature of what the packed frame's capture wrote that no view's camera decides: the program,
    /// the transforms, the draw records and their count, the sampled values, the media, the lights, the sky and its layers,
    /// the shadows' hand-offs and the screens' surfaces in the tables, and the frame's flow clock, world lanes, exposure,
    /// tone and occluders. Two captures with one signature composed the same content; what the residency's upkeep moves
    /// beside a capture (meshes landing, the irradiance volume's publications, the screens' sources and decals) is left
    /// out, and so are the views. Read after <see cref="Pack"/> on the thread that packed.</summary>
    /// <param name="frame">The frame the tables packed.</param>
    /// <returns>The signature.</returns>
    internal ulong CaptureContentSignature(SdfFrame frame) {
        ArgumentNullException.ThrowIfNull(argument: frame);

        var hash = ProbeHash.Create();
        Span<ulong> values = [
            m_programRevision,
            m_dynamicTransformRevision,
            unchecked((ulong)m_meshRegion.ContentRevision),
            m_meshDrawCount,
            m_frameSampledRevision,
            unchecked((ulong)m_volumeRegion.ContentRevision),
            unchecked((ulong)m_lightRegion.ContentRevision),
            unchecked((ulong)m_lightGridRegion.ContentRevision),
            unchecked((ulong)m_skyRegion.ContentRevision),
            unchecked((ulong)m_skyLayerRegion.ContentRevision),
            XxHash3.HashToUInt64(source: MemoryMarshal.AsBytes(span: m_shadowHandoffs.AsSpan(length: m_shadowHandoffCount, start: 0))),
            unchecked((ulong)m_screenSurfaceRegion.ContentRevision),
            unchecked((ulong)m_occluderRegion.ContentRevision),
        ];

        hash.Add(values: MemoryMarshal.AsBytes(span: values));
        hash.AddBits(value: SdfFrameBlock.FlowClockOf(frame: frame));
        hash.AddBits(value: SdfFrameBlock.WorldLanesOf(frame: frame));
        hash.Add(value: unchecked((uint)frame.Exposure.GetHashCode()));
        hash.Add(value: unchecked((uint)frame.Tone.GetHashCode()));

        return hash.Value;
    }
}
