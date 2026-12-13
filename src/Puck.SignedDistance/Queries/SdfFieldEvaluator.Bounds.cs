using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Puck.Abstractions.Jobs;
using Puck.Maths;

namespace Puck.SignedDistance.Queries;

// THE INTERVAL INTERPRETER: a third reading of the same compiled stream TryDistance walks, over a box of points instead
// of one. Every point step is a faithful rounding of an exact expression (one raw or less from it, on the Q16 grid), and
// each step here encloses that exact expression over the box with outward rounding, so the box's interval holds every
// TryDistance answer inside it: by induction over the stream, each point value lies in its interval, and a faithful
// rounding of a value inside a grid-ended interval stays inside it. Where the point code branches, the interval takes
// every branch the box can reach and joins them. A shape, fold, field edit or warp whose formula the interval reader
// lowers (SdfFormula's interval reader; SdfShapeIntervalAction.Lowered and its siblings) reads that lowering
// (EvaluateShapeInterval, MapPointInterval, EditFieldInterval), so a formula changed is its bound changed; the rules
// still written here mirror their TryDistance or EvaluateShape step where the formula reads a node the lowering has no
// rule for (a power, a noise, the ellipse's root, a side table) or where the lowering would read an operand twice and
// enclose more loosely (Elongate, the trapezoid's profile). SdfFieldBoundsLawTests holds every op, shape and blend's point
// answers inside these bounds. Two rules enclose rather than mirror: Sweep encloses whatever parameter its point search
// picks, and a Superellipsoid of any exponent but two raises through the interval power. A shape with no rule answers the
// unbounded interval, never an approximation, so it can only shrink the frame.
//
// Every rule reads an instruction's parameters as their enclosures (CompiledInstruction's THE PARAMETER ENCLOSURES), so
// under the render reading a bound also holds the field whose parameters are the packed floats the kernels evaluate:
// each rule encloses its exact expression over every parameter its enclosures hold, which includes both the raw the point
// walk reads and the float. A rule that tests a parameter's value (an identity turn, a unit scale, a branch on a lane)
// tests its enclosure. The affine reading reads an instruction off the grid through the formulas' enclosed overloads
// (SdfFormula's THE ENCLOSED READING), every lane a form of its enclosure, so it keeps the box's symbols there too; a turn
// adds its enclosed entries' widths (RotateAffine), and a formula with no enclosed overload takes the interval rule's answer.
public sealed partial class SdfFieldEvaluator {
    private static readonly FixedQ4816 SuperellipsoidSphereExponent = FixedQ4816.FromInteger(value: 2L);
    // The sweep's parameter runs over the whole curve: every closest parameter the point search can pick lies in it.
    private static readonly FixedInterval SweepParameter = new(lower: FixedQ4816.Zero, upper: FixedQ4816.One);
    // A unit vector's component, and a cross product of two unit vectors' component, each rounded: inside [−2, 2].
    private static readonly FixedInterval SweepFrameComponent = new(lower: FixedQ4816.FromInteger(value: -2L), upper: FixedQ4816.FromInteger(value: 2L));
    // A sine or cosine: SinCos answers inside [−1, 1] for every angle.
    private static readonly FixedInterval UnitRange = new(lower: -FixedQ4816.One, upper: FixedQ4816.One);

    // The raws by which a fixed-point rotation can miss its exact linear image (see RotateBoundsByInverseQuaternion).
    private const long LinearRotationSlackRaws = 4L;

    // The frame's half-width in raws (see Frame), found once at construction.
    private long m_frameRaw;

    // Per thread, the reach of every cullable instance from the box being walked, filled once per walk.
    [ThreadStatic]
    private static FixedQ4816[]? BoxReachScratch;

    // Per instruction, the slot of its RotationBounds in m_rotationBounds; minus one for every other op.
    private readonly int[] m_rotationSlots;
    private readonly RotationBounds[] m_rotationBounds;

    /// <summary>Encloses every distance <see cref="TryDistance(FixedPosition, out FixedQ4816, out int)"/> answers at a point of the box
    /// <c>[<paramref name="lower"/>, <paramref name="upper"/>]</c>, corners included.</summary>
    /// <param name="lower">The box's least corner.</param>
    /// <param name="upper">The box's greatest corner, at or above <paramref name="lower"/> on every axis.</param>
    /// <param name="distance">The enclosing interval on success; zero on failure.</param>
    /// <returns><see langword="false"/> when the program has no shape or a corner leaves the evaluator's frame, as
    /// <see cref="TryDistance(FixedPosition, out FixedQ4816, out int)"/> refuses; <see langword="true"/> otherwise.</returns>
    /// <exception cref="ArgumentException"><paramref name="lower"/> exceeds <paramref name="upper"/> on an
    /// axis.</exception>
    /// <remarks>The interval is certified, not estimated: its lower endpoint is at or below the least point answer in the
    /// box and its upper at or above the greatest. It is a conservative hull, so it widens with the box, and a rotation
    /// or a fold that reuses a coordinate widens it further; a smaller box answers tighter.</remarks>
    public bool TryDistanceBounds(FixedPosition lower, FixedPosition upper, out FixedInterval distance) =>
        TryDistanceBounds(
            distance: out distance,
            instructionsWalked: out _,
            lower: lower,
            upper: upper
        );
    /// <summary>Encloses every distance <see cref="TryDistance(FixedPosition, out FixedQ4816, out int)"/> answers at a point of the box, and counts the work: the
    /// instructions the walk visited, after the instance cull skipped every instance the box cannot reach.</summary>
    /// <param name="lower">The box's least corner.</param>
    /// <param name="upper">The box's greatest corner, at or above <paramref name="lower"/> on every axis.</param>
    /// <param name="distance">The enclosing interval on success; zero on failure.</param>
    /// <param name="instructionsWalked">The instructions the walk visited; zero on failure.</param>
    /// <returns><see langword="false"/> when the program has no shape or a corner leaves the evaluator's frame.</returns>
    /// <exception cref="ArgumentException"><paramref name="lower"/> exceeds <paramref name="upper"/> on an
    /// axis.</exception>
    /// <remarks>The walk skips an instance or chain of shapes only where a certificate proves the lower end of every
    /// interval it could join lies at or beyond the running interval's upper end, or the nearest instance's, so the skip
    /// leaves the interval exactly as walking every instruction answers it. An evaluator that indexes regions
    /// (<see cref="IndexesRegions"/>) walks the box in parts, each over its own region's part of the program, and answers
    /// the hull of the parts: an enclosure as certain and a function of the program and the box alone, which need not be
    /// the interval an evaluator without the index answers.</remarks>
    public bool TryDistanceBounds(FixedPosition lower, FixedPosition upper, out FixedInterval distance, out int instructionsWalked) =>
        TryDistanceBounds(distance: out distance, instructionsWalked: out instructionsWalked, lower: lower, rotationsExpanded: out _, upper: upper);
    /// <summary>Encloses the box and counts visited instructions and full interval rotation expansions.</summary>
    /// <param name="lower">The box's least corner.</param>
    /// <param name="upper">The box's greatest corner.</param>
    /// <param name="distance">The enclosing interval on success.</param>
    /// <param name="instructionsWalked">The instructions visited after culling.</param>
    /// <param name="rotationsExpanded">The rotations evaluated through the full interval formula.</param>
    /// <returns>Whether the field can enclose this box.</returns>
    public bool TryDistanceBounds(FixedPosition lower, FixedPosition upper, out FixedInterval distance, out int instructionsWalked, out int rotationsExpanded) =>
        TryDistanceBounds(distance: out distance, instructionsWalked: out instructionsWalked, lower: lower, reading: SdfBoundsReading.Interval, rotationsExpanded: out rotationsExpanded, upper: upper);
    /// <summary>Encloses every distance <see cref="TryDistance(FixedPosition, out FixedQ4816, out int)"/> answers at a point of the box, in a chosen
    /// reading: the interval rules alone, or those rules met at every step with the affine reading (SdfFormula's affine
    /// lowering), which carries the box's three axes as shared symbols so a rotated box stays rotated and a blend reads
    /// its operands' difference narrow.</summary>
    /// <param name="lower">The box's least corner.</param>
    /// <param name="upper">The box's greatest corner, at or above <paramref name="lower"/> on every axis.</param>
    /// <param name="reading">The reading: <see cref="SdfBoundsReading.Affine"/> answers an interval inside the one
    /// <see cref="SdfBoundsReading.Interval"/> answers, at more work an instruction.</param>
    /// <param name="distance">The enclosing interval on success; zero on failure.</param>
    /// <param name="instructionsWalked">The instructions the walk visited; zero on failure.</param>
    /// <returns><see langword="false"/> when the program has no shape or a corner leaves the evaluator's frame.</returns>
    /// <exception cref="ArgumentException"><paramref name="lower"/> exceeds <paramref name="upper"/> on an
    /// axis.</exception>
    /// <remarks>Both readings are certified: each step's affine form and its interval each hold every point answer, so
    /// their meet does. An evaluator that indexes regions (<see cref="IndexesRegions"/>) answers its interval reading
    /// whichever reading is asked.</remarks>
    public bool TryDistanceBounds(FixedPosition lower, FixedPosition upper, SdfBoundsReading reading, out FixedInterval distance, out int instructionsWalked) =>
        TryDistanceBounds(distance: out distance, instructionsWalked: out instructionsWalked, lower: lower, reading: reading, rotationsExpanded: out _, upper: upper);

    /// <summary>Encloses the inner field of a mesh bake projection before its terminal box intersection.</summary>
    /// <remarks>The projection's outer scope closes immediately after the box. The enclosure is used for its sign inside
    /// that scope, before the positive step scale applied at the pop.</remarks>
    public bool TryBoundsBeforeClosingBox(FixedPosition lower, FixedPosition upper, out FixedInterval distance) {
        distance = FixedInterval.Entire;
        if (BeforeClosingBox() is not { } end) { return false; }

        return TryDistanceBounds(lower: lower, upper: upper, reading: SdfBoundsReading.Interval,
            distance: out distance, instructionsWalked: out _, rotationsExpanded: out _, end: end);
    }

    private bool TryDistanceBounds(FixedPosition lower, FixedPosition upper, SdfBoundsReading reading, out FixedInterval distance, out int instructionsWalked, out int rotationsExpanded, int? end = null) {
        RegionProgress progress = default;
        return ReadBounds(lower, upper, reading, out distance, out instructionsWalked, out rotationsExpanded, end, ref progress, WorkBudget.Unbounded);
    }

    // A box intersects at most eight region tapes. No thread-local scratch survives a yield, only the completed
    // regions' hull and visit counts. Reuse the walk for successive boxes in one descent.
    public sealed class DistanceWalk(SdfFieldEvaluator evaluator) : IResumableWork {
        private RegionProgress m_progress;
        private readonly WalkCheckpoint m_cursor = new();
        private FixedPosition m_lower;
        private FixedPosition m_upper;
        private SdfBoundsReading m_reading;
        private int? m_end;
        private bool m_running;

        public FixedInterval Distance { get; private set; }
        public int InstructionsWalked { get; private set; }
        public int RotationsExpanded { get; private set; }
        public bool Answered { get; private set; }

        public void Begin(FixedPosition lower, FixedPosition upper, SdfBoundsReading reading) {
            if (m_running) { throw new InvalidOperationException("The current bounds walk is still running."); }
            m_end = null;
            (m_lower, m_upper, m_reading) = (lower, upper, reading);
            m_progress = new RegionProgress { Cursor = m_cursor };
            m_running = true;
            Answered = false;
        }

        public void BeginBeforeClosingBox(FixedPosition lower, FixedPosition upper) {
            Begin(lower, upper, SdfBoundsReading.Interval);
            m_end = evaluator.BeforeClosingBox();
            if (!m_end.HasValue) {
                m_running = false;
                Distance = FixedInterval.Entire;
                InstructionsWalked = RotationsExpanded = 0;
            }
        }

        public bool Advance(WorkBudget budget) {
            if (!m_running) { return true; }
            m_cursor.Budget = budget;
            var answered = evaluator.ReadBounds(m_lower, m_upper, m_reading, out var distance, out var walked, out var expanded, m_end, ref m_progress, budget);
            if (m_progress.Pending || m_cursor.Paused) { return false; }
            (Answered, Distance, InstructionsWalked, RotationsExpanded) = (answered, distance, walked, expanded);
            m_running = false;
            return true;
        }
    }

    private sealed class WalkCheckpoint {
        public WorkBudget Budget;
        public bool Paused, Skip, MaySkip;
        public int Index, End, TapeAt, Cull, Visited, Expanded, Depth;
        public IntervalVector3 Local;
        public FixedInterval Scale, Result, Amount;
        public PointFrame<BoxPoint, FixedInterval> Root;
        public BoxPrimer Primer;
        public FixedAffineForm3 AffineLocal;
        public FixedAffineForm AffineResult;
        public PowerWork Power;
        public readonly FixedInterval[] Scopes = new FixedInterval[SdfProgramBuilder.MaxFieldScopeDepth];
        public readonly FixedAffineForm[] AffineScopes = new FixedAffineForm[SdfProgramBuilder.MaxFieldScopeDepth];
    }

    private struct RegionProgress {
        public WalkCheckpoint? Cursor;
        public int Parts, Walked, Expanded;
        public FixedInterval Hull;
        public bool Pending;
    }

    private bool ReadBounds(FixedPosition lower, FixedPosition upper, SdfBoundsReading reading, out FixedInterval distance,
        out int instructionsWalked, out int rotationsExpanded, int? end, ref RegionProgress progress, WorkBudget budget) {
        distance = FixedInterval.FromPoint(value: FixedQ4816.Zero);
        instructionsWalked = 0;
        rotationsExpanded = 0;

        if (
            !m_hasShape ||
            !lower.TryDelta(delta: out var lowerPoint, origin: FixedPosition.Zero) ||
            !upper.TryDelta(delta: out var upperPoint, origin: FixedPosition.Zero)
        ) {
            return false;
        }

        if ((lowerPoint.X > upperPoint.X) || (lowerPoint.Y > upperPoint.Y) || (lowerPoint.Z > upperPoint.Z)) {
            throw new ArgumentException(message: $"The box's lower corner {lowerPoint} exceeds its upper corner {upperPoint}.", paramName: nameof(lower));
        }

        // A box reaching outside the frame holds points TryDistance refuses, so the bounds refuse it as well.
        if (!IsInFrame(point: lowerPoint) || !IsInFrame(point: upperPoint)) {
            return false;
        }

        var world = new IntervalVector3(
            X: new FixedInterval(lower: lowerPoint.X, upper: upperPoint.X),
            Y: new FixedInterval(lower: lowerPoint.Y, upper: upperPoint.Y),
            Z: new FixedInterval(lower: lowerPoint.Z, upper: upperPoint.Z)
        );

        // A stream too short to divide a region has nothing an index could drop.
        distance = (((m_regions is null) || (m_instructions.Length <= RegionShortTape) || end.HasValue)
            ? BoundsOver(cursor: progress.Cursor, affine: (reading == SdfBoundsReading.Affine), cull: !end.HasValue, end: end, instructionsWalked: out instructionsWalked, rotationsExpanded: out rotationsExpanded, world: world)
            : BoundsOverRegions(world, out instructionsWalked, out rotationsExpanded, ref progress, budget));

        return true;
    }

    /// <summary>Gets the evaluator's frame: the half-width, in each world axis, of the cube about the origin inside
    /// which <see cref="TryDistance(FixedPosition, out FixedQ4816, out int)"/> answers and outside which it refuses. Inside it, no step of the evaluation can
    /// leave the carrier. Negative when no position can be answered.</summary>
    /// <remarks>Found once, at construction, by the bounds interpreter: the frame is the widest power-of-two cube over
    /// which the bounds of the whole program stay bounded. A bounded interval proves that no step of the interval walk
    /// left the carrier, and every point step that reads the position lies inside its step's interval, so none can wrap
    /// inside the cube. Every instruction has an inclusion rule; one without would answer the unbounded interval, which
    /// can only shrink the frame, never widen it.</remarks>
    public FixedQ4816 Frame => FixedQ4816.FromRawBits(value: m_frameRaw);

    // Whether every axis of a point lies inside the frame (the carrier's minimum, whose magnitude has no raw, never does).
    private bool IsInFrame(FixedVector3 point) =>
        (WithinRaw(raw: point.X.Value, limit: m_frameRaw) && WithinRaw(raw: point.Y.Value, limit: m_frameRaw) && WithinRaw(raw: point.Z.Value, limit: m_frameRaw));
    private static bool WithinRaw(long raw, long limit) =>
        ((raw != long.MinValue) && (Math.Abs(value: raw) <= limit));
    // The widest power-of-two cube whose bounds stay bounded, capped so the cull's subtraction of each certificate's
    // centre stays inside the carrier; minus one raw when not even a one-raw cube is bounded. Every instruction joins the
    // proof: one whose bounds were ever missing would answer the unbounded interval, which shrinks the frame, and never
    // grants one.
    private struct FrameSearch {
        private readonly long m_ceiling;
        private WalkCheckpoint? m_cursor;
        private int m_low;
        private int m_high;
        private long m_frame;

        public FrameSearch(SdfFieldEvaluator evaluator) {
            var centre = 0UL;

            foreach (var bound in evaluator.m_cullBounds) {
                centre = Math.Max(val1: centre, val2: CentreMagnitude(reach: in bound.Reach));
            }

            foreach (var bound in evaluator.m_segmentBounds) {
                centre = Math.Max(val1: centre, val2: CentreMagnitude(reach: in bound.Reach));
            }

            foreach (var member in evaluator.m_members) {
                centre = Math.Max(val1: centre, val2: CentreMagnitude(reach: in member));
            }

            m_ceiling = centre >= (ulong)long.MaxValue ? 0L : long.MaxValue - (long)centre;
            m_low = 0;
            m_high = 62;
            m_frame = -1;
        }

        public bool Advance(SdfFieldEvaluator evaluator, WorkBudget budget) {
            // Inclusion isotonicity makes the bounded radii an initial run of the powers of two.
            if (budget.Bounded || m_cursor is not null) { (m_cursor ??= new WalkCheckpoint()).Budget = budget; }
            while (m_low <= m_high) {
                var middle = (m_low + m_high) / 2;
                var radius = Math.Min(1L << middle, m_ceiling);
                var side = new FixedInterval(FixedQ4816.FromRawBits(-radius), FixedQ4816.FromRawBits(radius));
                var bounds = evaluator.BoundsOver(cull: false, instructionsWalked: out _, rotationsExpanded: out _,
                    world: new IntervalVector3(side, side, side), cursor: m_cursor);
                if (m_cursor is { Paused: true }) { return false; }
                if (bounds.IsUnbounded) { m_high = middle - 1; }
                else { m_frame = radius; m_low = middle + 1; }
                if (m_low <= m_high && budget.Spent) { return false; }
            }
            evaluator.m_frameRaw = m_frame;
            return true;
        }
    }
    // This thread's reach scratch, long enough to hold a reach for every cullable instance of this evaluator.
    private FixedQ4816[] BoxReaches() => (((BoxReachScratch is { } scratch) && (scratch.Length >= m_cullBounds.Length))
        ? scratch
        : (BoxReachScratch = CreateReachScratch(length: m_cullBounds.Length, work: SdfBoundsCache.ProcessWork, arrays: SdfBoundsCache.ScratchArraysCreated, bytes: SdfBoundsCache.ScratchPayloadCreated)));
    // The bounds over a box whose every point the frame holds, and the instructions the walk visited. A culling walk
    // skips what the cull tables prove cannot change its interval (SdfFieldEvaluator.Cull.cs); the frame's own walks
    // skip nothing, so a frame rests on every instruction.
    private FixedInterval BoundsOver(IntervalVector3 world, out int instructionsWalked, out int rotationsExpanded, bool cull = true, bool affine = false, int? end = null, WalkCheckpoint? cursor = null) {
        var cullBounds = m_cullBounds;
        var reaches = BoxReaches();
        var primer = BoxPrimer.None;
        var walked = 0;
        var query = new BoxQuery(box: world);

        rotationsExpanded = 0;

        if (cull) {
            SdfBoundsCache.ProcessWork.Add(kind: SdfBoundsCache.PrepassBounds, amount: cullBounds.Length);
            for (var bound = 0; (bound < cullBounds.Length); bound++) {
                RankBoxReach(bound: bound, primer: ref primer, query: in query, reaches: reaches);
            }
        }

        var result = WalkBounds(
            cursor: cursor, affine: affine,
            cull: cull,
            end: (end ?? m_instructions.Length),
            first: 0,
            primer: ref primer,
            reaches: (cull ? reaches.AsSpan(start: 0, length: cullBounds.Length) : []),
            query: in query,
            rotationsExpanded: ref rotationsExpanded,
            walked: ref walked,
            world: world
        );

        instructionsWalked = walked;

        return result;
    }
    // Files one cullable instance's cheap reach from a box, and takes it as the primer's candidate when it is the least
    // so far and the program is primeable. A regional walk files the point certificate's reach over the box.
    private void RankBoxReach(int bound, in BoxQuery query, FixedQ4816[] reaches, ref BoxPrimer primer, bool regional = false) {
        ref readonly var reach = ref m_cullBounds[bound].Reach;

        // An instance with no box certificate is never skipped, and its key only orders the primer's choice.
        reaches[bound] = FixedQ4816.FromRawBits(value: (regional
            ? reach.CheapRegionReach(query: in query)
            : (reach.Boxed ? reach.CheapBoxReach(query: in query) : reach.CheapPointReach(point: Corner(box: query.Box)))));

        if (m_primeable && ((primer.Candidate < 0) || (reaches[bound] < reaches[primer.Candidate]))) {
            primer.Candidate = bound;
        }
    }
    // Walks [first, end) over a box from the far seed, the box form of WalkPoints: with reaches it skips each cullable
    // instance whose candidates' lower ends clear the running upper end or the primer's, walking the primer on its own
    // first when the running upper end clears nothing, and joins the primer as the bounds already walked; a culling walk
    // also skips each chain whose candidates' lower ends clear the running upper end by its margin. With a tape it walks
    // the tape's ranges in stream order in place of [first, end). With a record it is a regional walk
    // (SdfFieldEvaluator.Regions.cs): it lists every range of the stream it did not jump over, and it jumps where the
    // point certificates clear at every point of the box, the primer's clearance held strict, in place of the box ones.
    //
    // With affine set, the walk carries the affine reading beside every interval it holds (SdfFormula's affine lowering:
    // the generated FixedAffineForm overloads of MapPoint, EvaluateShape, EditField and BlendShape): the point as forms
    // over the box's three axes, the running distance and each open scope's as forms. Every form and its interval hold
    // the same point values, so each step meets the two (Meet) and both readings walk on from the tighter. A step the
    // affine reading has no rule for lifts its interval as fresh noise, and the culls and skips stay the interval's, read
    // from the met interval. The primer's walk and a regional walk read intervals alone.
    private FixedInterval WalkBounds(int first, int end, IntervalVector3 world, in BoxQuery query, ReadOnlySpan<FixedQ4816> reaches, ref BoxPrimer primer, bool cull, ref int walked, ref int rotationsExpanded, ReadOnlySpan<int> tape = default, List<(int First, int End)>? record = null, bool nested = false, bool affine = false, DirectionalBounds? directional = null, WalkCheckpoint? cursor = null) {
        var visited = 0;
        var expanded = 0;
        var cullBounds = m_cullBounds;
        var segmentSlots = m_segmentSlots;
        var segmentBounds = m_segmentBounds;
        var local = world;
        var distanceScale = Point(value: FixedQ4816.One);
        var frames = m_rootFrames.Span;
        var root = new PointFrame<BoxPoint, FixedInterval>();
        var result = FixedInterval.FromPoint(value: FarDistance);
        var affineWorld = (affine ? FixedAffineForm3.FromBox(lower: new FixedVector3(X: world.X.Lower, Y: world.Y.Lower, Z: world.Z.Lower), upper: new FixedVector3(X: world.X.Upper, Y: world.Y.Upper, Z: world.Z.Upper)) : default);
        var affineLocal = affineWorld;
        var affineResult = FixedAffineForm.FromPoint(value: FarDistance);
        var affinePower = new PowerWork();
        Span<FixedAffineForm> affineScopes = stackalloc FixedAffineForm[(affine ? SdfProgramBuilder.MaxFieldScopeDepth : 0)];
        // A pending LaneErode's effect on the next shape (WalkPoints' laneErodeSkip and laneErodeAmount): skipped, or
        // eroded by an interval of its reach; cleared by ResetPoint.
        var laneErodeSkip = false;
        var laneErodeMaySkip = false;
        var laneErodeAmount = FixedInterval.FromPoint(value: FixedQ4816.Zero);
        Span<FixedInterval> scopes = stackalloc FixedInterval[SdfProgramBuilder.MaxFieldScopeDepth];
        var scopeDepth = 0;
        var cullIndex = (reaches.IsEmpty ? cullBounds.Length : 0);
        var tapeAt = 0;
        var regional = (record is not null);
        var test = new BoxReachTest(query: query, regional: regional);

        if (!tape.IsEmpty) {
            (first, end, tapeAt) = (tape[0], tape[1], 2);
        }

        // The start of the stretch the walk is reading: every jump a certificate grants closes it into the record.
        var live = first;
        // A regional walk's chain, from its ResetPoint, and whether every instruction read in it so far leaves the
        // accumulator of every point of the box as it was (RegionJoinClears). A chain inert to its end is left out of
        // the record: its shapes need no certificate, since the walk has enclosed their candidates over the box.
        var chain = -1;
        var inert = false;
        // The live stretch and the record's length as the chain opened. While the chain is inert each of its joins is
        // left out of the record as it is read (an inert join changes no point walk whatever follows it), and a chain
        // inert to its end takes its record back to these and leaves out whole.
        var chainLive = first;
        var chainMark = 0;

        // A stepped walk never records a region. Its cursor holds only value state and the optional chart
        // walk keeps its own derivative accumulator. Prepass reaches and the instruction spans are read again on the resuming worker.
        if (cursor is { Paused: true }) {
            (first, end, tapeAt, cullIndex) = (cursor.Index, cursor.End, cursor.TapeAt, cursor.Cull);
            (visited, expanded, scopeDepth) = (cursor.Visited, cursor.Expanded, cursor.Depth);
            (local, distanceScale, root, result) = (cursor.Local, cursor.Scale, cursor.Root, cursor.Result);
            (affineLocal, affineResult, affinePower) = (cursor.AffineLocal, cursor.AffineResult, cursor.Power);
            (laneErodeSkip, laneErodeMaySkip, laneErodeAmount) = (cursor.Skip, cursor.MaySkip, cursor.Amount);
            primer = cursor.Primer;
            cursor.Scopes.AsSpan(0, scopeDepth).CopyTo(scopes);
            if (affine) { cursor.AffineScopes.AsSpan(0, scopeDepth).CopyTo(affineScopes); }
            cursor.Paused = false;
        }
        var stride = 0;
        for (var index = first; NextLive(at: ref tapeAt, end: ref end, index: ref index, tape: tape); index++) {
            // A tape can open past an instance's first instruction, which then meets no instance test.
            if (cursor is not null && ++stride > (affine ? 4 : 16)) {
                stride = 1;
                if (cursor.Budget.Spent) {
                    (cursor.Index, cursor.End, cursor.TapeAt, cursor.Cull) = (index, end, tapeAt, cullIndex);
                    (cursor.Visited, cursor.Expanded, cursor.Depth) = (visited, expanded, scopeDepth);
                    (cursor.Local, cursor.Scale, cursor.Root, cursor.Result) = (local, distanceScale, root, result);
                    (cursor.AffineLocal, cursor.AffineResult, cursor.Power) = (affineLocal, affineResult, affinePower);
                    (cursor.Skip, cursor.MaySkip, cursor.Amount) = (laneErodeSkip, laneErodeMaySkip, laneErodeAmount);
                    cursor.Primer = primer;
                    scopes[..scopeDepth].CopyTo(cursor.Scopes);
                    if (affine) { affineScopes[..scopeDepth].CopyTo(cursor.AffineScopes); }
                    cursor.Paused = true;
                    return default;
                }
            }
            while ((cullIndex < cullBounds.Length) && (cullBounds[cullIndex].First < index)) {
                cullIndex++;
            }

            if (
                (cullIndex < cullBounds.Length) &&
                (cullBounds[cullIndex].First == index)
            ) {
                var bound = cullIndex++;

                if (inert) {
                    record!.RemoveRange(count: (record.Count - chainMark), index: chainMark);
                    record.Add(item: (chainLive, chain));
                    live = index;
                    inert = false;
                }

                if (bound == primer.Bound) {
                    result = FixedInterval.Min(first: result, second: primer.Bounds);
                    if (affine) { affineResult = Meet(form: FixedAffineForms.Min(a: affineResult, b: FixedAffineForm.FromInterval(interval: primer.Bounds)), interval: ref result); }
                    record?.Add(item: (live, index));
                    live = cullBounds[bound].End;
                    index = (cullBounds[bound].End - 1);

                    continue;
                }

                if (BoxInstanceClears(bound: in cullBounds[bound], cheapReach: reaches[bound], regional: regional, test: in test, threshold: primer.Clearance(strict: regional, upper: result.Upper))) {
                    record?.Add(item: (live, index));
                    live = cullBounds[bound].End;
                    index = (cullBounds[bound].End - 1);

                    continue;
                }

                if ((primer.Bound < 0) && (primer.Candidate >= 0) && (primer.Candidate != bound)) {
                    var none = BoxPrimer.None;

                    primer.Bound = primer.Candidate;
                    primer.Bounds = WalkBounds(
                        cull: true,
                        end: cullBounds[primer.Bound].End,
                        first: cullBounds[primer.Bound].First,
                        primer: ref none,
                        reaches: [],
                        query: in query,
                        nested: true,
                        record: record,
                        rotationsExpanded: ref expanded,
                        walked: ref visited,
                        world: world
                    );

                    if (BoxInstanceClears(bound: in cullBounds[bound], cheapReach: reaches[bound], regional: regional, test: in test, threshold: primer.Clearance(strict: regional, upper: result.Upper))) {
                        record?.Add(item: (live, index));
                        live = cullBounds[bound].End;
                        index = (cullBounds[bound].End - 1);

                        continue;
                    }
                }

                if (bound == primer.Candidate) {
                    primer.Candidate = -1;
                }
            }

            if (root.Captures(index: index)) {
                root.Capture(index: index, point: new BoxPoint(Affine: affineLocal, Box: local), scale: distanceScale);
            }
            ref readonly var instruction = ref m_instructions[index];

            ++visited;

            switch (instruction.IntervalAction) {
                case SdfIntervalAction.ResetPoint: {
                        local = world;
                        affineLocal = affineWorld;
                        directional?.Reset();
                        distanceScale = Point(value: FixedQ4816.One);
                        laneErodeSkip = false;
                        laneErodeMaySkip = false;
                        laneErodeAmount = FixedInterval.FromPoint(value: FixedQ4816.Zero);

                        if (inert) {
                            record!.RemoveRange(count: (record.Count - chainMark), index: chainMark);
                            record.Add(item: (chainLive, chain));
                            live = index;
                        }

                        var segment = segmentSlots[index];
                        var skipped = ((!cull || (segment < 0))
                            ? -1
                            : (regional
                                ? SkippedChainsEnd(above: result.Upper, below: result.Lower, segment: segment, test: in test)
                                : ((segmentBounds[segment].Reach.Boxed && test.Clears(reach: in segmentBounds[segment].Reach, threshold: SegmentThreshold(above: result.Upper, below: result.Lower, bound: in segmentBounds[segment]))) ? segmentBounds[segment].End : -1)));

                        chain = index;
                        inert = (regional && (skipped < 0));

                        chainLive = live;
                        chainMark = (record?.Count ?? 0);

                        if (skipped >= 0) {
                            record?.Add(item: (live, index));
                            live = skipped;
                            index = (skipped - 1);
                        } else if (!frames.IsEmpty && (directional is null)) {
                            var restored = new BoxPoint(Affine: affineLocal, Box: local);

                            root.Reset(frame: frames[index], index: ref index, point: ref restored, scale: ref distanceScale);
                            (local, affineLocal) = (restored.Box, restored.Affine);
                        }

                        break;
                    }
                case SdfIntervalAction.Translate: {
                        var translation = instruction.BoundsVector;

                        local = new(
                            X: (local.X - translation.X),
                            Y: (local.Y - translation.Y),
                            Z: (local.Z - translation.Z)
                        );
                        if (affine) { affineLocal = Meet(box: ref local, point: AffineMapPoint(instruction: in instruction, p: affineLocal)); }
                        break;
                    }
                case SdfIntervalAction.Rotate: {
                        if (TryAxialRotationBounds(instruction: instruction, p: local, rotated: out var axial)) {
                            local = axial;
                        } else {
                            expanded++;
                            local = RotateBoundsByInverseQuaternion(p: local, rotation: in m_rotationBounds[m_rotationSlots[index]]);
                        }
                        // The point walk takes the identity, either sign of it, as the point itself; a quaternion off the grid
                        // is no identity, whatever raws it rounds to.
                        if (affine && !(instruction.ExactData0 && IsIdentityRotation(instruction: in instruction))) { affineLocal = Meet(box: ref local, point: RotateAffine(instruction: in instruction, p: affineLocal, rotation: in m_rotationBounds[m_rotationSlots[index]])); }
                        directional?.Rotate(in m_rotationBounds[m_rotationSlots[index]]);
                        break;
                    }
                case SdfIntervalAction.Scale: {
                        // A unit scale divides by one and multiplies by one, both exact on a point interval.
                        if (instruction.ExactData0 && IsUnitScale(instruction: in instruction)) {
                            break;
                        }

                        var scale = instruction.BoundsVector;
                        directional?.Scale(scale);

                        local = new(
                            X: (local.X / scale.X),
                            Y: (local.Y / scale.Y),
                            Z: (local.Z / scale.Z)
                        );
                        distanceScale *= instruction.Bounds0W;
                        if (affine) { affineLocal = Meet(box: ref local, point: AffineMapPoint(instruction: in instruction, p: affineLocal)); }
                        break;
                    }
                case SdfIntervalAction.Fold: {
                        directional?.UnknownPoint();
                        local = FoldBounds(instruction: in instruction, local: local);
                        if (affine) { affineLocal = Meet(box: ref local, point: AffineMapPoint(instruction: in instruction, p: affineLocal)); }
                        break;
                    }
                case SdfIntervalAction.Warp: {
                        directional?.UnknownPoint();
                        local = WarpBounds(distanceScale: ref distanceScale, instruction: in instruction, local: local);
                        // A warp whose formula has an affine overload keeps the box's symbols through it; any other's
                        // overload answers the unbounded point, and the meet lifts the interval as fresh noise.
                        if (affine) { affineLocal = Meet(box: ref local, point: AffineMapPoint(instruction: in instruction, p: affineLocal)); }
                        break;
                    }
                case SdfIntervalAction.RenderWarp: {
                        directional?.UnknownPoint();
                        local = RenderWarpBounds(distanceScale: ref distanceScale, instruction: in instruction, local: local);
                        if (affine) { affineLocal = Meet(box: ref local, point: AffineMapPoint(instruction: in instruction, p: affineLocal)); }
                        break;
                    }
                case SdfIntervalAction.LaneErode: {
                        (laneErodeSkip, laneErodeMaySkip, laneErodeAmount) = LaneErodeBounds(instruction: in instruction);
                        inert = false;
                        break;
                    }
                case SdfIntervalAction.EditField: {
                        directional?.Edit(in instruction, result);
                        var edited = EditFieldBounds(instruction: in instruction, local: local, result: result);

                        if (affine) {
                            affineResult = Meet(form: (instruction.Exact
                                ? EditField(distance: affineResult, instruction: in instruction, p: affineLocal)
                                : EditFieldEnclosed(distance: affineResult, instruction: in instruction, p: affineLocal)), interval: ref edited);
                        }
                        result = edited;
                        inert = false;
                        break;
                    }
                case SdfIntervalAction.RenderEditField: {
                        directional?.UnknownField();
                        result = RenderEditFieldBounds(instruction: in instruction, result: result);
                        if (affine) { affineResult = FixedAffineForm.FromInterval(interval: result); }
                        inert = false;
                        break;
                    }
                case SdfIntervalAction.WeightedRelief: {
                        var weight = ((instruction.ReliefMasks is { } masks) ? MaskProductBounds(masks: masks, q: local) : (FixedInterval?)null);
                        directional?.Noise(in instruction, weight);
                        result = NoiseDisplaceBounds(instruction: in instruction, local: local, result: result, weight: weight);
                        if (affine) { affineResult = FixedAffineForm.FromInterval(interval: result); }
                        inert = false;
                        break;
                    }
                case SdfIntervalAction.Identity: {
                        // Data for the following relief.
                        break;
                    }
                case SdfIntervalAction.PushField: {
                        directional?.Push(scopeDepth);
                        // A scope's accumulator is its own: no chain spans a push or a pop.
                        if (affine) {
                            affineScopes[scopeDepth] = affineResult;
                            affineResult = FixedAffineForm.FromPoint(value: FarDistance);
                        }
                        scopes[scopeDepth++] = result;
                        result = FixedInterval.FromPoint(value: FarDistance);
                        chain = -1;
                        inert = false;
                        break;
                    }
                case SdfIntervalAction.PopField: {
                        var saved = scopes[--scopeDepth];
                        var candidate = ScaleCandidateBounds(candidate: result, instruction: in instruction);
                        var popped = BlendBounds(blend: instruction.Blend, candidate: candidate, current: saved,
                            smoothRadius: instruction.Bounds1X, operand: PopOperandInterval(instruction: in instruction));
                        directional?.Pop(in instruction, scopeDepth, saved, candidate);

                        if (affine) {
                            var scoped = ScaleCandidate(candidate: affineResult, instruction: in instruction);

                            affineResult = Meet(form: (instruction.Exact
                                ? BlendShape(blend: instruction.Blend, candidate: scoped, current: affineScopes[scopeDepth], operand: PopOperand(instruction: in instruction), smoothRadius: instruction.Data1X)
                                : BlendShapeEnclosed(blend: instruction.Blend, candidate: scoped, current: affineScopes[scopeDepth], operand: PopOperandEnclosed(instruction: in instruction), smoothRadius: FixedAffineForm.FromInterval(interval: instruction.Bounds1X))), interval: ref popped);
                        }
                        result = popped;
                        chain = -1;
                        inert = false;
                        break;
                    }
                case SdfIntervalAction.ShapeBlend: {
                        var erosion = laneErodeAmount;
                        var skipped = laneErodeSkip;
                        var maySkip = laneErodeMaySkip;

                        laneErodeSkip = false;
                        laneErodeMaySkip = false;
                        laneErodeAmount = FixedInterval.FromPoint(value: FixedQ4816.Zero);

                        if (instruction.Detail || skipped) {
                            break;
                        }

                        var shape = ShapeBounds(instruction: instruction, p: local);
                        var affineCandidate = FixedAffineForm.Entire;

                        if (affine) {
                            var affineShape = Meet(form: (instruction.Exact
                                ? EvaluateShape(instruction: in instruction, p: affineLocal, powerWork: ref affinePower)
                                : EvaluateShapeEnclosed(instruction: in instruction, p: affineLocal, powerWork: ref affinePower)), interval: ref shape);

                            // The point walk's (shape · distanceScale) + erosion, then the scope's fraction.
                            affineCandidate = ScaleCandidate(candidate: FixedAffineForms.Add(a: Multiply(form: affineShape, scale: distanceScale), b: FixedAffineForm.FromInterval(interval: erosion)), instruction: in instruction);
                        }

                        var candidate = ScaleCandidateBounds(candidate: ((shape * distanceScale) + erosion), instruction: in instruction);
                        directional?.Shape(in instruction, local, distanceScale, result, candidate, erosion, maySkip);

                        if (affine) { affineCandidate = Meet(form: affineCandidate, interval: ref candidate); }

                        // An inert join, its candidate past the accumulator by the blend's reach, leaves every point's
                        // accumulator as it was, so the interval that encloses them stands as it is, tighter than the
                        // blend's rule would leave it.
                        if (regional && JoinLeavesAccumulator(accumulator: result, candidate: candidate, instruction: in instruction)) {
                            if (inert) {
                                record!.Add(item: (live, index));
                                live = (index + 1);
                            }

                            break;
                        }

                        // The chain's first join that is not inert, where every join before it in the chain is out of
                        // the record: a walk that entered the stream at the chain's ResetPoint arrives here holding
                        // the far seed. Where the candidate stands below both the accumulator and the far seed by the
                        // blend's margin, that walk and the whole stream's leave with the candidate and its material,
                        // so nothing before the chain reaches any later instruction. A chain that has read anything
                        // else (a join of another blend, a field edit, a scope) arrives holding what a walk from its
                        // ResetPoint does not, and takes nothing over; the primer's own walk holds its instance's
                        // accumulator, not the root's, and a scope holds its own.
                        var opens = inert;

                        inert = false;

                        if (
                            opens && !maySkip && !nested && (scopeDepth == 0) &&
                            JoinTakesCandidate(accumulator: result, candidate: candidate, instruction: in instruction) &&
                            JoinTakesCandidate(accumulator: FixedInterval.FromPoint(value: FarDistance), candidate: candidate, instruction: in instruction)
                        ) {
                            var kept = 0;

                            for (var entry = 0; (entry < record!.Count); entry++) {
                                if (record[entry].End > chain) {
                                    record[kept++] = (Math.Max(val1: record[entry].First, val2: chain), record[entry].End);
                                }
                            }

                            record.RemoveRange(count: (record.Count - kept), index: kept);
                            live = Math.Max(val1: live, val2: chain);
                        }

                        var blended = BlendBounds(blend: instruction.Blend, candidate: candidate, current: result, smoothRadius: instruction.Bounds1X, operand: FixedInterval.FromPoint(value: FixedQ4816.Zero));
                        var unblended = affineResult;

                        if (affine) {
                            affineResult = Meet(form: (instruction.ExactData1X
                                ? BlendShape(blend: instruction.Blend, candidate: affineCandidate, current: affineResult, operand: FixedQ4816.Zero, smoothRadius: instruction.Data1X)
                                : BlendShapeEnclosed(blend: instruction.Blend, candidate: affineCandidate, current: affineResult, operand: FixedAffineForm.FromPoint(value: FixedQ4816.Zero), smoothRadius: FixedAffineForm.FromInterval(interval: instruction.Bounds1X))), interval: ref blended);
                        }
                        // A LaneErode whose fraction straddles its skip may skip the shape (LaneErodeBounds): the
                        // accumulator either way, and the join of both forms holds both.
                        if (maySkip) {
                            blended = FixedInterval.Union(first: result, second: blended);
                            if (affine) { affineResult = Meet(form: FixedAffineForms.Join(a: unblended, b: affineResult), interval: ref blended); }
                        }
                        result = blended;
                        break;
                    }
                case SdfIntervalAction.Unsupported: {
                        ThrowNoInclusionRule(op: instruction.Op);
                        break;
                    }
                default:
                    throw new InvalidOperationException(message: "Invalid Interval action.");
            }
        }

        walked += visited;
        rotationsExpanded += expanded;

        if (inert) {
            record!.RemoveRange(count: (record.Count - chainMark), index: chainMark);
            record.Add(item: (chainLive, chain));
            live = int.MaxValue;
        }

        // A walk over a tape can close past a gap of its tape; the region's build takes the record within the tape.
        record?.Add(item: (live, (tape.IsEmpty ? end : int.MaxValue)));

        return result;
    }
    // Whether a shape's candidate stands past the accumulator at every point of a box by the blend's reach
    // (SdfFieldBlends.GuardOf), so the blend returns the accumulator to the bit, with its derivatives and its material.
    private static bool JoinLeavesAccumulator(in CompiledInstruction instruction, FixedInterval accumulator, FixedInterval candidate) {
        if (
            accumulator.IsUnbounded || candidate.IsUnbounded ||
            (SdfFieldBlends.GuardOf(value: ((SdfBlendOp)instruction.Blend)) is not { } reach) ||
            !SegmentGuard.None.TryWiden(guard: reach, radius: BlendRadiusReach(instruction: in instruction), widened: out var guard)
        ) {
            return false;
        }

        return (candidate.Lower.Value >= guard.Threshold(above: accumulator.Upper, below: accumulator.Lower));
    }
    // Whether a shape's candidate stands below the accumulator at every point of a box by the blend's reach read the other
    // way (SdfFieldBlends.SymmetricReachOf), so the blend returns the candidate to the bit, with its derivatives and its
    // material. A join returns the accumulator on a tie, so the candidate must stand strictly below.
    private static bool JoinTakesCandidate(in CompiledInstruction instruction, FixedInterval accumulator, FixedInterval candidate) {
        if (accumulator.IsUnbounded || candidate.IsUnbounded || (SdfFieldBlends.SymmetricReachOf(value: ((SdfBlendOp)instruction.Blend)) is not { } reach)) {
            return false;
        }

        var radius = BlendRadiusReach(instruction: in instruction);
        var clearance = (((Int128)accumulator.Lower.Value) - candidate.Upper.Value);

        return (clearance > SdfFieldBlends.RadiiRaws(radii: reach.Above, radius: radius)) &&
            ((reach.Floor is not { } floor) || (accumulator.Lower.Value >= SdfFieldBlends.RadiiRaws(radii: floor, radius: radius)));
    }
    // The box folds, the cold half of WalkBounds' switch, kept out of it so its hot cases inline their helpers.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IntervalVector3 FoldBounds(in CompiledInstruction instruction, IntervalVector3 local) {
        switch (SdfFieldOps.IntervalFoldOf(value: instruction.Op)) {
            case SdfIntervalFoldAction.Lowered: {
                    // The fold's own formula over intervals (Repeat, RepeatLimited, SymmetryPlane), every operand read
                    // once, so the lowering is the rule this switch held, step for step; and RepeatPolar's, whose mirrors
                    // the lowering takes through their box rules (SdfFormula.MarkBoxRule).
                    return MapPointInterval(instruction: in instruction, p: local);
                }
            case SdfIntervalFoldAction.Elongate: {
                    // Elongate keeps its own rule: the formula's p − clamp(p, −e, e) reads p twice, where the rule below
                    // takes the exact extremes at the box's corners.
                    var extents = instruction.BoundsVector;

                    return new(
                        X: ElongateBounds(extent: extents.X, value: local.X),
                        Y: ElongateBounds(extent: extents.Y, value: local.Y),
                        Z: ElongateBounds(extent: extents.Z, value: local.Z)
                    );
                }
            case SdfIntervalFoldAction.Unsupported:
                throw new InvalidOperationException(message: "Unsupported IntervalFold action.");
            default:
                throw new InvalidOperationException(message: "Invalid IntervalFold action.");
        }
    }
    // The box field edits, kept out of WalkBounds with the folds: Onion's and Dilate's own formulas over intervals, and
    // CellDisplace's rule, since its cell noise has no interval lowering.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static FixedInterval EditFieldBounds(in CompiledInstruction instruction, IntervalVector3 local, FixedInterval result) => SdfFieldOps.IntervalFieldEditOf(value: instruction.Op) switch {
        SdfIntervalFieldEditAction.Lowered => EditFieldInterval(distance: result, instruction: in instruction, p: local),
        SdfIntervalFieldEditAction.CellDisplace => (result + (instruction.Bounds0Y * (CellBounds(
            mode: ((SdfCellMode)instruction.Blend),
            point: (local * instruction.Bounds0X),
            randomness: instruction.Bounds0Z,
            seed: instruction.Shape
        ) - Point(value: Half)))),
        SdfIntervalFieldEditAction.Unsupported => throw new InvalidOperationException(message: "The point walk selected an unsupported field edit."),
        _ => throw new InvalidOperationException(message: "Invalid IntervalFieldEdit action."),
    };
    // The flare's and the twist's point maps over a box: their own formulas over intervals (SdfFieldFormulas'
    // AxialProfilePoint and RotatePlanePoint, lowered with directed interval trigonometry), so the enclosure shrinks with
    // the query box and a contact solve can certify its surface. The flare's other two axes are divided by its profile's
    // scale over the box, which stands at least FlareMinScale, never by the whole range down to it; its distance factor is
    // the builder's correction, a lane.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static IntervalVector3 WarpBounds(in CompiledInstruction instruction, IntervalVector3 local, ref FixedInterval distanceScale) {
        if (instruction.Op == SdfOp.AxialProfile) {
            distanceScale *= instruction.Bounds1X;
        }

        return MapPointInterval(instruction: in instruction, p: local);
    }
    [DoesNotReturn]
    private static void ThrowNoInclusionRule(SdfOp op) =>
        throw new NotSupportedException(message: $"The bounds interpreter has no inclusion rule for op {op}.");
    // Whether the box walk may skip an instance: every candidate interval it can join has its lower end at or past the
    // threshold, as its box certificate proves, or, for an unscoped instance, each of its members' does. A regional walk
    // asks the point walk's question (InstanceClears) of every point of the box at once.
    private bool BoxInstanceClears(in CullBound bound, in BoxReachTest test, FixedQ4816 cheapReach, FixedQ4816 threshold, bool regional) =>
        (regional
            ? InstanceClears(bound: in bound, cheapReach: cheapReach, test: in test, threshold: threshold)
            : ((threshold.Value <= bound.SeedFloor) && bound.Reach.Boxed && (
                (cheapReach >= threshold) ||
                test.Clears(reach: in bound.Reach, threshold: threshold.Value) ||
                (!bound.Scoped && (bound.MemberCount > 1) && MembersClear(bound: in bound, test: in test, threshold: threshold.Value)))));
    // The box's least corner, the point whose reach orders an uncertified instance as a primer.
    private static FixedVector3 Corner(IntervalVector3 box) => new(X: box.X.Lower, Y: box.Y.Lower, Z: box.Z.Lower);
    private static ulong CentreMagnitude(in Reach reach) =>
        Math.Max(val1: FusedArithmetic.RawMagnitude(value: reach.CenterX), val2: Math.Max(val1: FusedArithmetic.RawMagnitude(value: reach.CenterY), val2: FusedArithmetic.RawMagnitude(value: reach.CenterZ)));

    /// <summary>Gets the ops the bounds interpreter has an inclusion rule for. Every op the point interpreter accepts
    /// under either reading must appear here; the sync law holds the two sets equal.</summary>
    public static IReadOnlyList<SdfOp> BoundedOps { get; } = Array.AsReadOnly(Enum.GetValues<SdfOp>()
        .Where(static op => SdfFieldOps.IntervalOf(value: op) != SdfIntervalAction.Unsupported).ToArray());
    /// <summary>Gets the shapes the bounds interpreter has an inclusion rule for. Every shape the point interpreter
    /// accepts must appear here; the sync law holds the two sets equal.</summary>
    public static IReadOnlyList<SdfShapeType> BoundedShapes { get; } = Array.AsReadOnly(Enum.GetValues<SdfShapeType>()
        .Where(static shape => SdfFieldShapes.ShapeIntervalOf(value: shape) != SdfShapeIntervalAction.Entire).ToArray());

    private static FixedInterval Point(FixedQ4816 value) =>
        FixedInterval.FromPoint(value: value);
    // x − clamp(x, −e, e) is x − e above e, x + e below −e and zero between: monotone in x, and for each x monotone in e
    // (falling for x above zero, rising below it), so its extremes over the box of x and e lie at its corners, each exact.
    // The builder admits no negative extent (Elongate), so an enclosure reaching below zero folds at zero there, the
    // clamp's bounds never crossing.
    private static FixedInterval ElongateBounds(FixedInterval value, FixedInterval extent) {
        static FixedQ4816 Fold(FixedQ4816 x, FixedQ4816 e) {
            var reach = FixedQ4816.Max(x: e, y: FixedQ4816.Zero);

            return (x - FixedQ4816.Clamp(maximum: reach, minimum: -reach, value: x));
        }

        return ((value.IsUnbounded || extent.IsUnbounded)
            ? FixedInterval.Entire
            : new(
                lower: FixedQ4816.Min(x: Fold(x: value.Lower, e: extent.Lower), y: Fold(x: value.Lower, e: extent.Upper)),
                upper: FixedQ4816.Max(x: Fold(x: value.Upper, e: extent.Lower), y: Fold(x: value.Upper, e: extent.Upper))
            ));
    }
    // A table value off the raw grid, read within a raw of the raw it compiled to (CompiledInstruction.TableInexact).
    private static readonly FixedInterval TableSlack = new(lower: -FixedQ4816.Epsilon, upper: FixedQ4816.Epsilon);
    private static FixedInterval Widened(FixedQ4816 value) => (Point(value: value) + TableSlack);
    private static FixedInterval TableValue(FixedQ4816 value, bool inexact) => (inexact ? Widened(value: value) : Point(value: value));
    // A Rotate in the affine reading: the generated turn by the quaternion's raws, and, for a quaternion off the grid,
    // what any quaternion of its enclosure turns the point by beyond it. Both lie in the enclosed map's entries
    // (RotationBounds, built from the enclosure), so each entry's difference is at most its width, and axis i moves by at
    // most the sum over j of that width times axis j's reach.
    private static FixedAffineForm3 RotateAffine(in CompiledInstruction instruction, FixedAffineForm3 p, in RotationBounds rotation) {
        var turned = MapPoint(instruction: in instruction, p: p);

        if (instruction.ExactData0) {
            return turned;
        }

        var (x, y, z) = (p.X.Range, p.Y.Range, p.Z.Range);
        FixedAffineForm Slack(FixedInterval m0, FixedInterval m1, FixedInterval m2) =>
            FixedAffineForm.FromInterval(interval: (((Spread(entry: m0) * x) + (Spread(entry: m1) * y)) + (Spread(entry: m2) * z)));
        static FixedInterval Spread(FixedInterval entry) => (entry.IsUnbounded
            ? FixedInterval.Entire
            : new FixedInterval(lower: (entry.Lower - entry.Upper), upper: (entry.Upper - entry.Lower)));

        return new FixedAffineForm3(
            X: FixedAffineForms.Add(a: turned.X, b: Slack(m0: rotation.M00, m1: rotation.M01, m2: rotation.M02)),
            Y: FixedAffineForms.Add(a: turned.Y, b: Slack(m0: rotation.M10, m1: rotation.M11, m2: rotation.M12)),
            Z: FixedAffineForms.Add(a: turned.Z, b: Slack(m0: rotation.M20, m1: rotation.M21, m2: rotation.M22))
        );
    }
    // Simplifies the general formula only when its quaternion coefficients are exactly 0 or +/-1. A half turn still
    // intersects the three-use interval with the slackened linear image: returning just the negated interval would
    // tighten the old answer and could move a sweep. The range guard proves every intermediate of the general formula
    // bounded (at most three copies of an endpoint, plus four raws); outside it, including Entire, use that formula
    // so its absorbing overflow and frame discovery remain identical.
    private static bool TryAxialRotationBounds(IntervalVector3 p, in CompiledInstruction instruction, out IntervalVector3 rotated) {
        rotated = p;

        if (!instruction.ExactData0 || !FitsAxialRotation(axis: p.X) || !FitsAxialRotation(axis: p.Y) || !FitsAxialRotation(axis: p.Z)) {
            return false;
        }

        var x = instruction.Data0X;
        var y = instruction.Data0Y;
        var z = instruction.Data0Z;
        var w = instruction.Data0W;
        var zero = FixedQ4816.Zero;
        var one = FixedQ4816.One;

        if ((x == zero) && (y == zero) && (z == zero)) {
            return ((w == one) || (w == -one));
        }

        if (w != zero) {
            return false;
        }

        var aroundX = (((x == one) || (x == -one)) && (y == zero) && (z == zero));
        var aroundY = ((x == zero) && ((y == one) || (y == -one)) && (z == zero));
        var aroundZ = ((x == zero) && (y == zero) && ((z == one) || (z == -one)));

        if (!aroundX && !aroundY && !aroundZ) {
            return false;
        }

        rotated = new IntervalVector3(
            X: (aroundX ? p.X : HalfTurnBounds(axis: p.X)),
            Y: (aroundY ? p.Y : HalfTurnBounds(axis: p.Y)),
            Z: (aroundZ ? p.Z : HalfTurnBounds(axis: p.Z))
        );
        return true;
    }

    private static readonly FixedInterval LinearRotationSlack = new(lower: FixedQ4816.FromRawBits(value: -LinearRotationSlackRaws), upper: FixedQ4816.FromRawBits(value: LinearRotationSlackRaws));

    private static bool FitsAxialRotation(FixedInterval axis) =>
        (!axis.IsUnbounded && (axis.Lower.Value >= -(long.MaxValue / 4L)) && (axis.Upper.Value <= (long.MaxValue / 4L)));
    // The step-by-step half turn, (axis + −axis) + −axis = [L − 2U, U − 2L], met with −axis widened by the linear
    // slack, [−U − 4, −L + 4], endpoint by endpoint: FitsAxialRotation keeps every sum inside the carrier, and both hold
    // [−U, −L], so the meet is never empty.
    private static FixedInterval HalfTurnBounds(FixedInterval axis) {
        var (lower, upper) = (axis.Lower.Value, axis.Upper.Value);

        return new FixedInterval(
            lower: FixedQ4816.FromRawBits(value: Math.Max(val1: ((lower - upper) - upper), val2: (-upper - LinearRotationSlackRaws))),
            upper: FixedQ4816.FromRawBits(value: Math.Min(val1: ((upper - lower) - lower), val2: (-lower + LinearRotationSlackRaws)))
        );
    }
    // The rotation constants every expansion of one Rotate instruction reads, enclosed once at construction: the
    // conjugate's components as points and the linear map M's entries (see RotateBoundsByInverseQuaternion). Each is a
    // function of the instruction alone, so the enclosure an expansion reads is the one it would have formed itself.
    private static (int[] Slots, RotationBounds[] Bounds) BuildRotationBounds(CompiledInstruction[] instructions) {
        var slots = new int[instructions.Length];
        var count = 0;

        // Numbered first, so the table is allocated once at its size.
        for (var index = 0; (index < instructions.Length); index++) {
            slots[index] = ((instructions[index].Op == SdfOp.Rotate) ? count++ : -1);
        }

        var bounds = new RotationBounds[count];

        for (var index = 0; (index < instructions.Length); index++) {
            if (slots[index] >= 0) { bounds[slots[index]] = RotationBounds.Of(instruction: in instructions[index]); }
        }

        return (slots, bounds);
    }
    // FixedQuaternion.Rotate's two fused stages over the conjugate, each stage's three-term sum enclosed by the sum of its
    // outward-rounded products: t = u×v + w·v, then d = u×t, then v + 2d.
    private static IntervalVector3 RotateBoundsByInverseQuaternion(IntervalVector3 p, in RotationBounds rotation) {
        var ux = rotation.Ux;
        var uy = rotation.Uy;
        var uz = rotation.Uz;
        var w = rotation.W;
        var tx = (((uy * p.Z) - (uz * p.Y)) + (w * p.X));
        var ty = (((uz * p.X) - (ux * p.Z)) + (w * p.Y));
        var tz = (((ux * p.Y) - (uy * p.X)) + (w * p.Z));
        var dx = ((uy * tz) - (uz * ty));
        var dy = ((uz * tx) - (ux * tz));
        var dz = ((ux * ty) - (uy * tx));
        var stepwise = new IntervalVector3(
            X: ((p.X + dx) + dx),
            Y: ((p.Y + dy) + dy),
            Z: ((p.Z + dz) + dz)
        );

        // The step-by-step enclosure reuses each coordinate several times, so a rotation as plain as a half turn
        // triples a box's width. The exact expression is linear in p, p + 2u×(u×p + w·p) = M·p with
        // M = (1 − 2|u|²)·I + 2·u·uᵀ + 2w·[u]×, so its enclosure as M·p reads each coordinate once per axis. The point
        // code rounds each of t and d to the nearest raw, so its answer lies within 0.5 + 2·0.5 raws of the exact d and
        // twice that of the exact result for |u| ≤ 1: three raws, widened to four. That error budget holds only while
        // no fused stage wraps, and the linear form never sees the stages: a stage can leave the carrier while M·p,
        // a rotated point, stays inside it. The step-by-step enclosure does see them, a bounded one proving every
        // stage of t and d representable, so the two meet only then (see Intersect).
        var mapped = rotation.Map(p);
        return new(
            X: Intersect(first: stepwise.X, second: mapped.X + LinearRotationSlack),
            Y: Intersect(first: stepwise.Y, second: mapped.Y + LinearRotationSlack),
            Z: Intersect(first: stepwise.Z, second: mapped.Z + LinearRotationSlack)
        );
    }

    /// <summary>Encloses the rounded inverse quaternion transform used by field-collider point reads.</summary>
    public static bool TryInverseRotationBounds(FixedQuaternion rotation, FixedVector3 lower, FixedVector3 upper, out FixedAabb box) {
        if (rotation == FixedQuaternion.Identity) { box = new FixedAabb(Maximum: upper, Minimum: lower); return true; }
        var constants = RotationBounds.Of(quaternion: rotation);
        var result = RotateBoundsByInverseQuaternion(p: new IntervalVector3(X: new(lower: lower.X, upper: upper.X), Y: new(lower: lower.Y, upper: upper.Y), Z: new(lower: lower.Z, upper: upper.Z)), rotation: in constants);

        box = FixedAabb.Everywhere;
        if (result.X.IsUnbounded || result.Y.IsUnbounded || result.Z.IsUnbounded) { return false; }
        box = new FixedAabb(new FixedVector3(X: result.X.Lower, Y: result.Y.Lower, Z: result.Z.Lower), new FixedVector3(X: result.X.Upper, Y: result.Y.Upper, Z: result.Z.Upper));
        return true;
    }

    // A faithful enclosure meets a tighter one that holds the point answer only where no point step wrapped. An unbounded
    // first stays unbounded: it is the proof that a point step may have wrapped, and the second, which assumes none did,
    // cannot bound what a wrap produced. An unbounded second, or an empty meet no point answer could produce, defers to
    // the first.
    private static FixedInterval Intersect(FixedInterval first, FixedInterval second) {
        if (first.IsUnbounded || second.IsUnbounded) {
            return first;
        }

        var lower = FixedQ4816.Max(x: first.Lower, y: second.Lower);
        var upper = FixedQ4816.Min(x: first.Upper, y: second.Upper);

        return ((lower <= upper)
            ? new FixedInterval(lower: lower, upper: upper)
            : first);
    }
    // A candidate times its scope scale's enclosure (ScopeScaleLow, ScopeScaleHigh): the product is monotone in the
    // candidate and in the scale, so its extremes lie at the corners, each rounded as the point walk rounds it and widened
    // by a raw.
    private static FixedInterval ScaleCandidateBounds(FixedInterval candidate, in CompiledInstruction instruction) {
        if ((instruction.ScopeScale <= 0L) || candidate.IsUnbounded) {
            return candidate;
        }

        var (low, high) = (instruction.ScopeScaleLow, instruction.ScopeScaleHigh);

        if (low > high) {
            return FixedInterval.Entire;
        }

        return new FixedInterval(
            lower: (FixedQ4816.Min(x: ScaleScope(candidate: candidate.Lower, scale: low), y: ScaleScope(candidate: candidate.Lower, scale: high)) - FixedQ4816.Epsilon),
            upper: (FixedQ4816.Max(x: ScaleScope(candidate: candidate.Upper, scale: low), y: ScaleScope(candidate: candidate.Upper, scale: high)) + FixedQ4816.Epsilon));
    }

    // A blend over intervals. Every cell's formula lowers to intervals operation for operation (BlendShapeInterval,
    // SdfFormula's interval reader), which proves no step of the point blend leaves the carrier but reads a repeated
    // operand as two, so a smooth join's gap |b − a| widens with every blend of a chain. A monotone profile's form rises
    // with x and y and falls with its radius (SdfFieldBlends.MonotoneOf), so over the box the exact blend lies between its
    // values at two corners, and the point blend lies within its rounding allowance A of the exact one
    // (SdfFieldBlends.AllowanceRaws): the point answers at those corners widened by 2A hold every point's, and the two
    // readings are intersected, so a chain of joins widens by 4A a blend. Each role orients the corners: the composed
    // field rises with the running field, rises with the candidate where the role's two signs agree and falls where they
    // differ, and falls with the radius under the union's positive outer sign and rises under a negative one.
    private static FixedInterval BlendBounds(FixedInterval current, FixedInterval candidate, uint blend, FixedInterval smoothRadius, FixedInterval operand) {
        var stepped = BlendShapeInterval(current: current, candidate: candidate, blend: blend, smoothRadius: smoothRadius, operand: operand);
        var value = ((SdfBlendOp)blend);

        if (stepped.IsUnbounded || smoothRadius.IsUnbounded || !SdfFieldBlends.MonotoneOf(value: value)) {
            return stepped;
        }

        var role = SdfFieldBlends.RoleOf(value: value);
        var falls = (role == SdfBlendRole.Subtraction);
        var rises = (role != SdfBlendRole.Union);
        var lower = BlendShape(
            current: current.Lower,
            candidate: (falls ? candidate.Upper : candidate.Lower),
            blend: blend,
            smoothRadius: (rises ? smoothRadius.Lower : smoothRadius.Upper),
            operand: FixedQ4816.Zero
        );
        var upper = BlendShape(
            current: current.Upper,
            candidate: (falls ? candidate.Lower : candidate.Upper),
            blend: blend,
            smoothRadius: (rises ? smoothRadius.Upper : smoothRadius.Lower),
            operand: FixedQ4816.Zero
        );
        var rounding = (2L * SdfFieldBlends.AllowanceRaws(value: value, radius: smoothRadius.Upper));

        return Intersect(
            first: stepped,
            second: Within(
                lower: (((Int128)lower.Value) - rounding),
                upper: (((Int128)upper.Value) + rounding)
            )
        );
    }
    // The interval between two raw ends, each held to the carrier: every point answer lies in the carrier, so clamping an
    // end that bounds them keeps it a bound.
    private static FixedInterval Within(Int128 lower, Int128 upper) => new(
        lower: FixedQ4816.FromRawBits(value: ((long)Int128.Clamp(value: lower, min: FixedQ4816.MinValue.Value, max: FixedQ4816.MaxValue.Value))),
        upper: FixedQ4816.FromRawBits(value: ((long)Int128.Clamp(value: upper, min: FixedQ4816.MinValue.Value, max: FixedQ4816.MaxValue.Value)))
    );
    // SampleCells over a box: walked exactly when the box stays inside one lattice cell on every axis, otherwise bounded by
    // the reach of the two nearest features (every feature offset lies within 1/2 + |randomness|/2 of its cell's centre, and
    // the second nearest is no farther than the nearer of two adjacent cells' features).
    private static FixedInterval CellBounds(IntervalVector3 point, uint seed, SdfCellMode mode, FixedInterval randomness) {
        // The frequency multiplication is a point-evaluation step even though a cell distance is bounded. Its
        // overflow must reach the program result rather than being hidden by the lattice's finite reach.
        if (point.X.IsUnbounded || point.Y.IsUnbounded || point.Z.IsUnbounded) {
            return FixedInterval.Entire;
        }

        var cx = (point.X.Lower.Value >> FixedQ4816.FractionBitCount);
        var cy = (point.Y.Lower.Value >> FixedQ4816.FractionBitCount);
        var cz = (point.Z.Lower.Value >> FixedQ4816.FractionBitCount);

        if (
            (cx != (point.X.Upper.Value >> FixedQ4816.FractionBitCount)) ||
            (cy != (point.Y.Upper.Value >> FixedQ4816.FractionBitCount)) ||
            (cz != (point.Z.Upper.Value >> FixedQ4816.FractionBitCount))
        ) {
            // The border distance is at most the radius of a ball inside the nearest feature's cell, which lies within
            // sqrt(3)·(1/2 + |randomness|/2) of that feature (every point lies that near its own cell's feature).
            if (mode == SdfCellMode.Border) {
                return CellBorderReach(randomness: randomness);
            }

            // Each delta component lies within |x| + 1/2 + |randomness|/2 + 1 of zero; the own cell (x = 0) bounds the
            // nearest feature and a face neighbour bounds the second, and F2 − F1 is at most the second.
            var reach = (FixedInterval.Abs(value: randomness).Upper * Half);
            var near = ((Half + reach) + FixedQ4816.One);
            var far = (near + FixedQ4816.One);
            var span = FixedInterval.Magnitude(
                x: Point(value: far),
                y: Point(value: near),
                z: Point(value: near)
            );

            return new(lower: FixedQ4816.Zero, upper: span.Upper);
        }

        var fraction = (point - new FixedVector3(
            X: FixedQ4816.FromInteger(value: cx),
            Y: FixedQ4816.FromInteger(value: cy),
            Z: FixedQ4816.FromInteger(value: cz)
        ));
        var first = Point(value: FixedQ4816.MaxValue);
        var second = Point(value: FixedQ4816.MaxValue);
        var nearest = new IntervalVector3(X: first, Y: first, Z: first);
        var (nearestX, nearestY, nearestZ) = (0, 0, 0);

        for (var z = -1; (z <= 1); z++) {
            for (var y = -1; (y <= 1); y++) {
                for (var x = -1; (x <= 1); x++) {
                    var feature = CellFeatureBounds(cx: cx, cy: cy, cz: cz, randomness: randomness, seed: seed, x: x, y: y, z: z);
                    var distance = FixedInterval.Magnitude(x: (feature.X - fraction.X), y: (feature.Y - fraction.Y), z: (feature.Z - fraction.Z));

                    if (distance.Upper < first.Upper) {
                        nearest = feature;
                        (nearestX, nearestY, nearestZ) = (x, y, z);
                    }

                    // The two smallest of the running set, each an order statistic monotone in every argument.
                    var lowest = FixedInterval.Min(first: first, second: distance);

                    second = FixedInterval.Min(first: second, second: FixedInterval.Max(first: first, second: distance));
                    first = lowest;
                }
            }
        }

        return mode switch {
            SdfCellMode.F1 => first,
            SdfCellMode.Border => CellBorderBounds(cx: cx, cy: cy, cz: cz, first: first, fraction: fraction, nearest: nearest, nearestX: nearestX, nearestY: nearestY, nearestZ: nearestZ, randomness: randomness, second: second, seed: seed),
            _ => (second - first),
        };
    }
    // The border distance (SdfFieldEvaluator.CellBorder) over a box inside one lattice cell. Where the box leaves the
    // nearest feature in doubt (the second nearest distance can reach the nearest's), it takes the cell-wide reach.
    // Otherwise each plane's distance (S·D)/(2|D|), S the sum of the two offsets and D the features' separation, is
    // enclosed with D free of the box, so the bound is about the box's own width; a cell is skipped by the point reader's
    // rule over the box's nearest reach. 16 raws widen it each way for the point reader's rounding.
    private static FixedInterval CellBorderBounds(long cx, long cy, long cz, FixedInterval first, FixedInterval second, IntervalVector3 fraction, IntervalVector3 nearest, int nearestX, int nearestY, int nearestZ, FixedInterval randomness, uint seed) {
        if (second.Lower <= first.Upper) {
            return CellBorderReach(randomness: randomness);
        }

        var spread = (FixedInterval.Abs(value: randomness).Upper * Half);
        var border = Point(value: FixedQ4816.MaxValue);

        for (var z = (nearestZ - 2); (z <= (nearestZ + 2)); z++) {
            for (var y = (nearestY - 2); (y <= (nearestY + 2)); y++) {
                for (var x = (nearestX - 2); (x <= (nearestX + 2)); x++) {
                    if ((x == nearestX) && (y == nearestY) && (z == nearestZ)) { continue; }
                    var reach = FixedInterval.Magnitude(
                        x: FixedInterval.Max(first: (FixedInterval.Abs(value: (fraction.X - Point(value: (FixedQ4816.FromInteger(value: x) + Half)))) - Point(value: spread)), second: Point(value: FixedQ4816.Zero)),
                        y: FixedInterval.Max(first: (FixedInterval.Abs(value: (fraction.Y - Point(value: (FixedQ4816.FromInteger(value: y) + Half)))) - Point(value: spread)), second: Point(value: FixedQ4816.Zero)),
                        z: FixedInterval.Max(first: (FixedInterval.Abs(value: (fraction.Z - Point(value: (FixedQ4816.FromInteger(value: z) + Half)))) - Point(value: spread)), second: Point(value: FixedQ4816.Zero))
                    );

                    if (((reach.Lower - first.Upper) * Half) >= border.Upper) { continue; }
                    var feature = CellFeatureBounds(cx: cx, cy: cy, cz: cz, randomness: randomness, seed: seed, x: x, y: y, z: z);
                    var apart = new IntervalVector3(X: (feature.X - nearest.X), Y: (feature.Y - nearest.Y), Z: (feature.Z - nearest.Z));
                    var separation = apart.Length;

                    // Two features the randomness can bring together bound nothing this rule can enclose.
                    if (separation.IsUnbounded || (separation.Lower <= FixedQ4816.Zero)) {
                        return CellBorderReach(randomness: randomness);
                    }
                    var sum = new IntervalVector3(
                        X: ((feature.X + nearest.X) - (fraction.X + fraction.X)),
                        Y: ((feature.Y + nearest.Y) - (fraction.Y + fraction.Y)),
                        Z: ((feature.Z + nearest.Z) - (fraction.Z + fraction.Z))
                    );
                    var plane = ((((sum.X * apart.X) + (sum.Y * apart.Y)) + (sum.Z * apart.Z)) / (separation + separation));

                    border = FixedInterval.Min(first: border, second: plane);
                }
            }
        }

        var slack = FixedQ4816.FromRawBits(value: 16L);

        return new(lower: (border.Lower - slack), upper: (border.Upper + slack));
    }
    // The border distance over a box the nearest feature is not certain over: at most the radius of a ball inside that
    // feature's cell, within sqrt(3)·(1/2 + |randomness|/2) of it, widened by 64 raws each way for the point reader's
    // rounding of a plane's distance.
    private static FixedInterval CellBorderReach(FixedInterval randomness) {
        var corner = (Half + (FixedInterval.Abs(value: randomness).Upper * Half));
        var radius = FixedInterval.Magnitude(x: Point(value: corner), y: Point(value: corner), z: Point(value: corner)).Upper;
        var slack = FixedQ4816.FromRawBits(value: 64L);

        return new(lower: -slack, upper: (radius + slack));
    }
    // The feature of the cell (x, y, z) about (cx, cy, cz) in that cell's frame, over the randomness's enclosure
    // (SdfFieldEvaluator.CellFeatureDelta's feature).
    private static IntervalVector3 CellFeatureBounds(long cx, long cy, long cz, FixedInterval randomness, uint seed, int x, int y, int z) {
        var h = Pcg3dLatticeNoise.Pcg3d(
            x: unchecked((uint)(cx + x)) ^ seed,
            y: unchecked((uint)(cy + y)) ^ (seed ^ Pcg3dLatticeNoise.NoiseSeedStreamY),
            z: unchecked((uint)(cz + z)) ^ (seed ^ Pcg3dLatticeNoise.NoiseSeedStreamZ)
        );

        return new IntervalVector3(
            X: (Point(value: (FixedQ4816.FromInteger(value: x) + Half)) + (randomness * (Point(value: FixedQ4816.FromRawBits(value: (h.X >> 16))) - Point(value: Half)))),
            Y: (Point(value: (FixedQ4816.FromInteger(value: y) + Half)) + (randomness * (Point(value: FixedQ4816.FromRawBits(value: (h.Y >> 16))) - Point(value: Half)))),
            Z: (Point(value: (FixedQ4816.FromInteger(value: z) + Half)) + (randomness * (Point(value: FixedQ4816.FromRawBits(value: (h.Z >> 16))) - Point(value: Half))))
        );
    }
    private static FixedInterval ShapeBounds(in CompiledInstruction instruction, IntervalVector3 p) {
        return instruction.ShapeIntervalAction switch {
            // The shape's own formula over intervals (SdfFormula's interval lowering, EvaluateShapeInterval).
            SdfShapeIntervalAction.Lowered => EvaluateShapeInterval(instruction: in instruction, p: p),
            SdfShapeIntervalAction.LiftedWithCap or SdfShapeIntervalAction.Trapezoid or SdfShapeIntervalAction.ConvexPolygon => (LiftedBounds(
                p: p,
                instruction: instruction,
                capChamfer: instruction.Bounds1Z
            ) - instruction.Bounds1W),
            SdfShapeIntervalAction.Superellipsoid => SuperellipsoidBounds(p: p, radii: instruction.BoundsVector, exponent: instruction.Bounds0W),
            SdfShapeIntervalAction.Sweep => SweepBounds(p: p, curve: (instruction.SweepCurve ?? throw new UnreachableException(message: "Compile always attaches a SweepCurve to a Sweep instruction.")), strandOffset: instruction.Bounds0W, inexact: instruction.TableInexact),
            SdfShapeIntervalAction.Path => PathBounds(instruction: in instruction, p: p),
            SdfShapeIntervalAction.Glyph => EscapeMagnitude(p.Length + FixedInterval.Abs(instruction.Bounds0Z) +
                FixedInterval.Abs(instruction.Bounds0W) + FixedInterval.Abs(instruction.Bounds1Y) + FixedInterval.Abs(instruction.Bounds1Z) +
                Point(instruction.Glyph?.HalfDepth ?? FixedQ4816.Zero)),
            SdfShapeIntervalAction.SampledRegion => instruction.SampledRegion?.Bounds(p, in instruction) ?? Point(FarDistance),
            // A shape with no rule proves nothing: the unbounded interval, which shrinks the frame and never grants it.
            SdfShapeIntervalAction.Entire => FixedInterval.Entire,
            _ => throw new InvalidOperationException(message: "Invalid ShapeInterval action."),
        };
    }
    // A glyph measures a distance to its bounded profile. Double the triangle-inequality bound to cover carrier rounding
    // in the atlas lookup, including at the profile's origin.
    private static FixedInterval EscapeMagnitude(FixedInterval magnitude) =>
        (magnitude + magnitude + Point(FixedQ4816.Epsilon)).SymmetricHull();
    // SdfSuperellipsoid over a box. The point side scales each ratio q_i/m into [0, 1] (each q_i is at most the largest,
    // m), raises it, sums, and roots the sum; the largest axis's ratio is exactly one and so is its power, so the sum is
    // at least one, which keeps the lower bound the gauge's own m − min(r), each ratio scaled by min(r) as the point side
    // carries it. A box reaching the centre (m = 0) joins the centre arm, −min(r). The field is the greater of that gauge
    // and the distance to the box of its radii, so its enclosure is the greater of the two enclosures.
    private static FixedInterval SuperellipsoidBounds(IntervalVector3 p, IntervalVector3 radii, FixedInterval exponent) {
        var gauge = SuperellipsoidGaugeBounds(exponent: exponent, p: p, radii: radii);

        // The box arm is the formula's own (SdfFieldFormulas' sdfBoxDistance over |p| − radii), lowered to intervals.
        return (gauge.IsUnbounded ? gauge : FixedInterval.Max(first: gauge, second: SdfBoxDistance(q: (p.Abs() - radii))));
    }
    private static FixedInterval SuperellipsoidGaugeBounds(IntervalVector3 p, IntervalVector3 radii, FixedInterval exponent) {
        var minimumRadius = FixedInterval.Min(first: radii.X, second: FixedInterval.Min(first: radii.Y, second: radii.Z));
        var q = SuperellipsoidScaledRatioBounds(absolute: p.Abs(), minimumRadius: minimumRadius, radii: radii);

        if (exponent.IsUnbounded || q.X.IsUnbounded || q.Y.IsUnbounded || q.Z.IsUnbounded) {
            return FixedInterval.Entire;
        }

        if ((exponent.Lower == SuperellipsoidSphereExponent) && (exponent.Upper == SuperellipsoidSphereExponent)) {
            return (q.Length - minimumRadius);
        }

        var m = FixedInterval.Max(first: q.X, second: FixedInterval.Max(first: q.Y, second: q.Z));
        FixedInterval? joined = null;

        if (m.Lower <= FixedQ4816.Zero) {
            joined = -minimumRadius;
        }

        if (m.Upper > FixedQ4816.Zero) {
            var power = exponent;

            FixedInterval Ratio(FixedInterval component) => ((m.Lower > FixedQ4816.Zero)
                ? FixedInterval.Clamp(maximum: FixedQ4816.One, minimum: FixedQ4816.Zero, value: (component / m))
                : new FixedInterval(lower: FixedQ4816.Zero, upper: FixedQ4816.One));
            var sum = ((FixedInterval.Pow(exponent: power, value: Ratio(component: q.X)) + FixedInterval.Pow(exponent: power, value: Ratio(component: q.Y))) + FixedInterval.Pow(exponent: power, value: Ratio(component: q.Z)));
            var root = FixedInterval.Pow(exponent: (Point(value: FixedQ4816.One) / power), value: FixedInterval.Max(first: sum, second: Point(value: FixedQ4816.One)));
            var norm = (m * root);
            // The point side's clamp of the norm to its certified band (SdfSuperellipsoid), over the box: certain where
            // the whole enclosure lies in the band, either way where it straddles a band edge.
            var banded = ((exponent.Upper > Two) && (exponent.Lower <= SuperellipsoidClampedExponent));

            if (banded) {
                var length = q.Length;
                var floor = ((Point(value: FixedQ4816.One) - (Point(value: SuperellipsoidNormSlope) * (power - Point(value: Two)))) * length);
                var clamped = FixedInterval.Max(first: floor, second: FixedInterval.Min(first: norm, second: length));

                norm = (((exponent.Lower > Two) && (exponent.Upper <= SuperellipsoidClampedExponent)) ? clamped : FixedInterval.Union(first: norm, second: clamped));
            }

            joined = Join(joined: joined, next: (norm - minimumRadius));
        }

        return joined!.Value;
    }
    // SdfFieldEvaluator.SuperellipsoidScaledRatio over a box: the point side's one rounding is non-decreasing in the
    // magnitude, so on the grid its values at the box's two ends enclose every value the box holds, exactly. Over radii off
    // the grid, all positive, the exact ratio also rises with the least radius and falls with the axis's own, so it lies
    // between its values at the enclosures' corners, each within half a raw of its rounding: those, a raw outward.
    private static IntervalVector3 SuperellipsoidScaledRatioBounds(IntervalVector3 absolute, IntervalVector3 radii, FixedInterval minimumRadius) {
        var exact = (!minimumRadius.IsUnbounded && !radii.X.IsUnbounded && !radii.Y.IsUnbounded && !radii.Z.IsUnbounded &&
            (minimumRadius.Lower == minimumRadius.Upper) && (radii.X.Lower == radii.X.Upper) && (radii.Y.Lower == radii.Y.Upper) && (radii.Z.Lower == radii.Z.Upper));

        FixedInterval Axis(FixedInterval magnitude, FixedInterval radius) {
            if (magnitude.IsUnbounded) {
                return FixedInterval.Entire;
            }

            if (exact) {
                return new FixedInterval(
                    lower: SuperellipsoidScaledRatio(magnitude: magnitude.Lower, minRadius: minimumRadius.Lower, radius: radius.Lower),
                    upper: SuperellipsoidScaledRatio(magnitude: magnitude.Upper, minRadius: minimumRadius.Lower, radius: radius.Lower));
            }

            if (radius.IsUnbounded || minimumRadius.IsUnbounded || (minimumRadius.Lower <= FixedQ4816.Zero)) {
                return FixedInterval.Entire;
            }

            return new FixedInterval(
                lower: (SuperellipsoidScaledRatio(magnitude: magnitude.Lower, minRadius: minimumRadius.Lower, radius: radius.Upper) - FixedQ4816.Epsilon),
                upper: (SuperellipsoidScaledRatio(magnitude: magnitude.Upper, minRadius: minimumRadius.Upper, radius: radius.Lower) + FixedQ4816.Epsilon));
        }

        return new(X: Axis(magnitude: absolute.X, radius: radii.X), Y: Axis(magnitude: absolute.Y, radius: radii.Y), Z: Axis(magnitude: absolute.Z, radius: radii.Z));
    }
    // The sweep (SdfSweep) over a box, whatever parameter the point side picks: the centreline over the whole parameter
    // range is the box of the Bézier's interval evaluation, the radius the interval of every radius, and the strand offset
    // the interval its rotated frame reaches. The lower bound is the box's least distance to that hull, less the largest
    // radius. The upper bound is the lesser of the far side of that hull and, because the tube's parameter
    // (SdfSweepParameter) and the search (SdfSweepSearch) each measure the gap at the curve's start and only ever keep a
    // gap they measure lower, the gap at that start.
    // A curve off the grid reads each control point and radius within a raw (TableValue).
    private static FixedInterval SweepBounds(IntervalVector3 p, SweepCurveFixed curve, FixedInterval strandOffset, bool inexact) {
        var t = SweepParameter;
        var centre = BezierBounds(a: curve.A, b: curve.B, c: curve.C, inexact: inexact, t: t);
        var radiusStart = TableValue(inexact: inexact, value: curve.RadiusStart);
        var taper = (radiusStart + ((TableValue(inexact: inexact, value: curve.RadiusEnd) - radiusStart) * t));
        var swell = FixedInterval.Max(first: FixedInterval.Sin(angle: (Point(value: Pi) * t)), second: Point(value: FixedQ4816.Zero));
        var radius = (taper + (TableValue(inexact: inexact, value: curve.Bulge) * FixedInterval.Pow(exponent: Point(value: SweepBulgeExponent), value: swell)));
        // SinCos answers inside [−1, 1] for every angle, so the phase (which never sees the point) needs no enclosure.
        var spread = (((SweepFrameComponent * UnitRange) + (SweepFrameComponent * UnitRange)) * strandOffset);
        var offsetCentre = new IntervalVector3(X: (centre.X + spread), Y: (centre.Y + spread), Z: (centre.Z + spread));
        var distance = new IntervalVector3(X: (p.X - offsetCentre.X), Y: (p.Y - offsetCentre.Y), Z: (p.Z - offsetCentre.Z)).Length;
        var hull = (distance - radius);

        if (hull.IsUnbounded) {
            return FixedInterval.Entire;
        }

        // From the start: the answer is at most the gap at t = 0, |p - a| less the start radius, which is at least the
        // least radius. The strand's reach and one raw for its rounded coordinates and final root bound that gap.
        var startDistance = new IntervalVector3(X: (p.X - TableValue(inexact: inexact, value: curve.A.X)), Y: (p.Y - TableValue(inexact: inexact, value: curve.A.Y)), Z: (p.Z - TableValue(inexact: inexact, value: curve.A.Z))).Length;
        var fromStart = (((startDistance + new IntervalVector3(X: spread, Y: spread, Z: spread).Length) + Point(value: FixedQ4816.Epsilon)) - radius);

        return (fromStart.IsUnbounded
            ? hull
            : new FixedInterval(lower: hull.Lower, upper: FixedQ4816.Max(x: hull.Lower, y: FixedQ4816.Min(x: hull.Upper, y: fromStart.Upper))));
    }
    // SdfBezierPoint over a parameter interval: the two Lerps and the Lerp between them, each a single rounding of
    // from + (to − from)·t on the point side, enclosed here as written.
    private static IntervalVector3 BezierBounds(FixedVector3 a, FixedVector3 b, FixedVector3 c, FixedInterval t, bool inexact) {
        static FixedInterval Lerp(FixedInterval from, FixedInterval to, FixedInterval amount) =>
            (from + ((to - from) * amount));
        FixedInterval Axis(FixedQ4816 a, FixedQ4816 b, FixedQ4816 c) {
            var (pa, pb, pc) = (TableValue(inexact: inexact, value: a), TableValue(inexact: inexact, value: b), TableValue(inexact: inexact, value: c));

            return Lerp(amount: t, from: Lerp(amount: t, from: pa, to: pb), to: Lerp(amount: t, from: pb, to: pc));
        }

        return new(X: Axis(a: a.X, b: b.X, c: c.X), Y: Axis(a: a.Y, b: b.Y, c: c.Y), Z: Axis(a: a.Z, b: b.Z, c: c.Z));
    }
    // The lifted formulas (SdfFieldFormulas.Lifted) over intervals, for a profile whose formula has no interval lowering:
    // the lift's extrusion and revolution are the formulas' own (sdfExtrudeChamfer2D, sdfRevolve2D, lowered to intervals),
    // and the profile is chosen by a switch on the instruction's shape rather than a delegate, so a bounds walk, which a
    // moving body's certified sweep runs every tick, allocates nothing. The lift (Data1.y) chooses extrusion above one
    // half; an enclosure straddling that test joins both readings.
    private static FixedInterval LiftedBounds(IntervalVector3 p, in CompiledInstruction instruction, FixedInterval capChamfer) {
        var (liftAmount, lift) = (instruction.Bounds0W, instruction.Bounds1Y);
        var extruded = (lift.IsUnbounded || (lift.Upper > Half));
        var revolved = (lift.IsUnbounded || (lift.Lower <= Half));
        FixedInterval? joined = null;

        if (extruded) {
            joined = SdfExtrudeChamfer2D(c: capChamfer, d: ProfileBounds(instruction: instruction, p: new(X: p.X, Y: p.Y)), h: liftAmount, pz: p.Z);
        }

        if (revolved) {
            joined = Join(joined: joined, next: ProfileBounds(instruction: instruction, p: SdfRevolve2D(o: liftAmount, p: p)));
        }

        return joined!.Value;
    }
    private static FixedInterval ProfileBounds(in CompiledInstruction instruction, IntervalVector2 p) => SdfFieldShapes.ProfileIntervalOf(value: ((SdfShapeType)instruction.Shape)) switch {
        SdfProfileIntervalAction.Ellipse => (Ellipse2DBounds(p: p, semiX: instruction.Data0X, semiY: instruction.Data0Y) + ParameterSlack(first: instruction.Bounds0X, second: instruction.Bounds0Y)),
        SdfProfileIntervalAction.Trapezoid => Trapezoid2DBounds(p: p, r1: instruction.Bounds0X, r2: instruction.Bounds0Y, halfHeight: instruction.Bounds0Z),
        SdfProfileIntervalAction.ConvexPolygon => (ConvexPolygon2DBounds(p: p, vertices: (instruction.ConvexPolygonVertices ?? [])) + TableReach(inexact: instruction.TableInexact)),
        SdfProfileIntervalAction.Unsupported => throw new NotSupportedException(message: $"The bounds interpreter has no profile for shape {((SdfShapeType)instruction.Shape)}."),
        _ => throw new InvalidOperationException(message: "Invalid ProfileInterval action."),
    };
    // The trapezoid keeps its own rule: the formula's px − min(px, r) reads px twice, which over an interval spans the
    // whole difference, where max(px − r, 0), the same value, reads it once.
    // The shared interval parameter encloses the point side's exact quotient without a carrier-rounded squared length; the
    // slant (r2 − r1, 2h) is the point side's exact difference and doubling, over the enclosures.
    private static FixedInterval Trapezoid2DBounds(IntervalVector2 p, FixedInterval r1, FixedInterval r2, FixedInterval halfHeight) {
        var slant = new IntervalVector2(X: (r2 - r1), Y: (Point(value: Two) * halfHeight));
        var px = FixedInterval.Abs(value: p.X);
        var zero = Point(value: FixedQ4816.Zero);
        // p.x − min(p.x, r) is max(p.x − r, 0) exactly; r is r1 below the axis and r2 at or above it.
        var r = ((p.Y.Upper < FixedQ4816.Zero)
            ? r1
            : ((p.Y.Lower >= FixedQ4816.Zero)
                ? r2
                : FixedInterval.Union(first: r1, second: r2)));
        var cax = FixedInterval.Max(first: (px - r), second: zero);
        var cay = (FixedInterval.Abs(value: p.Y) - halfHeight);
        var projection = FixedInterval.SegmentParameter(x: (r2 - px), y: (halfHeight - p.Y), segmentX: slant.X, segmentY: slant.Y);
        var cbx = ((px - r2) + (slant.X * projection));
        var cby = ((p.Y - halfHeight) + (slant.Y * projection));
        var magnitude = FixedInterval.Sqrt(value: FixedInterval.Min(
            first: (FixedInterval.Square(value: cax) + FixedInterval.Square(value: cay)),
            second: (FixedInterval.Square(value: cbx) + FixedInterval.Square(value: cby))
        ));
        var surelyInside = ((cbx.Upper < FixedQ4816.Zero) && (cay.Upper < FixedQ4816.Zero));
        var surelyOutside = ((cbx.Lower >= FixedQ4816.Zero) || (cay.Lower >= FixedQ4816.Zero));

        return (surelyInside
            ? -magnitude
            : (surelyOutside
                ? magnitude
                : FixedInterval.Union(first: -magnitude, second: magnitude)));
    }
    // The exact polygon field over a box: the edge-list core (Polygon2DBounds) walked from each vertex back to the one
    // before it.
    private static FixedInterval ConvexPolygon2DBounds(IntervalVector2 p, FixedVector2[] vertices) =>
        Polygon2DBounds(edges: new PolygonEdges(vertices: vertices), p: p);
    // What an outline compiled from a side table off the grid can move its field by: each coordinate lies within half a
    // raw of its raw, so each point of an edge (a vertex, or a stroke's end and radius) moves by at most a raw, and a
    // signed distance to an outline whose every point moves by at most δ moves by at most 2δ.
    private static readonly FixedInterval TableOutlineReach = new(lower: FixedQ4816.FromRawBits(value: -2L), upper: FixedQ4816.FromRawBits(value: 2L));
    private static FixedInterval TableReach(bool inexact) => (inexact ? TableOutlineReach : Point(value: FixedQ4816.Zero));
    // What the ellipse's field can move by as its semi-axes run over their enclosures: each point of the outline moves by
    // at most the larger change, so the signed distance by at most twice it.
    private static FixedInterval ParameterSlack(FixedInterval first, FixedInterval second) {
        if (first.IsUnbounded || second.IsUnbounded) {
            return FixedInterval.Entire;
        }

        var widest = FixedQ4816.Max(x: (first.Upper - first.Lower), y: (second.Upper - second.Lower));
        var reach = (widest + widest);

        return new FixedInterval(lower: -reach, upper: reach);
    }
    private static bool? Decide(bool always, bool never) =>
        (always
            ? true
            : (never
                ? false
                : null));
    private static FixedInterval Join(FixedInterval? joined, FixedInterval next) =>
        ((joined is { } value)
            ? FixedInterval.Union(first: value, second: next)
            : next);

    // === The affine reading's meets =====================================================================================
    // A form and an interval that hold the same point values meet: the interval narrows to the form's range, and a form
    // the affine reading could not keep (unbounded where the interval is bounded) is the interval as fresh noise. An
    // unbounded interval stays unbounded, as Intersect keeps it: it is the proof a point step may have wrapped.
    private static readonly FixedAffineForm3 AffineEntirePoint = new(X: FixedAffineForm.Entire, Y: FixedAffineForm.Entire, Z: FixedAffineForm.Entire);

    private static FixedAffineForm Meet(FixedAffineForm form, ref FixedInterval interval) {
        if (form.IsUnbounded) {
            return FixedAffineForm.FromInterval(interval: interval);
        }

        interval = Intersect(first: interval, second: form.Range);
        return form;
    }
    private static FixedAffineForm3 Meet(FixedAffineForm3 point, ref IntervalVector3 box) {
        var (x, y, z) = (box.X, box.Y, box.Z);
        var met = new FixedAffineForm3(X: Meet(form: point.X, interval: ref x), Y: Meet(form: point.Y, interval: ref y), Z: Meet(form: point.Z, interval: ref z));

        box = new IntervalVector3(X: x, Y: y, Z: z);
        return met;
    }
    private static FixedAffineForm3 Lift(IntervalVector3 box) => FixedAffineForm3.FromIntervals(x: box.X, y: box.Y, z: box.Z);
    // A candidate times the walk's distance scale, as the point walk's carrier product rounds it: a constant multiple
    // for a point scale, a product with the scale's interval as noise otherwise.
    private static FixedAffineForm Multiply(FixedAffineForm form, FixedInterval scale) => (scale.IsUnbounded
        ? FixedAffineForm.Entire
        : ((scale.Lower == scale.Upper)
            ? FixedAffineForms.Multiply(a: form, b: scale.Lower)
            : FixedAffineForms.Multiply(a: form, b: FixedAffineForm.FromInterval(interval: scale))));
    // A candidate scaled by a scope's 2⁻³² fraction (ScaleScope): the rounded quotient of its product with the scale.
    private static FixedAffineForm ScaleScope(FixedAffineForm candidate, long scale) =>
        FixedAffineForms.MultiplyDivide(divisor: FixedQ4816.FromRawBits(value: (1L << ScopeScaleBits)), multiplier: FixedQ4816.FromRawBits(value: scale), value: candidate);
    // A shape's or a pop's candidate times its scope scale's enclosure (ScopeScaleLow, ScopeScaleHigh), as
    // ScaleCandidateBounds takes it over intervals. At every point the product, and its rounding, is monotone in the scale,
    // so it lies between the two ends' products, and the join of their forms holds every value between them.
    private static FixedAffineForm ScaleCandidate(FixedAffineForm candidate, in CompiledInstruction instruction) {
        if (instruction.ScopeScale <= 0L) {
            return candidate;
        }

        var (low, high) = (instruction.ScopeScaleLow, instruction.ScopeScaleHigh);

        return ((low > high)
            ? FixedAffineForm.Entire
            : ((low == high) ? ScaleScope(candidate: candidate, scale: low) : FixedAffineForms.Join(a: ScaleScope(candidate: candidate, scale: low), b: ScaleScope(candidate: candidate, scale: high))));
    }
    // A point op's map over the box: over the raws where every lane is its float, else over the lanes' enclosures
    // (SdfFormula's THE ENCLOSED READING), so a fold or a map whose floats lie off the grid keeps the box's symbols.
    private static FixedAffineForm3 AffineMapPoint(in CompiledInstruction instruction, FixedAffineForm3 p) =>
        (instruction.Exact ? MapPoint(instruction: in instruction, p: p) : MapPointEnclosed(instruction: in instruction, p: p));

    // === The interval lowering's carriers and decisions (SdfFormula's interval reader) =================================
    // Every point of a box takes the unbounded point: what an op without an interval overload answers.
    private static readonly IntervalVector3 IntervalEntirePoint = new(X: FixedInterval.Entire, Y: FixedInterval.Entire, Z: FixedInterval.Entire);

    // A selection over intervals: the one value a decided truth picks, else both joined.
    private static FixedInterval IntervalSelect(FixedAffineTruth truth, FixedInterval whenTrue, FixedInterval whenFalse) => truth switch {
        FixedAffineTruth.True => whenTrue,
        FixedAffineTruth.False => whenFalse,
        _ => FixedInterval.Union(first: whenTrue, second: whenFalse),
    };
    // A comparison of computed values: its truth over the intervals, and a mark, where either side is unbounded, that the
    // point reader may have compared a wrapped value, so the overload answers the unbounded interval (IntervalAnswer).
    private static FixedAffineTruth IntervalLess(FixedInterval left, FixedInterval right, ref bool unbounded) {
        unbounded |= (left.IsUnbounded || right.IsUnbounded);

        return FixedInterval.Less(left: left, right: right);
    }
    private static FixedAffineTruth IntervalLessEqual(FixedInterval left, FixedInterval right, ref bool unbounded) {
        unbounded |= (left.IsUnbounded || right.IsUnbounded);

        return FixedInterval.LessEqual(left: left, right: right);
    }
    private static FixedAffineTruth IntervalEqual(FixedInterval left, FixedInterval right, ref bool unbounded) {
        unbounded |= (left.IsUnbounded || right.IsUnbounded);

        return FixedInterval.Equal(left: left, right: right);
    }
    // An overload's answer, unbounded where one of its comparisons read an unbounded computed value.
    private static FixedInterval IntervalAnswer(FixedInterval value, bool unbounded) => (unbounded ? FixedInterval.Entire : value);
    private static IntervalVector2 IntervalAnswer(IntervalVector2 value, bool unbounded) => (unbounded ? new IntervalVector2(X: FixedInterval.Entire, Y: FixedInterval.Entire) : value);
    private static IntervalVector3 IntervalAnswer(IntervalVector3 value, bool unbounded) => (unbounded ? IntervalEntirePoint : value);

    // === The box rules of the formulas' marked helpers (SdfFormula.MarkBoxRule) ===========================================
    // The raws past which a mirror fold's box rule takes the helper's own lowering (see FixedAffineForms.Mirror).
    private const int MirrorBits = 58;

    // A mirror fold, q − n·(2·max(q·n, 0)) (SdfFieldFormulas.Mirror2D, Mirror3D), over a box and a normal of one value:
    // the box itself where every dot the box holds is at most zero, the exact linear image (I − 2·n·nᵀ)·q where every dot
    // is at least zero, and the hull of the two where the dot takes both signs. The image's extremes on each axis lie at
    // the box's corners and are taken there in exact integers, then widened by the point fold's own rounding: its dot
    // rounds to the nearest raw, which twice nᵢ carries as |nᵢ| raws, and its scaled component by half a raw more. The
    // lowering reads q in the dot and again in the difference, so a box widens about threefold at each fold of a chain;
    // the image only hulls the turned box. A normal off one value, or a box past 2⁵⁸ raws, takes the lowering.
    private static IntervalVector2 SdfMirror2DBox(IntervalVector2 q, IntervalVector2 n) {
        Span<FixedInterval> folded = stackalloc FixedInterval[2];

        return (TryMirrorBox(folded: folded, normal: [n.X, n.Y], q: [q.X, q.Y])
            ? new IntervalVector2(X: folded[0], Y: folded[1])
            : SdfMirror2D(q: q, n: n));
    }
    private static IntervalVector3 SdfMirror3DBox(IntervalVector3 q, IntervalVector3 n) {
        Span<FixedInterval> folded = stackalloc FixedInterval[3];

        return (TryMirrorBox(folded: folded, normal: [n.X, n.Y, n.Z], q: [q.X, q.Y, q.Z])
            ? new IntervalVector3(X: folded[0], Y: folded[1], Z: folded[2])
            : SdfMirror3D(q: q, n: n));
    }
    private static IntervalVector2 SdfPolarMirror2DBox(IntervalVector2 q, IntervalVector2 n) {
        Span<FixedInterval> folded = stackalloc FixedInterval[2];

        return (TryMirrorBox(folded: folded, normal: [n.X, n.Y], q: [q.X, q.Y])
            ? new IntervalVector2(X: folded[0], Y: folded[1])
            : SdfPolarMirror2D(q: q, n: n));
    }
    // The same fold over forms: the affine library's exact image (FixedAffineForms.Mirror) for a constant normal.
    private static FixedAffineForm2 SdfMirror2DBox(FixedAffineForm2 q, FixedAffineForm2 n) =>
        ((IsConstant(form: n.X) && IsConstant(form: n.Y)) ? FixedAffineForms.Mirror(normal: new FixedVector2(X: n.X.Center, Y: n.Y.Center), q: q) : SdfMirror2D(q: q, n: n));
    private static FixedAffineForm3 SdfMirror3DBox(FixedAffineForm3 q, FixedAffineForm3 n) =>
        ((IsConstant(form: n.X) && IsConstant(form: n.Y) && IsConstant(form: n.Z)) ? FixedAffineForms.Mirror(normal: new FixedVector3(X: n.X.Center, Y: n.Y.Center, Z: n.Z.Center), q: q) : SdfMirror3D(q: q, n: n));
    private static FixedAffineForm2 SdfPolarMirror2DBox(FixedAffineForm2 q, FixedAffineForm2 n) =>
        ((IsConstant(form: n.X) && IsConstant(form: n.Y)) ? FixedAffineForms.Mirror(normal: new FixedVector2(X: n.X.Center, Y: n.Y.Center), q: q) : SdfPolarMirror2D(q: q, n: n));
    private static bool TryMirrorBox(ReadOnlySpan<FixedInterval> q, ReadOnlySpan<FixedInterval> normal, Span<FixedInterval> folded) {
        const long Unit = (1L << 16);
        Span<long> n = stackalloc long[q.Length];
        Int128 low = 0;
        Int128 high = 0;

        for (var axis = 0; (axis < q.Length); axis++) {
            if (!IsPoint(interval: normal[axis]) || q[axis].IsUnbounded ||
                (normal[axis].Lower.Value < (-2L * Unit)) || (normal[axis].Lower.Value > (2L * Unit)) ||
                (q[axis].Lower.Value < -(1L << MirrorBits)) || (q[axis].Upper.Value > (1L << MirrorBits))) {
                return false;
            }

            n[axis] = normal[axis].Lower.Value;
            // The exact dot over the box at raw² scale: each term's extremes at the axis's ends.
            low += Int128.Min(x: (((Int128)n[axis]) * q[axis].Lower.Value), y: (((Int128)n[axis]) * q[axis].Upper.Value));
            high += Int128.Max(x: (((Int128)n[axis]) * q[axis].Lower.Value), y: (((Int128)n[axis]) * q[axis].Upper.Value));
        }

        // The point fold's dot is the nearest raw to the exact one: at most zero wherever the exact dot is, at least zero
        // wherever it is.
        if (high <= 0) {
            q.CopyTo(destination: folded);
            return true;
        }

        for (var row = 0; (row < q.Length); row++) {
            Int128 least = 0;
            Int128 most = 0;

            for (var column = 0; (column < q.Length); column++) {
                var weight = (((row == column) ? (((Int128)1) << 32) : 0) - (2 * (((Int128)n[row]) * n[column])));

                least += Int128.Min(x: (weight * q[column].Lower.Value), y: (weight * q[column].Upper.Value));
                most += Int128.Max(x: (weight * q[column].Lower.Value), y: (weight * q[column].Upper.Value));
            }

            var pad = (((Math.Abs(value: n[row]) + (Unit >> 1)) + (Unit - 1L)) >> 16);
            var image = new FixedInterval(
                lower: FixedQ4816.FromRawBits(value: (((long)(least >> 32)) - pad)),
                upper: FixedQ4816.FromRawBits(value: (((long)((most + ((((Int128)1) << 32) - 1)) >> 32)) + pad))
            );

            folded[row] = ((low >= 0) ? image : FixedInterval.Union(first: q[row], second: image));
        }

        return true;
    }
    // (sin, cos) of k·π/count, a dihedral mirror's angle (SdfFieldFormulas.DihedralSinCos): a value of the instruction
    // alone, so where k and count each hold one value every point of the box reads the one value the point reader
    // computes from them, which the rule takes as a point; elsewhere the helper's own lowering, as fresh noise for the forms.
    private static IntervalVector2 SdfDihedralSinCosBox(FixedInterval k, FixedInterval count) =>
        (TakesPointAngle(count: count, k: k) ? IntervalVector2.FromPoint(value: SdfDihedralSinCos(k: k.Lower, count: count.Lower)) : SdfDihedralSinCos(k: k, count: count));
    private static IntervalVector2 SdfPolarSinCosBox(FixedInterval k, FixedInterval count) =>
        (TakesPointAngle(count: count, k: k) ? IntervalVector2.FromPoint(value: SdfPolarSinCos(k: k.Lower, count: count.Lower)) : SdfPolarSinCos(k: k, count: count));
    private static FixedAffineForm2 SdfDihedralSinCosBox(FixedAffineForm k, FixedAffineForm count) =>
        (TakesPointAngle(count: count.Range, k: k.Range) ? SdfDihedralSinCos(k: k.Center, count: count.Center) : Lift(box: SdfDihedralSinCos(k: k.Range, count: count.Range)));
    private static FixedAffineForm2 SdfPolarSinCosBox(FixedAffineForm k, FixedAffineForm count) =>
        (TakesPointAngle(count: count.Range, k: k.Range) ? SdfPolarSinCos(k: k.Center, count: count.Center) : Lift(box: SdfPolarSinCos(k: k.Range, count: count.Range)));
    // A reflection-group fold over a box (SdfFieldFormulas' DihedralFold and IcosahedralFold): the fold's lowering over
    // the intervals met, axis by axis, with its lowering over the box's own affine forms, each axis its own symbol. Each
    // mirror turns the box over, which the intervals can only hull, so a chain of mirrors widens the hull by the mirror's
    // row sum at each (the golden ratio for an icosahedral wall); the forms carry the chain as one turn. The forms are
    // seeded here and read back to their ranges, so no symbol leaves the rule. Over forms the fold is its own lowering.
    private static IntervalVector3 SdfIcosahedralFoldBox(IntervalVector3 p) {
        var folded = SdfIcosahedralFold(p: p);

        if (!p.X.IsUnbounded && !p.Y.IsUnbounded && !p.Z.IsUnbounded) {
            _ = Meet(box: ref folded, point: SdfIcosahedralFold(p: FixedAffineForm3.FromBox(lower: new FixedVector3(X: p.X.Lower, Y: p.Y.Lower, Z: p.Z.Lower), upper: new FixedVector3(X: p.X.Upper, Y: p.Y.Upper, Z: p.Z.Upper))));
        }

        return folded;
    }
    private static FixedAffineForm3 SdfIcosahedralFoldBox(FixedAffineForm3 p) => SdfIcosahedralFold(p: p);
    private static IntervalVector3 SdfDihedralFold2DBox(IntervalVector2 p, FixedInterval count) {
        var folded = SdfDihedralFold2D(p: p, count: count);

        if (PlaneForms(p: p) is { } plane) { _ = Meet(box: ref folded, point: SdfDihedralFold2D(count: FixedAffineForm.FromInterval(interval: count), p: plane)); }
        return folded;
    }
    private static FixedAffineForm3 SdfDihedralFold2DBox(FixedAffineForm2 p, FixedAffineForm count) => SdfDihedralFold2D(p: p, count: count);
    private static IntervalVector3 SdfPolarFold2DBox(IntervalVector2 p, FixedInterval count) {
        var folded = SdfPolarFold2D(p: p, count: count);

        if (PlaneForms(p: p) is { } plane) { _ = Meet(box: ref folded, point: SdfPolarFold2D(count: FixedAffineForm.FromInterval(interval: count), p: plane)); }
        return folded;
    }
    private static FixedAffineForm3 SdfPolarFold2DBox(FixedAffineForm2 p, FixedAffineForm count) => SdfPolarFold2D(p: p, count: count);
    // A plane's box as forms, each axis its own symbol; none for an unbounded box.
    private static FixedAffineForm2? PlaneForms(IntervalVector2 p) => ((p.X.IsUnbounded || p.Y.IsUnbounded)
        ? null
        : new FixedAffineForm2(X: FixedAffineForm.Symbol(lower: p.X.Lower, symbol: 0, upper: p.X.Upper), Y: FixedAffineForm.Symbol(lower: p.Y.Lower, symbol: 1, upper: p.Y.Upper)));
    // A zero count divides nothing the point reader reads (a fold of one chamber returns first).
    private static bool TakesPointAngle(FixedInterval k, FixedInterval count) =>
        (IsPoint(interval: k) && IsPoint(interval: count) && (count.Lower != FixedQ4816.Zero));
    private static bool IsPoint(FixedInterval interval) => (!interval.IsUnbounded && (interval.Lower == interval.Upper));
    private static bool IsConstant(FixedAffineForm form) => (!form.IsUnbounded && (form.Radius == FixedQ4816.Zero));
    private static FixedAffineForm2 Lift(IntervalVector2 box) => new(X: FixedAffineForm.FromInterval(interval: box.X), Y: FixedAffineForm.FromInterval(interval: box.Y));

    // The point a box walk carries and its root frame restores: the box's interval and its affine forms together.
    private readonly record struct BoxPoint(IntervalVector3 Box, FixedAffineForm3 Affine);
    // A box of points: one interval per axis. Its operations are the fixed carrier's componentwise, each component's
    // enclosed by FixedInterval's rule, which is what lets the interval lowering read a formula's vectors.
    private readonly record struct IntervalVector3(FixedInterval X, FixedInterval Y, FixedInterval Z) {
        public FixedInterval Length => FixedInterval.Magnitude(x: X, y: Y, z: Z);

        public static IntervalVector3 FromPoint(FixedVector3 value) => new(X: FixedInterval.FromPoint(value: value.X), Y: FixedInterval.FromPoint(value: value.Y), Z: FixedInterval.FromPoint(value: value.Z));
        // The hull of two boxes, component by component: what a guarded return the box cannot decide joins.
        public static IntervalVector3 Union(IntervalVector3 first, IntervalVector3 second) => new(
            X: FixedInterval.Union(first: first.X, second: second.X),
            Y: FixedInterval.Union(first: first.Y, second: second.Y),
            Z: FixedInterval.Union(first: first.Z, second: second.Z)
        );
        public static FixedInterval Dot(IntervalVector3 left, IntervalVector3 right) => (((left.X * right.X) + (left.Y * right.Y)) + (left.Z * right.Z));
        // The carriers' widening projection onto the segment from the origin, its exact quotient held to [0, 1].
        public static FixedInterval SegmentParameter(IntervalVector3 point, IntervalVector3 segment) =>
            FixedInterval.SegmentParameter(x: point.X, y: point.Y, z: point.Z, segmentX: segment.X, segmentY: segment.Y, segmentZ: segment.Z);
        public static IntervalVector3 Clamp(IntervalVector3 value, IntervalVector3 minimum, IntervalVector3 maximum) => new(
            X: FixedInterval.Clamp(value: value.X, minimum: minimum.X, maximum: maximum.X),
            Y: FixedInterval.Clamp(value: value.Y, minimum: minimum.Y, maximum: maximum.Y),
            Z: FixedInterval.Clamp(value: value.Z, minimum: minimum.Z, maximum: maximum.Z)
        );
        public static IntervalVector3 MultiplyComponents(IntervalVector3 left, IntervalVector3 right) => new(X: (left.X * right.X), Y: (left.Y * right.Y), Z: (left.Z * right.Z));
        public static IntervalVector3 DivideComponents(IntervalVector3 left, IntervalVector3 right) => new(X: (left.X / right.X), Y: (left.Y / right.Y), Z: (left.Z / right.Z));
        public IntervalVector3 Round() => new(X: FixedInterval.Round(value: X), Y: FixedInterval.Round(value: Y), Z: FixedInterval.Round(value: Z));

        public static IntervalVector3 operator +(IntervalVector3 left, IntervalVector3 right) => new(X: (left.X + right.X), Y: (left.Y + right.Y), Z: (left.Z + right.Z));
        public static IntervalVector3 operator -(IntervalVector3 left, IntervalVector3 right) => new(X: (left.X - right.X), Y: (left.Y - right.Y), Z: (left.Z - right.Z));
        public static IntervalVector3 operator -(IntervalVector3 value) => new(X: -value.X, Y: -value.Y, Z: -value.Z);
        public static IntervalVector3 operator /(IntervalVector3 left, FixedInterval right) => new(X: (left.X / right), Y: (left.Y / right), Z: (left.Z / right));

        public FixedInterval this[int axis] => axis switch {
            0 => X,
            1 => Y,
            2 => Z,
            _ => throw new ArgumentOutOfRangeException(paramName: nameof(axis)),
        };

        public IntervalVector3 With(int axis, FixedInterval value) => axis switch {
            0 => (this with { X = value }),
            1 => (this with { Y = value }),
            2 => (this with { Z = value }),
            _ => throw new ArgumentOutOfRangeException(paramName: nameof(axis)),
        };
        public IntervalVector3 Abs() => new(
            X: FixedInterval.Abs(value: X),
            Y: FixedInterval.Abs(value: Y),
            Z: FixedInterval.Abs(value: Z)
        );

        public static IntervalVector3 operator -(IntervalVector3 left, FixedVector3 right) => new(
            X: (left.X - FixedInterval.FromPoint(value: right.X)),
            Y: (left.Y - FixedInterval.FromPoint(value: right.Y)),
            Z: (left.Z - FixedInterval.FromPoint(value: right.Z))
        );
        public static IntervalVector3 operator *(IntervalVector3 left, FixedInterval right) => new(
            X: (left.X * right),
            Y: (left.Y * right),
            Z: (left.Z * right)
        );
    }
    private readonly record struct IntervalVector2(FixedInterval X, FixedInterval Y) {
        public FixedInterval Length => FixedInterval.Magnitude(x: X, y: Y);

        public static IntervalVector2 FromPoint(FixedVector2 value) => new(X: FixedInterval.FromPoint(value: value.X), Y: FixedInterval.FromPoint(value: value.Y));
        // The hull of two boxes, component by component: what a guarded return the box cannot decide joins.
        public static IntervalVector2 Union(IntervalVector2 first, IntervalVector2 second) => new(
            X: FixedInterval.Union(first: first.X, second: second.X),
            Y: FixedInterval.Union(first: first.Y, second: second.Y)
        );

        public static FixedInterval Dot(IntervalVector2 left, IntervalVector2 right) => ((left.X * right.X) + (left.Y * right.Y));
        // The carriers' widening projection onto the segment from the origin, its exact quotient held to [0, 1].
        public static FixedInterval SegmentParameter(IntervalVector2 point, IntervalVector2 segment) =>
            FixedInterval.SegmentParameter(x: point.X, y: point.Y, segmentX: segment.X, segmentY: segment.Y);
        // The sine and the cosine of an angle, the sine first, as the carriers' SinCos pairs them.
        public static IntervalVector2 SinCos(FixedInterval angle) {
            var (sin, cos) = FixedInterval.SinCos(angle: angle);

            return new(X: sin, Y: cos);
        }
        public IntervalVector2 Abs() => new(X: FixedInterval.Abs(value: X), Y: FixedInterval.Abs(value: Y));

        public static IntervalVector2 operator +(IntervalVector2 left, IntervalVector2 right) => new(X: (left.X + right.X), Y: (left.Y + right.Y));
        public static IntervalVector2 operator -(IntervalVector2 left, IntervalVector2 right) => new(X: (left.X - right.X), Y: (left.Y - right.Y));
        public static IntervalVector2 operator -(IntervalVector2 value) => new(X: -value.X, Y: -value.Y);
        public static IntervalVector2 operator *(IntervalVector2 left, FixedInterval right) => new(X: (left.X * right), Y: (left.Y * right));
        public static IntervalVector2 operator /(IntervalVector2 left, FixedInterval right) => new(X: (left.X / right), Y: (left.Y / right));
    }
    // The nearest cullable instance a box walk may evaluate ahead of its place, and its bounds once walked.
    private struct BoxPrimer {
        public static BoxPrimer None => new() { Bound = -1, Candidate = -1 };

        // The instance chosen to walk first, or -1 once the walk no longer needs one.
        public int Candidate;
        // The instance walked, or -1 before it is.
        public int Bound;
        public FixedInterval Bounds;

        // The reach at or past which an instance's candidates cannot lower any point answer in the box: the running
        // upper end, or the primer's when it is lower. Strict, the primer's end stands one raw higher: an instance
        // skipped by it may stand before the primer in the stream, where a candidate equal to the primer's answer
        // would keep its own material, so only one strictly past it leaves a point walk's material as well.
        public readonly FixedQ4816 Clearance(FixedQ4816 upper, bool strict) =>
            ((Bound >= 0) ? FixedQ4816.Min(x: upper, y: (strict ? (Bounds.Upper + FixedQ4816.Epsilon) : Bounds.Upper)) : upper);
    }
    // One Rotate instruction's enclosed constants: the conjugate's vector part and scalar as points, and the linear
    // map M = (1 − 2|u|²)·I + 2·u·uᵀ + 2w·[u]× entry by entry, each formed with outward rounding exactly as written.
    private readonly record struct RotationBounds(
        FixedInterval Ux, FixedInterval Uy, FixedInterval Uz, FixedInterval W,
        FixedInterval M00, FixedInterval M01, FixedInterval M02,
        FixedInterval M10, FixedInterval M11, FixedInterval M12,
        FixedInterval M20, FixedInterval M21, FixedInterval M22
    ) {
        public IntervalVector3 Map(IntervalVector3 p) => new(
            ((M00 * p.X) + (M01 * p.Y)) + (M02 * p.Z),
            ((M10 * p.X) + (M11 * p.Y)) + (M12 * p.Z),
            ((M20 * p.X) + (M21 * p.Y)) + (M22 * p.Z));

        // A Rotate's constants over its quaternion's enclosure, so they hold the packed float's map as well as the raws'.
        public static RotationBounds Of(in CompiledInstruction instruction) => Of(w: instruction.Bounds0W, x: instruction.Bounds0X, y: instruction.Bounds0Y, z: instruction.Bounds0Z);
        public static RotationBounds Of(FixedQuaternion quaternion) => Of(w: Point(value: quaternion.W), x: Point(value: quaternion.X), y: Point(value: quaternion.Y), z: Point(value: quaternion.Z));
        public static RotationBounds Of(FixedInterval x, FixedInterval y, FixedInterval z, FixedInterval w) {
            var ux = -x;
            var uy = -y;
            var uz = -z;
            var two = Point(value: Two);
            var usq = (((ux * ux) + (uy * uy)) + (uz * uz));
            var diagonal = (Point(value: FixedQ4816.One) - (two * usq));

            return new(
                M00: (diagonal + (two * (ux * ux))), M01: (two * ((ux * uy) - (w * uz))), M02: (two * ((ux * uz) + (w * uy))), M10: (two * ((uy * ux) + (w * uz))),
                M11: (diagonal + (two * (uy * uy))),
                M12: (two * ((uy * uz) - (w * ux))),
                M20: (two * ((uz * ux) - (w * uy))),
                M21: (two * ((uz * uy) + (w * ux))),
                M22: (diagonal + (two * (uz * uz))),
                Ux: ux,
                Uy: uy,
                Uz: uz,
                W: w
            );
        }
    }
}
