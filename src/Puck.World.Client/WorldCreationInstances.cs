using System.Numerics;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.SdfVm.Views;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.Text;
using Puck.World.Authoring;
using Puck.World.Protocol;

namespace Puck.World.Client;

/// <summary>Live creation presentation: articulated instances retain animation state and actual motion-owner transforms; rigid bodies share local geometry assets and own only a root pose. Animated, attached and inhabited placements use the same pose and anchor machinery.</summary>
/// <remarks>Articulated instances allocate their actual root and motion-owner slots. Rigid bodies share local geometry through <see cref="WorldRigidAssets"/>.</remarks>
public sealed partial class WorldCreationInstances : IWorldBodyPoses {

    private const float GroupBoundMargin = 0.4f;

    private Registration?[] m_pool = [];
    private int m_poolCount;
    private readonly Stack<int> m_freeSlots = [];
    private readonly Dictionary<string, int> m_rowSlots = new(StringComparer.Ordinal);

    /// <summary>Returns the pose serial of a body's registration (moved each time a full pack changes one of its slots),
    /// which a rig that reads the body hashes (<see cref="WorldRigReads.Revision"/>).</summary>
    /// <param name="body">The body's population index.</param>
    /// <returns>The serial; zero for a body with no registration.</returns>
    public int PoseSerial(int body) => (FindBody(bodyIndex: body)?.PoseSerial ?? 0);

    /// <summary>Gets the pool's rigid catalogue, whose templates take their slots from <see cref="Seats"/>.</summary>
    public WorldRigidAssets Rigid { get; }

    /// <summary>Gets the seat space the pool takes its dynamic-transform slots from: each registration's, the rigid
    /// catalogue's templates' and the guess layer's rows are seats of it, which an emitter composing the pool hands its
    /// composition (<see cref="ISdfSceneEmitter.Seats"/>). A table the pool packs holds at least
    /// <see cref="SdfSlotSeats.End"/> rows.</summary>
    public SdfSlotSeats Seats { get; }

    // The tags the pool's seats carry (SdfSlotSeats.Take).
    internal const string ArticulatedTag = "articulated";
    internal const string GuessTag = "guess";

    // Whether the pool has packed: its registrations' rows hold their poses only after the first pack.
    private bool m_packed;

    /// <summary>Gets the operator's live shape isolation (<c>view.isolate</c>), which every live <see cref="Emit"/>
    /// applies to its registrations and the boot scene applies to its static placements.</summary>
    public WorldShapeIsolation Isolation { get; } = new();

    /// <summary>Restarts the presentation-only animation state of every registration a body roots, as for a new
    /// occupant: its gait drivers' phases, weights and eased speed, its foot plants and steps, and its root and part
    /// followers seed again from the next frame's pose. Nothing the simulation reads changes. A teleport of the same
    /// occupant otherwise keeps its gait phases, so a scripted motion repeated from one reset pose shows a different
    /// stride; this is the reset that makes the repeat look the same.</summary>
    /// <param name="bodyIndex">The 0-based entity index of the body.</param>
    /// <returns>The number of registrations restarted, zero when the body roots none.</returns>
    public int Reseed(int bodyIndex) {
        if (!TryFindBody(bodyIndex: bodyIndex, live: out var live, poolIndex: out var poolIndex)) {
            return 0;
        }

        live.DriverSeeded = false;
        live.RootEpoch = -1;
        WakeEntry(index: poolIndex);

        return 1;
    }

    // The bounded volumes every live registration's creation authors (CreationDocument.Volumes), rebuilt in
    // PackTransforms only when a volume-bearing registration's membership, seat, isolation or scale moves.
    private readonly List<SdfVolume> m_volumes = new(capacity: SdfProgramBuilder.MaxVolumes);
    private readonly List<object?> m_volumeOwners = new(capacity: SdfProgramBuilder.MaxVolumes);
    private bool m_volumesDirty = true;
    private bool m_hasAnyVolumes;
    private bool[] m_volumeActive = [];
    private float[] m_volumeScale = [];
    private bool[]?[] m_volumeHidden = [];

    /// <summary>Gets a monotonic revision bumped whenever <see cref="Volumes"/> is rebuilt.</summary>
    public long VolumesRevision { get; private set; }
    /// <summary>Gets a monotonic revision bumped whenever <see cref="RigidVolumes"/> is rebuilt.</summary>
    public long RigidVolumesRevision => Rigid.VolumesRevision;
    /// <summary>Gets a monotonic revision bumped whenever pool registrations reconcile or any live registration's
    /// active carry pose frame changes.</summary>
    public long CarryRevision { get; private set; }
    /// <summary>Gets a monotonic revision bumped whenever pool registrations reconcile or any packed transform moves.</summary>
    public long PoseRevision { get; private set; }
    /// <summary>Returns whether the pool holds a live registration (animated or attached) for <paramref name="placementId"/>.</summary>
    public bool HasPlacementRegistration(string placementId) => m_rowSlots.ContainsKey(key: placementId);

    // Latched by Tick, consumed once by the next PackTransforms — the frame delta the pool's root/part followers
    // step by (accumulates across a Tick called more than once before a pack, mirroring the replay clock above).
    private float m_pendingDeltaSeconds;

    /// <summary>One body-rooted creation stamp the frame source requests: a population body index and the creation whose
    /// geometry rides that body's live pose (an inhabited placement's creature, or a crowd body wearing a creation
    /// look).</summary>
    /// <param name="BodyIndex">The population entity index whose interpolated pose roots the stamp.</param>
    /// <param name="Creation">The creation whose geometry the body wears.</param>
    /// <param name="Scale">The uniform render scale (a placement's scale, or a look's scale).</param>
    /// <param name="Look">The look the body wears, whose motion carries the cues, timeline replay, and the root/part
    /// second-order followers (<see cref="WorldLookMotion.Dynamics"/>/<see cref="WorldLookMotion.PartDynamics"/>), and
    /// whose state reads the registration's lease acquires when the body arrives.</param>
    public readonly record struct BodyStamp(int BodyIndex, WorldPrototype Creation, float Scale, WorldLook Look);

    /// <summary>One body a reconcile names, with the stamp it draws now.</summary>
    /// <param name="Body">The population entity index.</param>
    /// <param name="Stamp">The stamp the body draws, or <see langword="null"/> for a body the scene draws no creation for
    /// (it left, wears no creation, or is presented elsewhere).</param>
    public readonly record struct BodyChange(int Body, BodyStamp? Stamp);

    // One live registration: the resolved creation, its root source (a placement row — static or attached — OR a body
    // index), and the replay cursor state.
    private sealed class Registration(CreationRig rig) {
        // The stamp of what the registration emits (EmitSegments), and what it was taken from.
        public uint EmissionStamp;
        public int StampedRootSlot = -1;
        public object? StampedCreation;
        public object? StampedMotion;
        public object? StampedLook;
        public CompiledPlacementFrame StaticFrame;
        // The body-rooted stamp's population index, or null for a row-rooted registration. An ATTACHED row leaves this
        // null deliberately: FindBody keys the one-per-body creation-look registration, and an attached row rides a body
        // WITHOUT owning its look or its part namespace.
        public int? BodyIndex;
        // A body-rooted registration's form (WorldCreationInstances.Forms): one of the creations its body's look can wear,
        // drawn by the bake one an owner. FormNamed says the body's look wears it now (m_bodySlots holds it), Rested that
        // the last pack held it at rest on the root as a form neither named nor drawn, and FormDrawnSeen the drawn flag
        // the pool last acted on. Null for a row-rooted registration. FormLingers says the form, no longer named, is kept
        // drawn while its look's leave effect plays (WorldCreationInstances.Transitions).
        public SdfMeshForm? Form;
        public bool FormNamed;
        public bool FormLingers;
        public bool Rested;
        public bool FormDrawnSeen;
        // FormChosen says a resident set names this form beside the look the body wears, so the pool keeps it resident
        // beside the one it wears (WorldCreationInstances.Forms); LatchedDynamics the dynamics rows its motion was last resolved
        // against, so a reconcile that hands it the same look and rows latches nothing again.
        public bool FormChosen;
        public IReadOnlyList<DynamicsRow>? LatchedDynamics;

        private WorldPickTarget? m_pickTarget;

        // The palette's material ids the latest emission registered (WorldCreationInstances.EmitOne), refilled each
        // emission and replaced only when the palette's length changes.
        public int[] PaletteIds = [];

        public WorldPickTarget PickTarget => m_pickTarget ??= new WorldPickTarget(Placement: Row?.Id, BodyIndex: BodyIndex) { CreationSlots = Slots, Prototype = Creation.Id };

        // The rig the registration was made for: its tables are sized from it, and every pose read goes through it.
        public readonly CreationRig Rig = rig;

        // The registration's motion plan, whose slot count (Slots) is the length of the seat it holds: the rig's shared plan,
        // which a worker derived before the pool admitted the registration (WorldLookCompositions).
        public CreationMotionPlan Motion = CreationMotionPlan.Of(rig: rig);

        // Where the pool's indexes hold the registration (WorldCreationInstances.Index): the body whose change wakes it as an
        // attached entry (-1 for none), and whether it is body-bound, visited every pack, a reader of another body, or a
        // named form with lane pieces.
        public int IndexedCarrier = -1;
        public bool IndexedBound;
        public bool IndexedEveryPack;
        public bool IndexedReads;
        public bool IndexedDetaches;

        public int Slots => Motion.SlotCount;

        // The registration's seat in the pool's articulated region: its first slot, relative to the pool's slot base, and
        // its length, -1 and 0 while it holds none (WorldCreationInstances.SeatPool, the one place that writes them).
        public int SeatStart = -1;
        public int SeatLength;

        // The screen rows this registration last carried, by the authored row (reference), each at the frame it was built for.
        public Dictionary<WorldScreen, WorldScreen>? CarriedScreens;

        public readonly DynamicTransform[] ShapeTransforms = new DynamicTransform[rig.ShapeCount];
        // Which shapes no driver term, part follower or driven parent moves (PackRegistration), and what their
        // ShapeTransforms were last composed from: the root, the scale, the lanes and the frame's pose table. While all
        // four stand, a still shape's composed pose stands too. Valid only while ShapeTransforms hold that composition:
        // anything else that writes them (CarryPose) clears it.
        public readonly bool[] PartStill = new bool[rig.ShapeCount];
        public bool StillPoseValid;
        public Vector3 StillRootPosition;
        public Quaternion StillRootRotation;
        public float StillScale;
        public Vector4 StillLanes;
        public object? StillPoses;

        public DynamicTransform? PackedRoot;

        // Whether the rig reads another body (CreationRigReadKind.Body): its wake hashes that body's pose serial and its
        // pose may read that body's drawn parts, so it is posed after the pack's fork, never inside it. Set with the
        // reader index at each reconcile (IndexBodyReaders).
        public bool ReadsBodies;

        // The registration's reads of the client's state mirror: every lane operand, driver signal and gate, pose and
        // effector reference the look reads, bound to BodyIndex so a $body key names the wearing body. Released when
        // the registration retires, so the mirror stops reading what no body wears any more.
        public readonly WorldStateLease Reads = new();

        private WorldRigReads? m_view;

        // Whether this is a pool's guess layer (WorldCreationInstances.Guess.cs), which no lookup of the pool reaches; only it
        // reads through a guessing view.
        public bool GuessLayer { get; init; }

        // The one view the pose pass reads through: the rig's compiled reads, state cells through Reads.
        public WorldRigReads View => (m_view ??= (GuessLayer ? WorldRigReads.ForGuess(lease: Reads, rig: Rig) : new WorldRigReads(lease: Reads, rig: Rig)));
        // Moves each time a full pack changes a slot, so a registration whose rig reads this body wakes (WorldRigReads.Revision).
        public int PoseSerial;
        // The Stopwatch ticks its latest full pose took, zero before one: the weight the pose fork cuts its partitions by.
        public long PoseTicks;
        // The view's revision at the last full pack, and at this frame's wake test, which tell a wake from a changed read.
        public ulong ReadRevision;
        public ulong WakeRevision;

        public float Clock;
        public required WorldPrototype Creation;
        // The look a body-rooted registration wears, or null for a row-rooted one: with Creation, the document objects
        // whose manifest templates Reads acquires when the body arrives.
        public WorldLook? Look;
        public int FrameCursor;
        // Cue state: the look's cues, each cue's timeline frame (1-based cursor, 0 = unresolved), when each next
        // self-fires on the cue clock, its fire count (the draw's seed), and the cue frame holding now (0 = none).
        public IReadOnlyList<WorldLookCue>? Cues;
        // The look's anonymous render-lane expressions (WorldLookMotion.Lanes), evaluated fresh every frame
        // against live state (WorldLookLaneEvaluator) and written into every dynamic slot this registration owns —
        // null for a row-rooted registration (row placements carry no WorldLookMotion) or an unauthored lane.
        public IReadOnlyList<ExpressionProgram?>? Lanes;

        // Whether the timeline replays on the render clock (an animated row always does; a body look only when its
        // motion says so — a cue-only timeline otherwise rests on frame 0, the live pose).
        public bool Replay = true;
        public int[] CueFrames = [];
        public float[] CueNextSeconds = [];
        public uint[] CueFires = [];

        public float CueClock;
        public int CueFrame;
        public float CueHoldUntil;

        // Pose state: each authored pose's timeline frame (1-based, 0 = unresolved) and state reference, and the pose
        // frame holding now (0 = none), re-read from the live state every PackTransforms.
        public int[] PoseFrames = [];
        public string[] PoseReferences = [];

        public int PoseFrame;

        // The cursor the frame reads: a holding pose overrides a firing cue, which overrides the replay cursor.
        public int EffectiveCursor => ((PoseFrame > 0) ? PoseFrame : ((CueFrame > 0) ? CueFrame : FrameCursor));

        // Memoized per-frame shape-id → pose index (a pure derivation of the immutable document).
        public Dictionary<int, FrameTransformDocument>?[] FramePoses = [];

        // The last text-run layout EmitOne computed for this registration's creation, and the scale it was computed
        // at (see ResolveTextLayouts) — null until the first hasText call. A creation-content change never reuses
        // this: Reconcile swaps in a brand-new Registration rather than mutating this one when the content hash
        // moves, so a stale layout can never survive onto different text.
        public TextLayoutResult[]? CachedTextLayouts;
        public float CachedTextLayoutScale;
        // The catalog the cached layouts' glyph bounds/UVs were resolved against: a definition.Text delivery packs a
        // new catalog while the creation hash (and so this Registration) survives, and a layout against the old
        // atlas must not be served against the new one.
        public object? CachedTextLayoutCatalog;
        public required AuthoredPartTable Parts;
        // The row-rooted placement (an ANIMATED or an ATTACHED one), or null for a body-rooted stamp.
        public WorldPlacement? Row;

        public float Scale = 1f;

        // The creation's mesh (WorldPrototype.Mesh) and the engine material its palette entry registered as, set by
        // each live EmitOne; PackTransforms poses it at the registration's root. Null for a creation without a mesh.
        public SdfMesh? Mesh;
        public int MeshMaterial;
        // The shapes the isolation hid when EmitOne last emitted this registration, null for none: PackTransforms drops
        // the volumes parented to them, so the volumes match the program the frame draws.
        public bool[]? Hidden;
        // The root position/orientation followers — set only for a body-rooted registration whose look names a root
        // Motion.Dynamics row (see ApplyMotion; a row-rooted registration never has this true). FollowedPosition/
        // FollowedOrientation are the values PackTransforms actually rendered this frame: the followers step at most
        // once per frame, there, so TryBodyPartAuthoredPose/TryLivePlacementPose read the latch instead of re-stepping.
        public bool HasRootDynamics;

        // The body's IWorldStampSource.PoseEpoch/EntityAddress this registration's followers last seeded against — -1/
        // default before the first pack. PackTransforms reseeds both root followers (and every part follower riding
        // this root) whenever either moves past this: PoseEpoch for a teleport or an over-threshold correction,
        // EntityAddress for a body index reused by a different inhabitant (a distinct address, even at the SAME
        // index and creation hash, so a same-content edit never inherits a stale follower position across it).
        public int RootEpoch = -1;
        // The body's IWorldStampSource.Carries count this registration's world-space state was last carried to; an
        // in-place crossing past it carries the state on (PackRegistration) instead of reseeding it.
        public int RootCarryEpoch = -1;
        // The creation's reach from its root (CreationGeometry.Reach), measured on the first pack that needs it; -1
        // before.
        public float Reach = -1f;

        // Each shape's reach about its own slot, in creation units, or -1 for a cutter (WorldCreationInstances.PartSpheres); null
        // before the first pack that needs it.
        public float[]? ShapeReaches;
        // The world.rates hold of a body's pose (WorldCreationInstances.Rates): the seconds the frames that held it carried its
        // pose past, which its next full pack advances its drivers, effectors and part followers by, and whether a held
        // frame owes that pack whatever wakes the registration.
        public float RateSeconds;
        public bool RateOwed;
        // What a pack that does not visit the registration leaves to its next visit (WorldCreationInstances.Awake): the
        // pool clock its replay cursor and cue clock stand at (negative before its first visit), the pool clock its held
        // seconds are counted to, the pool clock its next cursor or cue change is scheduled for (infinity for none), the
        // packs that last visited it and last posed it in full, and the door clip its last visit found.
        public double ClockStamp = -1d;
        public double RateStamp;
        public double DeadlineDue = double.PositiveInfinity;
        public long VisitPack = -1L;
        public long PosedPack = -1L;
        public SdfSlotClip? Clip;

        // The slowest tier the body was rated at since its last full pack, the tier its next interval is recorded under.
        public int RateSlowest = SdfUpdateRateTiers.EveryFrameHertz;
        // The tier the body's phase within its period was chosen at (every frame while unchosen), and the seconds its hold
        // decisions count ahead of its held seconds until its next full pack, so the bodies that take a tier together
        // spread their packs over the period's frames (WorldCreationInstances.Rates).
        public int RatePhaseHertz = SdfUpdateRateTiers.EveryFrameHertz;

        public float RateLead;

        // The pack whose rate decision RateHertz and RatePixelsPerMetre hold (WorldCreationInstances.RateOf), and the name
        // world.rates lists the registration by, made on its first reading.
        public long RatePack = -1L;
        public int RateHertz = SdfUpdateRateTiers.EveryFrameHertz;

        public float RatePixelsPerMetre;
        public string? RateName;

        // The measured part speed relative to the root, in creation units a second (infinity until measured): a reducing
        // placed creation's fastest any interval showed, a body's over its latest interval between full packs; and each
        // shape's root-relative pose at its last full pack, which the next one measures against
        // (WorldCreationInstances.MeasurePartSpeed).
        public float PartSpeed = float.PositiveInfinity;
        // A body's motion (WorldCreationInstances.Rates): the digest of the inputs its pose reads besides its root, as
        // this frame's wake read it; its root target and that digest at its last full pack; whether they differ now
        // (Moving) and whether they differed over the interval its last full pack closed (MovedLast); and the fastest part
        // speed measured since it started moving.
        public ulong InputVersion;
        public ulong PackedInputVersion;
        public Vector3 PackedRootTarget;
        public Quaternion PackedRootTurn;
        public bool Moving;
        public bool MovedLast;
        public float MovingPartSpeed;
        public Vector3[] PartLocalPositions = [];
        public Quaternion[] PartLocalOrientations = [];
        // The pack count when something outside the pack last read one of the body's parts (NotePoseRead), and the
        // farthest, in creation units, any full pack has posed one of its parts' geometry from its root.
        public long PoseReadPack = (long.MinValue / 2);

        public float MotionReach;
        // The per-driver animation state of this registration, advanced once per PackTransforms by
        // WorldGaitDrivers. A placement without a body reads its root pose and world state with no body facts;
        // time and ungated/state-driven swings work there too.
        public bool DriverSeeded;
        public WorldGaitDrivers.Activity DriverActivity;

        public float PackedSize = 1f;

        public WorldEntityAddress DriverAddress;
        public Vector3 DriverPosition;
        public WorldBodyTravel? DriverTravel;

        public Quaternion DriverOrientation = Quaternion.Identity;

        public float DriverSpeed;

        public readonly float[] DriverPhase = new float[rig.Drivers.Count];
        public readonly float[] DriverWeight = new float[rig.Drivers.Count];
        // Whether each driver read the presenting seat's guess on its lead in place of its cell at the last advance.
        public readonly bool[] DriverLed = new bool[rig.Drivers.Count];
        public readonly WorldGaitKinematics Kinematics = new();

        public WorldEntityAddress RootAddress;
        public SecondOrderResponse RootResponse;
        public SecondOrderFollower3 RootPositionFollower;
        public SecondOrderFollower4 RootOrientationFollower;
        public Vector3 FollowedPosition;

        public Quaternion FollowedOrientation = Quaternion.Identity;
        // Per-shape-slot part position followers, resolved from the look's PartDynamics map through Parts —
        // indexed by shape slot (the same index PackTransforms's per-shape loop and Parts.TryResolve's
        // transformSlot use), sized once to the document's shape count.
        public readonly bool[] PartFollows = new bool[rig.ShapeCount];
        // The rigid delta each shape's animation produced this frame, kept so a later shape naming it as `parent`
        // rides it and a pose read (LatchedShapePose) answers with what was drawn; PartParent is the resolved parent
        // index per shape (−1 = the root), filled on first pack. The rotations start at identity, so a read before the
        // first pack answers the rest pose.
        public readonly Quaternion[] PartDeltaRotation = Enumerable.Repeat(
            count: rig.ShapeCount,
            element: Quaternion.Identity
        ).ToArray();
        public readonly Vector3[] PartDeltaTranslation = new Vector3[rig.ShapeCount];
        public readonly int[] PartParent = new int[rig.ShapeCount];

        public bool PartParentsResolved;

        // Each shape's OWN delta before the parent chain — kept because an effector folds its correction into a
        // bone's own delta and the whole chain then re-chains off these.
        public readonly Quaternion[] PartOwnRotation = new Quaternion[rig.ShapeCount];
        public readonly Vector3[] PartOwnTranslation = new Vector3[rig.ShapeCount];
        // The per-effector solve state, one entry an effector of the rig (whose bones and tip it resolved): each
        // effector's eased gate weight and its plant latch.
        public readonly float[] EffectorWeight = new float[rig.Effectors.Count];
        public readonly bool[] EffectorPlanted = new bool[rig.Effectors.Count];
        public readonly Vector3[] EffectorPlantTarget = new Vector3[rig.Effectors.Count];
        public readonly Vector3[] EffectorPlantNormal = new Vector3[rig.Effectors.Count];
        // The world point and contact normal each effector resolved this frame, and the share of the tip's tilt its
        // align took out, latched purely so `body.rig` can echo the decision the solve acted on; a frame that resolved
        // nothing leaves EffectorHasTarget false.
        public readonly Vector3[] EffectorTarget = new Vector3[rig.Effectors.Count];
        public readonly Vector3[] EffectorNormal = new Vector3[rig.Effectors.Count];
        public readonly float[] EffectorAlign = new float[rig.Effectors.Count];
        public readonly bool[] EffectorHasTarget = new bool[rig.Effectors.Count];
        // Each effector's held surface-probe answer, which its next question reuses where WorldSurfaceQuery.Covers holds.
        public readonly WorldFieldAnswer<WorldSurfaceQuery, WorldSurfaceAnswer>[] EffectorProbe = new WorldFieldAnswer<WorldSurfaceQuery, WorldSurfaceAnswer>[rig.Effectors.Count];
        // A resting plant's step (CreationReplantDocument): whether the tip is mid-step, the latched point it left,
        // the point it is heading for and that point's contact normal, and how far through the step it is, in [0, 1].
        public readonly bool[] EffectorStepping = new bool[rig.Effectors.Count];
        public readonly Vector3[] EffectorStepFrom = new Vector3[rig.Effectors.Count];
        public readonly Vector3[] EffectorStepTo = new Vector3[rig.Effectors.Count];
        public readonly Vector3[] EffectorStepToNormal = new Vector3[rig.Effectors.Count];
        public readonly float[] EffectorStepProgress = new float[rig.Effectors.Count];
        // Who each effector's target was when it last acted (WorldCreationInstances.TargetIdentity); a change releases its
        // latch. The last goal each drew and its normal, in the creation's own frame, which a frame with no target
        // solves toward while the weight eases out, and whether one was drawn. The weight each last applied (eased
        // level times authored weight times layer share), and its error on the final pose (NaN with no target).
        public readonly EffectorTargetIdentity[] EffectorIdentity = new EffectorTargetIdentity[rig.Effectors.Count];
        public readonly Vector3[] EffectorGoal = new Vector3[rig.Effectors.Count];
        public readonly Vector3[] EffectorGoalNormal = new Vector3[rig.Effectors.Count];
        public readonly bool[] EffectorHasGoal = new bool[rig.Effectors.Count];
        public readonly float[] EffectorApplied = new float[rig.Effectors.Count];
        public readonly float[] EffectorError = Enumerable.Repeat(count: rig.Effectors.Count, element: float.NaN).ToArray();

        public readonly SecondOrderResponse[] PartResponse = new SecondOrderResponse[rig.ShapeCount];
        public readonly SecondOrderFollower3[] PartFollower = new SecondOrderFollower3[rig.ShapeCount];
    }

    /// <summary>Gets the number of pool entries, live or free, that <see cref="SlotsAt"/> and
    /// <see cref="TryRegistrationSlots"/> accept.</summary>
    public int RegistrationCount => m_poolCount;

    /// <summary>Returns the dynamic-transform slots the registration at a pool index holds.</summary>
    /// <param name="index">The pool index, below <see cref="RegistrationCount"/>.</param>
    /// <returns>The registration's slot count, zero for a free entry.</returns>
    public int SlotsAt(int index) => (m_pool[index]?.Slots ?? 0);

    // The registrations' seats (SdfSlotSeats). Each pool registration holds a seat of exactly its Slots from the
    // reconcile that admits it to the one that releases it or changes its slot count, so a registration coming, going or
    // resizing moves no other owner's slots, the pool's or any other emitter's.
    //
    // The invariant: after every reconcile, each live pool registration's seat is SeatLength == Slots slots at SeatStart,
    // and no two seats overlap. What enforces it: SeatPool, the last step of every reconcile, over m_seatOwed, which Place
    // (the one door a registration enters m_pool by) and Wear (the one door that hands a pooled registration another
    // motion plan, through LatchLook) write; Unseat, which Vacate (the one door a registration leaves m_pool by) calls; the
    // space, which hands out no row twice. Every row a seat given back held reads parked from the first pack after, before
    // any registration writes its own seat (SdfSlotSeats.ParkUnheld, which the composition and PackTransforms call first).

    // The pool indices whose registration may hold no seat, or one its slot count no longer matches.
    private readonly List<int> m_seatOwed = [];

    // The first row of the seat the registration at a pool index holds; zero for a free entry, which holds none.
    private int SeatOf(int index) => (m_pool[index]?.SeatStart ?? 0);
    // Gives a registration's seat back as it leaves the pool.
    private void Unseat(Registration live) {
        if (live.SeatStart < 0) {
            return;
        }

        Seats.Give(start: live.SeatStart);
        live.SeatStart = -1;
        live.SeatLength = 0;
    }
    // Seats every owed registration that holds none, or one its slot count no longer matches: those that resized give
    // their seats up first, then every seatless one takes the lowest free run that holds it, in pool order. A registration
    // that takes a new seat packs again in full on its next visit, as one new to its entry does.
    private void SeatPool() {
        if (m_seatOwed.Count == 0) {
            return;
        }

        m_seatOwed.Sort();
        foreach (var index in m_seatOwed) {
            if ((m_pool[index] is { SeatStart: >= 0 } live) && (live.SeatLength != live.Slots)) {
                Unseat(live: live);
            }
        }
        foreach (var index in m_seatOwed) {
            if (m_pool[index] is not { SeatStart: < 0 } live) {
                continue;
            }

            live.SeatStart = Seats.Take(count: live.Slots, tag: ArticulatedTag);
            live.SeatLength = live.Slots;
            m_packedRegistrations[index] = null;
            m_formRangesDirty = true;
        }
        m_seatOwed.Clear();
    }

    // Puts a registration in a free pool entry: it owes a seat, its volumes count, the indexes hold it and the next pack
    // visits it.
    private void Place(int index, Registration live) {
        m_pool[index] = live;
        m_seatOwed.Add(item: index);
        CountVolumes(live: live, sign: 1);
        Index(index: index, live: live);
        WakeEntry(index: index);
    }
    // Takes the registration out of a pool entry, which stays taken: the indexes, the held cells, the state watch, the
    // clipped set and the mesh draws let it go, its reads and its seat are given back, and the next pack visits the entry,
    // which vacates the slots it left (or poses the entry's next registration).
    private void Vacate(int index) {
        if (m_pool[index] is not { } live) {
            return;
        }

        Unindex(live: live, index: index);
        CountVolumes(live: live, sign: -1);
        Unhold(index: index);
        m_stateWatch.Forget(holder: index);
        if (m_clipped.Remove(item: index)) { m_clipsChanged = true; }
        SetMeshDraw(draw: null, index: index);
        live.Reads.Release();
        Unseat(live: live);
        m_pool[index] = null;
        WakeEntry(index: index);
    }

    // The live registrations whose creation authors volumes.
    private int m_volumeHolders;

    // Counts a registration's volumes in or out of the pool's.
    private void CountVolumes(Registration live, int sign) {
        if (live.Creation.EngineDocument.Volumes is not { Count: > 0 }) {
            return;
        }

        var had = m_hasAnyVolumes;

        m_volumeHolders += sign;
        m_hasAnyVolumes = (m_volumeHolders > 0);
        if (m_hasAnyVolumes && !had) {
            // The flags were kept only while some registration had volumes, so they start again.
            Array.Clear(array: m_volumeActive);
        }
        m_volumesDirty = true;
    }

    // The Registration-cached text layout for hasText's (document, scale): a cache hit when the last layout this
    // registration computed still matches the scale being rendered this call, a fresh CreationStampEmitter.LayoutTextRuns
    // otherwise (also the first call — CachedTextLayouts starts null on every freshly registered/recreated instance).
    private static TextLayoutResult[] ResolveTextLayouts(PackedFontAtlasCatalog catalog, Registration live, CreationDocument document, float scale) {
        if (
            (live.CachedTextLayouts is { } cached) &&
            (live.CachedTextLayoutScale == scale) &&
            ReferenceEquals(
                objA: live.CachedTextLayoutCatalog,
                objB: catalog
            )
        ) {
            return cached;
        }

        var layouts = CreationStampEmitter.LayoutTextRuns(
            document: document,
            fontFor: catalog.Resolve,
            scale: scale
        );

        live.CachedTextLayouts = layouts;
        live.CachedTextLayoutScale = scale;
        live.CachedTextLayoutCatalog = catalog;

        return layouts;
    }

    // A pooled shape's frame for ShapeEmission. Every slot holds the rigid delta its motion imparts to creation space
    // (PackTransforms), and the bake reads it at identity, so a chain starts under the slot that moves the shape (a
    // trim's reference under its own) and then takes the shape's rest pose, in creation units; the slot's pose carries
    // the registration's scale. A relief samples the shape's rigid frame the same way.
    private readonly struct PoolShapeFrame(int slot, int rootSlot, CreationMotionPlan motion, int[] paletteIds) : IShapeEmissionFrame {
        public float FacetScale => 1f;

        public SdfProgramBuilder Prefix(SdfProgramBuilder builder) => builder.ResetPoint().TransformDynamic(slot: slot);
        public SdfProgramBuilder PrefixOf(SdfProgramBuilder builder, int shapeIndex) => builder.ResetPoint().TransformDynamic(slot: (rootSlot + motion.ShapeSlots[shapeIndex]));
        public SdfProgramBuilder Relief(SdfProgramBuilder builder, ShapeDocument shape) => Prefix(builder: builder).Translate(offset: shape.Position).Rotate(rotation: shape.Rotation);
        public int MaterialOf(ShapeDocument shape, int paletteSlot) => paletteIds[(paletteSlot % paletteIds.Length)];
        // A pooled shape rides its slot, so its face has no fixed world pose: it declares none.
        public void EmitterFace(SdfProgramBuilder builder, ShapeDocument shape, int material) { }
    }

    private Registration? FindBody(int bodyIndex) =>
        TryFindBody(bodyIndex, out _, out var live) ? live : null;
    private bool TryFindRow(string id, out int poolIndex, out Registration live) {
        if (m_rowSlots.TryGetValue(key: id, value: out poolIndex)) {
            live = m_pool[poolIndex]!;

            return true;
        }

        poolIndex = -1;
        live = null!;

        return false;
    }
    // The memoized shape-id → pose index for one frame cursor (null at cursor 0 — the rest pose).
    private static Dictionary<int, FrameTransformDocument>? FramePoses(Registration live, int frameCursor) {
        if (
            (frameCursor <= 0) ||
            (live.Creation.EngineDocument.Frames is not { Count: > 0 } frames) ||
            (frameCursor > frames.Count)
        ) {
            return null;
        }

        if (live.FramePoses[frameCursor] is { } cached) {
            return cached;
        }

        var frame = frames[(frameCursor - 1)];
        var poses = new Dictionary<int, FrameTransformDocument>(capacity: frame.Transforms.Count);

        foreach (var pose in frame.Transforms) {
            poses[pose.Id] = pose;
        }

        live.FramePoses[frameCursor] = poses;

        return poses;
    }
    private int FreeSlot() {
        if (m_freeSlots.TryPop(out var slot)) { return slot; }
        var required = checked(m_poolCount + 1);
        if (required > m_pool.Length) {
            var capacity = ArrayCapacity.Grown(m_poolCount, required);
            Array.Resize(ref m_packedRegistrations, capacity);
            Array.Resize(ref m_meshDraws, capacity);
            Array.Resize(ref m_meshDrawAt, capacity);
            Array.Resize(ref m_heldCell, capacity);
            Array.Resize(ref m_heldAt, capacity);
            m_owners.EnsureCapacity(capacity);
            Array.Resize(ref m_pool, capacity);
        }
        return m_poolCount++;
    }
    private static bool GroupNeedsScope(IReadOnlyList<ShapeDocument> shapes, int groupId, int fromIndex) {
        for (var member = fromIndex; (member < shapes.Count); member++) {
            var shape = shapes[member];

            // A warp or relief member taxes every march in the frame unless its chain sits inside a scope, whose pop
            // clamps the group's own 1/L onto its candidate instead (SdfProgram.AnalyzeLipschitz).
            if (
                ((shape.Group ?? 0) == groupId) &&
                (((shape.Blend ?? SdfBlendOp.Union) != SdfBlendOp.Union) || ((shape.Onion ?? 0f) != 0f) || ((shape.Dilate ?? 0f) != 0f) || (shape.Flare is not null) || (shape.Shear is not null) || (shape.Bumps is { Count: > 0 }) || (shape.Erode is not null) || (shape.Cells is not null))
            ) {
                return true;
            }
        }

        return false;
    }
    // Whether a placement row renders through THIS pool rather than as a static stamp: an animated creation (a replayed
    // timeline), an attached row (a live body root) or a turning row (a root state turns). The exact complement of
    // WorldPlacementStamper.IsStaticStamp for a non-inhabited row — an inhabited row roots through the body-stamp census
    // instead.
    private static bool PoolRooted(WorldPlacement row, WorldPrototype creation) =>
        ((row.Inhabit is null) && (WorldPlacementStamper.IsAnimated(creation: creation) || row.MovesRoot));
    // Whether the pool registers a row: one it roots that the rigid catalog does not copy. A responding row riding a body
    // is a rigid copy there (WorldRigidAssets.ReconcileStatic, which a reconcile runs first), so its responses swap a
    // template rather than recreating a registration and composing the program again.
    private bool PoolOwns(WorldPlacement row, WorldPrototype creation) => (PoolRooted(row: row, creation: creation) && !Rigid.ContainsPlacement(placement: row));
    private static Registration RegisterBody(BodyStamp stamp, bool guessLayer = false) {
        var registration = new Registration(rig: stamp.Creation.Rig) {
            BodyIndex = stamp.BodyIndex,
            GuessLayer = guessLayer,
            Creation = stamp.Creation,
            Parts = CreationPartCompiler.Compile(document: stamp.Creation.Document),
            Scale = stamp.Scale,
            FramePoses = new Dictionary<int, FrameTransformDocument>?[((stamp.Creation.Document.Frames?.Count ?? 0) + 1)],
        };

        LatchLook(
            live: registration,
            stamp: stamp
        );

        return registration;
    }
    // Latches what a body-rooted registration reads from its look: the lanes, the replay switch, the poses' frames and
    // references, and the cues. Called on registration and again on every same-content update, so a live look edit (a
    // retuned lane, a new pose) applies on the next frame; the cue clocks restart only when the cues themselves change.
    private static void LatchLook(Registration live, BodyStamp stamp) {
        var motion = stamp.Look.Motion;

        live.Motion = CreationMotionPlan.Of(rig: live.Rig.Follow(partDynamics: motion.PartDynamics));
        var frames = (stamp.Creation.Document.Frames ?? []);

        live.Look = stamp.Look;
        live.Replay = motion.ReplayFrames;
        live.Lanes = motion.Lanes;

        if (motion.Poses is { Count: > 0 } poses) {
            ResolvePoses(
                frames: frames,
                poses: poses,
                references: out live.PoseReferences,
                timelineFrames: out live.PoseFrames
            );
        } else {
            live.PoseReferences = [];
            live.PoseFrames = [];
        }

        if (
            (live.CueFrames.Length > 0) &&
            ReferenceEquals(
            objA: live.Cues,
            objB: motion.Cues
        )
        ) {
            return;
        }

        live.Cues = motion.Cues;

        var cues = (motion.Cues ?? []);

        live.CueFrames = new int[cues.Count];
        live.CueNextSeconds = new float[cues.Count];
        live.CueFires = new uint[cues.Count];

        for (var index = 0; (index < cues.Count); index++) {
            for (var frame = 0; (frame < frames.Count); frame++) {
                if (string.Equals(a: frames[frame]?.Name, b: cues[index].Frame, comparisonType: StringComparison.Ordinal)) {
                    live.CueFrames[index] = (frame + 1);

                    break;
                }
            }

            live.CueNextSeconds[index] = CueRest(
                cue: cues[index],
                fires: 0,
                seed: ((uint)stamp.BodyIndex)
            );
        }
    }
    // Resolves a body-rooted registration's follower response state from its look's Motion against the definition's
    // declared dynamics rows: HasRootDynamics/RootResponse from Motion.Dynamics, and PartFollows/PartResponse from
    // Motion.PartDynamics resolved through Parts. A row-rooted registration never calls this (Row-rooted rows carry
    // no WorldLookMotion), so HasRootDynamics/PartFollows stay at their all-false default for every animated/attached
    // placement. A dangling row or part id here — never authored, since the validator refuses one at document scope —
    // simply carries no follower for that entry, mirroring the camera compiler's own dangling-op rule. Called on
    // every Reconcile (both the same-content-edit branch and right after a fresh RegisterBody), so a live dynamics-
    // row retune takes effect on the same rebuild while every follower's Value/Velocity/Seeded state survives.
    private static void ApplyMotion(Registration live, WorldLookMotion motion, IReadOnlyList<DynamicsRow> dynamics) {
        live.HasRootDynamics = WorldDynamicsResponse.TryResolveResponse(
            name: motion.Dynamics,
            response: out live.RootResponse,
            rows: dynamics
        );

        Array.Clear(array: live.PartFollows);

        if (motion.PartDynamics is not { Count: > 0 } partDynamics) {
            return;
        }

        foreach (var (partId, rowName) in partDynamics) {
            if (
                !live.Parts.TryResolve(
                partId: partId,
                transformSlot: out var shapeSlot
            ) ||
                (((uint)shapeSlot) >= ((uint)live.PartFollows.Length)) ||
                !WorldDynamicsResponse.TryResolveResponse(
                name: rowName,
                response: out var response,
                rows: dynamics
            )
            ) {
                continue;
            }

            live.PartFollows[shapeSlot] = true;
            live.PartResponse[shapeSlot] = response;
        }
    }
    // Steps a body-rooted registration's root followers once (position and, hemisphere-matched, orientation) and
    // latches the result into FollowedPosition/FollowedOrientation for every other reader this frame.
    private static void StepRootFollower(Registration live, float deltaSeconds, Vector3 targetPosition, Quaternion targetRotation) {
        (live.FollowedPosition, live.FollowedOrientation) = SecondOrderPoseFollower.StepPose(
            deltaSeconds: deltaSeconds,
            orientation: ref live.RootOrientationFollower,
            position: ref live.RootPositionFollower,
            response: in live.RootResponse,
            targetOrientation: targetRotation,
            targetPosition: targetPosition
        );
    }
    // Steps one part's position follower once, in place, and returns the eased world position.
    private static Vector3 StepPartFollower(Registration live, int shapeSlot, float deltaSeconds, Vector3 target) => live.PartFollower[shapeSlot].Step(
        response: in live.PartResponse[shapeSlot],
        deltaSeconds: deltaSeconds,
        target: target
    );
    // The root pose FollowedRootPose falls back to before the first PackTransforms has ever latched one, or for a
    // registration whose root has no dynamics — the un-followed RootPose, bit for bit.
    private static (Vector3 Position, Quaternion Rotation, float Scale) FollowedRootPose(Registration live, IWorldStampSource client) {
        if (live.PackedRoot is { } packed) { return (packed.Position, packed.Orientation, packed.Scale); }
        var (position, rotation, scale) = RootPose(
            client: client,
            live: live
        );

        if (!live.HasRootDynamics) {
            return (position, rotation, scale);
        }

        return (
            (live.RootPositionFollower.Seeded ? live.FollowedPosition : position),
            (live.RootOrientationFollower.Seeded ? live.FollowedOrientation : rotation),
            scale
        );
    }
    // The rest before a cue's next self-fire: a uniform draw in min..max keyed by (body, fire count) — the same body
    // blinks the same way on every run, and no two bodies in step (each body is its own stream). Infinity for a
    // demand-only cue.
    private static float CueRest(WorldLookCue cue, uint fires, uint seed) {
        if ((cue.MinSeconds is not { } min) || (cue.MaxSeconds is not { } max)) {
            return float.PositiveInfinity;
        }

        var rng = Pcg32XshRr.Create(
            state: fires,
            stream: seed
        );
        var unit = ((float)((double)rng.NextUnitFraction32()));

        return (min + ((max - min) * unit));
    }

    /// <summary>Fires one of a body look's cues now — the door a driver (a face probe reading the player's camera, a
    /// dialogue line) blinks or mouths the avatar through; the cue's self-fire interval re-arms from this fire.</summary>
    /// <param name="bodyIndex">The population entity index.</param>
    /// <param name="frame">The cue's frame name.</param>
    /// <returns><see langword="true"/> when the body wears a creation look with such a cue.</returns>
    public bool TriggerCue(int bodyIndex, string frame) {
        if (!TryFindBody(bodyIndex: bodyIndex, live: out var live, poolIndex: out var poolIndex) || (live.Cues is not { } cues)) {
            return false;
        }

        for (var index = 0; (index < cues.Count); index++) {
            if (!string.Equals(a: cues[index].Frame, b: frame, comparisonType: StringComparison.Ordinal)) {
                continue;
            }

            // The cue holds from the registration's own cue clock, which a sleeping registration has not advanced.
            AdvanceClock(live: live);
            FireCue(index: index, live: live);
            WakeEntry(index: poolIndex);

            return true;
        }

        return false;
    }

    internal void PresentCues(Puck.World.Protocol.WorldPresentationCueFeed feed, IWorldStampSource source) {
        while (feed.TryTake(out var tick)) {
            foreach (var delivered in tick.Cues) {
                var cue = delivered.Cue;
                if (cue.Body is { } body && source.IsActive(body) && source.EntityAddress(body).Generation == cue.Generation) {
                    TriggerCue(body, cue.Name);
                }
            }
        }
    }

    private static void FireCue(Registration live, int index) {
        var cue = live.Cues![index];

        live.CueFrame = live.CueFrames[index];
        live.CueHoldUntil = (live.CueClock + cue.HoldSeconds);
        live.CueFires[index]++;
        live.CueNextSeconds[index] = (live.CueHoldUntil + CueRest(
            cue: cue,
            fires: live.CueFires[index],
            seed: ((uint)(live.BodyIndex ?? 0))
        ));
    }
    private static Registration RegisterRow(WorldPlacement row, WorldPrototype creation, CompiledPlacementFrame frame) => new(rig: creation.Rig) {
        Row = row,
        Creation = creation,
        Parts = CreationPartCompiler.Compile(document: creation.Document),
        Scale = frame.Scale,
        StaticFrame = frame,
        FramePoses = new Dictionary<int, FrameTransformDocument>?[((creation.Document.Frames?.Count ?? 0) + 1)],
    };
    // The root pose of a live registration: a body-rooted stamp reads the client's interpolated body pose; an ATTACHED
    // row reads that same pose composed with its authored local offset/yaw; an animated placement reads its static
    // stamped transform.
    private static (Vector3 Position, Quaternion Rotation, float Scale) RootPose(Registration live, IWorldStampSource client) {
        if (live.BodyIndex is { } bodyIndex) {
            return (client.Position(index: bodyIndex), client.Orientation(index: bodyIndex), live.Scale);
        }

        var row = live.Row!;

        // A shift is read through the registration's own lease, so the pool's state watch wakes the row when a cell it
        // reads moves (WorldCreationInstances.Awake); a turn moves with the presented clock, so its row is visited every pack.
        if (row.Shift is not null) { live.Reads.Bind(bodyIndex: -1, mirror: client.StateMirror); }

        var (position, orientation) = WorldTurnedPose.Root(orientation: live.StaticFrame.Rotation, position: live.StaticFrame.Position, reads: live.Reads, row: row, source: client);

        return (position, orientation, ((row.Attach is null) ? live.StaticFrame.Scale : row.Scale));
    }
    private bool TryFindBody(int bodyIndex, out int poolIndex, out Registration live) {
        if ((uint)bodyIndex < (uint)m_bodySlots.Length && m_bodySlots[bodyIndex] is var entry and > 0) {
            poolIndex = entry - 1;
            live = m_pool[poolIndex]!;
            return true;
        }
        poolIndex = -1;
        live = null!;

        return false;
    }

    /// <summary>Returns whether the next emission of the catalogue's static templates (<see cref="Rigid"/>) derives
    /// nothing on the emitting thread, with this pool's isolation, otherwise starting their preparation on
    /// <see cref="Jobs"/> (<see cref="WorldRigidAssets.TryPrepareStatic"/>).</summary>
    /// <param name="textCatalog">The font catalog the emission letters creations from, as <see cref="Emit"/> takes it.</param>
    /// <returns>Whether the next emission is prepared.</returns>
    public bool TryPrepareStatic(PackedFontAtlasCatalog? textCatalog) => Rigid.TryPrepareStatic(isolation: Isolation, jobs: Jobs, text: textCatalog);
    /// <summary>Emits registered geometry: each live palette, ungrouped shapes as per-slot dynamic instances, and
    /// blend groups as bounded scoped instances. Rigid groups use a traveling member bound; other groups retain
    /// the creation-root envelope. Unused registrations and shape slots emit no instances;
    /// dynamic-transform addresses remain fixed.</summary>
    /// <param name="builder">The program builder.</param>
    /// <param name="colors">The colors the build bakes, which a registration's state-bound palette color resolves
    /// through.</param>
    /// <param name="textCatalog">The world's packed font catalog, or <see langword="null"/> when none is resolved (a
    /// remote projection) — a registration's text runs are then omitted, exactly as the static stamper omits
    /// them.</param>
    /// <param name="picks">The presentation identity table populated alongside live emission, or null.</param>
    /// <param name="screens">The world's screen rows, whose carried screens a body's look shows on its box
    /// (<see cref="TryCarriedScreen"/>), or <see langword="null"/> for none.</param>
    public void Emit(SdfProgramBuilder builder, WorldBakedColors colors, PackedFontAtlasCatalog? textCatalog = null, WorldPickMapBuilder? picks = null, IReadOnlyList<WorldScreen>? screens = null) {
        ArgumentNullException.ThrowIfNull(argument: colors);

        for (var index = 0; (index < m_poolCount); index++) {
            if (m_pool[index] is not { } live) {
                continue;
            }
            EmitRegistration(builder: builder, colors: colors, live: live, picks: picks, rootSlot: live.SeatStart, screens: screens, textCatalog: textCatalog);
        }
        Rigid.Emit(builder, colors, textCatalog, (picks ?? new WorldPickMapBuilder()), Isolation);
        m_volumesDirty = true;
        // The isolation may have hidden other shapes, which each registration's volumes follow at its next visit.
        m_wakeAll = true;
    }
    /// <summary>The segment key of the rigid catalogue's templates (<see cref="EmitSegments"/>); a registration's is its
    /// pool index, never negative.</summary>
    public const long RigidSegment = -1L;
    // The stamps handed out (Registration.EmissionStamp): none is handed out twice.
    private uint m_emissionStamps;
    // The rigid templates' stamp, and the catalogue serial (WorldRigidAssets.TakeEmissionSerial) it was taken from.
    private uint m_rigidStamp;
    private long m_rigidStampedSerial = -1L;
    private int m_rigidStampedTemplates = -1;
    // The scene revision the latest EmitSegments read.
    private int m_emittedScene = -1;

    /// <summary>Names the pool's segments of a composed program, as <see cref="Emit"/> emits its whole content: one a
    /// registration, emitted when that registration's own emission moved (its creation, its look, its motion plan or
    /// its root slot) or <paramref name="scene"/> did, and the rigid catalogue's templates as one more
    /// (<see cref="RigidSegment"/>), emitted when the templates, <paramref name="templates"/> or
    /// <paramref name="scene"/> moved. A registration that left the pool is not named, so its segment leaves the program;
    /// no other registration is emitted for it. Only an emitted registration is woken to pose in full.</summary>
    /// <param name="segments">The composition's segments, open on the owning emitter.</param>
    /// <param name="scene">The revision of everything the owning emitter hands every registration alike (the definition,
    /// the isolation, the colours, the text catalogue, the screens): moving it emits every segment again.</param>
    /// <param name="templates">The revision of what the owning emitter knows the rigid templates alone read (the
    /// holdings, the static templates): moving it emits the templates' segment again.</param>
    /// <param name="colors">The color resolver the emissions bake bound colors through.</param>
    /// <param name="textCatalog">The world's packed font catalog, or <see langword="null"/>.</param>
    /// <param name="picks">The presentation identity table populated alongside live emission.</param>
    /// <param name="screens">The world's screen rows, or <see langword="null"/> for none.</param>
    public void EmitSegments(SdfProgramSegments segments, int scene, int templates, WorldBakedColors colors, PackedFontAtlasCatalog? textCatalog, WorldPickMapBuilder picks, IReadOnlyList<WorldScreen>? screens) {
        ArgumentNullException.ThrowIfNull(argument: segments);
        ArgumentNullException.ThrowIfNull(argument: colors);
        ArgumentNullException.ThrowIfNull(argument: picks);

        if (segments.Invalidated || (scene != m_emittedScene)) {
            // The isolation may have hidden other shapes, which each registration's volumes follow at its next visit.
            m_emittedScene = scene;
            m_volumesDirty = true;
            m_wakeAll = true;
        }
        var rigidSerial = Rigid.TakeEmissionSerial();

        if ((rigidSerial != m_rigidStampedSerial) || (templates != m_rigidStampedTemplates)) {
            (m_rigidStampedSerial, m_rigidStampedTemplates) = (rigidSerial, templates);
            m_rigidStamp = ++m_emissionStamps;
        }
        for (var index = 0; (index < m_poolCount); index++) {
            if (m_pool[index] is not { } live) {
                continue;
            }
            var rootSlot = live.SeatStart;

            // A registration's emission reads its creation, its motion plan, its look and its root slot: it takes a stamp
            // no registration has held whenever one of them is another than it was stamped from, by comparison, so a
            // pool entry's next occupant and a form restyled in place are emitted and nothing else is.
            if ((live.StampedRootSlot != rootSlot) || !ReferenceEquals(objA: live.StampedCreation, objB: live.Creation) ||
                !ReferenceEquals(objA: live.StampedMotion, objB: live.Motion) || !ReferenceEquals(objA: live.StampedLook, objB: live.Look)) {
                (live.StampedRootSlot, live.StampedCreation, live.StampedMotion, live.StampedLook) = (rootSlot, live.Creation, live.Motion, live.Look);
                live.EmissionStamp = ++m_emissionStamps;
            }
            var revision = ((((long)scene) << 32) | live.EmissionStamp);

            if (segments.Emit(
                emit: static (builder, state) => state.Pool.EmitRegistration(builder: builder, colors: state.Colors, live: state.Live, picks: state.Picks, rootSlot: state.RootSlot, screens: state.Screens, textCatalog: state.Text),
                key: index,
                revision: revision,
                state: (Pool: this, Live: live, RootSlot: rootSlot, Colors: colors, Picks: picks, Screens: screens, Text: textCatalog)
            )) {
                WakeEntry(index: index);
                m_volumesDirty = true;
            }
        }
        if (segments.Emit(
            emit: static (builder, state) => state.Pool.Rigid.Emit(builder, state.Colors, state.Text, state.Picks, state.Pool.Isolation),
            key: RigidSegment,
            revision: ((((long)scene) << 32) | m_rigidStamp),
            state: (Pool: this, Colors: colors, Text: textCatalog, Picks: picks)
        )) {
            m_volumesDirty = true;
        }
    }
    // One registration's emission: every instance of it is one object (SdfInstanceRange.JoinsPreviousObject), however its
    // moving parts, text and glass bake, keyed by what the registration is: a body's form by the body and the creation it
    // wears, a row's by the row, so a registration before it coming or going changes no key.
    private void EmitRegistration(SdfProgramBuilder builder, WorldBakedColors colors, Registration live, int rootSlot, PackedFontAtlasCatalog? textCatalog, WorldPickMapBuilder? picks, IReadOnlyList<WorldScreen>? screens) {
        var firstInstance = builder.InstanceCount;

        live.Hidden = Isolation.HiddenFor(document: live.Creation.EngineDocument, prototype: live.Creation.Id.Value);
        _ = builder.BeginObject(key: ((live.BodyIndex is { } body)
            ? WorldPlacementStamper.ObjectKey(id: live.Creation.Id.Value, kind: (live.GuessLayer ? "guess" : "body"), ordinal: body)
            : WorldPlacementStamper.ObjectKey(id: live.Row?.Id, kind: "row", ordinal: 0L)));
        EmitOne(
            builder: builder,
            colors: colors,
            live: live,
            picks: picks,
            rootSlot: rootSlot,
            screenMaterials: CarriedScreenMaterials(live: live, screens: screens),
            textCatalog: textCatalog
        );
        _ = builder.EndObject();
        picks?.Instances(first: firstInstance, end: builder.InstanceCount, target: live.PickTarget);
    }
    /// <summary>Whether a live body-rooted creation look owns the entity's part namespace.</summary>
    /// <param name="bodyIndex">The population entity index.</param>
    public bool HasBodyRegistration(int bodyIndex) => (Rigid.ContainsBody(body: bodyIndex) || (FindBody(bodyIndex: bodyIndex) is not null));

    /// <summary>Gets the bounded volumes the pool's live registrations author, as packed by the latest
    /// <see cref="PackTransforms"/> — each riding its registration's root slot or its parent shape's slot. The rigid
    /// assets' volumes are <see cref="RigidVolumes"/>; the frame's volume list takes both without a joined copy of them.</summary>
    public IReadOnlyList<SdfVolume> Volumes => m_volumes;
    /// <summary>Gets the registration each of <see cref="Volumes"/> stands for, index for index.</summary>
    public IReadOnlyList<object?> VolumeOwners => m_volumeOwners;
    /// <summary>Gets the bounded volumes the rigid assets author.</summary>
    public IReadOnlyList<SdfVolume> RigidVolumes => Rigid.Volumes;
    /// <summary>Gets the copy each of <see cref="RigidVolumes"/> stands for, index for index.</summary>
    public IReadOnlyList<object?> RigidVolumeOwners => Rigid.VolumeOwners;

    // Volumes follow the root or motion owner with the authored parent frame composed in. Every one is a candidate: the
    // residency's volume table holds the ones whose lane is up and the views see nearest (SdfWorldTables.HeldVolumesOf),
    // reading the lanes each frame, so a lane crossing zero rebuilds nothing here.
    private void AppendVolumes(Registration live, CreationDocument document, float placementScale, int rootSlot, bool[]? hidden) {
        if (document.Volumes is not { Count: > 0 } volumes) {
            return;
        }

        // Indexed, since the list is an interface and a foreach over it boxes its enumerator every frame.
        for (var position = 0; (position < volumes.Count); position++) {
            if (!WorldShapeIsolation.TryAdmitVolume(
                creation: document,
                hidden: hidden,
                parentIndex: out var parentIndex,
                position: position,
                volume: out var volume
            )) {
                continue;
            }

            var slot = rootSlot;
            var origin = Vector3.Zero;
            var rotation = Quaternion.Identity;

            if (parentIndex >= 0) {
                var shape = document.Shapes![parentIndex];

                slot = (rootSlot + live.Motion.ShapeSlots[parentIndex]);
                origin = shape.Position.Value;
                rotation = shape.Rotation.Value;
            }

            m_volumes.Add(item: volume.ToVolume(
                dynamicSlot: slot,
                origin: (origin * placementScale),
                rotation: rotation,
                scale: placementScale
            ));
        }
        WorldVolumeOwners.Fill(count: m_volumes.Count, owner: live.PickTarget, owners: m_volumeOwners);
    }
    // The shape's rest pose, or the timeline frame's snapshot of it when the registration's cursor names one.
    private static (Vector3 Position, Quaternion Rotation) BasePose(ShapeDocument shape, Dictionary<int, FrameTransformDocument>? poses) => (((poses is not null) && poses.TryGetValue(
        key: shape.Id,
        value: out var pose
    ))
        ? (pose.Position.Value, pose.Rotation.Value)
        : (shape.Position.Value, shape.Rotation.Value)
    );
    // Chains every shape's own delta under its parent's chained delta, in declaration order — a parent is validated to
    // precede its children, so one forward pass resolves the whole skeleton.
    private static void ChainPartDeltas(Registration live, int shapeCount) {
        for (var shapeIndex = 0; (shapeIndex < shapeCount); shapeIndex++) {
            var rotation = live.PartOwnRotation[shapeIndex];
            var translation = live.PartOwnTranslation[shapeIndex];
            var parent = live.PartParent[shapeIndex];

            if (parent >= 0) {
                WorldGaitDrivers.Chain(
                    parentRotation: live.PartDeltaRotation[parent],
                    parentTranslation: live.PartDeltaTranslation[parent],
                    rotation: ref rotation,
                    translation: ref translation
                );
            }

            live.PartDeltaRotation[shapeIndex] = rotation;
            live.PartDeltaTranslation[shapeIndex] = translation;
        }
    }
    // Resolves each shape's `parent` name to the index of an EARLIER shape (−1 = the root); the canonicalizer refuses a
    // parent that is missing or declared later, so an unresolved name here can only be a bypassed document.
    private static void ResolvePartParents(Registration live, IReadOnlyList<ShapeDocument> shapes) {
        CreationMotion.ResolveParents(parents: live.PartParent, shapes: shapes);
        live.PartParentsResolved = true;
    }

    /// <summary>Reconciles the pool against a delivered definition (call at the delivery boundary, before the program
    /// rebuild): the animated placements root statically, the attached ones root on their target body, and the body
    /// stamps root on a population body. Diff-by-stable-key, cheap pose edits in place, release+recreate on
    /// creation-content change, symmetric release on removal. Row-rooted placements are admitted first; body stamps fill
    /// the remaining free slots.</summary>
    /// <param name="placementFrames">The same delivery's canonical resolved frames, required for every static root.</param>
    /// <param name="placements">The delivered placement rows.</param>
    /// <param name="creations">The delivered creation rows.</param>
    /// <param name="dynamics">The delivered <c>dynamics</c> rows — resolves each body-rooted registration's root/part
    /// followers against its look's <see cref="WorldLookMotion.Dynamics"/>/<see cref="WorldLookMotion.PartDynamics"/>.</param>
    /// <param name="bodyStamps">The resolved body-rooted stamps (inhabitants + crowd creation-looks) this frame.</param>
    /// <param name="looks">The world's declared looks, whose rigid assets are compiled independently of body membership.</param>
    /// <param name="lookAssignment">The world's look assignment, whose selectors' resident sets name the forms the pool
    /// keeps beside the one a body wears (<see cref="WorldRowAssignment.ResidentBeside"/>), or <see langword="null"/> for
    /// none.</param>
    /// <remarks>Every placement row, every body and every registration is visited; the rigid catalogue's templates are
    /// reconciled against the creations first (<see cref="WorldRigidAssets.ReconcileAssets"/>). A change that names its
    /// bodies alone takes <see cref="ReconcileBodies"/>, which visits none of the rest.</remarks>
    public void Reconcile(IReadOnlyDictionary<string, CompiledPlacementFrame> placementFrames, IReadOnlyList<WorldPlacement> placements, IReadOnlyList<WorldPrototype> creations, IReadOnlyList<DynamicsRow> dynamics, IReadOnlyList<BodyStamp> bodyStamps, IReadOnlyList<WorldLook>? looks = null, WorldRowAssignment? lookAssignment = null) {
        var templates = Rigid.ReconcileAssets(bodies: bodyStamps, creations: creations, looks: looks, placements: placements);

        // Every body the scene draws, and every body the pool or the catalogue holds that it no longer draws.
        m_changes.Clear();
        m_changeBodies.Clear();
        foreach (var stamp in bodyStamps) {
            if (m_changeBodies.Add(item: stamp.BodyIndex)) { m_changes.Add(item: new BodyChange(Body: stamp.BodyIndex, Stamp: stamp)); }
        }
        foreach (var body in m_formOwners.Keys) {
            if (m_changeBodies.Add(item: body)) { m_changes.Add(item: new BodyChange(Body: body, Stamp: null)); }
        }
        foreach (var held in Rigid.Bodies) {
            if (m_changeBodies.Add(item: held)) { m_changes.Add(item: new BodyChange(Body: held, Stamp: null)); }
        }

        var registrations = ReconcileRows(creations: creations, placementFrames: placementFrames, placements: placements);

        registrations += ReconcileChanged(changes: System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list: m_changes), creations: creations, dynamics: dynamics, lookAssignment: lookAssignment, looks: (looks ?? []));
        // The rows and the document may have moved anything a registration reads, so the next pack visits every entry.
        m_wakeAll = true;
        CountReconcile(amount: 1, kind: WorldCreationWork.ReconcilesWhole);
        CountReconcile(amount: placements.Count, kind: WorldCreationWork.ReconciledPlacements);
        CountReconcile(amount: registrations, kind: WorldCreationWork.ReconciledRegistrations);
        CountReconcile(amount: templates, kind: WorldCreationWork.ReconciledTemplates);
    }

    /// <summary>Reconciles the named bodies alone, against the document the last <see cref="Reconcile"/> read: each body's
    /// forms in the pool (the one its stamp wears, those resident beside it, and those it may still be drawn in), or its
    /// rigid copy (<see cref="WorldRigidAssets.ReconcileBodies"/>), and nothing else. No placement, template, other body or
    /// other body's registration is visited, the indexes keep every other entry as it stands, and the next pack visits only
    /// the named bodies' registrations and the entries they left.</summary>
    /// <param name="changes">The bodies, each once, with the stamp each draws now.</param>
    /// <param name="creations">The world's creation rows, as the last <see cref="Reconcile"/> read them.</param>
    /// <param name="dynamics">The world's <c>dynamics</c> rows, as the last <see cref="Reconcile"/> read them.</param>
    /// <param name="looks">The world's looks, as the last <see cref="Reconcile"/> read them.</param>
    /// <param name="lookAssignment">The world's look assignment, as the last <see cref="Reconcile"/> read it, or
    /// <see langword="null"/> for none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="creations"/>, <paramref name="dynamics"/> or
    /// <paramref name="looks"/> is <see langword="null"/>.</exception>
    public void ReconcileBodies(ReadOnlySpan<BodyChange> changes, IReadOnlyList<WorldPrototype> creations, IReadOnlyList<DynamicsRow> dynamics, IReadOnlyList<WorldLook> looks, WorldRowAssignment? lookAssignment) {
        ArgumentNullException.ThrowIfNull(argument: creations);
        ArgumentNullException.ThrowIfNull(argument: dynamics);
        ArgumentNullException.ThrowIfNull(argument: looks);

        var registrations = ReconcileChanged(changes: changes, creations: creations, dynamics: dynamics, lookAssignment: lookAssignment, looks: looks);

        CountReconcile(amount: 1, kind: WorldCreationWork.ReconcilesBodies);
        CountReconcile(amount: registrations, kind: WorldCreationWork.ReconciledRegistrations);
    }

    /// <summary>Gets the reconcile work this pool did, by kind (<see cref="WorldCreationWork.ReconcilesWhole"/>,
    /// <see cref="WorldCreationWork.ReconcilesBodies"/> and the rows each visited): process totals for this pool alone,
    /// which its scene's census adds the bodies it read to; read twice to measure a window.</summary>
    public Puck.Abstractions.Counting.WorkCounterSet ReconcileWork { get; } = new(name: "sdf.creations.pool", kinds: [WorldCreationWork.ReconcilesWhole, WorldCreationWork.ReconcilesBodies, WorldCreationWork.ReconciledPlacements, WorldCreationWork.ReconciledBodies, WorldCreationWork.ReconciledRegistrations, WorldCreationWork.ReconciledTemplates]);

    /// <summary>Counts reconcile work into this pool's <see cref="ReconcileWork"/> and the process's
    /// <see cref="WorldCreationWork.ProcessWork"/>.</summary>
    /// <param name="kind">One of <see cref="ReconcileWork"/>'s kinds.</param>
    /// <param name="amount">The amount, in the kind's unit.</param>
    internal void CountReconcile(Puck.Abstractions.Counting.WorkKind kind, long amount) {
        ReconcileWork.Add(amount: amount, kind: kind);
        WorldCreationWork.ProcessWork.Add(amount: amount, kind: kind);
    }

    // The bodies a whole reconcile names, and which it has named.
    private readonly List<BodyChange> m_changes = [];
    private readonly HashSet<int> m_changeBodies = [];

    // Reconciles the named bodies' rigid copies and forms, then seats what came. Returns the registrations visited.
    private int ReconcileChanged(ReadOnlySpan<BodyChange> changes, IReadOnlyList<WorldPrototype> creations, IReadOnlyList<DynamicsRow> dynamics, IReadOnlyList<WorldLook> looks, WorldRowAssignment? lookAssignment) {
        _ = Rigid.ReconcileBodies(changes: changes);

        var switching = SwitchingLooks(assignment: lookAssignment, creations: creations, looks: looks);
        var visited = 0;

        foreach (var (body, stamp) in changes) {
            // A body the rigid catalogue copies holds no form here.
            visited += ReconcileBody(body: body, drawnStamp: (((stamp is { } drawn) && !WorldRigidAssets.TakesBody(stamp: drawn)) ? drawn : null), dynamics: dynamics, switching: switching);
        }
        // Seated after every body has released what leaves, so a form that left and came back in one reconcile can take
        // its run again.
        SeatPool();
        m_formRangesDirty = true;
        CarryRevision++;
        PoseRevision++;
        return visited;
    }

    // Holds a registration in the indexes its kind and rig call for, and records where, so Unindex lets it go without
    // visiting any other entry: the registrations reading another body, the body-bound entries, the entries a body's change
    // wakes beside its named form, and the entries every pack visits.
    private void Index(int index, Registration live) {
        live.ReadsBodies = false;
        foreach (var read in live.Rig.Reads) {
            if (read.Kind != CreationRigReadKind.Body) {
                continue;
            }
            live.ReadsBodies = true;
            if (read.Reference is not null) {
                m_selectedBodyReaders.Add(item: (live, read));

                continue;
            }
            if (!m_bodyReaders.TryGetValue(key: read.Body, value: out var readers)) {
                m_bodyReaders.Add(key: read.Body, value: readers = []);
            }

            readers.Add(item: live);
        }
        live.IndexedReads = live.ReadsBodies;
        if (live.ReadsBodies) { m_selectedReadersPack = -1L; }

        var carrier = -1;

        if (live.BodyIndex is { } body) {
            live.IndexedBound = true;
            // A body's other forms (WorldCreationInstances.Forms) ride its root as its attached rows do.
            if (!live.FormNamed) { carrier = body; }
        } else if (live.Row?.Attach is { } attach) {
            live.IndexedBound = true;
            carrier = (attach.BodyIndex ?? -1);
        } else {
            live.IndexedBound = false;
        }
        if (live.IndexedBound) { _ = m_bodyBound.Add(item: index); }
        if (carrier >= 0) {
            if (!m_attachedByBody.TryGetValue(key: carrier, value: out var attached)) {
                m_attachedByBody.Add(key: carrier, value: attached = []);
            }
            attached.Add(item: index);
        }
        live.IndexedCarrier = carrier;
        // A solid's sampled scale is interpolated each frame beside the bodies, in no journal. A row riding the body of a
        // placement or of a cell has no fixed index a body's change could wake it by (its carrier moves with an admission
        // or a cell write). Document bindings on the attachment read outside the look lease, and turns follow the clock.
        live.IndexedEveryPack = (live.ReadsBodies || ((live.Row?.Attach is { } riding) &&
            ((riding.BodyIndex is null) || WorldStateDocumentValues.HasReference(graph: riding))) ||
            (live.Row is { Turn: not null }) || ((live.Creation.EngineDocument.SizeBy is not null) && (live.Row is { Solid: not null })));
        if (live.IndexedEveryPack) { _ = m_everyPack.Add(item: index); }
        // A named form with lane pieces is read every pack for the pieces its lanes take off (StepDetaches).
        live.IndexedDetaches = ((live.BodyIndex is not null) && live.FormNamed && live.Motion.Pieces.Detaches);
        if (live.IndexedDetaches) {
            var wearer = live.BodyIndex!.Value;

            if (m_detaching.TryAdd(key: wearer, value: index)) { m_detachingBodies.Insert(index: ~m_detachingBodies.BinarySearch(item: wearer), item: wearer); } else { m_detaching[wearer] = index; }
        }
    }
    // Lets a registration go from every index Index recorded it in.
    private void Unindex(int index, Registration live) {
        if (live.IndexedReads) {
            foreach (var read in live.Rig.Reads) {
                if (read.Kind != CreationRigReadKind.Body) {
                    continue;
                }
                if (read.Reference is not null) {
                    _ = m_selectedBodyReaders.Remove(item: (live, read));
                } else if (m_bodyReaders.TryGetValue(key: read.Body, value: out var readers)) {
                    _ = readers.Remove(item: live);
                    if (readers.Count == 0) { _ = m_bodyReaders.Remove(key: read.Body); }
                }
            }
            m_selectedReadersPack = -1L;
            live.IndexedReads = false;
        }
        if (live.IndexedBound) { _ = m_bodyBound.Remove(item: index); live.IndexedBound = false; }
        if ((live.IndexedCarrier >= 0) && m_attachedByBody.TryGetValue(key: live.IndexedCarrier, value: out var attached)) {
            _ = attached.Remove(item: index);
            if (attached.Count == 0) { _ = m_attachedByBody.Remove(key: live.IndexedCarrier); }
        }
        live.IndexedCarrier = -1;
        if (live.IndexedEveryPack) { _ = m_everyPack.Remove(item: index); live.IndexedEveryPack = false; }
        if (live.IndexedDetaches) {
            // The body's next named form may hold the entry already.
            var body = live.BodyIndex!.Value;

            if (m_detaching.TryGetValue(key: body, value: out var held) && (held == index)) {
                _ = m_detaching.Remove(key: body);
                m_detachingBodies.RemoveAt(index: m_detachingBodies.BinarySearch(item: body));
            }
            live.IndexedDetaches = false;
        }
    }
    // Indexes a registration again after what its index reads (its row, its creation, whether its form is named) moved.
    private void Reindex(int index) {
        if (m_pool[index] is not { } live) {
            return;
        }

        Unindex(index: index, live: live);
        Index(index: index, live: live);
    }
    // Resolves each selected reader to the body its cell names, once a pack: a rate decision then reads a body's selected
    // readers by index rather than asking every selected reader for every body it rates. The lists are kept between packs
    // and cleared, so a pack allocates only for a body no selected reader has named before.
    private void ResolveSelectedReaders() {
        if (m_selectedReadersPack == m_packCount) {
            return;
        }

        m_selectedReadersPack = m_packCount;
        foreach (var readers in m_selectedReadersByBody.Values) {
            readers.Clear();
        }
        foreach (var (reader, read) in m_selectedBodyReaders) {
            if (!reader.View.TryBodyIndex(index: out var body, read: read)) {
                continue;
            }
            if (!m_selectedReadersByBody.TryGetValue(key: body, value: out var readers)) {
                m_selectedReadersByBody.Add(key: body, value: readers = []);
            }
            readers.Add(item: reader);
        }
    }

    // The registrations whose rig reads each body (CreationRigReadKind.Body), by the body read, valid while no reconcile
    // is running: the rate decision rates a read body no slower than its readers.
    private readonly Dictionary<int, List<Registration>> m_bodyReaders = [];
    // The registrations whose rig reads a body a state cell selects, with that read: which body it names is resolved
    // once a pack, through the reader's own view (ResolveSelectedReaders).
    private readonly List<(Registration Reader, CreationRigRead Read)> m_selectedBodyReaders = [];
    // The selected readers by the body each named at the pack m_selectedReadersPack resolved them for.
    private readonly Dictionary<int, List<Registration>> m_selectedReadersByBody = [];
    private long m_selectedReadersPack = -1L;

    // Zero denotes an empty entry. Live entries store the pool slot plus one.
    private int[] m_bodySlots = [];
    // Reconciles the row-rooted registrations against the placements. Returns the registrations visited.
    private int ReconcileRows(IReadOnlyDictionary<string, CompiledPlacementFrame> placementFrames, IReadOnlyList<WorldPlacement> placements, IReadOnlyList<WorldPrototype> creations) {
        // Diff-by-stable-key (KeyedReconciler.Reconcile): the entry's current row resolves the fate — gone releases the
        // slot, changed content releases+recreates, otherwise the entry updates in place (clock preserved, and the
        // refreshed Row/Creation carries any edited offset). A body's registrations are its forms, reconciled apart
        // (ReconcileBody), so a look switch never drops the form its body still draws.
        (WorldPlacement Row, WorldPrototype Creation)? TryFindPoolRootedRow(Registration entry) {
            if (
                (WorldDefinitionRows.FindPlacement(
                placements: placements,
                id: entry.Row!.Id
            ) is not { } presentRow) ||
                (WorldDefinitionRows.FindCreation(
                creations: creations,
                id: presentRow.ShownPrototypeId
            ) is not { } presentCreation) ||
                !PoolOwns(
                creation: presentCreation,
                row: presentRow
            )
            ) {
                return null;
            }

            return (presentRow, presentCreation);
        }

        // Pass 1 — retire: a row-rooted registration whose row vanished, went static (lost its frames or its attach
        // facet), or changed creation content releases its slot here; a same-content edit updates in place.
        for (var index = 0; (index < m_poolCount); index++) {
            if ((m_pool[index] is not { } live) || (live.BodyIndex is not null)) {
                continue;
            }

            var reconciled = (
                KeyedReconciler.Reconcile(
                    live: live,
                    tryFindRow: TryFindPoolRootedRow,
                    isRecreateRequired: static (entry, found) => !string.Equals(
                        a: found.Creation.Hash,
                        b: entry.Creation.Hash,
                        comparisonType: StringComparison.Ordinal
                    ),
                    recreate: found => RegisterRow(
                        frame: placementFrames[found.Row.Id],
                        creation: found.Creation,
                        row: found.Row
                    ),
                    update: (entry, found) => {
                        entry.Row = found.Row;
                        entry.Creation = found.Creation;
                        entry.StaticFrame = placementFrames[found.Row.Id];
                        entry.Scale = entry.StaticFrame.Scale;
                    }
                )
            );

            if (ReferenceEquals(objA: reconciled, objB: live)) {
                // Updated in place: its row may ride another body now.
                Reindex(index: index);
                continue;
            }
            Vacate(index: index);
            if (reconciled is null) {
                m_freeSlots.Push(index);
                m_rowSlots.Remove(live.Row!.Id);
            } else {
                Place(index: index, live: reconciled);
            }
        }

        // Pass 2 — admit new row-rooted (animated or attached) rows into free slots (the validator holds the ceiling; a
        // race past it skips loudly rather than corrupting a neighbor's slot).
        foreach (var placement in placements) {
            if (
                (WorldDefinitionRows.FindCreation(
                creations: creations,
                id: placement.ShownPrototypeId
            ) is not { } creation) ||
                !PoolOwns(
                creation: creation,
                row: placement
            ) ||
                TryFindRow(id: placement.Id, live: out _, poolIndex: out _)
            ) {
                continue;
            }

            var registered = RegisterRow(
                frame: placementFrames[placement.Id],
                creation: creation,
                row: placement
            );

            var slot = FreeSlot();
            Place(index: slot, live: registered);
            m_rowSlots.Add(placement.Id, slot);
        }
        return m_poolCount;
    }

    /// <summary>Advances the pool's render clock, which every replay cursor and cue is counted on (each registration
    /// follows it when a pack next visits it, <see cref="AdvanceClock"/>), and latches <paramref name="deltaSeconds"/>
    /// for the pool's root/part followers, stepped once by the next <see cref="PackTransforms"/>. Costs nothing a
    /// registration.</summary>
    /// <param name="deltaSeconds">Seconds advanced since the previous produced frame.</param>
    public void Tick(float deltaSeconds) {
        m_pendingDeltaSeconds += deltaSeconds;
        m_clockSeconds += deltaSeconds;
    }
    /// <summary>Resolves a body-rooted creation look's current part pose without a packed buffer.</summary>
    /// <param name="bodyIndex">The population entity index.</param>
    /// <param name="partId">The ordinal, case-sensitive authored part identifier.</param>
    /// <param name="client">The client supplying the entity root pose.</param>
    /// <param name="pose">The current part pose, or default when unresolved.</param>
    /// <returns><see langword="true"/> when the live creation look publishes the part.</returns>
    /// <remarks>The pose carries the shape's COMPOSED delta — its own swings and slides, the parent chain, and any
    /// effector correction — read off the latch the last <see cref="PackTransforms"/> left, so an anchor consumer
    /// and the rendered geometry answer with the same pose (<see cref="TryLivePlacementPose"/> reads the same latch). A
    /// shape with no animation has an identity delta, so its anchor is its authored pose.</remarks>
    public bool TryBodyPartAuthoredPose(int bodyIndex, string partId, IWorldStampSource client, out SdfAnchor pose) {
        if (Rigid.ContainsBody(body: bodyIndex)) { return Rigid.TryPartPose(body: bodyIndex, partId: partId, pose: out pose, source: client); }
        if (
            !TryFindBody(
            bodyIndex: bodyIndex,
            live: out var live,
            poolIndex: out _
        ) ||
            !live.Parts.TryResolve(
            partId: partId,
            transformSlot: out var shapeSlot
        ) ||
            (live.Creation.EngineDocument.Shapes is not { } shapes) ||
            (((uint)shapeSlot) >= ((uint)shapes.Count))
        ) {
            pose = default;

            return false;
        }

        NotePoseRead(live: live);
        pose = LatchedShapePose(
            client: client,
            live: live,
            shapeSlot: shapeSlot,
            shapes: shapes
        );

        return true;
    }

    // A live registration's shape as the last PackTransforms drew it: the rest or frame pose, the composed delta (own
    // swings and slides, the parent chain, effector corrections) and the part follower, all read off the latch that
    // pack left. PackRegistration is the one evaluator; this reads its results, because the drivers advance once a
    // frame and a second evaluation would double-advance them or answer at a phase nothing was drawn at. A
    // domain-bearing shape's slot holds only its parent's delta frame, and composing its rest pose onto that delta is
    // what its drawn geometry shows.
    private static SdfAnchor LatchedShapePose(Registration live, int shapeSlot, IReadOnlyList<ShapeDocument> shapes, IWorldStampSource client) {
        // Before the first pack there is no published animation pose; expose the authored rest/frame pose.
        if (live.PackedRoot is null) {
            var (position, rotation) = BasePose(poses: FramePoses(frameCursor: live.EffectiveCursor, live: live), shape: shapes[shapeSlot]);
            var root = RootPose(client: client, live: live);

            return new SdfAnchor(Position: (root.Position + Vector3.Transform(rotation: root.Rotation, value: (position * root.Scale))),
                Orientation: Quaternion.Normalize(value: (root.Rotation * rotation)));
        }
        var pose = PackedShapePose(live: live, shapeIndex: shapeSlot);

        return new SdfAnchor(Position: pose.Position, Orientation: pose.Orientation);
    }

    /// <summary>Reads a packed shape's world pose by authored index, independently of the shared transform layout.</summary>
    public DynamicTransform BodyShapePose(int bodyIndex, int shapeIndex) {
        var live = FindBody(bodyIndex: bodyIndex);

        if ((live is null) || (((uint)shapeIndex) >= ((uint)live.ShapeTransforms.Length))) { throw new ArgumentOutOfRangeException(paramName: nameof(shapeIndex)); }
        NotePoseRead(live: live);
        return PackedShapePose(live: live, shapeIndex: shapeIndex);
    }

    // Anchor and rig readers use exactly the pose the pack published, including uniform size and followers.
    private static DynamicTransform PackedShapePose(Registration live, int shapeIndex) {
        var pose = live.ShapeTransforms[shapeIndex];
        var shape = live.Creation.EngineDocument.Shapes![shapeIndex];

        return ((shape.Domain is { Count: > 0 }) ? new DynamicTransform(
            Position: (pose.Position + Vector3.Transform((shape.Position.Value * pose.Scale), pose.Orientation)),
            Orientation: Quaternion.Normalize(value: (pose.Orientation * shape.Rotation.Value)), Lanes: pose.Lanes) { Scale = pose.Scale, MaterialScale = pose.Scale } : pose);
    }

    /// <summary>Resolves a body-rooted creation look's authored part pose from the current packed transforms.</summary>
    /// <param name="bodyIndex">The population entity index.</param>
    /// <param name="partId">The ordinal, case-sensitive authored part identifier.</param>
    /// <param name="transforms">The current composed transform buffer.</param>
    /// <param name="pose">The live part pose, or default when unresolved.</param>
    /// <returns><see langword="true"/> when the live creation look publishes a packed part pose.</returns>
    /// <remarks>An ordinary shape's slot IS its composed pose. A domain-bearing shape's slot carries only the
    /// parent's delta frame (see <see cref="PackTransforms"/>), so its rest pose is composed onto that frame here —
    /// the same answer <see cref="TryBodyPartAuthoredPose"/> gives for it, read from the packed buffer instead of
    /// the latch.</remarks>
    public bool TryBodyPartPose(int bodyIndex, string partId, ReadOnlySpan<DynamicTransform> transforms, out SdfAnchor pose) {
        if (Rigid.ContainsBody(body: bodyIndex)) { return Rigid.TryPartPose(body: bodyIndex, partId: partId, pose: out pose, source: null); }
        if (
            !m_packed ||
            !TryFindBody(
            bodyIndex: bodyIndex,
            live: out var live,
            poolIndex: out _
        ) ||
            !live.Parts.TryResolve(
            partId: partId,
            transformSlot: out var shapeSlot
        )
        ) {
            pose = default;

            return false;
        }

        var transformSlot = (live.SeatStart + live.Motion.ShapeSlots[shapeSlot]);

        NotePoseRead(live: live);

        if (((uint)transformSlot) >= ((uint)transforms.Length)) {
            pose = default;

            return false;
        }

        var transform = transforms[transformSlot];
        var shape = live.Creation.EngineDocument.Shapes![shapeSlot];

        pose = new SdfAnchor(Position: (transform.Position + Vector3.Transform((shape.Position.Value * transform.Scale), transform.Orientation)),
            Orientation: Quaternion.Normalize(value: (transform.Orientation * shape.Rotation.Value)));

        return true;
    }
    /// <summary>Gets the creation a live body wears in this pool: the form its look names, which for a look with
    /// attachment choices is the composed creation (<see cref="WorldPrototype.ComposedFrom"/>) the body's registers
    /// picked once it was composed.</summary>
    /// <param name="bodyIndex">The population entity index.</param>
    /// <param name="creation">The worn creation, or <see langword="null"/>.</param>
    /// <returns><see langword="true"/> when the pool registers a form the body wears; <see langword="false"/> for a body
    /// it does not draw, or one the rigid catalog copies.</returns>
    public bool TryBodyCreation(int bodyIndex, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out WorldPrototype? creation) {
        creation = (TryFindBody(bodyIndex: bodyIndex, live: out var live, poolIndex: out _) ? live.Creation : null);

        return (creation is not null);
    }
    // Transform slots belong to the pool that packed this frame. A seat crossing a boundary
    // carries a body index and visibility across the latch, never a slot in its old scene.
    internal SdfStampFade FadeForBody(int body, float opacity) =>
        body >= 0 && TryBodyTransformSlot(body, out var first, out var count)
            ? new SdfStampFade(first, count, opacity) : default;

    /// <summary>Resolves a live body's root dynamic transform, or false when its render stamp is absent.</summary>
    public bool TryBodyTransformSlot(int bodyIndex, out int transformSlot) => TryBodyTransformSlot(bodyIndex: bodyIndex, slotCount: out _, transformSlot: out transformSlot);
    /// <summary>Resolves a live body's root dynamic transform and the slots its registration reserves from it, or false
    /// when its render stamp is absent.</summary>
    /// <param name="bodyIndex">The population entity index.</param>
    /// <param name="transformSlot">The absolute composed-buffer root slot, or -1 when unresolved.</param>
    /// <param name="slotCount">The dynamic-transform slots the registration reserves from its root, or 0 when
    /// unresolved.</param>
    /// <returns><see langword="true"/> when the body's stamp is live and its pool range has packed.</returns>
    public bool TryBodyTransformSlot(int bodyIndex, out int transformSlot, out int slotCount) {
        if (Rigid.TryRootSlot(body: bodyIndex, slot: out transformSlot)) { slotCount = 1; return true; }
        if (!m_packed || !TryFindBody(bodyIndex: bodyIndex, live: out var live, poolIndex: out _)) {
            transformSlot = -1;
            slotCount = 0;
            return false;
        }
        transformSlot = live.SeatStart;
        slotCount = live.SeatLength;
        return true;
    }
    /// <summary>Describes a live registration's place in the packed transform buffer: the creation it rides, what roots it
    /// (a placement row or a body, as <see cref="WorldPickTarget"/> names them), and the slots it reserves.</summary>
    /// <param name="Creation">The creation the registration poses.</param>
    /// <param name="Placement">The placement row that roots it, or <see langword="null"/> for a body-rooted registration.</param>
    /// <param name="BodyIndex">The body that roots it, or <see langword="null"/> for a row-rooted registration.</param>
    /// <param name="RootSlot">The absolute composed-buffer root slot.</param>
    /// <param name="SlotCount">The slots it reserves from <paramref name="RootSlot"/>.</param>
    /// <param name="ShapeSlots">Each authored shape's slot, relative to <paramref name="RootSlot"/>.</param>
    public readonly record struct RegistrationSlots(WorldPrototype Creation, string? Placement, int? BodyIndex, int RootSlot, int SlotCount, IReadOnlyList<int> ShapeSlots);

    /// <summary>Resolves a pool registration's slots by its pool index: a body's named creation, any other form a body
    /// keeps, or an animated placement, each on slots of its own.</summary>
    /// <param name="index">The pool index, below <see cref="RegistrationCount"/>.</param>
    /// <param name="registration">The registration's slots, or default when unresolved.</param>
    /// <returns><see langword="true"/> when the index holds a live registration and its pool range has packed.</returns>
    public bool TryRegistrationSlots(int index, out RegistrationSlots registration) {
        if (!m_packed || (((uint)index) >= ((uint)m_poolCount)) || (m_pool[index] is not { } live)) {
            registration = default;

            return false;
        }

        registration = new RegistrationSlots(BodyIndex: live.BodyIndex, Creation: live.Creation, Placement: live.Row?.Id, RootSlot: live.SeatStart, ShapeSlots: live.Motion.ShapeSlots, SlotCount: live.SeatLength);

        return true;
    }
    /// <summary>Resolves an entity's drawn root pose: its rigid copy's, or its registration's root as the last
    /// <see cref="PackTransforms"/> drew it (followers included), before the first pack its un-followed root.</summary>
    /// <param name="bodyIndex">The population entity index.</param>
    /// <param name="client">The body poses a registration roots on.</param>
    /// <param name="pose">The pose, or default.</param>
    /// <returns><see langword="false"/> when the body draws no stamp.</returns>
    public bool TryBodyRootPose(int bodyIndex, IWorldStampSource client, out SdfAnchor pose) {
        if (Rigid.ContainsBody(body: bodyIndex)) { return Rigid.TryShapePose(body: bodyIndex, pose: out pose, shapeId: null, source: client); }
        if (!TryFindBody(bodyIndex: bodyIndex, live: out var live, poolIndex: out _)) {
            pose = default;

            return false;
        }

        var (position, rotation, _) = FollowedRootPose(client: client, live: live);

        pose = new SdfAnchor(Position: position, Orientation: rotation);

        return true;
    }
    /// <summary>Resolves a placement's live pose, for one of its shapes or its root, as the last
    /// <see cref="PackTransforms"/> drew it: a shape's pose carries its composed delta (its own swings and slides, the
    /// parent chain, effector corrections) and its part follower, read off the pack's latch with no rig evaluation of
    /// its own; before the first pack it is the rest or frame pose. An inhabited placement rides its lowest live
    /// inhabitant's registration or rigid copy, or the inhabitant's body pose before the pool registers it.</summary>
    /// <param name="placementId">The placement row id.</param>
    /// <param name="shapeId">The creation shape id to ride, or <see langword="null"/> for the root; one the creation
    /// does not name rides the root.</param>
    /// <param name="client">The body poses an inhabited or attached row roots on.</param>
    /// <param name="pose">The pose, or default.</param>
    /// <param name="held">Whether the pool holds a registration for the placement, so that a <see langword="false"/>
    /// answer means it draws nothing this frame rather than that it is not pool-rooted.</param>
    /// <returns><see langword="true"/> when the pool draws the placement this frame; <see langword="false"/> when no
    /// registration holds it, or for an attached row whose carrier is not active (the row contributes nothing, the
    /// same verdict <see cref="PackTransforms"/> renders as a hidden stamp).</returns>
    public bool TryLivePlacementPose(string placementId, int? shapeId, IWorldStampSource client, out SdfAnchor pose, out bool held) {
        var inhabitant = (client.TryInhabitantBody(index: out var body, placementId: placementId) ? body : -1);

        if ((inhabitant >= 0) && Rigid.ContainsBody(body: inhabitant) && Rigid.TryShapePose(body: inhabitant, pose: out pose, shapeId: shapeId, source: client)) {
            held = true;

            return true;
        }

        held = true;

        if (
            !TryFindRow(id: placementId, live: out var live, poolIndex: out _) &&
            ((inhabitant < 0) || !TryFindBody(bodyIndex: inhabitant, live: out live, poolIndex: out _))
        ) {
            // An inhabitant the pool has not registered yet is drawn at its body's pose all the same.
            if (inhabitant >= 0) {
                pose = new SdfAnchor(Position: client.Position(index: inhabitant), Orientation: client.Orientation(index: inhabitant));

                return true;
            }

            pose = default;
            held = false;

            return false;
        }

        // An attached row whose target body is not live resolves no pose: the same inactive-body verdict PackTransforms
        // applies before hiding the render stamp below the floor, so no reader treats a stale carrier pose as the row's.
        if (
            (live.Row?.Attach is { } attach) &&
            !WorldAttachedPose.IsRiding(attach: attach, source: client)
        ) {
            pose = default;

            return false;
        }

        if (shapeId is { } targetShapeId) {
            var shapes = (live.Creation.EngineDocument.Shapes ?? []);

            for (var shapeIndex = 0; (shapeIndex < shapes.Count); shapeIndex++) {
                if (shapes[shapeIndex].Id == targetShapeId) {
                    NotePoseRead(live: live);
                    pose = LatchedShapePose(
                        client: client,
                        live: live,
                        shapeSlot: shapeIndex,
                        shapes: shapes
                    );

                    return true;
                }
            }
        }

        var (position, rotation, _) = FollowedRootPose(client: client, live: live);

        pose = new SdfAnchor(Position: position, Orientation: rotation);

        return true;
    }
}
