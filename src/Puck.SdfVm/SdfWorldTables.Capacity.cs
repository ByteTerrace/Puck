using Puck.Abstractions.Gpu;
using Puck.SignedDistance;

namespace Puck.SdfVm;

public sealed partial class SdfWorldTables {
    // One more whenever what the World sets bind changes: a region replaced by growth, the glyph atlas uploaded or cleared,
    // the mesh atlases repacked.
    private long m_bindingRevision;

    /// <summary>Gets the program words the tables are provisioned for: the options' reserve, or the program region's
    /// words once a program has grown it past that. The region itself holds the live program and grows by half again
    /// when a larger one is uploaded.</summary>
    public int ProgramWordCapacity => Math.Max(
        val1: m_programWordCapacity,
        val2: m_programWordReserve
    );
    /// <summary>Gets the program instances the tables are provisioned for, which the bake's instance masks are counted
    /// by; it grows with a larger program's upload.</summary>
    public int InstanceCapacity => m_instanceCapacity;

    /// <summary>Refuses, by name and before anything is allocated, tables whose descriptor pools
    /// (<see cref="DescriptorPoolsOf"/>) the device's heaps cannot admit (<see cref="IGpuBindings.CanAdmit"/>), so nothing
    /// grows. The constructor calls it first, with the arguments it was given, so every creation site is admitted and one
    /// building through a pipeline source's refusing build records the refusal like any other.</summary>
    /// <param name="device">The device the tables would be created on.</param>
    /// <param name="options">The options they would be created with.</param>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The device's heaps cannot admit the tables' pools; the message
    /// carries <see cref="GpuDescriptorHeapBudget.RefusalCode"/>.</exception>
    public static void CheckAdmission(IGpuDeviceContext device, SdfWorldTablesOptions options) {
        ArgumentNullException.ThrowIfNull(argument: device);
        ArgumentNullException.ThrowIfNull(argument: options);

        if (!device.Services.Bindings.CanAdmit(
            owner: "SDF world tables",
            pools: DescriptorPoolsOf(device: device),
            refusal: out var refusal
        )) {
            throw new GpuDescriptorHeapRefusalException(message: refusal);
        }
    }
    /// <summary>Gets every descriptor pool the tables create, which a device's heap admits them by: their own
    /// (<see cref="DescriptorPoolSizes"/>), then the one pool holding the copy sets they reserve for all their regions
    /// (<see cref="GpuRegionCopyPool"/>, sized by <see cref="GpuRegionCopyPool.SizesOf"/>), whatever policy the device
    /// selects: the shared frame tables and the shadow handoff controls, then the pools of the presentation's mesh region
    /// (<see cref="SdfMeshRegionStore.DescriptorPools"/>), which the first tables attached to it create. Construction
    /// creates these, the strided history-copy pool and the pools of the shadow entries the world cannot shadow without,
    /// and the residency the mesh bake's and the probe trace's background work pools (its scatters' copy pool among them),
    /// so no later frame, the first to draw
    /// a mesh or a shadow or a growing program included, takes a descriptor range; a later shadow anchor is made only
    /// where the heaps admit it then.</summary>
    public static GpuDescriptorPoolSizes[] DescriptorPools => [
        DescriptorPoolSizes,
        RegionCopyPoolSizes,
        .. SdfMeshRegionStore.DescriptorPools,
        GpuBufferStridedCopy.PoolSizes(frameSlotCount: FrameRingSize, recordingCount: 2),
        .. ShadowPoolSizes,
        SdfMeshBakeGpuWork.PoolSizes,
        SdfMeshProbeGpuWork.PoolSizes,
        GpuBufferStridedCopy.PoolSizes(frameSlotCount: SdfGpuWork.SlotCount, recordingCount: SdfMeshProbeGpuWork.ScatterRecordings),
    ];
    /// <summary>Returns every descriptor pool the tables create on a device: <see cref="DescriptorPools"/>, then the probe
    /// trace's ray-query pool on a device that runs the probe kernels' ray-query variants
    /// (<see cref="SdfMeshProbeGpuWork.RunsRays"/>), the one predicate the probe client creates that pool by.</summary>
    /// <param name="device">The device the tables would be created on.</param>
    /// <returns>The pools.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="device"/> is <see langword="null"/>.</exception>
    public static GpuDescriptorPoolSizes[] DescriptorPoolsOf(IGpuDeviceContext device) =>
        SdfMeshProbeGpuWork.RunsRays(device: device) ? [.. DescriptorPools, SdfMeshProbeGpuWork.RaysPoolSizes] : DescriptorPools;
    /// <summary>Gets the one descriptor pool the tables create themselves, the statement their construction creates the
    /// pool from: the World set per ring slot, holding the World group of <see cref="SdfWorldInterfaces.World"/>, and the
    /// pose kernel's and the still kernel's set per ring slot, each a pass group of the mesh interface.</summary>
    public static GpuDescriptorPoolSizes DescriptorPoolSizes {
        get {
            var sizes = default(GpuDescriptorPoolSizes);
            var world = GpuDescriptorPoolSizes.ForGroups(groups: PipelineLayouts.World.Groups.Where(predicate: static group => (group.Ordinal == WorldGroup)).ToArray());
            var mesh = GpuDescriptorPoolSizes.ForGroups(groups: PipelineLayouts.MeshOcclusion.Groups);

            for (var slot = 0; (slot < FrameRingSize); slot++) {
                sizes += world;
                sizes += mesh;
                sizes += mesh;
            }

            return sizes;
        }
    }

    // The words the program region holds: the program, then the shading tail after its last vector (PackShadePrograms: the
    // default's code and parameters, the views' own programs and their binding tables). The constructor, UploadProgram and
    // PackShadePrograms all size the region by it.
    private static int ProgramRegionWords(SdfProgram program, int tailWords) => checked(program.WordCount + tailWords);
    // The words a program's code and parameters take in the shading tail.
    private static int ShadeWords(SdfShadeProgram? shade) => ((shade is null) ? 0 : checked(shade.Words.Length + shade.ParameterWords.Length));
    // The tail the first frame packs before any view binds a program of its own (PackShadePrograms): the default's code and
    // parameters, and the world's gloss table, a vector a material, when the default shades a material its own row cannot
    // carry the envelope of. The constructor provisions it, so the first frame packs into the region it was built with.
    private static int DefaultTailWords(SdfProgram program, SdfShadeProgram? shadeDefault) {
        var appearance = program.Appearance;
        var gloss = appearance.GlossUnder(fallback: shadeDefault);

        return checked(ShadeWords(shade: shadeDefault) + (ReferenceEquals(objA: gloss, objB: appearance.Gloss) ? 0 : (4 * gloss.Materials.Count)));
    }

    // The one growth path of the program region and the instance capacity the bake's masks are sized by. The region grows
    // without waiting for the device: what it replaces retires after the following upload, which signals only once every
    // earlier view and background job that bound it has finished. A grown region keeps every word it held (GpuRegion.Grow),
    // so no caller writes the program again after growth, and a size past the ring's share of the aperture restages it
    // there. No per-frame allocations.
    /// <summary>Returns whether the program region and the instance capacity hold <paramref name="program"/> as they
    /// stand, so <see cref="UploadProgram"/> would grow nothing. Reads two counts, on any thread.</summary>
    /// <param name="program">The program to hold.</param>
    /// <returns><see langword="true"/> when nothing would grow.</returns>
    public bool FitsProgram(SdfProgram program) {
        ArgumentNullException.ThrowIfNull(argument: program);
        return ((ProgramRegionWords(program: program, tailWords: m_shadeTailWords) <= m_programWordCapacity) && (program.Instances.Count <= m_instanceCapacity));
    }
    /// <summary>Grows the program region and the instance capacity to hold <paramref name="program"/> ahead of its
    /// upload, deferring any device memory block the growth needs to the provisioning thread
    /// (<see cref="Puck.Abstractions.Gpu.GpuMemoryProvisioning.Defer"/>), so the frame's thread makes none.</summary>
    /// <param name="program">The program to hold.</param>
    /// <returns><see langword="true"/> when the tables hold the program's size; <see langword="false"/> while a block the
    /// growth needs is being made, when the caller asks again at a later frame.</returns>
    /// <exception cref="Puck.Abstractions.Gpu.GpuMemoryRefusedException">The account or the device refused the memory.</exception>
    public bool TryReserveProgram(SdfProgram program) {
        ArgumentNullException.ThrowIfNull(argument: program);
        if (FitsProgram(program: program)) { return true; }

        using var deferral = Puck.Abstractions.Gpu.GpuMemoryProvisioning.Defer();

        try {
            EnsureProgramCapacity(program: program, tailWords: m_shadeTailWords);
            return true;
        } catch (Puck.Abstractions.Gpu.GpuMemoryRefusedException refusal) when (refusal.Deferred) {
            return false;
        }
    }
    private void EnsureProgramCapacity(SdfProgram program, int tailWords) {
        var requiredWords = ProgramRegionWords(program: program, tailWords: tailWords);
        if ((requiredWords <= m_programWordCapacity) && (program.Instances.Count <= m_instanceCapacity)) {
            return;
        }

        var words = (int)GpuCapacity.Grown(current: m_programWordCapacity, required: requiredWords, ceiling: (int.MaxValue / sizeof(uint)), divisor: 2);
        var instances = (int)GpuCapacity.Grown(current: m_instanceCapacity, required: program.Instances.Count, ceiling: SdfProgramBuilder.MaxInstances, divisor: 2);

        if (words != m_programWordCapacity) {
            var bytes = checked(((long)words) * sizeof(uint));

            // Retirement allocates nothing once the region has changed.
            m_retired.Reserve();
            Retire(replaced: m_programRegion.Grow(byteCount: bytes), carryingRegion: m_programRegion);
        }
        m_programWordCapacity = words;
        m_instanceCapacity = instances;
        m_bindingRevision++;
    }
}
