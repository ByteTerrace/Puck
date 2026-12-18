using Puck.Abstractions.Gpu;
using Puck.Shaders;
using Puck.SignedDistance;

namespace Puck.SdfVm;

// What a view's pass binds of the tables: the World set of the ring slot the frame's upload wrote, holding every table's
// buffer in that slot (the lights and the sky's among them), the sampled-values filler, the samplers, the glyph atlas and the mesh atlases; and what it binds at a member
// of its pass set whose storage it does not touch. The tables own one World set per ring slot and write each when a view
// first binds it after what they bind moved (the binding revision), which happens only in a frame's pack or upload or a
// host call between frames. A view binds only the set of the slot the frame's upload took, and that upload waited the
// previous one's fence, which one queue signals after every view that bound the slot's set before, so a set is rewritten
// without waiting for the device; what it bound before is kept until no view can read it (Retire), or was replaced
// once the device was idle.
public sealed partial class SdfWorldTables {
    // The World set per ring slot, and the binding revision each was last written at, or -1 before its first write.
    private readonly nint[] m_worldSets = new nint[FrameRingSize];
    private readonly long[] m_worldSetRevisions = Enumerable.Repeat(count: FrameRingSize, element: -1L).ToArray();

    // Gets the buffer a pass binds at a buffer member it does not touch.
    internal IGpuBuffer DummyBuffer => m_dummyBuffer;
    // Gets the image a pass binds at a sampled member it does not touch, resting shader-readable.
    internal IGpuImage SampledFiller => m_sampledFiller;
    // Gets the image a pass binds at a storage member it does not touch, resting General.
    internal IGpuImage StorageFiller => m_storageFiller;
    // Gets the device's bindings, counted under the tables.
    internal IGpuBindings Bindings => m_bindings;

    // Returns the World set every pass of every view binds for the ring slot the latest upload took, written first when
    // the binding revision moved since it was last written. Each is allocated from the tables' pool at its first bind,
    // against the surface kernel's group layouts, which every per-view pass shares: a view binds only once its frame
    // waits on no pipeline (FrameWaiting), while the tables are built before those kernels are.
    internal nint WorldSet(int slot) {
        if (m_worldSets[slot] == 0) {
            m_worldSets[slot] = m_bindings.AllocateSet(
                name: NameOf(detail: "world group", index: slot, part: "tables"),
                descriptorSetLayoutHandle: m_pipelines.Pipeline(kernel: SdfKernel.Surface).GroupLayoutHandles[((int)WorldGroup)],
                poolHandle: m_pool
            );
        }
        if (m_worldSetRevisions[slot] != m_bindingRevision) {
            WriteWorldSet(
                set: m_worldSets[slot],
                slot: slot
            );
            m_worldSetRevisions[slot] = m_bindingRevision;
        }

        return m_worldSets[slot];
    }
    // Returns the binding, in its group, of a resource of the world interface.
    internal static uint WorldBinding(string member) =>
        SdfKernelInterfaces.BindingOf(
            layout: SdfWorldInterfaces.WorldLayout,
            member: member
        );
    // Writes a buffer at a resource of the world interface in a set of its group.
    internal void WriteWorldBuffer(nint set, string member, IGpuBuffer buffer) =>
        WriteInterfaceBuffer(
            buffer: buffer,
            layout: SdfWorldInterfaces.WorldLayout,
            member: member,
            set: set
        );

    internal bool NeedsUpload => ((m_liveProgram is not null) &&
        (!BindsBackgroundWork || !ReferenceEquals(objA: m_backgroundProgram, objB: m_liveProgram) ||
            (m_keyedLights is not null) || RetirementOwesUpload));
    /// <summary>Gets whether background GPU work (<see cref="GpuWork"/>) may bind the World set of the latest upload's
    /// ring slot now: an upload has been submitted and nothing the set binds has moved since. Between a frame's pack and
    /// its upload the slot's buffers are owed contents the upload has not yet sent, so the work waits for the
    /// upload.</summary>
    internal bool BindsBackgroundWork => ((m_uploads > 0UL) && (m_bindingRevision == m_uploadedBindingRevision) && (m_backgroundProgram is not null));
    /// <summary>Gets the program whose words the latest submitted upload sent, which background work's field reads, or
    /// <see langword="null"/> while it may not bind the World set (<see cref="BindsBackgroundWork"/>).</summary>
    internal SdfProgram? BackgroundProgram => (BindsBackgroundWork ? m_backgroundProgram : null);
    // The program's words and the dynamic transforms the background World set binds (BackgroundWorldSet), which a bake
    // capture copies back (SdfMeshBakeGpuWork.RecordCapture).
    internal (IGpuBuffer Program, IGpuBuffer DynamicTransforms) BackgroundReadBuffers =>
        (m_programRegion.Buffer(slot: m_currentSlot), m_dynamicTransformRegion.Buffer(slot: m_currentSlot));
    // Whether the World set binds a glyph atlas rather than the sampled filler.
    internal bool GlyphAtlasBound => (m_glyphAtlasView != 0);

    // The binding revision and the program the latest submitted upload sent.
    private long m_uploadedBindingRevision = -1;

    private SdfProgram? m_backgroundProgram;

    // Writes a World set of background work as the latest upload's ring slot's World set, with the work's own point
    // table at the bake's points: the set is the work's own, rewritten only while no job of it is in flight, and the
    // buffers it binds are retired only after the upload that follows the work's submission (Retire).
    internal sealed class BackgroundBindings(nint set) {
        public nint Set { get; } = set;
        public long Revision = -1;

        public IGpuBuffer? Points;
        public IGpuBuffer? Sampled;
    }

    internal nint BackgroundWorldSet(BackgroundBindings[] sets, IGpuBuffer points, IGpuBuffer sampled) {
        if (!BindsBackgroundWork) { throw new InvalidOperationException(message: "Background work needs an uploaded World set."); }
        var bound = sets[m_currentSlot];
        var set = bound.Set;

        if (bound.Revision != m_bindingRevision) {
            WriteWorldSet(set: set, slot: m_currentSlot);
            bound.Points = bound.Sampled = null;
            bound.Revision = m_bindingRevision;
        }
        if (!ReferenceEquals(objA: points, objB: bound.Points)) {
            WriteWorldBuffer(buffer: points, member: SdfWorldPackage.MeshBakePoints, set: set);
            bound.Points = points;
        }
        if (!ReferenceEquals(objA: sampled, objB: bound.Sampled)) {
            WriteWorldBuffer(buffer: sampled, member: SdfWorldPackage.SampledValues, set: set);
            bound.Sampled = sampled;
        }
        return set;
    }

    // Writes a ring slot's World set: each table's buffer in the slot, the samplers and the glyph atlas, with the sampled
    // filler at an image not set, and the unused-member buffer at the bake's point table and sampled values, which only
    // background work binds (BackgroundWorldSet).
    private void WriteWorldSet(nint set, int slot) {
        WriteWorldBuffer(buffer: m_programRegion.Buffer(slot: slot), member: SdfWorldPackage.ProgramWords, set: set);
        WriteWorldBuffer(buffer: m_dynamicTransformRegion.Buffer(slot: slot), member: SdfWorldPackage.DynamicTransforms, set: set);
        WriteWorldBuffer(buffer: m_previousDynamicTransforms.Buffer!, member: SdfWorldPackage.PreviousDynamicTransforms, set: set);
        WriteWorldBuffer(buffer: m_previousMeshTransforms.Buffer!, member: SdfWorldPackage.PreviousMeshTransforms, set: set);
        WriteWorldBuffer(buffer: m_screenSurfaceRegion.Buffer(slot: slot), member: SdfWorldPackage.ScreenSurfaces, set: set);
        WriteWorldBuffer(buffer: m_screenMappingRegion.Buffer(slot: slot), member: SdfWorldPackage.ScreenMappings, set: set);
        WriteWorldBuffer(buffer: LightingBuffer(bound: m_screenEmissionBound, published: ScreenEmission), member: SdfWorldPackage.ScreenLights, set: set);
        WriteWorldBuffer(buffer: m_decalRegion.Buffer(slot: slot), member: SdfWorldPackage.DecalCells, set: set);
        WriteWorldBuffer(buffer: m_volumeRegion.Buffer(slot: slot), member: SdfWorldPackage.Volumes, set: set);
        WriteWorldBuffer(buffer: m_meshStore.Buffer, member: SdfWorldPackage.MeshRegion, set: set);
        WriteWorldBuffer(buffer: m_meshRegion.Buffer(slot: slot), member: SdfWorldPackage.MeshDrawRecords, set: set);
        WriteWorldBuffer(buffer: m_entryRegion.Buffer(slot: slot), member: SdfWorldPackage.MeshEntries, set: set);
        WriteWorldBuffer(buffer: m_dummyBuffer, member: SdfWorldPackage.MeshBakePoints, set: set);
        WriteWorldBuffer(buffer: (MeshIrradianceTable ?? m_dummyBuffer), member: SdfWorldPackage.MeshIrradiance, set: set);
        WriteWorldBuffer(buffer: ((m_followsLighting ? m_lightOverlay.Lights : m_meshIrradianceLights) ?? m_dummyBuffer), member: SdfWorldPackage.MeshIrradianceLights, set: set);
        WriteWorldBuffer(buffer: m_dummyBuffer, member: SdfWorldPackage.SampledValues, set: set);
        WriteWorldBuffer(buffer: m_frameSampledRegion.Buffer(slot: slot), member: SdfWorldPackage.FrameSampled, set: set);
        WriteWorldBuffer(buffer: m_fieldEntriesRegion.Buffer(slot: slot), member: SdfWorldPackage.FieldEntries, set: set);
        WriteWorldBuffer(buffer: m_poseTableRegion.Buffer(slot: slot), member: SdfWorldPackage.MeshPoseTable, set: set);
        WriteWorldBuffer(buffer: PosedBufferOf(slot: slot), member: SdfWorldPackage.MeshPosed, set: set);
        WriteWorldBuffer(buffer: m_meshDrawStill.Buffer!, member: SdfWorldPackage.MeshDrawStill, set: set);
        WriteLightAndSkySet(set: set, slot: slot);

        var samplers = WorldBinding(member: SdfWorldPackage.Samplers);

        for (var sampler = 0; (sampler < m_samplers.Length); sampler++) {
            m_bindings.WriteSampler(
                arrayElement: ((uint)sampler),
                binding: samplers,
                descriptorSetHandle: set,
                samplerHandle: m_samplers[sampler]
            );
        }

        m_bindings.WriteSampledImage(
            arrayElement: 0,
            binding: WorldBinding(member: SdfWorldPackage.GlyphAtlas),
            descriptorSetHandle: set,
            imageViewHandle: ((m_glyphAtlasView != 0)
                ? m_glyphAtlasView
                : m_sampledFiller.ImageViewHandle)
        );
    }

    // The places of a mesh set's bound array, each the buffer last written at one member of the mesh interface
    // (WriteMeshBuffer, which compares by object, since a handle value may name a new buffer once the old one is
    // released): the tables WriteMeshTables writes, the work counters, the visibility records and the glass sums and tiles
    // a raster part writes; a selection kernel's set holds MeshSetOcclusionBuffers more after them
    // (SdfMeshOcclusion.Bind).
    internal const int MeshSetRegion = 0;
    internal const int MeshSetTransforms = 1;
    internal const int MeshSetCounters = 2;
    internal const int MeshSetVisibility = 3;
    internal const int MeshSetGlassSums = 4;
    internal const int MeshSetProgram = 5;
    internal const int MeshSetSampled = 6;
    internal const int MeshSetDraws = 7;
    internal const int MeshSetGlassTiles = 8;
    internal const int MeshSetPoseTable = 9;
    internal const int MeshSetPosed = 10;
    internal const int MeshSetPosedWritten = 11;
    internal const int MeshSetPreviousTransforms = 12;
    internal const int MeshSetPreviousMeshTransforms = 13;
    internal const int MeshSetStillWritten = 14;
    internal const int MeshSetEntries = 15;
    internal const int MeshSetBuffers = 16;
    internal const int MeshSetOcclusionBuffers = 6;

    // Writes the presentation's mesh region, a ring slot's draw records and look entries, the dynamic transforms the vertices of a mesh
    // with members ride, the sampled table a height field's draw is displaced by, the pose table and the slot's posed
    // vertices into a mesh pass set of the mesh interface, each only when the set does not already bind that buffer. A
    // raster or selection set binds the posed vertices it reads and the dummy at their writable binding; the pose
    // kernel's set (posing) binds them writable alone. The previous tables go into every set, and the still words at
    // their writable binding into the still kernel's set (stilling) alone, the dummy into every other.
    internal void WriteMeshTables(nint set, int slot, IGpuBuffer?[] bound, bool posing = false, bool stilling = false) {
        var posed = PosedBufferOf(slot: slot);

        WriteMeshBuffer(bound: ref bound[MeshSetPreviousTransforms], buffer: m_previousDynamicTransforms.Buffer!, member: SdfWorldPackage.PreviousDynamicTransforms, set: set);
        WriteMeshBuffer(bound: ref bound[MeshSetPreviousMeshTransforms], buffer: m_previousMeshTransforms.Buffer!, member: SdfWorldPackage.PreviousMeshTransforms, set: set);
        WriteMeshBuffer(bound: ref bound[MeshSetStillWritten], buffer: (stilling ? m_meshDrawStill.Buffer! : m_dummyBuffer), member: SdfWorldPackage.MeshDrawStillWritten, set: set);

        WriteMeshBuffer(bound: ref bound[MeshSetRegion], buffer: m_meshStore.Buffer, member: SdfWorldPackage.MeshRegion, set: set);
        WriteMeshBuffer(bound: ref bound[MeshSetDraws], buffer: m_meshRegion.Buffer(slot: slot), member: SdfWorldPackage.MeshDrawRecords, set: set);
        WriteMeshBuffer(bound: ref bound[MeshSetEntries], buffer: m_entryRegion.Buffer(slot: slot), member: SdfWorldPackage.MeshEntries, set: set);
        WriteMeshBuffer(bound: ref bound[MeshSetTransforms], buffer: m_dynamicTransformRegion.Buffer(slot: slot), member: SdfWorldPackage.DynamicTransforms, set: set);
        WriteMeshBuffer(bound: ref bound[MeshSetProgram], buffer: m_programRegion.Buffer(slot: slot), member: SdfWorldPackage.ProgramWords, set: set);
        WriteMeshBuffer(bound: ref bound[MeshSetSampled], buffer: m_frameSampledRegion.Buffer(slot: slot), member: SdfWorldPackage.FrameSampled, set: set);
        WriteMeshBuffer(bound: ref bound[MeshSetPoseTable], buffer: m_poseTableRegion.Buffer(slot: slot), member: SdfWorldPackage.MeshPoseTable, set: set);
        WriteMeshBuffer(bound: ref bound[MeshSetPosed], buffer: (posing ? m_dummyBuffer : posed), member: SdfWorldPackage.MeshPosed, set: set);
        WriteMeshBuffer(bound: ref bound[MeshSetPosedWritten], buffer: (posing ? posed : m_dummyBuffer), member: SdfWorldPackage.MeshPosedWritten, set: set);
    }
    // Writes the work counters a mesh pass's fragments count into, at the mesh interface's binding, when the set does not
    // already bind them.
    internal void WriteMeshWorkCounters(nint set, IGpuBuffer counters, ref IGpuBuffer? bound) =>
        WriteMeshBuffer(bound: ref bound, buffer: counters, member: ShaderWorkCounters.Buffer, set: set);
    // Writes the image view the mesh pass's occlusion reads its first phase from at the mesh interface's mesh target, when
    // the set does not already bind it: the view's target, or the sampled filler for a pass that does not occlude.
    internal void WriteMeshTarget(ref nint bound, nint set, nint view) {
        if (bound == view) {
            return;
        }

        m_bindings.WriteSampledImage(
            arrayElement: 0,
            binding: SdfKernelInterfaces.BindingOf(layout: SdfWorldInterfaces.MeshLayout, member: SdfWorldPackage.MeshVisibility),
            descriptorSetHandle: set,
            imageViewHandle: view
        );
        bound = view;
    }

    // Allocates a set of the mesh interface's pass group for one of the tables' own kernels (the still words, the posed
    // vertices) from the tables' pool, with the tables' pass block at its block binding: the one door both allocate
    // through, so no dispatch binds a set whose block was never written.
    private nint AllocateTableKernelSet(IGpuComputePipeline pipeline, string detail, int slot) {
        var set = m_bindings.AllocateSet(
            descriptorSetLayoutHandle: pipeline.GroupLayoutHandles[((int)ShaderInterfaceGroup.Pass)],
            name: NameOf(detail: detail, index: slot, part: "tables"),
            poolHandle: m_pool
        );

        m_bindings.WriteConstantBuffer(
            arrayElement: 0,
            binding: 0,
            bufferHandle: m_tablePassBlocks[slot].BufferHandle,
            bufferSize: m_tablePassBlocks[slot].SizeBytes,
            descriptorSetHandle: set
        );
        return set;
    }

    // Writes a buffer at a member of the mesh interface in a mesh pass set, when the set does not already bind it.
    internal void WriteMeshBuffer(ref IGpuBuffer? bound, IGpuBuffer buffer, string member, nint set) {
        if (ReferenceEquals(objA: bound, objB: buffer)) {
            return;
        }

        WriteInterfaceBuffer(buffer: buffer, layout: SdfWorldInterfaces.MeshLayout, member: member, set: set);
        bound = buffer;
    }
    // Writes the buffer a raster pass accumulates into (the glass sums, a cascade's optical depth, the overlap spans, or
    // the dummy) at both of the mesh interface's views of it, its 32-bit words and its 64-bit layer entries, when the set
    // does not already bind it: the one door either member is written through, so the two always name one buffer.
    internal void WriteMeshAccumulation(ref IGpuBuffer? bound, IGpuBuffer buffer, nint set) {
        if (ReferenceEquals(objA: bound, objB: buffer)) {
            return;
        }

        WriteInterfaceBuffer(buffer: buffer, layout: SdfWorldInterfaces.MeshLayout, member: SdfWorldPackage.GlassSumsWritten, set: set);
        WriteInterfaceBuffer(buffer: buffer, layout: SdfWorldInterfaces.MeshLayout, member: SdfWorldPackage.GlassLayersWritten, set: set);
        bound = buffer;
    }
}
