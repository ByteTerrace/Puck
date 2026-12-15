namespace Puck.SdfVm;

/// <summary>The SDF engine's compute kernels, in pipeline order: the one table each kernel's file stem
/// (<see cref="SdfKernelSet.StemOf"/>), pipeline, build order and loaded bytecode (<see cref="SdfKernelSet"/>) derive
/// from.</summary>
public enum SdfKernel {
    /// <summary>The background probe trace over the uploaded static scene hierarchy.</summary>
    ProbeTrace,
    /// <summary>Shades cached probe hits against the uploaded hierarchy and feedback volume, each probe over
    /// <see cref="SdfMeshProbeRelight.Slices"/> groups that write partial sums.</summary>
    ProbeRelight,
    /// <summary>Sums each relit probe's slices into its lighting output and publication record.</summary>
    ProbeCombine,
    /// <summary>Selects probes owing geometry or lighting work from captured cache metadata.</summary>
    ProbeSelect,
    /// <summary>Compacts a relight batch into indirect dispatch arguments and a stable work list.</summary>
    ProbeCompact,
    /// <summary>Stores newly traced hit blocks in the resident cache before relighting.</summary>
    ProbeCache,
    /// <summary>Converts the irradiance volume's published traced-light lists into its occluded-light masks
    /// (<see cref="SdfMeshProbeLightMasks"/>): a commit's slots, or every slot after a table change.</summary>
    ProbeLights,
    /// <summary>Samples the irradiance volume at view cameras, from probes or GPU-cached camera rays.</summary>
    ProbeCameraSample,
    /// <summary><see cref="ProbeTrace"/> with each ray traced by a ray query through the scene's acceleration structures
    /// (<see cref="Puck.Abstractions.Gpu.GpuOptionalCapabilities.RayQuery"/>).</summary>
    ProbeTraceRays,
    /// <summary><see cref="ProbeRelight"/> with each shadow ray traced by a ray query.</summary>
    ProbeRelightRays,
    /// <summary><see cref="ProbeCameraSample"/> with each camera and shadow ray traced by a ray query.</summary>
    ProbeCameraSampleRays,
    /// <summary>The mesh bake's instance mask, selecting one bake group's instances.</summary>
    MeshBakeMask,
    /// <summary>The mesh bake's field sampler over the lattices that ask no gradient: the frame's walk of the SDF
    /// program, run only while a bake is pending. Full instruction set.</summary>
    MeshBake,
    /// <summary>The mesh bake's field sampler over the lattices that ask a gradient: the same walk in forward mode, a
    /// value and its analytic gradient from one interpretation (field/sdf-dual.hlsli).</summary>
    MeshBakeGradient,
    /// <summary>The mesh bake's edge-root search over a surface lattice's searched rows: the same forward-mode walk at
    /// each probe of the search (<see cref="Puck.SignedDistance.Baking.SdfEdgeRoot"/>), which runs whole in one
    /// dispatch.</summary>
    MeshBakeSurface,
    /// <summary>Classifies a lattice's owned crossings.</summary>
    MeshBakeCrossings,
    /// <summary>Solves the cells' local dual planes.</summary>
    MeshBakeContour,
    /// <summary>The shadow block reduction: each block of a shadow layer pair's fitted plane, depth bounds and glass
    /// flag, which the residency's shadow upload dispatches after each drawing into the pair and the surface pass
    /// classifies receivers by.</summary>
    ShadowBlocks,
    /// <summary>The shadow window: a square of one shadow layer's stored depths copied into words the host reads back,
    /// which the residency's shadow upload dispatches for the listener's shelter (<see cref="SdfListenerShelter"/>).</summary>
    ShadowWindow,
    /// <summary>The pose kernel, on the mesh interface: every skinned or displaced draw's vertices under the frame's
    /// transforms, once a pose set, into the posed vertices every reader of a vertex fetches (<see cref="SdfMeshPosed"/>),
    /// which the residency's upload dispatches ahead of its shadows.</summary>
    MeshPose,
    /// <summary>The still kernel, on the mesh interface: every staged draw's still bits (<see cref="SdfMeshStill"/>) from the
    /// draw records and the previous tables, which the residency's upload dispatches once it has copied and seeded
    /// them.</summary>
    MeshStill,
    /// <summary>The pyramid pass: the mesh depth pyramid the surface pass's occlusion reads, from the mesh target.</summary>
    MeshPyramid,
    /// <summary>The surface pass: every pixel's visibility record from the mesh target, screen-space occlusion and the
    /// shadow cascades, with no field query.</summary>
    Surface,
    /// <summary>Compares thinned draw sizes between the current and preceding cameras of a view.</summary>
    DrawThinning,
    /// <summary>The probe lookup: each cell's representative and each pixel's mix, every job a history entry serves
    /// resolved into its slot of the probe records views reads, and the rest listed for <see cref="ViewsProbeGathers"/>.</summary>
    ViewsProbes,
    /// <summary>The probe lookup's gathers: the irradiance volume's gather and resolve for each job the lookup's history
    /// did not serve, dispatched after it.</summary>
    ViewsProbeGathers,
    /// <summary>The spatial probe lookup at the nearest glass interfaces.</summary>
    GlassProbes,
    /// <summary>The glass probe lookup's gathers, as <see cref="ViewsProbeGathers"/> for <see cref="GlassProbes"/>.</summary>
    GlassProbeGathers,
    /// <summary>The reflection pass's tracing kernel: its prefilter step writes the preceding frame's history colour into
    /// every level of the reflection colour, and its tracing step marches each glossy cell's mirror ray through the mesh
    /// target's depth, its hit read from that colour, into the reflection records. Acquired only by a temporal
    /// view.</summary>
    ViewsReflections,
    /// <summary>The reflection pass's tile survey, its first dispatch: each render tile listed where any of its pixels may
    /// reflect the screen, and an unlisted tile's records and answers written empty. Acquired only by a temporal
    /// view.</summary>
    ViewsReflectionsTiles,
    /// <summary>The reflection pass's answering kernel, its last dispatch: each glossy pixel's reflection from the records
    /// of the cells about it, which views reads. Acquired only by a temporal view.</summary>
    ViewsReflectionsAnswer,
    /// <summary>Shading the visibility records into the lit image, with no field query.</summary>
    Views,
    /// <summary>The views kernel with authored interpretation absent, for frames with no active program.</summary>
    ViewsPlain,
    /// <summary>A binned view's filter pass: one tile a group over the same bin lists as views.</summary>
    ViewsFilter,
    /// <summary>A binned view's bins pass: each bin's offset, its jobs' indirect arguments and the tile list sorted by
    /// bin. Acquired only by a binned view.</summary>
    ViewsBins,
    /// <summary>A binned view's shading of the tiles whose pixels have programs, reading the filter record. Acquired only
    /// by a binned view.</summary>
    ViewsShade,
    /// <summary>The binned shading kernel with authored interpretation absent, for the tiles no pixel of which has a
    /// program. Acquired only by a binned view.</summary>
    ViewsShadePlain,
    /// <summary>The field pass: the residency's field evaluated at every render pixel through the field interpreter, for
    /// the slicing plane and the proximity view, into the field colours the composite lays over the view. Acquired only by
    /// a view showing a field view (<c>SdfWorldPackage.WithField</c>).</summary>
    FieldView,
    /// <summary>The sky's field runs, evaluated where the lit image's coverage is below one.</summary>
    Sky,
    /// <summary>The composite: the sky's runs, the lit image over them by its coverage, the fog and the bounded media.</summary>
    Composite,
    /// <summary>Classifies output tiles and compacts the ones needing full composition.</summary>
    CompositeSurvey,
    /// <summary>Composes tiles that need no bounded volume or image-backed sky layer.</summary>
    CompositeOrdinary,
    /// <summary>Composes the tiles listed by the composite survey.</summary>
    CompositeDeferred,
    /// <summary>The particle pass: every particle the frame's emitters generate in the view, then every mote its form
    /// bands raise off or settle onto a surface, one invocation each, each a closed form of its seed and time, drawn into
    /// the light the composite adds. Run by the composite's recorder before the composite, only while one flies. This one
    /// interprets an emitter's program's particle phase, and is the source a program's unit specializes.</summary>
    Particles,
    /// <summary>The particle kernel with authored interpretation absent, for the emitters that shade with the engine's
    /// response and for the motes.</summary>
    ParticlesPlain,
    /// <summary>The glass shading pass: the lit image written again with each glass pixel shaded over the opaque image
    /// behind it, run between views and the sky only by a view of a program that holds glass.</summary>
    Glass,
    /// <summary>The glass kernel with authored interpretation absent, for frames with no active program.</summary>
    GlassPlain,
    /// <summary>The glass tiles' upkeep, on the glass interface: the glass clear's zeroing of the sums of the tiles the
    /// preceding raster listed and of the tiles' mask, and the glass tiles pass's indirect arguments for the glass shading
    /// pass, each a step its pushed index chooses.</summary>
    GlassTiles,
    /// <summary>The glass reflections, on the glass interface: the screen-space mirror ray off each listed pixel's nearest
    /// pane face, which the glass shading pass dispatches over its tiles before it shades.</summary>
    GlassReflections,
    /// <summary>The sky's candidate environment map, the lit layers in every texel's direction, dispatched by the
    /// residency's <c>sdf.environment</c> graph producer when the layers its lighting sees change.</summary>
    SkyEnvironment,
    /// <summary>The candidate map's reduction to its spherical-harmonic coefficients, dispatched after the candidate, which
    /// the host reads back to decide whether the change crosses one display code.</summary>
    SkyEnvironmentReduce,
    /// <summary>The publication of a decided candidate: one dispatch copying the candidate map into the map the views read
    /// and reducing it into their coefficients.</summary>
    SkyEnvironmentPublish,
    /// <summary>One acquired-image reduction per bound screen, which direct lighting reads.</summary>
    ScreenEmission,
    /// <summary>Full-output reconstruction, whose pipeline is acquired only by reduced or variable views.</summary>
    Resolve,
    /// <summary>Full-output reconstruction with the compact stationary history.</summary>
    ResolveCompact,
    /// <summary>Normalized thirteen-fetch optical downfilter.</summary>
    BloomDown,
    /// <summary>Normalized tent optical upfilter.</summary>
    BloomUp,
    /// <summary>A view's display pass: its scene light sharpened, bloomed, toned and encoded into the working image.</summary>
    Display,
}
