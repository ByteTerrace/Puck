using Puck.Abstractions.Gpu;
using Puck.Hosting;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>What changes from one frame to the next in an <see cref="SdfFrame"/>: the program it carries, its views and
/// clocks, the borrowed tables of moving entities and draws, and the lighting resolved at its presented tick. A producer
/// writes the whole value each frame (<see cref="SdfFrame.Writer.Write(in SdfFrameContent, in SdfFrameSettings)"/>), so a
/// value it does not set this frame takes its default rather than standing from the last; the slow-changing part is
/// <see cref="SdfFrameSettings"/>. A struct, so composing it allocates nothing.</summary>
/// <param name="Program">The SDF program to render.</param>
/// <param name="ProgramChanged">Whether the renderer must upload <paramref name="Program"/> for this frame.</param>
/// <param name="Views">The camera views to render, each into its own output.</param>
/// <param name="Time">The presentation time in seconds.</param>
public readonly record struct SdfFrameContent(SdfProgram Program, bool ProgramChanged, IReadOnlyList<SdfViewSnapshot> Views, float Time) {
    private readonly SdfMovedTransforms? m_movedTransforms;

    /// <summary>Gets the contiguous views the passes borrow until the next capture. Producers supply a list or array.
    /// A non-contiguous input is materialized once when supplied.</summary>
    public IReadOnlyList<SdfViewSnapshot> Views {
        get => field;
        init => field = Contiguous(views: value);
    } = Contiguous(views: Views);

    private static IReadOnlyList<SdfViewSnapshot> Contiguous(IReadOnlyList<SdfViewSnapshot> views) =>
        (views is List<SdfViewSnapshot> or SdfViewSnapshot[]) ? views : views.ToArray();

    /// <summary>Per-frame transforms for the scene's moving entities, indexed by dynamic-transform slot. Must supply
    /// at least the program's <see cref="SdfProgram.RequiredDynamicTransformCapacity"/> entries (the render frame
    /// throws otherwise — a dynamic slot silently rendering at identity is a bug, not a default); empty is therefore
    /// valid only for a program with no dynamic slots (the renderer then binds a single identity slot the program
    /// never references). Updating this list is how entities move — the program (binding 1) is uploaded once and left
    /// untouched.</summary>
    public IReadOnlyList<DynamicTransform> DynamicTransforms { get; init; } = [];
    /// <summary>The moved set of <see cref="DynamicTransforms"/>: which slots changed in each recent frame of the
    /// table's producer. An engine stages only the rows moved since the frame it last consumed from this producer,
    /// and every row when it has none of this producer's history. <see langword="null"/>, the default, declares the
    /// table static: an engine stages it whole the first time it sees that table instance and never again, so a
    /// producer whose transforms move must supply its moved set.</summary>
    public SdfMovedTransforms? MovedTransforms {
        get => m_movedTransforms;
        init {
            m_movedTransforms = value;
            MovedTransformsSerial = (value?.Serial ?? 0);
        }
    }
    /// <summary>Gets the moved-set endpoint captured with this frame's borrowed transform table.</summary>
    public long MovedTransformsSerial { get; private init; }
    /// <summary>Display demand from another residency showing this scene in the same coordinates.</summary>
    public SdfDisplayDemand? BorrowedDemand { get; init; }
    internal SdfDisplayDemand? DisplayDemand { get; init; }
    /// <summary>Where this frame's views are heading: each a view of this frame whose camera is easing toward another
    /// (a cut moving to another wall, a zoom narrowing), at the camera it is heading to. They render nothing and are
    /// demand points alone (<see cref="SdfMeshDemand"/>). Empty when the cameras have reached their targets.</summary>
    public IReadOnlyList<SdfViewSnapshot> AnticipatedViews { get; init; } = [];
    /// <summary>The frame's bounded flow and cloud volumes, any number of them: the candidates a residency's volume table
    /// selects from (<see cref="SdfWorldTables.HeldVolumesOf"/>), every live one while they fit in
    /// <see cref="SdfWorldTables.MaxVolumes"/> entries, else the ones its views see nearest, the rest counted dropped and
    /// not drawn; a medium whose lane gain is zero or below takes no entry. The held ones are packed into their own
    /// structured buffer (never <c>sdfScreenLights</c>) and integrated by the composite pass (<c>shade-volumes.hlsli</c>)
    /// after the surface colour is final. Empty (the default) uploads an all-zero table.</summary>
    public IReadOnlyList<SdfVolume> Volumes { get; init; } = [];
    /// <summary>The host identity each of <see cref="Volumes"/> stands for, index for index, or a shorter list (empty by
    /// default) whose missing and <see langword="null"/> entries name nothing. Presentation-only: a pick reads it to name a
    /// volume its ray crosses (<see cref="SdfPickVolumes.Capture"/>), and nothing renders from it.</summary>
    public IReadOnlyList<object?> VolumeOwners { get; init; } = [];
    /// <summary>The frame's opaque triangle meshes: every placement and stamp of a prototype that carries a mesh. Empty by
    /// default; rasterized per view before primary traversal. A residency's tables repack them when the list is a different one or
    /// <see cref="MeshDrawsRevision"/> moved, so a producer that reuses one list rewrites it in place and moves the
    /// revision.</summary>
    public IReadOnlyList<SdfMeshDraw> MeshDraws { get; init; } = [];
    /// <summary>The revision of <see cref="MeshDraws"/>' content, which a producer that rewrites one list in place moves
    /// whenever it does; 0 for a producer that supplies a new list instead. It is the host's input: dressing leaves it
    /// as the producer set it.</summary>
    public long MeshDrawsRevision { get; init; }
    /// <summary>Gets the producer's bounded draw-row changes, or null when a consumer must compare the revised list.
    /// The list and journal are borrowed together until their producer next rewrites them. It is the host's input:
    /// dressing leaves it as the producer set it, and the dressed rows keep their own journal
    /// (<see cref="SdfMeshRows.Changes"/>).</summary>
    public GpuRowChanges? MeshDrawChanges { get; init; }
    /// <summary>Gets the journal endpoint captured with <see cref="MeshDraws"/>. The dresser collects only through this
    /// serial and retains its own rows when a later producer frame rewrites the borrowed list.</summary>
    public long MeshDrawChangesSerial { get; init; }
    /// <summary>Gets the slot ranges drawn on both sides of a portal this frame (<see cref="SdfSlotClip"/>): the frame's
    /// producer fills it from the stamp pools whose slots the frame carries (a composition from every emitter's
    /// <see cref="ISdfSceneEmitter.SlotClips"/>), and the mesh bake's dressing clips each draw in a range and adds its
    /// carried copy through <see cref="SdfMeshRows.Writer.SetClips"/>. Empty when no body straddles a portal.</summary>
    public IReadOnlyList<SdfSlotClip> SlotClips { get; init; } = [];
    /// <summary>Gets the form bands this frame draws (<see cref="SdfFormBand"/>): the frame's producer fills it from every
    /// emitter's <see cref="ISdfSceneEmitter.FormBands"/>, and a residency's tables pack it into the frame's sampled table.
    /// The producer publishes a new list whenever a band changes and never rewrites one it published. Empty when no form
    /// is changing.</summary>
    public IReadOnlyList<SdfFormBand> FormBands { get; init; } = [];
    /// <summary>Gets the particle emitters this frame draws (<see cref="SdfParticleEmitter"/>), at most
    /// <see cref="SdfParticleEmitter.MaxEmitters"/>; a residency's tables pack them into the frame's sampled table. The
    /// producer publishes a new list whenever an emitter changes and never rewrites one it published. Empty draws
    /// none.</summary>
    public IReadOnlyList<SdfParticleEmitter> Particles { get; init; } = [];
    /// <summary>Gets where the frame's listener stands, in world space, or <see langword="null"/>, the default, for no
    /// listener: the world's shadow solution reads the shelter about it into <see cref="Shelter"/>.</summary>
    public System.Numerics.Vector3? Listener { get; init; }
    /// <summary>Gets the reading the world's shadow solution publishes the listener's shelter into, or
    /// <see langword="null"/>, the default, where nothing reads it.</summary>
    public SdfListenerShelter? Shelter { get; init; }
    /// <summary>Gets the lattice rows this frame's shade programs read with <c>field</c> (<see cref="SdfShadeField"/>), at
    /// most <see cref="SdfFrameSampled.MaxFields"/>; a residency's tables pack them into the frame's sampled table. The
    /// producer publishes a new list whenever a value moves and never rewrites one it published. Empty carries none, and
    /// every read then finds zero.</summary>
    public IReadOnlyList<SdfShadeField> ShadeFields { get; init; } = [];
    /// <summary>Gets the key of each world render lane's name (<c>SdfShadeOps.NameKey</c>), in lane order, at most
    /// <see cref="SdfLanes.WorldCount"/>, which a shade program's <c>lane</c> read finds its lane by; a residency's tables
    /// pack them into the frame's sampled table (<see cref="SdfFrameSampled.TableLaneKeysWord"/>). The producer publishes a
    /// new list only when the world's lanes change. Empty names none, and every read then finds zero.</summary>
    public IReadOnlyList<uint> LaneKeys { get; init; } = [];
    /// <summary>The lit path's lights table, its shadow slots and its curvature shading, or <see langword="null"/>, the
    /// default, for the pinned sun an unauthored world renders (<see cref="SdfFrame.Lights"/>).</summary>
    public SdfLights? Lights { get; init; }
    /// <summary>The analytic occluders that darken the ambient light about them and shadow the ranged lights
    /// (<see cref="SdfOccluder"/>), or <see langword="null"/>, the default, for none. The producer owns the table and may
    /// rewrite it at its next capture, as it does its lights.</summary>
    public SdfOccluders? Occluders { get; init; }
    /// <summary>The sky: its open layer stack, fog and environment gains, or <see langword="null"/>, the default, for the
    /// default look an unauthored world renders: the two-stop gradient and the default fog, as data
    /// (<see cref="SdfFrame.Sky"/>).</summary>
    public SdfSky? Sky { get; init; }
    /// <summary>The camera exposure every exposed view of the frame maps the luminance it shades to the display by
    /// (<c>render.exposure</c>). The default is the manual exposure an unauthored world renders at.</summary>
    public SdfExposure Exposure { get; init; } = SdfExposure.Default;
    /// <summary>Each dynamic-transform slot's <see cref="SdfUpdateRateCode"/>, indexed by slot, which a residency showing
    /// a tier view (<see cref="DebugViewModes.ShowsRates"/>) packs into the slot's position row; a slot past the end
    /// packs <see cref="SdfUpdateRateCode.None"/>. Empty, the default, tints nothing.</summary>
    public ReadOnlyMemory<byte> SlotRateCodes { get; init; }
    /// <summary>Each screen's <see cref="SdfUpdateRateCode"/>, indexed by screen, which a residency showing a tier view
    /// binds into the screen's record; a screen past the end binds <see cref="SdfUpdateRateCode.None"/>. Empty, the
    /// default, tints nothing.</summary>
    public ReadOnlyMemory<byte> ScreenRateCodes { get; init; }
    /// <summary>Whether presentation uses completed simulation ticks and the frame's own time for exposure adaptation,
    /// rather than the host interval. Lighting convergence is an independent request through
    /// <see cref="ConvergesLighting"/>. Default <see langword="false"/>.</summary>
    public bool TickLocked { get; init; }
    /// <summary>Whether the renderer finishes this frame's scene, irradiance-window trace and lighting feedback before
    /// rendering it: the work runs off the frame thread, and the frame is held, its residency answering waiting with where
    /// the work stands (<see cref="SdfMeshIrradiance.Convergence"/>), until it lands. False retains ordinary budgeted
    /// asynchronous lighting at the same quality settings. Independent of clock pinning: a tick-locked throughput run need
    /// not hold every tick for its indirect light.</summary>
    public bool ConvergesLighting { get; init; }
    /// <summary>Gets the presented engine tick the sky and the bounded media animate on: the star-twinkle phase, the
    /// cloud layer's drift, shear and spin, and each medium's advection and pulse, all reduced on the host (the sky
    /// block, <see cref="SdfSkyBlock"/>, and the volume table), so no pass reads a raw tick. It comes from the
    /// state mirror of the world the frame draws, never from <see cref="Time"/>, which advances by wall-clock
    /// deltas, so a frame at a given tick and fraction draws the same sky and media on every run.</summary>
    public PresentedTick Clock { get; init; }
    /// <summary>Gets the world's four render lanes (<see cref="SdfLanes"/> 4 to 7), which every surface reads alike: the
    /// host resolves them from the world's state at the frame's presented tick, as it resolves the sky's bindings, and the
    /// pass block carries them (<c>SdfWorldPackage.WorldLanes</c>). Zero where the world authors none.</summary>
    public System.Numerics.Vector4 WorldLanes { get; init; }
}
