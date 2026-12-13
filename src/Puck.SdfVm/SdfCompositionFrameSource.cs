using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>The host seam <see cref="SdfCompositionFrameSource"/> calls once per <see cref="ISdfFrameSource.CaptureFrame"/>
/// to turn the composed <see cref="SdfProgram"/> + dynamic transforms into a full <see cref="SdfFrame"/> — the "dress"
/// half of frame production (views, camera/lighting mood, the grid-lock overlay, debug view flags) that has nothing to
/// do with what geometry exists and everything to do with how this frame presents it. Composition owns the emitter
/// list (content); a host implements this to own presentation, without needing to know how the program was built.</summary>
public interface ISdfFrameDresser {
    /// <summary>Gets whether this frame belongs to a tick-locked presentation, whose content builds finish before the
    /// frame reads them. Ordinary presentation may keep its previous program while a replacement builds.</summary>
    bool TickLocked => false;
    /// <summary>Gets the dressed world's far distance (<see cref="ISdfFrameSource.FarDistance"/>) before its first frame is
    /// captured.</summary>
    float FarDistance => SdfFrame.DefaultFarDistance;

    /// <summary>Builds this frame's <see cref="SdfFrame"/> from the composed program/transforms.</summary>
    /// <param name="program">This frame's program (freshly rebuilt this call, or the same instance as last call when
    /// the composed content revision hasn't changed — compare by reference against a previous frame's
    /// <see cref="SdfFrame.Program"/> to detect a real change, exactly like <see cref="SdfFrame.ProgramChanged"/>).</param>
    /// <param name="transforms">This frame's packed dynamic-transform buffer (every registered emitter's slots) — the
    /// host's OWN buffer, handed over as the concrete array rather than a read-only view because a dresser typically
    /// retains it past this call (an offscreen view pass rendering the same world after capture) and passes it to
    /// span-taking consumers. Never mutated by the host until the next <see cref="ISdfFrameSource.CaptureFrame"/>.</param>
    /// <param name="moved">The table's moved set, which the dressed frame carries as
    /// <see cref="SdfFrame.MovedTransforms"/> so every engine rendering it stages only the rows it is owed.</param>
    /// <param name="width">The render width in pixels.</param>
    /// <param name="height">The render height in pixels.</param>
    /// <param name="deltaSeconds">The presentation frame delta in seconds.</param>
    /// <param name="interpolationAlpha">The fraction in <c>[0, 1)</c> toward the current fixed simulation tick.</param>
    /// <param name="meshDraws">Every emitter's mesh draws (<see cref="ISdfSceneEmitter.MeshDraws"/>), composed in list
    /// order with their revision and the journal of the rows that changed, which the dressed frame carries as
    /// <see cref="SdfFrame.MeshDraws"/> and the fields beside it. The host may rewrite one list in place from frame to
    /// frame, moving the revision whenever it does.</param>
    /// <returns>The frame to render. The composition completes it in place (its pick map, slot clips, geometry assets
    /// and sampled snapshots), so a dresser returns a frame it owns and hands to no one else to complete: a frame its
    /// <see cref="SdfFrame.Writer"/> writes again at the next dress.</returns>
    SdfFrame Dress(SdfProgram program, DynamicTransform[] transforms, SdfMovedTransforms moved, SdfMeshDrawList meshDraws, uint width, uint height, float deltaSeconds, float interpolationAlpha);

    /// <summary>Gets the font atlas the dressed world's text samples, which the composed frame source hands its host as
    /// its <see cref="ISdfFrameSource.GlyphAtlas"/>; <see langword="null"/>, the default, for a world with no text.</summary>
    SdfGlyphAtlas? GlyphAtlas => null;
    /// <summary>Gets the glyph decals the dressed world's text screens draw, which the composed frame source hands its
    /// host as its <see cref="ISdfFrameSource.ScreenDecals"/>; <see langword="null"/>, the default, for none.</summary>
    IReadOnlyDictionary<int, Func<SdfScreenDecalFrame?>>? ScreenDecals => null;
    /// <summary>Gets what supplies the glyphs of the dressed world's surface text slots, which the composed frame source
    /// hands its host as its <see cref="ISdfFrameSource.SurfaceTexts"/>; <see langword="null"/>, the default, for
    /// none.</summary>
    ISdfSurfaceTexts? SurfaceTexts => null;
    /// <summary>Gets the screen-surface transforms of the dressed world's screens that move, which the composed frame
    /// source hands its host as its <see cref="ISdfFrameSource.ScreenSurfaceTransforms"/>; <see langword="null"/>, the
    /// default, for none.</summary>
    IReadOnlyDictionary<int, Func<SdfScreenSurfaceTransform?>>? ScreenSurfaceTransforms => null;
}
/// <summary>A dresser whose frame's views a residency can fit again on content it holds, so a world whose content stands
/// is not composed again for each view that moves (<see cref="SdfWorldResidency.ContentHoldHertz"/>).</summary>
public interface ISdfRefitDresser {
    /// <summary>Returns the views and settings a dress now would give a frame of <paramref name="held"/>'s content, or
    /// <see langword="false"/> when anything a dress reads beside the views and the settings (the world's delivered
    /// state, its bodies, its replay cursors, the presentation's levers, the frame's interest) may have moved since the
    /// dress that made <paramref name="held"/>'s content. Called on the frame thread in place of a capture, after the
    /// residency's film gate; a <see langword="true"/> answer has run every per-frame step of a dress that places views
    /// (the filmed cameras, the fitted sky layers) and nothing that composes content.</summary>
    /// <param name="held">The frame the residency holds, the latest it captured or fitted again.</param>
    /// <param name="width">The render width, in pixels.</param>
    /// <param name="height">The render height, in pixels.</param>
    /// <param name="views">The views, when this returns <see langword="true"/>: a list the dresser writes again at its
    /// next dress or fit.</param>
    /// <param name="settings">The settings, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the views and settings answer for a dress of the held content.</returns>
    bool TryRefit(SdfFrame held, uint width, uint height, out IReadOnlyList<SdfViewSnapshot> views, out SdfFrameSettings settings);
}
/// <summary>Composes geometry sources, allocating their actual encoded transforms and rigid-copy roots. Only geometry revisions rebuild the field program; copy membership and poses do not.</summary>
public sealed partial class SdfCompositionFrameSource : ISdfFrameSource, IDisposable {
    /// <summary>Gets the generic "far below anything" fallback park position — a host that needs a matching literal
    /// outside a live <see cref="SdfEmitContext"/> (a construction-time capacity probe, say) reads this rather than
    /// carrying its own copy.</summary>
    public static readonly Vector3 DefaultParkPosition = new(
        x: 0f,
        y: -1000f,
        z: 0f
    );

    // The components as they stood when the program currently held in m_program was built. No sentinel is needed:
    // m_program is null until the first build, and that null is what forces it.
    private readonly int[] m_builtRevisions;
    private readonly ISdfFrameDresser m_dresser;
    private readonly IReadOnlyList<ISdfSceneEmitter> m_emitters;
    // Each emitter's type name, the steps of a long emitter preparation's diagnostic line (PrepareEmitters).
    private readonly string[] m_emitterNames;
    // This frame's freshly-read components, and the STAGING half of the built record: captured before a build, promoted
    // into m_builtRevisions only once that build has returned. See CaptureRevisions/CaptureFrame for why both halves
    // of that ordering are load-bearing.
    private readonly int[] m_pendingRevisions;
    // Where each emitter's revision components start inside the two flattened vectors below — Count + 1 entries, so
    // emitter i owns [m_revisionOffsets[i], m_revisionOffsets[i + 1]) and the last entry is the total length. Sized
    // once at construction from each emitter's RevisionComponentCount, which its contract pins for the emitter's life.
    private readonly int[] m_revisionOffsets;
    // The one seat space every emitter's slots and every copy's root row are taken from (SdfSlotSeats): no owner's rows
    // are placed relative to another's, so nothing an owner does, nor the table growing, moves another owner's rows.
    //
    // The invariant: every slot a program word, a bake plan, a form range, a clip or a draw carries names one owner's row
    // for as long as that owner holds its seat. What enforces it: the space, which hands out no row twice and is the only
    // place a row is assigned; the constructor, which refuses emitters that take slots from two spaces; the table, laid
    // over the space's rows (ResizesTable keeps it at least End long, and resizing copies every row in place).
    private readonly SdfSlotSeats m_seats;
    // The seats of the copies' root rows, RootChunk rows a seat: copy position p roots at row RootOf(p), which stands for
    // as long as the roster holds p.
    private readonly List<int> m_rootChunks = [];
    // Every emitter's mesh draws composed in list order, with the journal of the composed rows that changed: recomposed
    // only where some emitter's list or revision moved, so an unchanged frame hands the engine what it already packed.
    private readonly SdfMeshDrawComposer m_meshDraws = new();
    // The shared table: it keeps every slot's last packed transform across frames, so an owner at rest costs nothing.
    private DynamicTransform[] m_transforms = [];
    // The copies the latest preparation counted (PrepareCapture), and the copies the last pack seated (PackTransforms).
    private int m_tableRoots;
    private int m_packedRoots;

    // The copies and template slots every frame publishes, rewritten in place, and the journal of the copies each pack
    // changed (another copy at an index, the copy at an index on another root slot or at another revision), which the dresser and the bake
    // read through their own cursors instead of comparing the whole list. Each copy keeps its index (its seat) for as long
    // as any emitter's roster holds it (SeatCopies), whatever joins or leaves any roster and however an emitter orders its
    // own list, so a change of rosters costs its consumers the copies that joined, left or were moved into a vacated seat.
    // A copy two rosters hold, or one holds twice, is one copy here.
    // The journal keeps its rows stable across a change of the copy count: it names every seat that took another copy
    // (a seat the roster grows into among them), so a seat the journal does not name holds the copy it held, and a
    // consumer drops the seats past a smaller count by extent.
    private readonly List<SdfMeshInstance> m_meshInstances = [];
    // How many of the copies the emitters' latest packs posed are previews (ISdfSceneEmitter.MeshPreviewCount).
    private int m_meshPreviews;
    // Each published copy's revision as this pack read it, beside m_meshInstances.
    private readonly List<long> m_meshInstanceRevisions = [];
    private readonly List<int> m_meshAssetSlots = [];
    private readonly List<SdfMeshTemplateRange> m_meshTemplateRanges = [];
    private readonly List<SdfMeshFormRange> m_meshForms = [];
    private readonly Puck.Abstractions.Gpu.GpuChangedRows m_copyChanges = new(stableRows: true);
    private readonly SdfMovedTransforms m_moved = new();

    // The table as it stood before a repack, which the repack is compared with; made at the first repack.
    private DynamicTransform[]? m_repackedTransforms;
    private bool m_transformsPacked;

    // The background build in flight, or landed and not yet adopted, if any, and the components it was emitted from.
    private readonly int[] m_buildingRevisions;

    private ProgramBuild? m_building;
    // Whether the build in flight was emitted with other template ranges than the held program's: the copies the packs
    // seat name their templates by the emitters' latest ranges, which the held program does not hold, so no frame is
    // filmed until the build lands (LayoutWaiting).
    private bool m_templateLayoutChanged;
    private Puck.Abstractions.Presentation.FrameCaptureRequest? m_convergence;
    private float m_interpolationAlpha;
    private Vector3 m_packedParkPosition;
    // The program the frames carry, under the composition's claim: a background build reads it as the program it replaces
    // (SdfProgram.Of, SdfProgramDelta.Between) until the frame thread adopts what the build made (Adopt).
    private SdfProgram? m_program;
    // Where the programs it builds hold their words and instructions (SdfProgramStorage), or null for managed arrays.
    private readonly SdfProgramStorage? m_storage;
    private bool m_disposed;
    // The snapshots of the held program's sampled fields the latest frame carried.
    private SdfSampledSet? m_sampled;
    // The words the held program differs in from the one held before it, when its background build measured them.
    private SdfProgramDelta? m_programDelta;
    // What makes the observation a background build hands the program it finished (ObserveBuilds), asked on the capturing
    // thread as the build starts, and the transforms the build's program was emitted under, copied at the emission: one
    // build runs at a time, so the next emission waits for this one's to finish.
    private Func<ISdfBuildObservation?>? m_observe;

    private DynamicTransform[] m_builtTransforms = [];

    /// <summary>Gets why the latest <see cref="CaptureFrame"/> filmed nothing or a frame that does not yet show what its
    /// content calls for: one of <see cref="FirstProgramWaiting"/>, <see cref="LayoutWaiting"/>,
    /// <see cref="LockedWaiting"/> or <see cref="PreparingWaiting"/>; <see langword="null"/> when the frame shows the
    /// program its content calls for, or ordinary presentation holds the program before a build or while an emitter
    /// prepares. Read on the frame's thread.</summary>
    public string? Waiting { get; private set; }
    /// <summary>The <see cref="Waiting"/> reason of a frame captured while an emitter prepares what the composition's next
    /// emission derives (<see cref="ISdfSceneEmitter.TryPrepareEmission"/>): a frame before the first program films
    /// nothing, and a tick-locked or converging frame carries the held program, which is not the one its content calls
    /// for.</summary>
    public const string PreparingWaiting = "an emitter is preparing what the composition's next emission derives";
    /// <summary>Gets how many captures emitted nothing although an emission was due, because an emitter was still
    /// preparing what it would derive (<see cref="ISdfSceneEmitter.TryPrepareEmission"/>). Read on the frame's
    /// thread.</summary>
    public long PreparingCaptures { get; private set; }

    /// <summary>The <see cref="Waiting"/> reason of a frame that films nothing while the first program builds.</summary>
    public const string FirstProgramWaiting = "the composition's first program is building";
    /// <summary>The <see cref="Waiting"/> reason of a frame that films nothing while the program for changed template
    /// ranges builds: the copies name their templates by instance ranges the held program does not hold.</summary>
    public const string LayoutWaiting = "the composition's program for its changed template ranges is building";
    /// <summary>The <see cref="Waiting"/> reason of a tick-locked or converging frame that carries the held program
    /// while the program its content calls for builds.</summary>
    public const string LockedWaiting = "the composition's program is building, and a tick-locked or converging frame shows only the program its content calls for";
    /// <summary>Gets whether a program build is in flight. False from a capture's
    /// preparation to its dress means <see cref="Program"/> was emitted from the revision components that capture read:
    /// none moved since its emission. A dresser that stamps a frame's content relies on it
    /// (<c>WorldFrameStamper</c>).</summary>
    public bool Building => (m_building is not null);
    /// <summary>Gets how many frames <see cref="CaptureFrame"/> has captured. A frame captured after a reading of it has
    /// read every emitter's content as it stood then, so once <see cref="Building"/> is false after such a frame,
    /// <see cref="Program"/> is the program that content calls for.</summary>
    public long Frames { get; private set; }
    /// <summary>Gets the program the frames carry, or <see langword="null"/> before the first frame.</summary>
    public SdfProgram? Program => m_program;
    /// <summary>Gets how many programs the composition has emitted from its emitters' content, which numbers each
    /// emission from one. A capture that emits does so after its frame's film gate and before its dress, so a dresser
    /// that reads this before and after a capture knows whether that capture read its content into a program.</summary>
    public long Emissions { get; private set; }
    /// <summary>Gets the number of the emission <see cref="Program"/> was built from (<see cref="Emissions"/>), or zero
    /// before any program is held. A program built in the background stays the frames' program until it is adopted, so
    /// this names the content the frames' program reads while a newer emission builds.</summary>
    public long ProgramEmission { get; private set; }
    // The emission the build in flight was emitted as.
    private long m_buildingEmission;
    /// <summary>Gets the number of completed program builds that derived a field, separate from per-frame instance poses.
    /// A rebuild whose emission left the field as it stood derives none (<see cref="SdfProgram.SharesField"/>) and counts
    /// under <see cref="AppearanceBuilds"/> instead, or under neither when it emitted the held program exactly.</summary>
    public long ProgramBuilds { get; private set; }
    /// <summary>Gets the number of completed rebuilds that took the held program's field with another appearance: a look
    /// value (a colour, a material value, a shade parameter) packed without a field build.</summary>
    public long AppearanceBuilds { get; private set; }
    /// <summary>Gets the code revision (<see cref="Puck.Abstractions.CodeRevision.Current"/>) every emitter emitted
    /// <see cref="Program"/> under: once it reaches a hot-reload edit's revision, the program carries what the edited code
    /// emits. Read on the frame thread.</summary>
    public int BuiltCodeRevision => m_builtRevisions[CodeComponent];
    // The revision component the code revision occupies, after every emitter's own.
    private int CodeComponent => m_revisionOffsets[m_emitters.Count];

    // The account owner every composition's native programs are charged to.
    private static readonly Lazy<Puck.Hosting.Jobs.MemoryAccount.Owner> ProgramOwner = new(valueFactory: static () => Puck.Hosting.Jobs.MemoryAccount.Shared.CreateOwner(name: "sdf-programs"));

    /// <summary>Gets a storage for a composition's programs (<see cref="SdfProgramStorage"/>): native blocks of the
    /// process's allocator, charged to the process account's program owner, which the composition and every frame that
    /// carries a program claim and the last claim frees. A composition built with it is disposed when its owner lets it
    /// go.</summary>
    public static SdfProgramStorage ProcessStorage => new(Allocator: Puck.Abstractions.Memory.ProcessAllocator.Current, Observer: ProgramOwner.Value);

    // The one door the composition's program changes through: the program a build made, whose maker's claim is the
    // composition's own once it is held. The program it replaces keeps whatever claims frames hold on it.
    private void Adopt(SdfProgram built) {
        SdfProgram.Exchange(held: ref m_program, next: built);
        built.Release();
    }
    /// <summary>Releases the composition's claim on the program it holds, once a background build still reading it has
    /// finished, and the claim of whatever that build made. Frames written from the composition keep their own claims.</summary>
    public void Dispose() {
        if (m_disposed) { return; }
        m_disposed = true;

        var held = m_program;

        m_program = null;
        m_programDelta = null;
        RetireBuilds(held: held);
    }
    // Counts an adopted build against the program it replaced.
    private void CountBuild(SdfProgram built, SdfProgram? held) {
        if (ReferenceEquals(objA: built, objB: held)) { return; }
        if (built.SharesField(other: held)) { AppearanceBuilds++; } else { ProgramBuilds++; }
    }

    private bool WaitsForBuild => (Converging || m_dresser.TickLocked);
    private bool Converging => (m_convergence is { Completion.IsCompleted: false });

    /// <inheritdoc/>
    /// <remarks>Until the request completes, a frame carries the held program only with <see cref="LockedWaiting"/>
    /// while a build stands.</remarks>
    public void BeginConvergence(Puck.Abstractions.Presentation.FrameCaptureRequest request) {
        ArgumentNullException.ThrowIfNull(argument: request);
        m_convergence = request;
    }
    /// <inheritdoc/>
    public void ObserveBuilds(Func<ISdfBuildObservation?> observe) {
        ArgumentNullException.ThrowIfNull(argument: observe);
        Volatile.Write(location: ref m_observe, value: observe);
    }
    /// <inheritdoc/>
    public void AdmitBuilds(Func<SdfProgram, bool> admits) {
        ArgumentNullException.ThrowIfNull(argument: admits);
        Volatile.Write(location: ref m_admits, value: admits);
    }
    // What a finished build's program is asked of before a frame carries it (AdmitBuilds).
    private Func<SdfProgram, bool>? m_admits;

    /// <summary>Gets the captures that left a finished build unadopted because its reader had no room for the program
    /// yet (<see cref="AdmitBuilds"/>).</summary>
    public long AdoptionWaits { get; private set; }
    /// <summary>Gets the captures that filmed nothing because the build in flight changes the template ranges the held
    /// program was emitted with (<see cref="LayoutWaiting"/>): each is a frame the residency went on showing its last
    /// complete frame.</summary>
    public long LayoutWaits { get; private set; }
    /// <summary>Gets the most captures in a row that waited for one layout's program (<see cref="LayoutWaits"/>).</summary>
    public long LongestLayoutWait { get; private set; }
    private long m_layoutWaitRun;

    /// <inheritdoc/>
    /// <remarks>The dresser's (<see cref="ISdfFrameDresser.FarDistance"/>).</remarks>
    public float FarDistance => m_dresser.FarDistance;
    /// <inheritdoc/>
    /// <remarks>The dresser's (<see cref="ISdfFrameDresser.GlyphAtlas"/>).</remarks>
    public SdfGlyphAtlas? GlyphAtlas => m_dresser.GlyphAtlas;
    /// <inheritdoc/>
    /// <remarks>The dresser's (<see cref="ISdfFrameDresser.ScreenDecals"/>).</remarks>
    public IReadOnlyDictionary<int, Func<SdfScreenDecalFrame?>>? ScreenDecals => m_dresser.ScreenDecals;
    /// <inheritdoc/>
    /// <remarks>The dresser's (<see cref="ISdfFrameDresser.SurfaceTexts"/>).</remarks>
    public ISdfSurfaceTexts? SurfaceTexts => m_dresser.SurfaceTexts;
    /// <inheritdoc/>
    /// <remarks>The dresser's (<see cref="ISdfFrameDresser.ScreenSurfaceTransforms"/>).</remarks>
    public IReadOnlyDictionary<int, Func<SdfScreenSurfaceTransform?>>? ScreenSurfaceTransforms => m_dresser.ScreenSurfaceTransforms;

    /// <summary>Composes <paramref name="emitters"/> into one frame source, dressed each frame by
    /// <paramref name="dresser"/>.</summary>
    /// <param name="emitters">The fixed emitter list, in emission order. Every emitter that takes dynamic-transform slots
    /// takes them from one seat space (<see cref="ISdfSceneEmitter.Seats"/>), which the composition lays its table over
    /// and takes its copies' root rows from. Copied defensively; mutating the source list afterward has no
    /// effect.</param>
    /// <param name="dresser">Builds each frame's <see cref="SdfFrame"/> from the composed program/transforms.</param>
    /// <param name="storage">Where the programs it builds hold their words and instructions: native blocks the composition
    /// and every frame that carries one claim (<see cref="SdfProgram.Exchange"/>), freed by the last claim, which
    /// <see cref="Dispose"/> lets go of; managed arrays when <see langword="null"/>.</param>
    /// <param name="jobs">The pool its program builds run on as background jobs of the bake's class, the host's, or
    /// <see langword="null"/> for the process's offline pool (<see cref="Puck.Hosting.Jobs.JobPool.Offline"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="emitters"/> or <paramref name="dresser"/> is
    /// <see langword="null"/>, or <paramref name="emitters"/> contains a <see langword="null"/> entry.</exception>
    /// <exception cref="ArgumentException">Two of <paramref name="emitters"/> take their slots from different seat
    /// spaces.</exception>
    public SdfCompositionFrameSource(IReadOnlyList<ISdfSceneEmitter> emitters, ISdfFrameDresser dresser, SdfProgramStorage? storage = null, Puck.Hosting.Jobs.JobPool? jobs = null) {
        ArgumentNullException.ThrowIfNull(emitters);
        ArgumentNullException.ThrowIfNull(dresser);

        m_storage = storage;
        m_jobs = jobs;

        m_emitters = [.. emitters];
        m_emitterNames = [.. m_emitters.Select(selector: static emitter => emitter.GetType().Name)];
        m_dresser = dresser;
        m_revisionOffsets = new int[(m_emitters.Count + 1)];

        var revisionCursor = 0;
        SdfSlotSeats? seats = null;
        var seated = -1;

        for (var index = 0; (index < m_emitters.Count); index++) {
            if (m_emitters[index] is not { } emitter) {
                throw new ArgumentNullException(
                    paramName: nameof(emitters),
                    message: $"emitters[{index}] is null."
                );
            }
            if (emitter.Seats is { } own) {
                if ((seats is not null) && !ReferenceEquals(objA: own, objB: seats)) {
                    throw new ArgumentException(paramName: nameof(emitters), message: $"emitters[{index}] ({m_emitterNames[index]}) takes its dynamic-transform slots from another seat space than emitters[{seated}] ({m_emitterNames[seated]}): one composition lays one table, so every emitter that takes slots takes them from one space.");
                }
                seats = own;
                seated = ((seated < 0) ? index : seated);
            }
            // The count is read exactly once, here, and is contract-pinned for the emitter's lifetime — an emitter that
            // grew a component later would silently overrun the slice this layout handed it.
            m_revisionOffsets[index] = revisionCursor;
            revisionCursor += Math.Max(
                val1: 0,
                val2: emitter.RevisionComponentCount
            );
        }

        m_revisionOffsets[m_emitters.Count] = revisionCursor;
        // The last component is the host's own: the code revision every emitter's emission is a product of.
        m_builtRevisions = new int[(revisionCursor + 1)];
        m_pendingRevisions = new int[(revisionCursor + 1)];
        m_buildingRevisions = new int[(revisionCursor + 1)];
        m_emittedRevisions = new int[(revisionCursor + 1)];
        m_emitted = new bool[m_emitters.Count];
        m_seats = (seats ?? new SdfSlotSeats());
        // The rows the emitters' seats hold now; the first frame parks and packs the whole table, and room past the seats
        // comes with the first growth (ResizesTable).
        m_transforms = new DynamicTransform[m_seats.End];
    }

    /// <summary>Gets or sets where a hidden/unused dynamic-transform slot parks this frame (<see cref="SdfEmitContext.ParkPosition"/>)
    /// — settable so a host can move it to sit well outside its own world's camera/tile-cull reach. Changing this does
    /// not rebuild the program; the next frame repacks the whole table.</summary>
    public Vector3 ParkPosition { get; set; } = DefaultParkPosition;

    /// <summary>Gets the dynamic-transform table's moved set, which also counts the packing work as
    /// <see cref="SdfMovedTransforms.SourceName"/>.</summary>
    public SdfMovedTransforms MovedTransforms => m_moved;
    /// <summary>Gets the dynamic-transform slot floor the render assembly must reserve: the table's length, which holds
    /// every row of <see cref="Seats"/> and room past them.</summary>
    public int DynamicTransformCapacity => m_transforms.Length;
    /// <summary>Gets the seat space the table is laid over: the emitters' (<see cref="ISdfSceneEmitter.Seats"/>), or the
    /// composition's own when none takes a slot, which the copies' root rows are taken from too. Read on the frame's
    /// thread.</summary>
    public SdfSlotSeats Seats => m_seats;
    /// <summary>Gets the live program's instance count, or zero before its first build.</summary>
    public int InstanceCapacity => (m_program?.Instances.Count ?? 0);
    /// <summary>Gets the live program's word count, or zero before its first build.</summary>
    public int ProgramWordCapacity => (m_program?.WordCount ?? 0);
    /// <summary>Gets whether the live program packs each segment's words at its seats (<see cref="SdfProgram.Seated"/>),
    /// so a program change writes the words of the segments it changed; <see langword="false"/> before its first build.</summary>
    public bool ProgramSeated => (m_program?.Seated ?? false);

    // The builder the background build links the composition's segments into. Only the build in flight touches it, and
    // one build runs at a time.
    private readonly SdfProgramBuilder m_builder = new();
    // The program's retained segments: each emitter's, emitted when its own revision components move and kept otherwise.
    // Only the frame thread runs its passes, and only while no build is in flight.
    private readonly SdfProgramSegments m_segments = new();
    // The revision components and the code revision each emitter's segments were last emitted from, and whether each
    // emitter has emitted. They lead the built record while a build is in flight and after one fails, so the retry emits
    // only what moved since.
    private readonly int[] m_emittedRevisions;
    private readonly bool[] m_emitted;
    // The segments the held program and the build in flight link. The segments return one composition until a pass
    // changes what they hold, so an emission whose composition is the held program's changed nothing.
    private SdfProgramSegments.Composition? m_programComposition;
    private SdfProgramSegments.Composition? m_buildingComposition;

    /// <summary>Gets the number of emissions that emitted every segment the composition holds, as its first does: the
    /// whole program composed on the frame's thread. An emission that keeps a segment is not one.</summary>
    public long WholeEmissions { get; private set; }
    /// <summary>Gets the number of emissions that changed no segment, so built no program: the components that moved
    /// changed nothing any emitter emits.</summary>
    public long StandingEmissions { get; private set; }
    /// <summary>Gets the composition's retained segments, whose counters say how many segments its emissions emitted,
    /// kept and dropped. Read on the frame's thread.</summary>
    public SdfProgramSegments Segments => m_segments;
    private double m_emitMilliseconds;
    private double m_buildMilliseconds;

    /// <summary>Gets how long, in milliseconds, the latest program's emission took on the frame's thread: every emitter
    /// writing its instructions into the builder.</summary>
    public double EmitMilliseconds => Volatile.Read(location: ref m_emitMilliseconds);
    /// <summary>Gets how long, in milliseconds, the latest background program build took: packing,
    /// validating and analysing the emitted builder.</summary>
    public double BuildMilliseconds => Volatile.Read(location: ref m_buildMilliseconds);

    // Takes the landed build's claim and records the inputs it was emitted from: the install point of the composition's
    // builds, which drains their channel first, so a build that settled before the capture is adopted by it. A failed
    // build leaves the record of the held program in place so the next capture retries, and so does one the pool dropped
    // as it settled. Only offline captures wait here, finishing on their own thread what no unit has run of the build.
    private bool AdoptBuild(bool waitForBuild) {
        LandBuilds();
        if ((m_building is { } dropped) && !dropped.Landed && dropped.WasDropped) {
            m_building = null;
            dropped.Orphan(held: null);
            return false;
        }
        if (waitForBuild && (m_building is { Landed: false } unfinished)) { unfinished.Finish(); }
        if ((m_building is { } building) && building.Landed) {
            // A reader still making room for the program leaves the build standing: the frames go on carrying the held
            // program, live, until the reader takes the new one. An offline capture and the first program do not wait.
            if (!waitForBuild && (m_program is not null) && (building.Program is { } candidate) &&
                (Volatile.Read(location: ref m_admits) is { } admits) && !admits(arg: candidate)) {
                AdoptionWaits++;
                return false;
            }
            m_building = null;
            var held = m_program;
            var (built, delta) = building.Take();

            Adopt(built: built);
            ProgramEmission = m_buildingEmission;
            m_programComposition = m_buildingComposition;
            m_programDelta = delta;
            CountBuild(built: built, held: held);
            Array.Copy(
                sourceArray: m_buildingRevisions,
                destinationArray: m_builtRevisions,
                length: m_builtRevisions.Length
            );
            return true;
        }

        return false;
    }
    // One emission pass over the segments: an emitter is asked for its segments when it has not emitted yet, or a revision
    // component of its own or the emitting code moved since its segments were last emitted, and is kept whole otherwise.
    // A moved code revision makes everything the emitter holds stale, so it emits them all; a moved component leaves that
    // to the emitter, which names a revision for each segment. Each segment of an OwnsMaterialScope emitter is emitted in
    // a material scope. A segment's slots are its owners' seats, which no other emitter's change moves.
    private SdfProgramSegments.Pass EmitSegments(SdfEmitContext context) {
        var code = CodeComponent;
        var codeMoved = (m_pendingRevisions[code] != m_emittedRevisions[code]);

        // Seats too sparse to settle start over; otherwise the owner of a segment that would settle is asked whatever its
        // revisions say, which moves that one segment down. Starting over lets go of every segment, so every emitter is
        // asked in this pass: one kept on its standing revisions would be kept holding nothing.
        var reseated = m_segments.MustReseat;

        if (reseated) { m_segments.Reseat(); }
        var settling = m_segments.SettlingOwner;

        m_segments.BeginPass();
        try {
            for (var index = 0; (index < m_emitters.Count); index++) {
                var emitter = m_emitters[index];
                var start = m_revisionOffsets[index];
                var length = (m_revisionOffsets[(index + 1)] - start);
                var emitted = m_emitted[index];

                if (emitted && !codeMoved && !reseated && (index != settling) && m_pendingRevisions.AsSpan(length: length, start: start).SequenceEqual(other: m_emittedRevisions.AsSpan(length: length, start: start))) {
                    m_segments.KeepOwner(owner: index);
                    continue;
                }
                if (!emitted || codeMoved) { m_segments.Invalidate(owner: index); }
                m_segments.BeginOwner(materialScope: emitter.OwnsMaterialScope, owner: index);
                emitter.EmitSegments(context: in context, segments: m_segments);
                m_emitted[index] = true;
                m_pendingRevisions.AsSpan(length: length, start: start).CopyTo(destination: m_emittedRevisions.AsSpan(length: length, start: start));
            }
        } catch {
            m_segments.AbandonPass();
            throw;
        }
        m_emittedRevisions[code] = m_pendingRevisions[code];
        return m_segments.EndPass();
    }
    // The instance runs the incidental emitters' segments hold in a composition. A new array each time: a frame holding
    // the previous program keeps the runs it was emitted with.
    private SdfInstanceSpan[] IncidentalOf(SdfProgramSegments.Composition composition) {
        List<SdfInstanceSpan>? incidental = null;

        for (var index = 0; (index < composition.Segments.Count); index++) {
            var segment = composition.Segments[index];

            if ((segment.InstanceCount > 0) && m_emitters[composition.Owners[index]].Incidental) {
                (incidental ??= []).Add(item: new SdfInstanceSpan(FirstInstance: segment.InstanceBase, InstanceCount: segment.InstanceCount));
            }
        }
        return ((incidental is null) ? [] : incidental.ToArray());
    }
    // The program instances each incidental emitter declared in the latest emission, and in the program the frames carry
    // (FinishCapture adopts the former once no build is in flight, as it does the template ranges).
    private SdfInstanceSpan[] m_emittedIncidental = [];
    private SdfInstanceSpan[] m_incidentalInstances = [];
    // THE REBUILD TRIGGER, and it must not be able to CANCEL — reading this frame's components into m_pendingRevisions
    // and reporting whether any of them moved, in one pass.
    //
    // CANCELLATION IS WHAT THIS SHAPE EXISTS TO KILL, and it has to be killed at the SOURCE, not layered over. An
    // elementwise compare of one number PER EMITTER is not enough while that number is itself a sum: not every counter
    // feeding it is monotonic (at least one is assigned from a server-supplied snapshot value and can move DOWN), so a
    // server revision falling by k while a sibling rises by k leaves that emitter's element unchanged, no rebuild
    // happens, and the frame renders silently stale geometry — the same defect, one level in. So emitters hand over
    // their COMPONENTS (ISdfSceneEmitter.WriteRevision) and this compares the flattened vector of all of them: with no
    // addition anywhere on the path, there is nothing left that can cancel. Impossible BY COMPARISON, not improbable
    // by hashing. Never re-fold any part of this into a sum, and never trade it for a digest — a digest reintroduces a
    // collision this shape does not have, and a per-emitter aggregate reintroduces the one just removed.
    //
    // Both arrays are sized once at construction against the defensively-copied emitter list, so the layout is fixed
    // for the instance's life and this allocates nothing; the indexed loop avoids an interface enumerator, and the
    // span slice hands each emitter exactly its own range. It deliberately does NOT stop at the first difference: the
    // whole pending vector must be filled, because a promotion after the build copies all of it.
    private bool CaptureRevisions() {
        var moved = false;

        for (var index = 0; (index < m_emitters.Count); index++) {
            var start = m_revisionOffsets[index];
            var length = (m_revisionOffsets[(index + 1)] - start);

            if (length == 0) {
                continue;
            }

            var components = m_pendingRevisions.AsSpan(
                length: length,
                start: start
            );

            m_emitters[index].WriteRevision(destination: components);

            for (var component = 0; (component < length); component++) {
                if (components[component] != m_builtRevisions[(start + component)]) {
                    moved = true;
                }
            }
        }

        // A hot-reload edit to any emission code re-emits every emitter, as a moved component of each would.
        var code = CodeComponent;

        m_pendingRevisions[code] = Puck.Abstractions.CodeRevision.Current;
        moved |= (m_pendingRevisions[code] != m_builtRevisions[code]);

        return moved;
    }
    // Reads every emitter's straddling slot runs after packing, then each straddling copy's run: one emitter's list with no
    // straddling copy passes through as it is, anything more is written in order into the composition's one list, and none
    // is the one empty list. A consumer copies the clips it keeps (SdfMeshRows.Writer.SetClips), so the list is rewritten
    // in place each frame and composing allocates nothing.
    private IReadOnlyList<SdfSlotClip> ComposeSlotClips() {
        IReadOnlyList<SdfSlotClip>? only = null;
        var lists = 0;
        var copies = 0;

        for (var index = 0; (index < m_emitters.Count); index++) {
            if (m_emitters[index].SlotClips is { Count: > 0 } clips) { only = clips; lists++; }
        }
        copies = m_clippedCopies.Count;
        if ((lists + copies) == 0) { return []; }
        if ((lists == 1) && (copies == 0)) { return only!; }
        m_composedClips.Clear();
        for (var index = 0; (index < m_emitters.Count); index++) {
            var clips = m_emitters[index].SlotClips;

            for (var at = 0; (at < clips.Count); at++) { m_composedClips.Add(item: clips[at]); }
        }
        foreach (var position in m_clippedCopies) {
            var copy = m_meshInstances[position];

            if (copy.Clip is { } clip) { m_composedClips.Add(item: (clip with { FirstSlot = copy.FrameSlot, SlotCount = 1 })); }
        }
        return m_composedClips;
    }

    private readonly List<SdfSlotClip> m_composedClips = [];
    // Reads every emitter's form bands after packing: one emitter's list passes through as it is, several are joined into
    // a new list in emitter order (each emitter's list is immutable once handed, so a frame copy may keep it), and none is
    // the one empty list. The list it composed last is kept while every emitter hands the same lists.
    private IReadOnlyList<SdfFormBand> ComposeFormBands() {
        IReadOnlyList<SdfFormBand>? only = null;
        var lists = 0;
        var same = (m_formBandSources.Count == m_emitters.Count);

        for (var index = 0; (index < m_emitters.Count); index++) {
            var bands = m_emitters[index].FormBands;

            if (bands.Count > 0) { only = bands; lists++; }
            same = (same && ReferenceEquals(objA: m_formBandSources[index], objB: bands));
        }
        if (lists == 0) { return []; }
        if (lists == 1) { return only!; }
        if (same) { return m_composedFormBands; }
        m_formBandSources.Clear();

        var joined = (ReferenceEquals(objA: m_composedFormBands, objB: m_composedFormBandsA) ? m_composedFormBandsB : m_composedFormBandsA);

        joined.Clear();
        for (var index = 0; (index < m_emitters.Count); index++) {
            var bands = m_emitters[index].FormBands;

            m_formBandSources.Add(item: bands);
            for (var at = 0; (at < bands.Count); at++) {
                joined.Add(item: bands[at]);
            }
        }
        if ((m_composedFormBands is List<SdfFormBand> current) && CollectionsMarshal.AsSpan(list: current).SequenceEqual(other: CollectionsMarshal.AsSpan(list: joined))) {
            return m_composedFormBands;
        }
        m_composedFormBands = joined;
        return joined;
    }

    private readonly List<IReadOnlyList<SdfFormBand>> m_formBandSources = [];
    private readonly List<SdfFormBand> m_composedFormBandsA = [];
    private readonly List<SdfFormBand> m_composedFormBandsB = [];
    private IReadOnlyList<SdfFormBand> m_composedFormBands = [];
    // Reads every emitter's mesh draws after packing and recomposes the rows an emitter's journal names changed.
    private void ComposeMeshDraws() {
        m_meshDraws.Begin(parts: m_emitters.Count);
        for (var index = 0; (index < m_emitters.Count); index++) {
            var emitter = m_emitters[index];

            m_meshDraws.Add(changes: emitter.MeshDrawChanges, draws: emitter.MeshDraws, revision: emitter.MeshDrawsRevision, serial: emitter.MeshDrawChangesSerial);
        }
        _ = m_meshDraws.End();
    }
    /// <summary>Gets or sets the residency's change ledger where moving emitter slots are recorded, or
    /// <see langword="null"/> when this source is not attached to a residency.</summary>
    public SdfCadenceMoves? CadenceMoves { get; set; }

    // The table as the frame before left it, which names the owners whose rows moved (SdfCadenceMoves), and the rows
    // each seat tag's moved seats changed this frame.
    private DynamicTransform[] m_ledgerTransforms = [];
    private bool m_ledgerValid;
    private readonly List<(string Tag, int Changed)> m_ledgerTags = [];
    // The ledger's own reading of the moved set: the runs the frames since its last note owed.
    private readonly Puck.Abstractions.Gpu.GpuRowCursor m_ledgerCursor = new();
    private readonly Puck.Abstractions.Gpu.GpuUploadRuns m_ledgerRuns = new(capacity: Puck.Abstractions.Gpu.GpuRegion.MaxCopyRuns);
    // Each tag's ledger inputs by rows changed, one to eight and then more, made once a tag.
    private readonly Dictionary<string, string[]> m_ledgerInputs = new(comparer: StringComparer.Ordinal);

    // Names each kind of owner (its seats' tag) whose rows differ from the frame before's, with how many rows changed, so
    // a still scene whose transforms keep moving names who moves them. Nothing is kept with no ledger to note in.
    //
    // Invariant: a row the moved set (m_moved) does not owe this frame holds what it held the frame before, the one the
    // table's GPU consumers already stage by. So an incremental frame compares and copies only the seats its owed runs
    // reach, and a frame that owes everything, repacks or lays the table again compares every seat.
    private void NoteSeatMoves() {
        if (CadenceMoves is not { } ledger) {
            m_ledgerValid = false;
            return;
        }

        var rows = m_transforms.Length;
        var whole = (m_ledgerCursor.Collect(into: m_ledgerRuns, reader: m_moved.Changes, revision: 0L, rows: rows, table: m_transforms, through: m_moved.Serial) ||
            m_moved.Everything);

        m_ledgerCursor.Commit();
        if (!m_ledgerValid || (m_ledgerTransforms.Length != rows)) {
            if (m_ledgerTransforms.Length != rows) { m_ledgerTransforms = new DynamicTransform[rows]; }
            m_transforms.CopyTo(array: m_ledgerTransforms, index: 0);
            m_ledgerValid = true;
            return;
        }

        var end = Math.Min(val1: m_seats.End, val2: rows);

        m_ledgerTags.Clear();
        if (whole) {
            _ = NoteSeats(from: 0, to: end, end: end);
            m_transforms.CopyTo(array: m_ledgerTransforms, index: 0);
        } else {
            var next = 0;

            for (var run = 0; (run < m_ledgerRuns.Count); run++) {
                var start = m_ledgerRuns.Start(index: run);
                var length = m_ledgerRuns.Length(index: run);
                var from = Math.Max(val1: start, val2: next);

                if (from < Math.Min(val1: (start + length), val2: end)) {
                    // A run that starts inside a seat reaches that whole seat; seats disjoint from the last one visited.
                    var seat = m_seats.SeatStartOf(row: from);

                    next = NoteSeats(from: ((seat >= 0) ? seat : from), to: Math.Min(val1: (start + length), val2: end), end: end);
                }
                m_transforms.AsSpan(start: start, length: length).CopyTo(destination: m_ledgerTransforms.AsSpan(start: start, length: length));
            }
        }
        foreach (var (tag, changed) in m_ledgerTags) {
            if (!m_ledgerInputs.TryGetValue(key: tag, value: out var inputs)) {
                inputs = new string[9];
                for (var count = 1; (count <= 9); count++) {
                    inputs[(count - 1)] = $"slots.{tag} changed={((count <= 8) ? count.ToString(provider: System.Globalization.CultureInfo.InvariantCulture) : ">8")}";
                }
                m_ledgerInputs.Add(key: tag, value: inputs);
            }
            ledger.Note(input: inputs[(Math.Min(val1: changed, val2: 9) - 1)]);
        }
    }
    // Compares each seat starting in [from, to) with the frame before's copy, clipped to end, adding its rows that differ to
    // its tag's count, and returns the row after the last seat or row visited.
    private int NoteSeats(int from, int to, int end) {
        var row = from;

        while (row < to) {
            if (!m_seats.TrySeatAt(length: out var length, row: row, tag: out var tag)) {
                row++;
                continue;
            }
            var count = Math.Min(val1: length, val2: (end - row));
            var now = m_transforms.AsSpan(start: row, length: count);
            var before = m_ledgerTransforms.AsSpan(start: row, length: count);

            row += length;
            if (now.SequenceEqual(other: before)) { continue; }
            // Whether a seat moved whole or a few rows did names where the repack's cost sits.
            var changed = 0;

            for (var slot = 0; (slot < count); slot++) {
                changed += ((now[slot] != before[slot]) ? 1 : 0);
            }
            var at = (m_ledgerTags.Count - 1);

            while ((at >= 0) && !string.Equals(a: m_ledgerTags[at].Tag, b: tag, comparisonType: StringComparison.Ordinal)) { at--; }
            if (at < 0) { m_ledgerTags.Add(item: (tag, changed)); } else { m_ledgerTags[at] = (tag, (m_ledgerTags[at].Changed + changed)); }
        }

        return row;
    }
    // The first frame and a moved park position owe the whole table, and a frame that adopts a rebuilt program repacks
    // it, since every slot's owner may have changed, owing only the rows the repack moved (SdfMovedTransforms.BeginRepack);
    // either way the table is parked first so a slot no owner claims reads hidden. Any other frame repacks only the
    // owners each emitter finds moved or settling.
    private void PackTransforms(bool rebuilt) {
        var everything = (!m_transformsPacked || (m_packedParkPosition != ParkPosition));
        var repack = (rebuilt && !everything);

        if (repack) {
            if (m_repackedTransforms?.Length != m_transforms.Length) { m_repackedTransforms = new DynamicTransform[m_transforms.Length]; }
            m_transforms.CopyTo(
                array: m_repackedTransforms,
                index: 0
            );
            m_moved.BeginRepack(tableRows: m_transforms.Length);
        } else {
            m_moved.Begin(
                everything: everything,
                tableRows: m_transforms.Length
            );
        }

        if (everything || repack) {
            Array.Fill(
                array: m_transforms,
                value: new DynamicTransform(
                    Position: ParkPosition,
                    Orientation: Quaternion.Identity
                )
            );
            m_packedParkPosition = ParkPosition;
        }
        // Rows no seat holds park before any owner writes its own seat.
        _ = m_seats.ParkUnheld(moved: m_moved, parkPosition: ParkPosition, table: m_transforms);

        // An emitter packs whatever seats it holds: its pack also keeps what it derives from its slots (a pool's media,
        // cues and forms) in step with them, so one that empties drops them the frame it does.
        var context = new SdfEmitContext(
            Probe: false,
            RenderOrigin: Vector3.Zero,
            ParkPosition: ParkPosition,
            InterpolationAlpha: m_interpolationAlpha
        );

        for (var index = 0; (index < m_emitters.Count); index++) {
            m_emitters[index].PackDynamicTransforms(
                context: in context,
                moved: m_moved,
                slots: m_transforms
            );
        }

        // An emitter with a copy journal also changes its roster revision whenever its template seats
        // move. Compare the concatenated slots only if an owner cannot prove its part stood.
        var copyCount = 0;
        var slotCount = 0;
        var checkSlots = (everything || repack || (m_copyRevisions.Length != m_emitters.Count));

        m_meshPreviews = 0;
        for (var owner = 0; (owner < m_emitters.Count); owner++) {
            var emitter = m_emitters[owner];

            copyCount += emitter.MeshInstances.Count;
            m_meshPreviews += emitter.MeshPreviewCount;
            if (!checkSlots) {
                var slots = emitter.MeshAssetSlots.Count;

                slotCount += slots;
                checkSlots = ((emitter.MeshInstancesRevision != m_copyRevisions[owner]) || ((slots > 0) && (emitter.MeshInstanceChanges is null)));
            }
        }
        var slotsMoved = ((checkSlots || (slotCount != m_meshAssetSlots.Count)) && RefreshTemplateSlots());
        // The copies are the ones the packs posed (ISdfSceneEmitter.MeshInstances), and a pack may lengthen a roster
        // PrepareCapture counted before it ran (a copy left behind by a leaving body): the root seats grow to the roster
        // the packs left, and a table they outgrow is laid again, which owes the whole table. This is the one place copies
        // are read into the table.
        SeatRoots(copies: copyCount);
        var grown = (m_seats.End > m_transforms.Length);

        if (grown) {
            _ = ResizesTable(rows: m_seats.End);
            m_moved.Grow(tableRows: m_transforms.Length);
        }
        m_tableRoots = copyCount;

        // Every copy is read where the table was parked or laid again or the slots moved; otherwise an emitter whose
        // roster stands, and which names the copies its pack rewrote, has those alone read, and any other has its roster
        // walked, which seats the copies that joined it and gives back the seats of those that left (SeatCopies).
        var global = (everything || repack || slotsMoved || grown || (m_copyRevisions.Length != m_emitters.Count));

        if (m_copyRevisions.Length != m_emitters.Count) {
            m_copyRevisions = new long[m_emitters.Count];
            m_copyWalked = new bool[m_emitters.Count];
            m_seatedCounts = new int[m_emitters.Count];
            m_rosterCopies = new SdfMeshInstance[m_emitters.Count][];
            Array.Fill(array: m_rosterCopies, value: []);
        }
        for (var owner = 0; (owner < m_emitters.Count); owner++) {
            var emitter = m_emitters[owner];
            var revision = emitter.MeshInstancesRevision;
            var count = emitter.MeshInstances.Count;

            m_copyWalked[owner] = (global || (m_copyRevisions[owner] != revision) || (count != m_seatedCounts[owner]) || ((count > 0) && (emitter.MeshInstanceChanges is null)));
            m_copyRevisions[owner] = revision;
        }
        SeatCopies();
        // A copy two rosters hold, or one roster holds twice, is one copy at one seat, so the journal's extent and the
        // roots parked below are the seats; the rosters' summed count bounds them, and sizes the root seats.
        var seated = m_meshInstances.Count;

        m_copyChanges.Begin(everything: slotsMoved, rows: seated);
        for (var owner = 0; (owner < m_emitters.Count); owner++) {
            var copies = m_emitters[owner].MeshInstances;

            if (m_copyWalked[owner]) {
                for (int at = 0, roster = copies.Count; (at < roster); at++) { ReadCopy(copy: copies[at], position: copies[at].Seat); }
            } else if (m_emitters[owner].MeshInstanceChanges is { } changes) {
                // An emitter's change list names the rows its pack rewrote on this frame: every emitter packs every frame.
                for (var at = 0; (at < changes.Count); at++) { ReadCopy(copy: copies[changes[at]], position: copies[changes[at]].Seat); }
            }
        }
        // A copy moved into a vacated seat is read where it ended, whichever rosters hold it; one a walked roster holds
        // was read there already, and reads again as standing.
        foreach (var seat in m_movedSeats) { ReadCopy(copy: m_meshInstances[seat], position: seat); }
        // The root rows of copies the last pack seated that are gone park again, then the root seats the roster no longer
        // reaches are given back: a root row holds a standing copy's pose or reads parked, whatever came before.
        var parked = new DynamicTransform(Position: ParkPosition, Orientation: Quaternion.Identity);

        for (var gone = seated; (!everything && !repack && (gone < m_packedRoots)); gone++) {
            var root = RootOf(position: gone);

            if (m_transforms[root] == parked) { continue; }
            m_transforms[root] = parked;
            m_moved.Owe(count: 1, start: root);
        }
        m_packedRoots = seated;
        UnseatRoots(copies: copyCount);
        NoteSeatMoves();
        if (repack) {
            m_moved.CompleteRepack(
                current: m_transforms,
                previous: m_repackedTransforms
            );
        }

        m_transformsPacked = true;
    }
    private bool RefreshTemplateSlots() {
        var slots = 0;
        var changed = false;
        for (var owner = 0; (owner < m_emitters.Count); owner++) {
            var assets = m_emitters[owner].MeshAssetSlots;

            for (var at = 0; (at < assets.Count); at++, slots++) {
                if (slots == m_meshAssetSlots.Count) { m_meshAssetSlots.Add(item: assets[at]); changed = true; }
                else if (m_meshAssetSlots[slots] != assets[at]) { m_meshAssetSlots[slots] = assets[at]; changed = true; }
            }
        }
        if (slots < m_meshAssetSlots.Count) { m_meshAssetSlots.RemoveRange(index: slots, count: (m_meshAssetSlots.Count - slots)); changed = true; }
        return changed;
    }
    // The rows a root seat holds (m_rootChunks), as a shift: a copy's position names its seat and its row in the seat.
    private const int RootChunkShift = 6;
    private const int RootChunk = (1 << RootChunkShift);
    // The tag the root seats carry (SdfSlotSeats.Take).
    private const string RootTag = "roots";

    // The root row of the copy at a roster position, which stands for as long as the roster holds the position.
    private int RootOf(int position) => (m_rootChunks[(position >> RootChunkShift)] + (position & (RootChunk - 1)));
    // Takes root seats until every one of `copies` positions has a row.
    private void SeatRoots(int copies) {
        var needed = ((copies + (RootChunk - 1)) >> RootChunkShift);

        while (m_rootChunks.Count < needed) { m_rootChunks.Add(item: m_seats.Take(count: RootChunk, tag: RootTag)); }
    }
    // Gives back the root seats past the one beyond those `copies` positions need, so a roster that rises and falls across
    // a seat's edge keeps its rows; the rows of a seat given back park with every other row given back.
    private void UnseatRoots(int copies) {
        var kept = (((copies + (RootChunk - 1)) >> RootChunkShift) + 1);

        while (m_rootChunks.Count > kept) {
            m_seats.Give(start: m_rootChunks[^1]);
            m_rootChunks.RemoveAt(index: (m_rootChunks.Count - 1));
        }
    }
    // Sizes the table for `rows` rows (the seat space's End) with room past them, so seats that come and go by a stream
    // step leave the table, its rows and every consumer's journal window in place: a resize allocates a new table with
    // every row where it was, which every consumer of the moved set refreshes whole. The table is laid again only past its
    // length, or once it holds four times the rows it needs. True when it was. Rows past End are never named by a slot or
    // a draw.
    private bool ResizesTable(int rows) {
        if ((rows <= m_transforms.Length) && (m_transforms.Length <= Math.Max(val1: (4 * rows), val2: LeastTableRows))) { return false; }
        var held = m_transforms.Length;

        Array.Resize(array: ref m_transforms, newSize: checked(rows + (rows / 2)));
        if (m_transforms.Length > held) { m_transforms.AsSpan(start: held).Fill(value: new DynamicTransform(Position: ParkPosition, Orientation: Quaternion.Identity)); }
        return true;
    }
    // The rows a table keeps room for whatever few it needs (ResizesTable).
    private const int LeastTableRows = 256;

    // Reads one rigid copy into the composition at the seat SeatCopies gave it: seats its root row, owes the row and the
    // copy where either differs from what the composition held, and keeps the set of copies drawn clipped at a door. A
    // seat that took another copy this pack holds a revision no copy carries (SeatCopies), so its copy is owed.
    private void ReadCopy(SdfMeshInstance copy, int position) {
        var root = RootOf(position: position);
        // A copy the producer rewrote in place (a moving body's pose) is the same row at another revision.
        var held = ((m_meshInstanceRevisions[position] == copy.Revision) && (copy.FrameSlot == root));

        copy.FrameSlot = root;
        var previous = m_transforms[root];

        m_transforms[root] = copy.Transform;
        if (previous != copy.Transform) { m_moved.Owe(count: 1, start: root); }
        m_meshInstanceRevisions[position] = copy.Revision;
        if (!held) { m_copyChanges.Owe(count: 1, start: position); }
        if ((copy.Clip is not null) || (m_clippedCopies.Count > 0)) {
            if (copy.Clip is null) { _ = m_clippedCopies.Remove(item: position); } else { _ = m_clippedCopies.Add(item: position); }
        }
    }

    // Brings the copies' seats (their positions in m_meshInstances, which SdfFrame.MeshInstances publishes) to the
    // emitters' rosters: a copy keeps its seat for as long as a roster holds it, however its emitter orders or reorders
    // its list and whatever joins or leaves before it. Only the emitters walked this pack (m_copyWalked) are compared; a
    // copy that joined takes the seat of one that left, the lowest first, then the seat past the last, and a seat left
    // with no joiner to take it takes the last seat's copy, from the highest, so the seats stay dense.
    //
    // A seat is one distinct copy: a copy two rosters hold, or one roster holds twice, keeps one seat (m_seatHolds counts
    // its memberships) until its last membership goes.
    //
    // The invariant: after this, every distinct copy of every roster sits at exactly one seat p < m_meshInstances.Count,
    // with m_meshInstances[p] that copy, copy.Seat == p and m_seatHolds[p] the number of roster entries naming it, and
    // every seat holds a copy some roster names; a seat holds another copy than the last pack's only where a copy joined
    // there or was moved there (m_movedSeats, each the seat its copy ended at, below the count), and its revision then
    // reads NoRevision, so ReadCopy owes it. Enforced here, the one writer of the seats and their holds, which changes a
    // seat's holds only by a walked roster's entries (the last pack's, kept in m_rosterCopies, out; this pack's in), and by
    // an emitter's revision contract (ISdfSceneEmitter.MeshInstancesRevision): a roster not walked names the copies it
    // named, whose holds stand. A copy finds its seat through SdfMeshInstance.Seat, which a copy keeps for one
    // composition: this one trusts it only where m_meshInstances still holds the copy there.
    private void SeatCopies() {
        var held = m_meshInstances.Count;

        m_copyJoiners.Clear();
        m_joinerHolds.Clear();
        m_copyLeavers.Clear();
        m_movedSeats.Clear();
        // The walked rosters' entries as the last pack read them let go of their holds, then their entries now take them,
        // a copy no seat holds joining once however many entries name it.
        for (var owner = 0; (owner < m_emitters.Count); owner++) {
            if (!m_copyWalked[owner]) { continue; }
            var before = m_rosterCopies[owner];

            for (var at = 0; (at < m_seatedCounts[owner]); at++) {
                if (SeatOf(copy: before[at], held: held) is var seat and >= 0) { m_seatHolds[seat]--; }
            }
        }
        for (var owner = 0; (owner < m_emitters.Count); owner++) {
            var copies = m_emitters[owner].MeshInstances;
            var count = copies.Count;

            if (!m_copyWalked[owner]) { continue; }
            if (m_rosterCopies[owner].Length < count) { m_rosterCopies[owner] = new SdfMeshInstance[Puck.Abstractions.Memory.ArrayCapacity.Grown(m_rosterCopies[owner].Length, count)]; }
            var now = m_rosterCopies[owner];

            for (var at = 0; (at < count); at++) {
                var copy = copies[at];

                now[at] = copy;
                if (SeatOf(copy: copy, held: held) is var seat and >= 0) {
                    m_seatHolds[seat]++;
                } else if (JoinerOf(copy: copy) is var joiner and >= 0) {
                    m_joinerHolds[joiner]++;
                } else {
                    copy.Seat = (JoiningSeat - m_copyJoiners.Count);
                    m_copyJoiners.Add(item: copy);
                    m_joinerHolds.Add(item: 1);
                }
            }
            Array.Clear(array: now, index: count, length: (now.Length - count));
            m_seatedCounts[owner] = count;
        }
        for (var seat = 0; (seat < held); seat++) {
            System.Diagnostics.Debug.Assert(condition: (m_seatHolds[seat] >= 0), message: "A seat let go of more holds than it took.");
            if (m_seatHolds[seat] <= 0) { m_copyLeavers.Add(item: seat); }
        }
        var paired = Math.Min(val1: m_copyJoiners.Count, val2: m_copyLeavers.Count);
        var seated = held;

        for (var joiner = 0; (joiner < m_copyJoiners.Count); joiner++) {
            var seat = ((joiner < paired) ? m_copyLeavers[joiner] : seated++);

            if (seat < held) { m_meshInstances[seat].Seat = -1; }
            Place(copy: m_copyJoiners[joiner], holds: m_joinerHolds[joiner], seat: seat);
        }
        for (var leaver = (m_copyLeavers.Count - 1); (leaver >= paired); leaver--) {
            var seat = m_copyLeavers[leaver];
            var last = (seated - 1);

            m_meshInstances[seat].Seat = -1;
            // The seats above this one that no joiner took have gone already, so the last seat holds a standing copy.
            if (seat != last) {
                Place(copy: m_meshInstances[last], holds: m_seatHolds[last], seat: seat);
                m_movedSeats.Add(item: seat);
            }
            seated--;
        }
        if (seated < m_meshInstances.Count) {
            m_meshInstances.RemoveRange(index: seated, count: (m_meshInstances.Count - seated));
            m_meshInstanceRevisions.RemoveRange(index: seated, count: (m_meshInstanceRevisions.Count - seated));
            m_seatHolds.RemoveRange(index: seated, count: (m_seatHolds.Count - seated));
            while ((m_clippedCopies.Count > 0) && (m_clippedCopies.Max >= seated)) { _ = m_clippedCopies.Remove(item: m_clippedCopies.Max); }
        }
        // A copy that moved again, from a seat it had moved into, left that seat past the count: only where it ended is read.
        var kept = 0;

        for (var at = 0; (at < m_movedSeats.Count); at++) { if (m_movedSeats[at] < seated) { m_movedSeats[kept++] = m_movedSeats[at]; } }
        m_movedSeats.RemoveRange(index: kept, count: (m_movedSeats.Count - kept));

        void Place(SdfMeshInstance copy, int holds, int seat) {
            if (seat == m_meshInstances.Count) {
                m_meshInstances.Add(item: copy);
                m_meshInstanceRevisions.Add(item: NoRevision);
                m_seatHolds.Add(item: holds);
            } else {
                m_meshInstances[seat] = copy;
                m_meshInstanceRevisions[seat] = NoRevision;
                m_seatHolds[seat] = holds;
            }
            copy.Seat = seat;
        }
    }
    // The seat a copy holds among the first `held`, or -1.
    private int SeatOf(SdfMeshInstance copy, int held) {
        var seat = copy.Seat;

        return (((((uint)seat) < ((uint)held)) && ReferenceEquals(objA: m_meshInstances[seat], objB: copy)) ? seat : -1);
    }
    // The joiner a copy is this pack, or -1: a joiner's seat reads JoiningSeat less its place among the joiners until it
    // is placed.
    private int JoinerOf(SdfMeshInstance copy) {
        var joiner = (JoiningSeat - copy.Seat);

        return (((((uint)joiner) < ((uint)m_copyJoiners.Count)) && ReferenceEquals(objA: m_copyJoiners[joiner], objB: copy)) ? joiner : -1);
    }
    // The seat the first joiner reads while SeatCopies places the joiners, the next one less, and so on: below -1, the
    // seat of a copy no composition seated.
    private const int JoiningSeat = -2;
    // The revision a seat holds once another copy takes it, which no copy carries (SdfMeshInstance.Revision counts up from
    // zero), so the copy's next read owes it.
    private const long NoRevision = -1L;
    // Each seat's holds: the roster entries naming its copy, beside m_meshInstances.
    private readonly List<int> m_seatHolds = [];
    // Each roster's copies as the last pack that walked it read them, m_seatedCounts[owner] of them, which a walk lets go
    // of before it takes the roster's copies now.
    private SdfMeshInstance[][] m_rosterCopies = [];
    // Whether this pack walks each emitter's roster (PackTransforms), and each roster's count as the last pack seated it.
    private bool[] m_copyWalked = [];
    private int[] m_seatedCounts = [];
    // A pack's distinct copies that joined and the entries naming each, the seats that lost their last hold, and the seats
    // a copy ended at after moving into a vacated one.
    private readonly List<SdfMeshInstance> m_copyJoiners = [];
    private readonly List<int> m_joinerHolds = [];
    private readonly List<int> m_copyLeavers = [];
    private readonly List<int> m_movedSeats = [];

    // The positions in m_meshInstances of the copies that straddle a door, in order: the only copies ComposeSlotClips reads.
    private readonly SortedSet<int> m_clippedCopies = [];
    // Each emitter's MeshInstancesRevision at the last pack.
    private long[] m_copyRevisions = [];

    // Apart from CaptureFrame, whose closure scope would otherwise cover every frame: a steady frame starts no build.
    private void StartBuild(SdfProgramSegments.Composition composition, bool finishHere) {
        var builder = m_builder;
        var held = m_program;
        // The delta that led to the held program, which the build's delta follows (SdfProgramDelta.TryRunsFrom).
        var after = m_programDelta;
        // The composition the held program was linked from, which names what this one changes (SdfProgramDelta.Changes).
        var heldComposition = m_programComposition;
        var observe = Volatile.Read(location: ref m_observe);
        var emittedUnder = m_builtTransforms;

        if (observe is not null) {
            // Before any program is held, give the observer the boot poses.
            if ((held is null) && !m_transformsPacked) {
                PackTransforms(rebuilt: false);
            }
            if (emittedUnder.Length != m_transforms.Length) {
                emittedUnder = new DynamicTransform[m_transforms.Length];
                m_builtTransforms = emittedUnder;
            }

            m_transforms.AsSpan().CopyTo(destination: emittedUnder);
        }

        // Only this build packs a composition's program, as a job of the bake's class on the composition's pool, its
        // observation (the residency's plan ahead of its bake, from the snapshot it takes here, on this thread) among its
        // steps (ProgramBuild). Captures adopt landed builds and read published words. The build holds the maker's claim
        // until packing, delta creation and the observation all succeed. An offline capture builds on its own thread
        // rather than wait for a worker.
        var observation = observe?.Invoke();
        var build = new ProgramBuild(after: after, builder: builder, composition: composition, emittedUnder: emittedUnder, held: held, heldComposition: heldComposition, observation: observation, source: this);

        m_building = build;
        if (finishHere) {
            build.Finish();
        } else {
            Submit(build: build);
        }
    }

    /// <inheritdoc/>
    /// <remarks>Never waits for a build. A frame before the first program, or while a build that changes the template
    /// ranges stands, films nothing and packs nothing, so the frame a residency holds keeps its transforms and the moved
    /// set loses no row; <see cref="Waiting"/> names why.</remarks>
    public SdfFrame? CaptureFrame(uint width, uint height, float deltaSeconds, float interpolationAlpha) =>
        Capture(width: width, height: height, deltaSeconds: deltaSeconds, interpolationAlpha: interpolationAlpha, waitForBuild: false);

    /// <inheritdoc cref="CaptureFrame"/>
    /// <remarks>For offline composition. Waits for the emitted program to finish before dressing the frame.</remarks>
    public SdfFrame? CaptureOfflineFrame(uint width, uint height, float deltaSeconds, float interpolationAlpha) =>
        Capture(width: width, height: height, deltaSeconds: deltaSeconds, interpolationAlpha: interpolationAlpha, waitForBuild: true);

    private SdfFrame? Capture(uint width, uint height, float deltaSeconds, float interpolationAlpha, bool waitForBuild) {
        if (!PrepareCapture(interpolationAlpha: interpolationAlpha, rebuilt: out var rebuilt, waitForBuild: waitForBuild)) { return null; }
        PackCapture(rebuilt: rebuilt);
        return FinishCapture(width: width, height: height, deltaSeconds: deltaSeconds, interpolationAlpha: interpolationAlpha);
    }

    /// <summary>Gets whether the composition's dresser fits views again on held content (<see cref="ISdfRefitDresser"/>),
    /// which <see cref="TryRefit"/> needs before anything else.</summary>
    internal bool Refits => (m_dresser is ISdfRefitDresser);
    /// <summary>Returns the views and settings a capture now would give a frame of <paramref name="held"/>'s content, in
    /// place of the capture, when the composition would compose that same content: its dresser fits views again
    /// (<see cref="ISdfRefitDresser"/>), no build is in flight, the held frame carries the program the composition holds,
    /// the table holds every seat and copy, and every emitter, prepared for the frame, writes the revision components the
    /// held program was built from. Prepares every emitter for the frame (<see cref="ISdfSceneEmitter.PrepareFrame"/>), as a
    /// capture does first; a capture that follows a <see langword="false"/> answer prepares them again, which finds them
    /// prepared.</summary>
    /// <param name="held">The frame the residency holds.</param>
    /// <param name="width">The render width, in pixels.</param>
    /// <param name="height">The render height, in pixels.</param>
    /// <param name="views">The views, when this returns <see langword="true"/>.</param>
    /// <param name="settings">The settings, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the held content answers for a capture.</returns>
    internal bool TryRefit(SdfFrame held, uint width, uint height, out IReadOnlyList<SdfViewSnapshot> views, out SdfFrameSettings settings) {
        ArgumentNullException.ThrowIfNull(argument: held);

        views = [];
        settings = held.Settings;
        if (m_disposed || (m_dresser is not ISdfRefitDresser refit) || (m_building is not null) || !m_transformsPacked ||
            (m_program is not { } program) || !ReferenceEquals(objA: program, objB: held.Program)) {
            return false;
        }
        PrepareEmitters();

        var roots = 0;

        for (var index = 0; (index < m_emitters.Count); index++) {
            roots += m_emitters[index].MeshInstances.Count;
        }

        return ((m_seats.End <= m_transforms.Length) && (roots == m_tableRoots) && !CaptureRevisions() &&
            refit.TryRefit(held: held, height: height, settings: out settings, views: out views, width: width));
    }

    // Program adoption and emitter preparation run before a fork. The host may latch shared presentation inputs here.
    internal bool PrepareCapture(float interpolationAlpha, out bool rebuilt) =>
        PrepareCapture(interpolationAlpha: interpolationAlpha, rebuilt: out rebuilt, waitForBuild: false);

    private bool PrepareCapture(float interpolationAlpha, out bool rebuilt, bool waitForBuild) {
        // A disposed composition builds nothing again, whose claim nothing would release, and films nothing.
        if (m_disposed) {
            rebuilt = false;
            return false;
        }
        m_interpolationAlpha = interpolationAlpha;

        // Captured BEFORE the build, deliberately, and into PENDING rather than straight into the built record. Both
        // halves of that are load-bearing, against two different failures:
        //
        //   BEFORE the build — because these are the revisions the program is built FROM. Were an emitter's Emit ever
        //   to bump its own revision inputs mid-build, capturing afterwards would record the post-bump values and
        //   silently absorb a change the built program does not reflect. Capturing first leaves it visible next frame.
        //
        //   Into PENDING — because a build can THROW. Writing the built record up front would leave it claiming the
        //   held program was built from revisions no program was ever built from, and since the compare then sees no
        //   movement, the stale program is held indefinitely: one failed build turns into permanently frozen geometry.
        //   Promotion happens only once AdoptBuild has a successful result, so a
        //   throw leaves the record describing the program actually held and the next frame retries the rebuild.
        //
        // A frame holding the previous program while its successor builds packs only the moved transforms: a slot's owner
        // may differ between the two programs for the frames until the adoption, which repacks the whole table.
        Span<long> marks = stackalloc long[(PrepareSteps.Length + 1)];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        PrepareEmitters();
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        var roots = 0;

        for (var index = 0; (index < m_emitters.Count); index++) { roots += m_emitters[index].MeshInstances.Count; }
        // The emitters' preparation took and gave their seats; the copies' root seats follow the roster, and the table
        // grows past the space's End. A resize allocates a new table with every row in place, so a frame captured before
        // it keeps the one it carries, and the next pack owes the whole new one.
        SeatRoots(copies: roots);
        if (ResizesTable(rows: m_seats.End)) { m_transformsPacked = false; }
        m_tableRoots = roots;
        rebuilt = AdoptBuild(waitForBuild: waitForBuild);
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        var moved = CaptureRevisions();
        var fits = (m_program is not null);

        marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
        // An emission due while an emitter still prepares what it would derive waits for that work, never derives it
        // here: the frame goes on with the program it holds, and an offline capture derives it on its own thread.
        var due = ((m_building is null) && (!fits || moved || (m_segments.SettlingOwner >= 0) || m_segments.MustReseat));
        var preparing = (due && !waitForBuild && !EmittersPrepared());

        if (preparing) {
            PreparingCaptures++;
        } else if (due) {
            var emitted = marks[3];
            var pass = EmitSegments(
                context: new SdfEmitContext(
                    Probe: false,
                    RenderOrigin: Vector3.Zero,
                    ParkPosition: ParkPosition,
                    InterpolationAlpha: interpolationAlpha
                )
            );

            Volatile.Write(location: ref m_emitMilliseconds, value: System.Diagnostics.Stopwatch.GetElapsedTime(startingTimestamp: emitted).TotalMilliseconds);
            var composition = m_segments.Compose();

            if (fits && ReferenceEquals(objA: composition, objB: m_programComposition)) {
                // The components that moved changed no segment: the held program is the one this content calls for.
                StandingEmissions++;
                Array.Copy(
                    sourceArray: m_pendingRevisions,
                    destinationArray: m_builtRevisions,
                    length: m_builtRevisions.Length
                );
            } else {
                if (pass.Whole) { WholeEmissions++; }
                Array.Copy(
                    sourceArray: m_pendingRevisions,
                    destinationArray: m_buildingRevisions,
                    length: m_buildingRevisions.Length
                );
                m_templateLayoutChanged = !TemplateLayoutFits();
                m_buildingEmission = ++Emissions;
                m_buildingComposition = composition;
                m_emittedIncidental = IncidentalOf(composition: composition);
                StartBuild(composition: composition, finishHere: waitForBuild);
                if (waitForBuild) {
                    rebuilt |= AdoptBuild(waitForBuild: true);
                    fits = true;
                }
            }
        }
        marks[4] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: PrepareSteps, source: "Puck.SdfVm", tag: "[sdf.capture] long prepare", countName: "emitters", count: m_emitters.Count);

        // Every slot keeps its row while its owner stands, so the held program reads the table the packs write. Copies name
        // their templates by instance ranges, which an emission may move: keep the previous complete frame until the
        // program holding the new ranges lands.
        if (!fits || (m_building is not null && m_templateLayoutChanged)) {
            Waiting = ((m_program is null) ? (preparing ? PreparingWaiting : FirstProgramWaiting) : LayoutWaiting);
            if (m_program is not null) {
                LayoutWaits++;
                LongestLayoutWait = Math.Max(val1: LongestLayoutWait, val2: ++m_layoutWaitRun);
            }

            return false;
        }
        m_layoutWaitRun = 0;

        Waiting = (!WaitsForBuild ? null : ((m_building is not null) ? LockedWaiting : (preparing ? PreparingWaiting : null)));
        return true;
    }
    // Asks every emitter whether its next emission is prepared (ISdfSceneEmitter.TryPrepareEmission), every one each
    // time, so each starts what it lacks in the same capture.
    private bool EmittersPrepared() {
        var prepared = true;

        for (var index = 0; (index < m_emitters.Count); index++) {
            prepared &= m_emitters[index].TryPrepareEmission();
        }
        return prepared;
    }

    // Prepares every emitter for the frame, in list order, naming each one's time when they run long together.
    private void PrepareEmitters() {
        Span<long> marks = stackalloc long[(m_emitters.Count + 1)];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        for (var index = 0; (index < m_emitters.Count); index++) {
            m_emitters[index].PrepareFrame();
            marks[(index + 1)] = System.Diagnostics.Stopwatch.GetTimestamp();
        }
        LongSteps.Note(marks: marks, steps: m_emitterNames, source: "Puck.SdfVm", tag: "[sdf.capture] long emitters");
    }

    // The steps each capture phase's diagnostic line names, in the order the phase runs them.
    private static readonly string[] PrepareSteps = ["emitters", "adopt", "revisions", "emit"];
    private static readonly string[] PackSteps = ["transforms", "draws"];
    private static readonly string[] FinishSteps = ["dress", "sampled", "pick", "compose"];

    private bool TemplateLayoutFits() {
        var index = 0;
        for (var owner = 0; owner < m_emitters.Count; owner++) {
            var ranges = m_emitters[owner].MeshTemplateRanges;
            for (var i = 0; i < ranges.Count; i++) {
                if (index == m_meshTemplateRanges.Count || m_meshTemplateRanges[index++] != ranges[i]) { return false; }
            }
        }
        return index == m_meshTemplateRanges.Count;
    }

    // Only the source's transform and draw journals and its emitters' own packers run here.
    internal void PackCapture(bool rebuilt) {
        Span<long> marks = stackalloc long[(PackSteps.Length + 1)];

        try {
            marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
            PackTransforms(rebuilt: rebuilt);
            marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
            ComposeMeshDraws();
            marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
            LongSteps.Note(marks: marks, steps: PackSteps, source: "Puck.SdfVm", tag: (rebuilt ? "[sdf.capture] long pack rebuilt" : "[sdf.capture] long pack"));
        } catch {
            m_transformsPacked = false;
            throw;
        }
    }

    // Dresser callbacks can place cameras and windows in the host's graph, so finish on the frame thread.
    internal SdfFrame FinishCapture(uint width, uint height, float deltaSeconds, float interpolationAlpha) {
        Span<long> marks = stackalloc long[(FinishSteps.Length + 1)];

        marks[0] = System.Diagnostics.Stopwatch.GetTimestamp();
        var dressed = m_dresser.Dress(
            deltaSeconds: deltaSeconds,
            height: height,
            interpolationAlpha: interpolationAlpha,
            meshDraws: m_meshDraws.List,
            moved: m_moved,
            program: m_program!,
            transforms: m_transforms,
            width: width
        );

        // The held program's fields as they stand after every emitter's PrepareFrame published this frame's values: a field
        // that moved makes a new set, and the program stands.
        marks[1] = System.Diagnostics.Stopwatch.GetTimestamp();
        m_sampled = SdfSampledSet.Capture(program: m_program!, previous: (m_sampled ?? m_program!.Sampled));
        marks[2] = System.Diagnostics.Stopwatch.GetTimestamp();
        dressed.PickMap = ComposePickMap();
        marks[3] = System.Diagnostics.Stopwatch.GetTimestamp();
        // Every emitter writes its templates into the one composed program, so its ranges are already that program's.
        // Each emitter's forms ride its own slot range of the one table, which its pack placed them in. They describe the
        // emitters' latest emission, so a frame holding the previous program while its successor builds keeps the forms
        // that program was emitted with: the bake must never judge one form by another's groups at the same slots.
        if (m_building is null) {
            m_meshTemplateRanges.Clear();
            for (var owner = 0; owner < m_emitters.Count; owner++) { m_meshTemplateRanges.AddRange(m_emitters[owner].MeshTemplateRanges); }
            m_meshForms.Clear();
            for (var owner = 0; (owner < m_emitters.Count); owner++) { m_meshForms.AddRange(collection: m_emitters[owner].MeshForms); }
            m_incidentalInstances = m_emittedIncidental;
        }
        dressed.Compose(meshAssetSlots: m_meshAssetSlots, meshInstances: m_meshInstances, meshPreviews: m_meshPreviews, meshTemplateRanges: m_meshTemplateRanges, sampled: m_sampled, slotClips: ComposeSlotClips(),
            copyChanges: m_copyChanges.Reader, copyChangesSerial: m_copyChanges.Serial, meshForms: m_meshForms, formBands: ComposeFormBands(), incidentalInstances: m_incidentalInstances);
        dressed.ProgramDelta = (ReferenceEquals(objA: m_programDelta?.To, objB: dressed.Program) ? m_programDelta : null);
        marks[4] = System.Diagnostics.Stopwatch.GetTimestamp();
        LongSteps.Note(marks: marks, steps: FinishSteps, source: "Puck.SdfVm", tag: "[sdf.capture] long finish");
        // The composition's first frame names its emitters, so a composition of no shapes (a far product's, which emits
        // materials and host draws alone) reads as what it is.
        if (Frames == 0) { EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(value: $"[world.render] envelope of {string.Join(separator: '+', values: m_emitters.Select(selector: static emitter => emitter.GetType().Name))}: {m_program!.Instances.Count} instances, {m_program.MaterialCount} materials, {m_program.WordCount} program words, {m_transforms.Length} dynamic slots, {m_meshAssetSlots.Count} geometry assets, {m_meshInstances.Count} rigid copies, {m_meshDraws.List.Draws.Count} host draws"); }
        Frames++;
        return dressed;
    }
}
