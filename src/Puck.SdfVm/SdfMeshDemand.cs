using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Puck.Abstractions.Cameras;
using Puck.Abstractions.Collections;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.SignedDistance;

namespace Puck.SdfVm;

/// <summary>
/// The demand points one residency's presentation orders its mesh residency by: the eye of every view its latest frame
/// renders (each seat's camera, the operator's, every layout slot's, every camera filmed for a screen), each with the
/// pixels a metre covers one metre in front of it. Everything whose box projects past a pixel at a demand point is
/// demanded, the nearest first by the pixels a metre covers there (<see cref="Priority(Vector3, Vector3)"/>), so the room a seat stands in
/// lands before the rest and a coarse camera's surroundings rank below a fine view's at the same distance; the bake takes
/// lattices and its off-thread work (<see cref="SdfMeshPathBake"/>) and the mesh region its owed meshes
/// (<see cref="SdfWorldTables"/>) in that order.
/// <para>Presentation alone reads it: nothing here reaches simulation state, and a mesh is the same whichever order it was
/// baked or loaded in. A view another residency renders (<see cref="SdfViewSnapshot.Elsewhere"/>) or a hidden one demands
/// nothing here; a frame with no demand point gives everything priority zero, which leaves the plan's order.</para>
/// <para>Written on the frame's thread; a read from another thread, as a diagnostic's, can see a frame's points
/// mid-update. A box is read against every point at once, its frustums included, and the read is kept for the next
/// question about the same box on the same thread, so a measure's pixel and bounds read it once.</para>
/// </summary>
public sealed class SdfMeshDemand {
    /// <summary>The nearest a demand point is counted to a box, in metres: one it stands inside, or nearer than this, ranks
    /// as though this far off, alike with every other such box.</summary>
    public const float NearDistance = 0.25f;

    /// <summary>The fraction a view's frustum sides are widened by where the view demands only inside it
    /// for detail: half as wide again, so the viewer's next steps find the meshes
    /// beside the aperture's edge at the tier their view asks.</summary>
    public const float WithinViewMargin = 0.5f;

    private Vector3[] m_points = new Vector3[4];
    private float[] m_focal = new float[4];
    // Each point's camera, begun at its near plane widened for a point that demands inside its view (m_within), and
    // whether the point has one: a point placed with no frame (Place) sees every box.
    private CameraSnapshot[] m_cameras = new CameraSnapshot[4];
    private bool[] m_within = new bool[4];
    private bool[] m_framed = new bool[4];
    // Each point's view, by the object whose view it shows and its cut (SdfViewSnapshot.Source, CutRevision), which an
    // observation matches the points it held by; a view with no source is matched by its place among those with none.
    private object?[] m_sources = new object?[4];
    private long[] m_cuts = new long[4];
    // The points the observation before held, which the next one matches its views against.
    private Viewpoint[] m_held = new Viewpoint[4];
    private int[] m_nextHeld = new int[4];
    private readonly Dictionary<ReferenceRevision, int> m_unmatched = new();
    private int m_heldCount;
    private int[] m_laneOf = new int[4];
    private int m_frustumLanes;
    // Matching a camera carries its own clocks forward. Replacing it leaves its watch queues behind.
    internal sealed class FrustumMotion {
        public double Shift;
        public double Turn;
    }
    private FrustumMotion?[] m_frustum = new FrustumMotion?[4];
    private FrustumMotion?[] m_heldFrustum = new FrustumMotion?[4];
    internal FrustumMotion? MotionOf(int index) => m_frustum[index];
    // The changes no odometer bounds since the bake last took them (TakeChanges), and whether they ran past what the list
    // holds or the solid cores moved (Hide), either of which leaves every answer open.
    private readonly List<Change> m_changes = [];
    private bool m_overflowed = true;

    /// <summary>The farthest, in metres, a point's eye moves between two observations before the move is read as a jump
    /// (<see cref="Change"/>) rather than travel: well past a step a walking or flying view takes in a frame, and well
    /// short of a teleport.</summary>
    public const float JumpMetres = 2f;
    /// <summary>The most changes the list keeps between two takes (<see cref="TakeChanges"/>) before it says only that
    /// it overflowed.</summary>
    public const int MostChanges = 256;

    /// <summary>One demand point as an observation saw it: its eye, its pixels a metre one metre in front of it, whether it
    /// demands only inside its view, whether it has a camera at all, and the camera, begun at its widened near plane for
    /// a point bounded to its view.</summary>
    /// <param name="Eye">The eye, in world space.</param>
    /// <param name="Focal">The pixels a metre one metre in front of the eye.</param>
    /// <param name="Within">Whether the point demands only inside its view's widened frustum.</param>
    /// <param name="Framed">Whether the point has a camera; a point placed with no frame sees every box.</param>
    /// <param name="Camera">The point's camera, when framed.</param>
    public readonly record struct Viewpoint(Vector3 Eye, float Focal, bool Within, bool Framed, CameraSnapshot Camera) {
        /// <summary>Returns the metres one display pixel covers at a box from this point's distance alone, whatever its view
        /// holds (<see cref="PixelAt(Vector3, Vector3)"/> without the view's test): no turn of a point bounded to its view
        /// can bring the box finer than this.</summary>
        /// <param name="center">The box's center, in world space.</param>
        /// <param name="half">The box's half extents along the world axes, none negative.</param>
        /// <returns>The pixel's size in metres.</returns>
        public float ReachAt(Vector3 center, Vector3 half) => (MathF.Max(x: NearDistance, y: DistanceTo(center: center, half: half, point: Eye)) / Focal);
        /// <summary>Returns whether this point's widened frustum refuses a box, so a point bounded to its view demands
        /// nothing of it, and how far the box may move before the frustum answers otherwise
        /// (<see cref="CameraSnapshot.FrustumSlack"/>).</summary>
        /// <param name="center">The box's center, in world space.</param>
        /// <param name="half">The box's half extents along the world axes, none negative.</param>
        /// <param name="slack">The distance, in metres, the box may move before the answer changes.</param>
        /// <returns><see langword="true"/> when the frustum refuses the box.</returns>
        public bool Refuses(Vector3 center, Vector3 half, out float slack) {
            var (x, y, z) = (new Vector3(x: half.X, y: 0f, z: 0f), new Vector3(x: 0f, y: half.Y, z: 0f), new Vector3(x: 0f, y: 0f, z: half.Z));

            slack = Camera.FrustumSlack(center: center, halfX: x, halfY: y, halfZ: z, margin: WithinViewMargin);
            return !Camera.MaySee(center: center, halfX: x, halfY: y, halfZ: z, margin: WithinViewMargin);
        }
    }
    /// <summary>A change of the demand points that no odometer bounds: a point that came (<paramref name="Before"/> none),
    /// went (<paramref name="After"/> none), or changed whether it is bounded to its view or has a frame. A pixel any box
    /// reads moves only through the points the change names, so a box neither side's pixel reaches below its own keeps
    /// its answer.</summary>
    /// <param name="Before">The point as it stood before, when it stood.</param>
    /// <param name="After">The point as it stands after, when it stands.</param>
    /// <param name="HadBefore">Whether <paramref name="Before"/> names a point.</param>
    /// <param name="HasAfter">Whether <paramref name="After"/> names a point.</param>
    /// <param name="Point">The point <paramref name="After"/> stands at among the latest observation's, below
    /// <see cref="Count"/>; -1 with none.</param>
    public readonly record struct Change(Viewpoint Before, Viewpoint After, bool HadBefore, bool HasAfter, int Point);

    /// <summary>Gets how many demand points the latest frame named.</summary>
    public int Count { get; private set; }
    /// <summary>The latest immutable display snapshot. The bake can defer applying it to its working points while a
    /// measure runs. Readers of the snapshot use the current capture immediately.</summary>
    public SdfDisplayDemand Display { get; private set; } = SdfDisplayDemand.Empty;
    /// <summary>Gets the share of each view's display rows the points demand for, as the latest observation gave it
    /// (<see cref="Observe"/>); one before any.</summary>
    public float Rows { get; private set; } = 1f;
    /// <summary>Gets the points' revision, which advances each time they change: an observation applied or a point
    /// placed. A residency observes only a display demand snapshot that differs from the one it holds
    /// (<see cref="SdfDisplayDemand"/>), so the revision stands while no reader camera moves, comes or leaves and no
    /// reader's display scale changes: a still view's revision never moves. Safe to read from any thread.</summary>
    public long Revision => Volatile.Read(location: ref m_version);

    /// <summary>Gets the demand points' travel, in metres a display pixel covers: each observation adds the most any point
    /// it matched moved over that point's pixels a metre. A box's <see cref="PixelAt(Vector3, Vector3)"/> answer moves
    /// by no more than the travel between two observations, divided by the units the box is measured in, together with
    /// <see cref="Scale"/> and <see cref="Changes"/>: a box's distance from a point moves no more than the point does,
    /// and the near clamp keeps that bound.</summary>
    public double Travel { get; private set; }
    /// <summary>Gets the demand points' change of scale: each observation adds the largest magnitude of the natural
    /// logarithm of a matched point's pixels a metre over what they were. A point's pixel at a fixed distance is
    /// multiplied by at most <c>e</c> to the scale between two observations, either way.</summary>
    public double Scale { get; private set; }
    private int FrustumStride => m_frustumLanes.AlignUp(alignment: Vector256<float>.Count);
    /// <summary>Gets the changes no odometer bounds since the bake last took them (<see cref="TakeChanges"/>).</summary>
    public IReadOnlyList<Change> Changes => m_changes;

    /// <summary>Hands over the changes since the last hand-over and starts the next list, for the one bake that measures by
    /// this demand.</summary>
    /// <param name="overflowed">Whether more changes came than the list keeps (<see cref="MostChanges"/>), none was
    /// observed yet, or the solid cores moved (<see cref="Hide"/>), so every answer may have moved.</param>
    /// <returns>The changes, valid until the next observation.</returns>
    public IReadOnlyList<Change> TakeChanges(out bool overflowed) {
        overflowed = m_overflowed;
        m_overflowed = false;
        m_taken.Clear();
        m_taken.AddRange(collection: m_changes);
        m_changes.Clear();
        return m_taken;
    }

    private readonly List<Change> m_taken = [];
    // The one bake that measures by these points reads them off the frame's thread from posting its measure until it
    // joins it (SdfMeshPathBake.JoinMeasure). Invariant: the points change only while no measure is posted. Enforced by
    // the two doors that change them, which ask that bake first: Place joins the measure (BeforeChange); Observe asks
    // whether one runs without waiting (MayChange) and, while one does, keeps its views staged (m_staged) for the bake
    // to apply once it has collected the measure and before it posts the next (ApplyStaged).
    internal Action? BeforeChange { get; set; }
    internal Func<bool>? MayChange { get; set; }
    // The latest observation's views not yet applied to the points: each view's point, the object whose view it shows and
    // its cut. A frame's views are borrowed until its source's next capture, so the observation keeps its own copy.
    private Viewpoint[] m_staged = new Viewpoint[4];
    private object?[] m_stagedSources = new object?[4];
    private long[] m_stagedCuts = new long[4];
    private int m_stagedCount;
    private bool m_stagedOwed;
    private readonly HashSet<Viewpoint> m_uniqueCameras = [];
    // The points in lanes (Lanes), and one more each time they change, which a kept read (BoxRead) is keyed by.
    private PointLanes m_lanes = new(capacity: 0);
    private long m_version;


    /// <summary>Reads the demand points from a frame's views, after them from the views of its world another residency
    /// renders (<see cref="SdfFrameContent.BorrowedDemand"/>), and last from where its views are heading
    /// (<see cref="SdfFrameContent.AnticipatedViews"/>): each view's eye, and its pixels a metre one metre in front of
    /// it, from the height its sizes are measured in (<see cref="SdfViewSnapshot.DemandHeight"/>) or else its share of
    /// the output's height, and its field of view. A view that demands only inside its frustum
    /// demands nothing of a box wholly outside it, widened by
    /// <see cref="WithinViewMargin"/> and begun at its near plane. The points keep the views' order, so the first is the
    /// primary seat's while that seat is presented here. Each view is matched to the point it held before by its source
    /// and cut, or by its place among the views with none: a matched point's moves add to the odometers
    /// (<see cref="Travel"/>, <see cref="Scale"/>, and its frustum lane's shift and turn when it is bounded to its view),
    /// and any other change is listed (<see cref="Changes"/>). While the bake that measures by these points still runs a
    /// measure, the points stand as they were and the observation takes effect once that measure completes, the latest
    /// observation replacing any held before it; this never waits for the measure.</summary>
    /// <param name="demand">The latest mapped display demand.</param>
    /// <param name="rows">The share of each view's display rows its points demand for
    /// (<see cref="Puck.SignedDistance.SdfTolerance.BakeRows"/>): one measures a tier's cell against the display itself, a
    /// half against one half as tall, so every reading of a point's pixel is in the pixels the tolerance admits.</param>
    public void Observe(SdfDisplayDemand demand, float rows = 1f) {
        Display = demand;
        Rows = rows;
        Stage(demand: demand);
        if (MayChange?.Invoke() ?? true) {
            ApplyStaged();
        } else {
            SdfResidencyWork.ProcessWork.Count(kind: SdfResidencyWork.DemandObservationsHeld);
        }
    }
    // Replaces the staged observation with the presentation's latest mapped cameras.
    private void Stage(SdfDisplayDemand demand) {
        var observers = demand.Observers;
        var total = observers.Length;

        if (m_staged.Length < total) {
            var capacity = ArrayCapacity.Grown(m_staged.Length, total);

            Array.Resize(array: ref m_staged, newSize: capacity);
            Array.Resize(array: ref m_stagedSources, newSize: capacity);
            Array.Resize(array: ref m_stagedCuts, newSize: capacity);
        }
        m_uniqueCameras.Clear();
        var count = 0;
        for (var index = 0; index < total; index++) {
            var view = observers[index];
            var camera = view.Camera;
            var focal = (view.Priority * Rows);
            var held = camera with { Near = camera.Near * SdfMeshCull.NearKeeps };

            var point = new Viewpoint(Camera: held, Eye: camera.Position, Focal: focal, Framed: true, Within: true);
            if (!m_uniqueCameras.Add(point)) { continue; }
            m_staged[count] = point;
            m_stagedSources[count] = view.Source;
            m_stagedCuts[count] = view.CutRevision;
            count++;
        }
        Array.Clear(m_stagedSources, count, Math.Max(0, m_stagedCount - count));
        m_stagedCount = count;
        m_stagedOwed = true;
    }
    // Applies the staged observation to the points, when one is staged: each staged view is matched to the point it held
    // before, its moves adding to the odometers, and every other change is listed. Called only while no measure is
    // posted (the invariant above): by Observe when the bake answers that none runs, and by the bake once it collects
    // one.
    internal void ApplyStaged() {
        if (!m_stagedOwed) { return; }
        m_stagedOwed = false;
        if (m_stagedCount == Count) {
            var index = 0;
            while (index < Count && m_staged[index] == PointAt(index: index) &&
                ReferenceEquals(m_stagedSources[index], m_sources[index]) && m_stagedCuts[index] == m_cuts[index]) { index++; }
            if (index == Count) { return; }
        }

        var count = 0;
        var travel = 0f;
        var scale = 0f;
        Hold();
        EnsureCapacity(m_stagedCount);
        for (var index = 0; (index < m_stagedCount); index++) {
            var point = m_staged[index];
            var source = m_stagedSources[index];
            var cut = m_stagedCuts[index];
            var within = point.Within;
            var held = point.Camera;
            var focal = point.Focal;
            var before = Match(source: source, cut: cut);
            FrustumMotion? motion = null;

            // A point that jumped (a teleport, a cut) is read as one that went and one that came: the boxes either side
            // reaches are measured again, rather than every box a jump's travel would make due.
            if ((before < 0) || (m_held[before].Within != within) || !m_held[before].Framed || (Vector3.Distance(value1: m_held[before].Eye, value2: point.Eye) > JumpMetres)) {
                if (before >= 0) { Changed(before: m_held[before], hadBefore: true, after: point, hasAfter: true, point: count); } else { Changed(before: default, hadBefore: false, after: point, hasAfter: true, point: count); }
            } else {
                var was = m_held[before];

                // A distance moves no more than the eye does; a pixel at a fixed distance by the focal's ratio.
                travel = MathF.Max(x: travel, y: (Vector3.Distance(value1: was.Eye, value2: point.Eye) / focal));
                scale = MathF.Max(x: scale, y: MathF.Abs(x: MathF.Log(x: (focal / was.Focal))));
                motion = m_heldFrustum[before];
                if (motion is not null && held != was.Camera) {
                    motion.Shift += Vector3.Distance(was.Eye, point.Eye) + MathF.Abs(held.Near - was.Camera.Near);
                    motion.Turn += held.FrustumTurn(other: was.Camera, margin: WithinViewMargin);
                }
            }
            m_frustum[count] = within ? motion ?? new FrustumMotion() : null;
            m_points[count] = point.Eye;
            m_focal[count] = focal;
            m_within[count] = within;
            m_framed[count] = true;
            m_cameras[count] = held;
            m_sources[count] = source;
            m_cuts[count] = cut;
            count++;
        }
        for (var before = 0; (before < m_heldCount); before++) {
            if (m_nextHeld[before] != Matched) { Changed(before: m_held[before], hadBefore: true, after: default, hasAfter: false, point: -1); }
        }
        m_unmatched.Clear();
        Array.Clear(m_sources, count, Math.Max(0, m_heldCount - count));
        Travel += travel;
        Scale += scale;
        Array.Clear(m_frustum, count, Math.Max(0, m_heldCount - count));
        Array.Clear(m_heldFrustum, 0, m_heldCount);
        Count = count;
        LayFrustums();
        Lanes();
    }
    private void LayFrustums() {
        var lanes = 0;
        for (var index = 0; index < Count; index++) {
            m_laneOf[index] = m_within[index] ? lanes++ : -1;
        }
        m_frustumLanes = lanes;
    }

    // Keeps the points the latest observation held, for the next one to match its views against.
    private void Hold() {
        if (m_held.Length < Count) {
            Array.Resize(array: ref m_held, newSize: m_points.Length);
            Array.Resize(array: ref m_nextHeld, newSize: m_points.Length);
            Array.Resize(ref m_heldFrustum, m_points.Length);
        }
        m_unmatched.Clear();
        for (var index = Count - 1; index >= 0; index--) {
            m_held[index] = PointAt(index: index);
            m_heldFrustum[index] = m_frustum[index];
            var key = ViewIdentity(source: m_sources[index], cut: m_cuts[index]);
            m_nextHeld[index] = m_unmatched.GetValueOrDefault(key, -1);
            m_unmatched[key] = index;
        }
        m_heldCount = Count;
    }

    private const int Matched = -2;

    private static ReferenceRevision ViewIdentity(object? source, long cut) => new(source, source is null ? 0L : cut);

    private int Match(object? source, long cut) {
        var key = ViewIdentity(source: source, cut: cut);
        if (!m_unmatched.TryGetValue(key, out var index)) { return -1; }
        var next = m_nextHeld[index];
        if (next < 0) { _ = m_unmatched.Remove(key); } else { m_unmatched[key] = next; }
        m_nextHeld[index] = Matched;
        return index;
    }
    // Lists a change no odometer bounds, or notes that the list overflowed.
    private void Changed(Viewpoint before, bool hadBefore, Viewpoint after, bool hasAfter, int point) {
        if (m_changes.Count >= MostChanges) {
            m_overflowed = true;
            return;
        }
        m_changes.Add(item: new Change(After: after, Before: before, HadBefore: hadBefore, HasAfter: hasAfter, Point: point));
    }
    /// <summary>Returns a demand point as the latest observation holds it.</summary>
    /// <param name="index">The point, below <see cref="Count"/>.</param>
    /// <returns>The point.</returns>
    public Viewpoint PointAt(int index) => new(Camera: m_cameras[index], Eye: m_points[index], Focal: m_focal[index], Framed: m_framed[index], Within: m_within[index]);
    private void EnsureCapacity(int required) {
        if (required <= m_points.Length) { return; }
        var capacity = ArrayCapacity.Grown(m_points.Length, required);
        Array.Resize(ref m_points, capacity);
        Array.Resize(ref m_focal, capacity);
        Array.Resize(ref m_cameras, capacity);
        Array.Resize(ref m_within, capacity);
        Array.Resize(ref m_framed, capacity);
        Array.Resize(ref m_sources, capacity);
        Array.Resize(ref m_cuts, capacity);
        Array.Resize(ref m_laneOf, capacity);
        Array.Resize(ref m_frustum, capacity);
    }
    /// <summary>Adds a demand point after those the latest frame named: an eye with its
    /// pixels a metre one metre in front of it, for a plan made with no frame (an offline audit at a chosen eye).</summary>
    /// <param name="eye">The eye's position, in world space.</param>
    /// <param name="height">The view's height in display pixels; at least one.</param>
    /// <param name="tanHalfFieldOfView">The tangent of half the view's vertical field of view; positive.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="tanHalfFieldOfView"/> is not positive.</exception>
    public void Place(Vector3 eye, uint height, float tanHalfFieldOfView) {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: tanHalfFieldOfView);
        BeforeChange?.Invoke();

        EnsureCapacity(Count + 1);
        m_points[Count] = eye;
        m_frustum[Count] = null;
        m_within[Count] = false;
        m_framed[Count] = false;
        m_focal[Count] = ((Math.Max(val1: height, val2: 1u) * 0.5f) / tanHalfFieldOfView);
        m_sources[Count] = null;
        m_cuts[Count] = 0L;
        m_laneOf[Count] = -1;
        Changed(before: default, hadBefore: false, after: PointAt(index: Count), hasAfter: true, point: Count);
        Count++;
        Lanes();
    }
    /// <summary>Returns the metres one display pixel covers at a box from the demand point that sees it finest: the
    /// distance from the eye to the box, no nearer than <see cref="NearDistance"/>, over the point's pixels a metre; what
    /// a tier's cell is measured against (<see cref="SdfMeshTier.Of"/>). A point that demands only inside its view
    /// counts for no box outside it.</summary>
    /// <param name="center">The box's center, in world space.</param>
    /// <param name="half">The box's half extents along the world axes, none negative.</param>
    /// <returns>The pixel's size in metres; infinity with no demand point.</returns>
    public float PixelAt(Vector3 center, Vector3 half) => ((Count == 0) ? float.PositiveInfinity : PixelOf(read: Read(center: center, half: half)));
    /// <summary>Returns the metres one display pixel covers at a box from the demand point that sees it finest
    /// (<see cref="PixelAt(Vector3, Vector3)"/>), and which point that is.</summary>
    /// <param name="center">The box's center, in world space.</param>
    /// <param name="half">The box's half extents along the world axes, none negative.</param>
    /// <param name="point">The demand point that sees the box finest, below <see cref="Count"/>; -1 with none.</param>
    /// <returns>The pixel's size in metres; infinity with no demand point.</returns>
    public float PixelAt(Vector3 center, Vector3 half, out int point) {
        point = -1;
        return ((Count == 0) ? float.PositiveInfinity : FinestOf(point: out point, read: Read(center: center, half: half)));
    }
    // The finest pixel a read box is demanded at, and the point demanding it so.
    private static float FinestOf(BoxRead read, out int point) {
        var finest = PixelOf(read: read);

        point = (float.IsFinite(f: finest) ? read.Lanes!.Points[read.Demanded.AsSpan(start: 0, length: read.Lanes.Stride).IndexOf(value: finest)] : -1);
        return finest;
    }
    // The finest pixel a read box is demanded at.
    private static float PixelOf(BoxRead read) {
        var lanes = read.Lanes!;
        ref var demanded = ref MemoryMarshal.GetArrayDataReference(array: read.Demanded);
        var least = Vector256.Create(value: float.PositiveInfinity);

        for (var at = 0; (at < lanes.Stride); at += Vector256<float>.Count) { least = Vector256.Min(left: least, right: Vector256.LoadUnsafe(elementOffset: ((nuint)at), source: ref demanded)); }

        return Least(values: least);
    }
    /// <summary>Returns the metres one display pixel covers at a planned group's box (<see cref="PixelAt(Vector3, Vector3)"/>),
    /// in the group's own units: a dynamic group's box is carried into world space by its slot's transform among
    /// <paramref name="transforms"/>, and its pixel read in the slot's units (<see cref="SdfMeshGeometryBuilder.UnitsOf"/>),
    /// since its lattice is in that frame. What a plan asks each group's tier of (<see cref="SdfMeshTier.Of"/>).</summary>
    /// <param name="group">The group, its box set.</param>
    /// <param name="transforms">The dynamic transforms the plan is made at.</param>
    /// <returns>The pixel's size in the group's units; infinity with no demand point.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="group"/> or <paramref name="transforms"/> is
    /// <see langword="null"/>.</exception>
    public float PixelAt(SdfMeshBakeGroup group, IReadOnlyList<DynamicTransform> transforms) {
        var (center, half, units) = WorldBoxOf(group: group, transforms: transforms);

        return (PixelAt(center: center, half: half) / units);
    }
    /// <summary>Returns a box's priority at the demand point that ranks it highest. A box whose diagonal projects past a
    /// pixel there is demanded, and ranks by the pixels a metre covers at its distance, one plus the point's pixels a
    /// metre over the distance from its eye to the box, no nearer than <see cref="NearDistance"/>: the nearer, and the
    /// finer the view, the sooner, whatever the box's size. A box under a pixel ranks below every demanded one, by the
    /// share of a pixel it covers. Zero with no demand point, or with none whose view may hold the box.</summary>
    /// <param name="center">The box's center, in world space.</param>
    /// <param name="half">The box's half extents along the world axes, none negative.</param>
    /// <returns>The priority: past one for a demanded box, below one for another.</returns>
    public float Priority(Vector3 center, Vector3 half) {
        return PriorityOf(pixel: PixelAt(center: center, half: half), half: half);
    }
    /// <summary>The share finer than it is seen a box that holds one of a fixed number of slots is ranked at when it
    /// competes for them again (<see cref="Priority(Vector3, Vector3, bool)"/>): a holder ranks as though it stood at four
    /// fifths of its distance, so a box that only matches it, or edges past it as both move, takes no slot from it, and a
    /// population that crowds a budget keeps its holders frame after frame rather than trading slots at the boundary.</summary>
    public const float HeldShare = 1.25f;

    /// <summary>Returns a box's priority (<see cref="Priority(Vector3, Vector3)"/>) as a candidate for one of a fixed
    /// number of slots: a box that holds one already ranks as though <see cref="HeldShare"/> times finer, the hysteresis
    /// every budget a residency fills by nearness shares (the screen slots, the bounded media's table).</summary>
    /// <param name="center">The box's center, in world space.</param>
    /// <param name="half">The box's half extents along the world axes, none negative.</param>
    /// <param name="held">Whether the box holds a slot of the budget now.</param>
    /// <returns>The priority, past one for a demanded box, below one for another; zero with no demand point that may see
    /// the box, held or not.</returns>
    public float Priority(Vector3 center, Vector3 half, bool held) {
        return PriorityOf(pixel: (PixelAt(center: center, half: half) / (held ? HeldShare : 1f)), half: half);
    }
    internal static float PriorityOf(float pixel, Vector3 half) {
        var density = 1f / pixel;
        var size = (2f * half.Length()) * density;
        return size >= 1f ? 1f + density : size;
    }
    /// <summary>Returns whether a box is in view: some demand point's view may see it, its frustum widened by
    /// <see cref="WithinViewMargin"/> so the viewer's next steps and turns find it, or a point placed with no frame
    /// (<see cref="Place"/>) stands, or no demand point does, so nothing ranks the box behind another (a boot or an
    /// arrival before any view). What the bake orders its work by and what it owes the frame first.</summary>
    /// <param name="center">The box's center, in world space.</param>
    /// <param name="half">The box's half extents along the world axes, none negative.</param>
    /// <returns><see langword="true"/> when the box is in view.</returns>
    public bool Sees(Vector3 center, Vector3 half) {
        if (Count == 0) { return true; }

        // An unframed point's planes hold every box; a pad's refuse it.
        var read = Read(center: center, half: half);

        return (read.Refused.AsSpan(start: 0, length: read.Lanes!.Stride).IndexOf(value: 0) >= 0);
    }
    /// <summary>Returns whether a planned group's box is in view (<see cref="Sees(Vector3, Vector3)"/>): a dynamic
    /// group's box carried into world space by its slot's transform among <paramref name="transforms"/>.</summary>
    /// <param name="group">The group, its box set.</param>
    /// <param name="transforms">The dynamic transforms the plan is made at.</param>
    /// <returns><see langword="true"/> when the group's box is in view.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="group"/> or <paramref name="transforms"/> is
    /// <see langword="null"/>.</exception>
    public bool Sees(SdfMeshBakeGroup group, IReadOnlyList<DynamicTransform> transforms) {
        var (center, half, _) = WorldBoxOf(group: group, transforms: transforms);

        return Sees(center: center, half: half);
    }
    // A planned group's box in world space, and the units its lattice is in: a dynamic group's carried out of its slot's
    // frame by the slot's transform among the plan's, in the slot's units (SdfMeshGeometryBuilder.UnitsOf); any other
    // group's as planned, in metres.
    internal static (Vector3 Center, Vector3 Half, float Units) WorldBoxOf(SdfMeshBakeGroup group, IReadOnlyList<DynamicTransform> transforms) {
        ArgumentNullException.ThrowIfNull(argument: group);
        ArgumentNullException.ThrowIfNull(argument: transforms);

        var center = ((group.Low + group.High) * 0.5f);
        var half = Vector3.Abs(value: ((group.High - group.Low) * 0.5f));

        if (!group.Dynamic || (group.Slot >= transforms.Count)) { return (center, half, 1f); }

        var transform = transforms[group.Slot];
        var box = SdfMeshBox.Carried(center: center, half: half, transform: transform);

        return (box.Center, box.AxisHalf, SdfMeshGeometryBuilder.UnitsOf(transform: transform));
    }
    /// <summary>Returns the distance from the nearest demand point's eye to a box, zero inside it, or infinity with no
    /// demand point.</summary>
    /// <param name="center">The box's center, in world space.</param>
    /// <param name="half">The box's half extents along the world axes, none negative.</param>
    /// <returns>The distance in metres.</returns>
    public float Distance(Vector3 center, Vector3 half) {
        var nearest = float.PositiveInfinity;

        for (var index = 0; (index < Count); index++) {
            nearest = MathF.Min(x: nearest, y: DistanceTo(center: center, half: half, point: m_points[index]));
        }

        return nearest;
    }
    /// <summary>Returns the distance from one demand point's eye to a box, zero inside it.</summary>
    /// <param name="index">The point, below <see cref="Count"/>.</param>
    /// <param name="center">The box's center, in world space.</param>
    /// <param name="half">The box's half extents along the world axes, none negative.</param>
    /// <returns>The distance in metres.</returns>
    public float DistanceFrom(int index, Vector3 center, Vector3 half) => DistanceTo(center: center, half: half, point: m_points[index]);
    /// <summary>Returns a demand point's eye.</summary>
    /// <param name="index">The point, below <see cref="Count"/>.</param>
    /// <returns>The eye's position.</returns>
    public Vector3 Point(int index) => m_points[index];
    /// <summary>Returns the pixels a metre covers one metre in front of a demand point.</summary>
    /// <param name="index">The point, below <see cref="Count"/>.</param>
    /// <returns>The pixels a metre.</returns>
    public float PixelsPerMetre(int index) => m_focal[index];
    /// <summary>Returns whether a demand point is bounded by a camera. A point placed without a view is omnidirectional.</summary>
    /// <param name="index">The point, below <see cref="Count"/>.</param>
    /// <returns><see langword="true"/> for a point bounded to its view's frustum.</returns>
    public bool WithinView(int index) => m_within[index];
    /// <summary>Returns the world-axis box about a draw's host box where a frame places it
    /// (<see cref="SdfMeshBox.TryOf"/>).</summary>
    /// <param name="draw">The draw.</param>
    /// <param name="transforms">The frame's dynamic transforms.</param>
    /// <param name="center">The box's center; the origin for a draw no host box bounds.</param>
    /// <param name="half">The box's half extents along the world axes; zero for a draw no host box bounds.</param>
    /// <returns><see langword="false"/> for a draw no host box bounds (a skinned body's).</returns>
    public static bool BoxOf(in SdfMeshDraw draw, IReadOnlyList<DynamicTransform> transforms, out Vector3 center, out Vector3 half) {
        var boxed = SdfMeshBox.TryOf(box: out var box, draw: in draw, transforms: transforms);

        center = box.Center;
        half = box.AxisHalf;
        return boxed;
    }

    /// <summary>How a box stands toward the demand points that could move its tier past a pixel, its band's top: the
    /// points whose distance alone puts the box's pixel at or under the top count (the rest read it no finer however they
    /// turn, and cannot become its finest while it moves less than <paramref name="Clearance"/>).</summary>
    /// <param name="Focal">The fewest pixels a metre among the counted points: a box that moves a distance moves its
    /// pixel by at most that distance over this; infinity with none counted.</param>
    /// <param name="Clearance">The least distance, in metres, the box may move before a point not counted could put its
    /// pixel under the top; infinity with none uncounted.</param>
    /// <param name="Beyond">The least pixel an uncounted point's distance puts the box at; infinity with none.</param>
    /// <param name="PlaneSlack">The minimum distance before a counted frustum can change its intersection.</param>
    public readonly record struct Bounds(float Focal, float Clearance, float Beyond, float PlaneSlack) {
        public static Bounds None { get; } = new(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity,
            float.PositiveInfinity);

        public Bounds Join(Bounds other) => new(
            Beyond: MathF.Min(x: Beyond, y: other.Beyond),
            Clearance: MathF.Min(x: Clearance, y: other.Clearance),
            Focal: MathF.Min(x: Focal, y: other.Focal),
            PlaneSlack: MathF.Min(x: PlaneSlack, y: other.PlaneSlack)
        );
    }

    /// <summary>Returns conservative distance and frustum bounds for a box at its current tier.</summary>
    internal Bounds BoundsOf(Vector3 center, Vector3 half, float units, float top, Span<FrustumBound> frustums) =>
        Count == 0 ? Bounds.None : BoundsOfRead(read: Read(center: center, half: half), top: top, units: units, frustums: frustums);

    internal readonly record struct FrustumBound(float Slack, float Reach);

    private Bounds BoundsOfRead(BoxRead read, float units, float top, Span<FrustumBound> frustums) {
        var stride = FrustumStride;

        var (center, half) = (read.Center, read.Half);
        var lanes = read.Lanes!;
        var inverse = Vector256.Create(value: (1f / units));
        var unit = Vector256.Create(value: units);
        var tops = Vector256.Create(value: top);
        var infinity = Vector256.Create(value: float.PositiveInfinity);
        var (cx, cy, cz) = (Vector256.Create(value: center.X), Vector256.Create(value: center.Y), Vector256.Create(value: center.Z));
        var extent = Vector256.Create(value: ((half.X + half.Y) + half.Z));
        var (beyond, clearance, focal) = (infinity, infinity, infinity);
        var planeSlack = infinity;
        ref var pixels = ref MemoryMarshal.GetArrayDataReference(array: read.Pixel);
        ref var slackOf = ref MemoryMarshal.GetArrayDataReference(array: read.Slack);
        ref var real = ref MemoryMarshal.GetArrayDataReference(array: lanes.Real);
        ref var focals = ref MemoryMarshal.GetArrayDataReference(array: lanes.Focal);
        ref var xs = ref MemoryMarshal.GetArrayDataReference(array: lanes.X);
        ref var ys = ref MemoryMarshal.GetArrayDataReference(array: lanes.Y);
        ref var zs = ref MemoryMarshal.GetArrayDataReference(array: lanes.Z);
        for (var at = 0; (at < lanes.Stride); at += Vector256<float>.Count) {
            var offset = ((nuint)at);
            var pixel = (Vector256.LoadUnsafe(elementOffset: offset, source: ref pixels) * inverse);
            var stands = Vector256.LoadUnsafe(elementOffset: offset, source: ref real).AsSingle();
            var past = Vector256.GreaterThan(left: pixel, right: tops);
            var over = (past & stands);
            var counted = Vector256.AndNot(left: stands, right: past);
            var lensing = Vector256.LoadUnsafe(elementOffset: offset, source: ref focals);

            beyond = Vector256.Min(left: beyond, right: Vector256.ConditionalSelect(condition: over, left: pixel, right: infinity));
            clearance = Vector256.Min(left: clearance, right: Vector256.ConditionalSelect(condition: over, left: (((pixel - tops) * lensing) * unit), right: infinity));
            focal = Vector256.Min(left: focal, right: Vector256.ConditionalSelect(condition: counted, left: lensing, right: infinity));
            if (at >= stride) { continue; }

            // The frustum lanes: a counted point bounded to its view watches its frustum.
            var dx = (Vector256.LoadUnsafe(elementOffset: offset, source: ref xs) - cx);
            var dy = (Vector256.LoadUnsafe(elementOffset: offset, source: ref ys) - cy);
            var dz = (Vector256.LoadUnsafe(elementOffset: offset, source: ref zs) - cz);
            var reach = (Vector256.Sqrt(vector: (((dx * dx) + (dy * dy)) + (dz * dz))) + extent);
            var slack = Vector256.LoadUnsafe(elementOffset: offset, source: ref slackOf);
            var watched = Vector256.ConditionalSelect(counted, slack, infinity);
            planeSlack = Vector256.Min(planeSlack, watched);
            for (var lane = 0; lane < Vector256<float>.Count; lane++) {
                var point = lanes.Points[at + lane];
                var margin = watched.GetElement(lane);
                if (point < 0 || !float.IsFinite(margin)) { continue; }
                ref var bound = ref frustums[point];
                bound = new(MathF.Min(bound.Slack, margin), MathF.Max(bound.Reach, reach.GetElement(lane)));
            }
        }

        return new Bounds(Beyond: Least(values: beyond), Clearance: Least(values: clearance), Focal: Least(values: focal),
            PlaneSlack: Least(values: planeSlack));
    }
    // The least of a vector's lanes.
    private static float Least(Vector256<float> values) {
        var least = float.PositiveInfinity;

        for (var lane = 0; (lane < Vector256<float>.Count); lane++) { least = MathF.Min(x: least, y: values.GetElement(index: lane)); }
        return least;
    }

    // The points in lanes, a vector's worth at a time: first the points bounded to their views, in their order, each at
    // its frustum lane, padded to whole vectors, then the rest, padded too. Each lane holds its
    // point (-1 for a pad), whether a point stands there, its eye and pixels a metre, and its frustum's near plane and
    // four sides widened by WithinViewMargin (CameraSnapshot.BoundingPlanes), PlaneLanes lanes a plane in their order
    // (the unit normal's three, its offset, and the normal's three magnitudes). An unframed point's planes hold every
    // box and a pad's refuse it, and a pad's pixel is infinite. Built whole each time the points change, into new arrays
    // when they outgrow the old, so a reader on another thread indexes only arrays as long as the stride it read.
    private const int PlaneLanes = 7;
    private sealed class PointLanes(int capacity) {
        public readonly int[] Points = new int[capacity];
        public readonly int[] Real = new int[capacity];
        public readonly float[] X = new float[capacity];
        public readonly float[] Y = new float[capacity];
        public readonly float[] Z = new float[capacity];
        public readonly float[] Focal = new float[capacity];
        public readonly float[] Planes = new float[(capacity * CameraSnapshot.BoundingPlaneCount * PlaneLanes)];
        public int Framed;
        public int Stride;

        public int Capacity => X.Length;
    }
    // Lays the points out in lanes after they change.
    private void Lanes() {
        var framedStride = FrustumStride;
        var rest = 0;

        for (var index = 0; (index < Count); index++) {
            if (m_laneOf[index] < 0) { rest++; }
        }

        var stride = (framedStride + rest.AlignUp(alignment: Vector256<float>.Count));
        var lanes = m_lanes;

        if (lanes.Capacity < stride) { lanes = new PointLanes(capacity: ArrayCapacity.Grown(lanes.Capacity, stride)); }
        lanes.Points.AsSpan(start: 0, length: stride).Fill(value: -1);

        var next = framedStride;

        for (var index = 0; (index < Count); index++) { lanes.Points[((m_laneOf[index] is >= 0 and var lane) ? lane : next++)] = index; }

        Span<Vector4> planes = stackalloc Vector4[CameraSnapshot.BoundingPlaneCount];
        var width = lanes.Capacity;

        for (var at = 0; (at < stride); at++) {
            var index = lanes.Points[at];
            var point = (index >= 0);

            lanes.Real[at] = (point ? -1 : 0);
            lanes.X[at] = (point ? m_points[index].X : 0f);
            lanes.Y[at] = (point ? m_points[index].Y : 0f);
            lanes.Z[at] = (point ? m_points[index].Z : 0f);
            lanes.Focal[at] = (point ? m_focal[index] : 0f);
            if (point && m_framed[index]) {
                m_cameras[index].BoundingPlanes(margin: WithinViewMargin, planes: planes);
            } else {
                planes.Fill(value: new Vector4(x: 0f, y: 0f, z: 0f, w: (point ? -1f : 1f)));
            }
            for (var plane = 0; (plane < CameraSnapshot.BoundingPlaneCount); plane++) {
                var lane = ((plane * PlaneLanes * width) + at);
                var (normal, offset) = (new Vector3(x: planes[plane].X, y: planes[plane].Y, z: planes[plane].Z), planes[plane].W);

                lanes.Planes[lane] = normal.X;
                lanes.Planes[(lane + width)] = normal.Y;
                lanes.Planes[(lane + (2 * width))] = normal.Z;
                lanes.Planes[(lane + (3 * width))] = offset;
                lanes.Planes[(lane + (4 * width))] = MathF.Abs(x: normal.X);
                lanes.Planes[(lane + (5 * width))] = MathF.Abs(x: normal.Y);
                lanes.Planes[(lane + (6 * width))] = MathF.Abs(x: normal.Z);
            }
        }
        lanes.Framed = framedStride;
        lanes.Stride = stride;
        m_lanes = lanes;
        m_version++;
    }

    // One box read against every point (Read), by lane: each point's pixel there, the pixel it demands the box at (its
    // pixel, or infinity for a point bounded to its view whose frustum refuses the box), and its frustum's answer, whether
    // it refuses the box and how far the box may move before the answer changes (CameraSnapshot.FrustumSlack), with the
    // lanes, the demand, its points' version and the box it was read for. Each thread keeps its own, a few boxes by their
    // hash, so a diagnostic reading on its own thread keeps no measure's read from it, and a measure of a shared
    // geometry reads each copy once for its pixel and its bounds.
    private sealed class BoxRead {
        public float[] Pixel = [];
        public float[] Demanded = [];
        public float[] Slack = [];
        public int[] Refused = [];
        public PointLanes? Lanes;
        public SdfMeshDemand? Demand;
        public long Version;
        public SdfSolidCore[]? Cores;
        public Vector3 Center;
        public Vector3 Half;
    }
    [ThreadStatic] private static BoxRead[]? ThreadReads;
    private const int KeptReads = 32;

    // Reads a box against every point, a vector of points at a time, or keeps this thread's latest read where it was of
    // the same box at the same points.
    private BoxRead Read(Vector3 center, Vector3 half) {
        var reads = (ThreadReads ??= NewReads());
        var hash = ProbeHash.Create();

        hash.AddBits(value: center);
        hash.AddBits(value: half);

        var read = reads[(int)(hash.Value & (KeptReads - 1))];

        if (!ReferenceEquals(objA: read.Demand, objB: this) || (read.Version != m_version) || !ReferenceEquals(objA: read.Cores, objB: Volatile.Read(location: ref m_cores)) || (read.Center != center) || (read.Half != half)) { ReadInto(center: center, half: half, read: read); }
        return read;
    }
    // The solid cores of the program the demand serves (Hide), each of which hides the boxes behind it from a framed point.
    private SdfSolidCore[] m_cores = [];

    /// <summary>Takes the solid cores a program's instances carry (<see cref="SdfInstanceRange.Core"/>), as the program found
    /// them where it was built, so taking a program costs its cores and never its instances: from then on a
    /// framed demand point refuses a box a core hides from it as it refuses a box past its frustum, so the box's tier is
    /// what no point demands, and its slack toward that point is how far the point may move with the box still
    /// hidden. Cores that differ from those held move what any box reads against any point, as an overflow of the changes
    /// does: the next <see cref="TakeChanges"/> says it overflowed, so the bake measures every box again, a core that left
    /// uncovering what it hid and one that came hiding what lies behind it. Called only while no measure reads the
    /// points, as the points' own changes are.</summary>
    /// <param name="cores">The program's distinct cores (<see cref="SdfProgram.SolidCores"/>).</param>
    /// <exception cref="ArgumentNullException"><paramref name="cores"/> is <see langword="null"/>.</exception>
    public void Hide(IReadOnlyList<SdfSolidCore> cores) {
        ArgumentNullException.ThrowIfNull(argument: cores);

        var held = Volatile.Read(location: ref m_cores);

        if (held.Length == cores.Count) {
            var same = true;

            for (var index = 0; (same && (index < held.Length)); index++) { same = (held[index] == cores[index]); }
            if (same) { return; }
        }
        Volatile.Write(location: ref m_cores, value: [.. cores]);
        m_overflowed = true;
    }
    // Reads a box against every point into a read, a vector of points at a time.
    private void ReadInto(BoxRead read, Vector3 center, Vector3 half) {
        var version = m_version;
        var lanes = m_lanes;
        var stride = lanes.Stride;
        var width = lanes.Capacity;

        if (read.Pixel.Length < stride) {
            read.Pixel = new float[width];
            read.Demanded = new float[width];
            read.Slack = new float[width];
            read.Refused = new int[width];
        }

        var (cx, cy, cz) = (Vector256.Create(value: center.X), Vector256.Create(value: center.Y), Vector256.Create(value: center.Z));
        var (hx, hy, hz) = (Vector256.Create(value: half.X), Vector256.Create(value: half.Y), Vector256.Create(value: half.Z));
        var near = Vector256.Create(value: NearDistance);
        var infinity = Vector256.Create(value: float.PositiveInfinity);
        ref var x = ref MemoryMarshal.GetArrayDataReference(array: lanes.X);
        ref var y = ref MemoryMarshal.GetArrayDataReference(array: lanes.Y);
        ref var z = ref MemoryMarshal.GetArrayDataReference(array: lanes.Z);
        ref var focal = ref MemoryMarshal.GetArrayDataReference(array: lanes.Focal);
        ref var planes = ref MemoryMarshal.GetArrayDataReference(array: lanes.Planes);
        ref var pixels = ref MemoryMarshal.GetArrayDataReference(array: read.Pixel);
        ref var demanded = ref MemoryMarshal.GetArrayDataReference(array: read.Demanded);
        ref var slacks = ref MemoryMarshal.GetArrayDataReference(array: read.Slack);
        var framed = lanes.Framed;
        ref var refusals = ref MemoryMarshal.GetArrayDataReference(array: read.Refused);

        for (var at = 0; (at < stride); at += Vector256<float>.Count) {
            var offset = ((nuint)at);
            var dx = Vector256.Max(left: (Vector256.Abs(vector: (Vector256.LoadUnsafe(elementOffset: offset, source: ref x) - cx)) - hx), right: Vector256<float>.Zero);
            var dy = Vector256.Max(left: (Vector256.Abs(vector: (Vector256.LoadUnsafe(elementOffset: offset, source: ref y) - cy)) - hy), right: Vector256<float>.Zero);
            var dz = Vector256.Max(left: (Vector256.Abs(vector: (Vector256.LoadUnsafe(elementOffset: offset, source: ref z) - cz)) - hz), right: Vector256<float>.Zero);
            var distance = Vector256.Sqrt(vector: (((dx * dx) + (dy * dy)) + (dz * dz)));
            var refused = Vector256<float>.Zero;
            var inside = infinity;
            var outside = Vector256<float>.Zero;
            var pixel = (Vector256.Max(left: near, right: distance) / Vector256.LoadUnsafe(elementOffset: offset, source: ref focal));

            pixel.StoreUnsafe(destination: ref pixels, elementOffset: offset);
            for (var plane = 0; (plane < CameraSnapshot.BoundingPlaneCount); plane++) {
                ref var lane = ref Unsafe.Add(source: ref planes, elementOffset: ((nuint)((plane * PlaneLanes * width) + at)));
                var centerSide = ((((Vector256.LoadUnsafe(source: ref lane) * cx) + (Vector256.LoadUnsafe(elementOffset: ((nuint)width), source: ref lane) * cy)) + (Vector256.LoadUnsafe(elementOffset: ((nuint)(2 * width)), source: ref lane) * cz)) + Vector256.LoadUnsafe(elementOffset: ((nuint)(3 * width)), source: ref lane));
                var extent = (((Vector256.LoadUnsafe(elementOffset: ((nuint)(4 * width)), source: ref lane) * hx) + (Vector256.LoadUnsafe(elementOffset: ((nuint)(5 * width)), source: ref lane) * hy)) + (Vector256.LoadUnsafe(elementOffset: ((nuint)(6 * width)), source: ref lane) * hz));
                // The box's nearest point's distance past the plane: at or past zero the whole box lies past it.
                var nearest = (centerSide - extent);
                var past = Vector256.GreaterThanOrEqual(left: nearest, right: Vector256<float>.Zero);

                refused |= past;
                outside = Vector256.Max(left: outside, right: Vector256.ConditionalSelect(condition: past, left: nearest, right: Vector256<float>.Zero));
                inside = Vector256.Min(left: inside, right: Vector256.ConditionalSelect(condition: past, left: infinity, right: -nearest));
            }
            // A refused box is held again once it lies past no plane; a held one is refused once it lies past any.
            Vector256.ConditionalSelect(condition: refused, left: outside, right: inside).StoreUnsafe(destination: ref slacks, elementOffset: offset);
            refused.AsInt32().StoreUnsafe(destination: ref refusals, elementOffset: offset);
            (((at < framed) ? Vector256.ConditionalSelect(condition: refused, left: infinity, right: pixel) : pixel)).StoreUnsafe(destination: ref demanded, elementOffset: offset);
        }

        var cores = Volatile.Read(location: ref m_cores);

        // A framed point a solid core hides the box from refuses it: it stays refused while the point moves less than the
        // larger of the frustum's slack and the core's, since either alone keeps it so.
        for (var at = 0; ((cores.Length > 0) && (at < Math.Min(val1: framed, val2: stride))); at++) {
            if (lanes.Points[at] < 0) { continue; }

            var eye = new Vector3(x: lanes.X[at], y: lanes.Y[at], z: lanes.Z[at]);
            var hidden = 0f;

            foreach (var core in cores) {
                if (core.Hides(center: center, eye: eye, half: half, slack: out var slack)) { hidden = MathF.Max(x: hidden, y: MathF.Max(x: slack, y: float.Epsilon)); }
            }
            if (hidden <= 0f) { continue; }
            read.Slack[at] = ((read.Refused[at] != 0) ? MathF.Max(x: read.Slack[at], y: hidden) : hidden);
            read.Refused[at] = -1;
            read.Demanded[at] = float.PositiveInfinity;
        }
        (read.Lanes, read.Demand, read.Version, read.Cores, read.Center, read.Half) = (lanes, this, version, cores, center, half);
    }
    private static BoxRead[] NewReads() {
        var reads = new BoxRead[KeptReads];

        for (var index = 0; (index < KeptReads); index++) { reads[index] = new BoxRead(); }
        return reads;
    }
    // The distance from a point to a box, zero inside it.
    private static float DistanceTo(Vector3 center, Vector3 half, Vector3 point) =>
        Vector3.Max(value1: (Vector3.Abs(value: (point - center)) - half), value2: Vector3.Zero).Length();
}
