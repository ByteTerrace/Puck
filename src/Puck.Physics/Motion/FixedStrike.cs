using Puck.Maths;

namespace Puck.Physics.Motion;

/// <summary>What a body's action reaches with: a sphere of <see cref="Radius"/> whose centre moves in the body's own
/// frame from <see cref="From"/> to <see cref="To"/> over <see cref="ActiveTicks"/> after <see cref="StartupTicks"/>,
/// along the timed move's own curve, arc and yaw law (<see cref="Path"/>, a <see cref="FixedTimedMove"/>), so one law
/// moves a body and its reach. The centre at progress <c>p</c> is <c>From + (To − From)·p + Arc·4p(1 − p)</c>, turned
/// about the body's up by <c>Yaw·p</c>: a thrust authors <see cref="From"/> and <see cref="To"/> apart, and a swing round
/// the body authors a turn, ending at <see cref="To"/> turned by the whole of it.</summary>
/// <remarks>Every length is in body-sized world units in the body's frame (<c>+X</c> right, <c>+Y</c> up, <c>−Z</c>
/// forward): the body's reach factor scales them, as it scales a timed move's travel. Times are the striker's own
/// engine ticks, so a body whose local time runs slow holds its strike with it. Where the strike meets a body is
/// <see cref="FixedStrikeContact"/>'s, and what a meeting does is the world's rules'.</remarks>
/// <param name="Name">The strike's name, which a rule reads a meeting's strike by.</param>
/// <param name="Radius">The sphere's radius, positive.</param>
/// <param name="From">The centre where the active window opens.</param>
/// <param name="To">The centre where it closes, before the turn.</param>
/// <param name="Arc">The offset the centre's path stands off the straight line at its middle.</param>
/// <param name="Yaw">The signed turn about the body's up over the window, in radians, in Puck's yaw convention.</param>
/// <param name="Curve">How progress runs over the window.</param>
/// <param name="StartupTicks">The engine ticks from the strike's start to its window opening.</param>
/// <param name="ActiveTicks">The engine ticks the window stays open, positive.</param>
public readonly record struct FixedStrike(string Name, FixedQ4816 Radius, FixedVector3 From, FixedVector3 To, FixedVector3 Arc, FixedQ4816 Yaw,
    BodyMotionCurve Curve, ulong StartupTicks, ulong ActiveTicks) {
    // The raws a placed centre's two roundings (the reach product and the turn, each to nearest per lane) can move it
    // off the exact placement, together under two raws in length: a sweep capsule's radius carries them.
    private const long PlacementSlack = 4L;

    /// <summary>Gets the engine ticks from the strike's start to its window closing.</summary>
    public ulong EndTicks => (StartupTicks + ActiveTicks);
    /// <summary>Gets the timed move whose progress, travel and turn the centre follows: the travel from
    /// <see cref="From"/> to <see cref="To"/>, the turn and the arc over the active window.</summary>
    public FixedTimedMove Path => new(Displacement: (To - From), Yaw: Yaw, DurationTicks: ActiveTicks, Curve: Curve, Arc: Arc);

    /// <summary>Returns whether the window is open at some time after one elapsed time and up to another: a tick that
    /// takes the strike from <paramref name="fromElapsed"/> to <paramref name="toElapsed"/> meets bodies.</summary>
    /// <param name="fromElapsed">The engine ticks since the start, where the tick began.</param>
    /// <param name="toElapsed">The engine ticks since the start, where the tick ended.</param>
    /// <returns><see langword="true"/> when the half-open spans <c>(fromElapsed, toElapsed]</c> and
    /// <c>(StartupTicks, EndTicks]</c> overlap.</returns>
    public bool OpensBetween(ulong fromElapsed, ulong toElapsed) =>
        ((fromElapsed < toElapsed) && (toElapsed > StartupTicks) && (fromElapsed < EndTicks));
    /// <summary>Returns how far into the window an elapsed time stands, clamped to it.</summary>
    /// <param name="elapsedTicks">The engine ticks since the start.</param>
    /// <returns>Zero up to the window's opening, <see cref="ActiveTicks"/> from its close on.</returns>
    public ulong Phase(ulong elapsedTicks) => ((elapsedTicks <= StartupTicks)
        ? 0UL
        : Math.Min(val1: (elapsedTicks - StartupTicks), val2: ActiveTicks));
    /// <summary>Returns the centre at an elapsed time, in the body's frame.</summary>
    /// <param name="elapsedTicks">The engine ticks since the start; outside the window the centre stands at its nearer
    /// end.</param>
    /// <returns>The centre, in body-sized units.</returns>
    public FixedVector3 Centre(ulong elapsedTicks) => CentreAt(progress: Path.Progress(elapsedTicks: Phase(elapsedTicks: elapsedTicks)));
    /// <summary>Returns the centre at a progress along the window, in the body's frame.</summary>
    /// <param name="progress">The progress, in <c>[0, 1]</c>, as <see cref="FixedTimedMove.Progress"/> reads it.</param>
    /// <returns>The centre, in body-sized units.</returns>
    public FixedVector3 CentreAt(FixedQ4816 progress) {
        var (travel, turn) = Path.SampleAt(progress: progress);
        var centre = (From + travel);

        return ((turn == FixedQ4816.Zero)
            ? centre
            : FixedQuaternion.FromAxisAngle(angle: turn, axis: FixedVector3.UnitY).Rotate(vector: centre));
    }
    /// <summary>Returns a bound on how far the centre's path strays from the chord between its centres at two
    /// progresses, in the body's frame: the predicted sweep widens each capsule by it.</summary>
    /// <param name="fromProgress">The progress at the chord's start.</param>
    /// <param name="toProgress">The progress at the chord's end.</param>
    /// <returns>The bound, in body-sized units, rounded up; <see cref="FixedQ4816.MaxValue"/> when it does not fit.</returns>
    /// <remarks>
    /// <para>The path is <c>P(p) = R(Yaw·p)·Q(p)</c> with <c>Q(p) = From + D·p + Arc·4p(1 − p)</c> and <c>D = To − From</c>,
    /// so <c>|P''| ≤ 8|Arc| + 2|Yaw|(|D| + 4|Arc|) + Yaw²(|From| + |D| + |Arc|) = M</c> over the whole window, from
    /// <c>|Q''| = 8|Arc|</c>, <c>|Q'| ≤ |D| + 4|Arc|</c> and <c>|Q| ≤ |From| + |D| + |Arc|</c>.</para>
    /// <para>A function with <c>|f''| ≤ M</c> strays from its chord over a span <c>Δ</c> by at most <c>M·Δ²/8</c>: along
    /// any unit direction <c>u</c>, the error <c>u·(f − chord)</c> vanishes at both ends with second derivative at most
    /// <c>M</c>, so it is at most <c>M·t(Δ − t)/2</c>; taking <c>u</c> along the error bounds its length. The point on the
    /// chord at the same parameter is on the chord, so the distance to the chord is no more.</para>
    /// <para>Every product and norm rounds up (<see cref="FixedDirectedRounding"/>), so the bound holds on the exact
    /// path. The samples themselves are the fixed-point centres <see cref="CentreAt"/> answers, which are the chord's
    /// ends exactly.</para>
    /// </remarks>
    public FixedQ4816 ChordDeviation(FixedQ4816 fromProgress, FixedQ4816 toProgress) {
        const int Bits = FixedQ4816.FractionBitCount;
        var span = Math.Abs(value: (toProgress.Value - fromProgress.Value));

        if (
            (span == 0L) ||
            !TryNorm(vector: Arc, norm: out var arc) ||
            !TryNorm(vector: (To - From), norm: out var travel) ||
            !TryNorm(vector: From, norm: out var start) ||
            !TryCeiling(left: Math.Abs(value: Yaw.Value), right: Math.Abs(value: Yaw.Value), product: out var yawSquared) ||
            !TryCeiling(left: (8L << Bits), right: arc, product: out var arcTerm) ||
            !TryCeiling(left: (2L << Bits), right: Math.Abs(value: Yaw.Value), product: out var twiceYaw) ||
            !TryCeiling(left: (4L << Bits), right: arc, product: out var fourArc) ||
            !TrySum(left: travel, right: fourArc, sum: out var slope) ||
            !TryCeiling(left: twiceYaw, right: slope, product: out var turnTerm) ||
            !TrySum(left: start, right: travel, sum: out var reach) ||
            !TrySum(left: reach, right: arc, sum: out reach) ||
            !TryCeiling(left: yawSquared, right: reach, product: out var swingTerm) ||
            !TrySum(left: arcTerm, right: turnTerm, sum: out var curvature) ||
            !TrySum(left: curvature, right: swingTerm, sum: out curvature) ||
            !TryCeiling(left: span, right: span, product: out var spanSquared) ||
            !TryCeiling(left: curvature, right: spanSquared, product: out var bound)
        ) {
            return ((span == 0L) ? FixedQ4816.Zero : FixedQ4816.MaxValue);
        }

        // One eighth, rounded up.
        return FixedQ4816.FromRawBits(value: ((bound >> 3) + (((bound & 7L) != 0L) ? 1L : 0L)));

        static bool TryNorm(FixedVector3 vector, out long norm) =>
            FixedDirectedRounding.TryCeilingMagnitude(result: out norm, x: vector.X.Value, y: vector.Y.Value, z: vector.Z.Value);
        static bool TryCeiling(long left, long right, out long product) =>
            FixedDirectedRounding.TryCeilingProduct(a: left, b: right, fractionBitsA: Bits, fractionBitsB: Bits, fractionBitsOut: Bits, result: out product);
        static bool TrySum(long left, long right, out long sum) {
            sum = unchecked((left + right));
            return (sum >= left);
        }
    }
    /// <summary>Places a centre the body's frame holds at a pose: the position plus the orientation's turn of the centre
    /// scaled by the reach factor. The one placement the predicted sweep and the meeting stage both read.</summary>
    /// <param name="centre">The centre, in the body's frame and body-sized units.</param>
    /// <param name="position">The body's position.</param>
    /// <param name="orientation">The body's orientation.</param>
    /// <param name="reach">The body's reach factor.</param>
    /// <returns>The world point.</returns>
    public static FixedVector3 Place(FixedVector3 centre, FixedVector3 position, FixedQuaternion orientation, FixedQ4816 reach) =>
        (position + orientation.Rotate(vector: (centre * reach)));
    /// <summary>Returns the number of capsules <see cref="Sweep"/> writes at most for a horizon.</summary>
    /// <param name="horizonTicks">The engine ticks ahead the sweep covers.</param>
    /// <param name="stepTicks">The engine ticks between samples, positive.</param>
    /// <returns>One per step the horizon spans, its last step partial.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stepTicks"/> is zero.</exception>
    public static int SweepCapacity(ulong horizonTicks, ulong stepTicks) {
        ArgumentOutOfRangeException.ThrowIfZero(value: stepTicks);

        return checked((int)((horizonTicks / stepTicks) + (((horizonTicks % stepTicks) != 0UL) ? 1UL : 0UL)));
    }
    /// <summary>Writes the volume the strike sweeps over the next ticks from a pose: the union of the capsules joining its
    /// centre's samples one step apart, each widened by the bound on how far the path strays from the chord between them
    /// (<see cref="ChordDeviation"/>), with the conservative box of the whole.</summary>
    /// <param name="elapsedTicks">The engine ticks since the strike's start, where the sweep begins.</param>
    /// <param name="horizonTicks">The engine ticks ahead the sweep covers; it stops at the window's close.</param>
    /// <param name="stepTicks">The engine ticks between samples, positive: the body's step.</param>
    /// <param name="position">The body's position the sweep is read from.</param>
    /// <param name="orientation">The body's orientation.</param>
    /// <param name="reach">The body's reach factor, positive.</param>
    /// <param name="capsules">The capsules, at least <see cref="SweepCapacity"/> long; a step the window is shut through
    /// writes none.</param>
    /// <param name="bounds">The box enclosing every capsule, or <see cref="FixedAabb.Empty"/> when none is written.</param>
    /// <returns>The number of capsules written.</returns>
    /// <remarks>Every centre the strike reaches over the horizon from this pose is a capsule's end, exactly, and every
    /// point of the continuous path between two samples lies inside its capsule. A presentation bound reads
    /// <paramref name="bounds"/>; a contact never reads it.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stepTicks"/> is zero.</exception>
    /// <exception cref="ArgumentException"><paramref name="capsules"/> is shorter than the horizon needs.</exception>
    public int Sweep(ulong elapsedTicks, ulong horizonTicks, ulong stepTicks, FixedVector3 position, FixedQuaternion orientation,
        FixedQ4816 reach, Span<FixedStrikeCapsule> capsules, out FixedAabb bounds) {
        if (capsules.Length < SweepCapacity(horizonTicks: horizonTicks, stepTicks: stepTicks)) {
            throw new ArgumentException(message: "The span holds fewer capsules than the horizon needs.", paramName: nameof(capsules));
        }

        var path = Path;
        var count = 0;
        var end = Math.Min(val1: (elapsedTicks + horizonTicks), val2: EndTicks);
        var from = elapsedTicks;
        var fromProgress = path.Progress(elapsedTicks: Phase(elapsedTicks: from));
        var fromPoint = Place(centre: CentreAt(progress: fromProgress), orientation: orientation, position: position, reach: reach);

        bounds = FixedAabb.Empty;
        while (from < end) {
            var to = Math.Min(val1: (from + stepTicks), val2: end);
            var toProgress = path.Progress(elapsedTicks: Phase(elapsedTicks: to));
            var toPoint = Place(centre: CentreAt(progress: toProgress), orientation: orientation, position: position, reach: reach);

            if (OpensBetween(fromElapsed: from, toElapsed: to)) {
                var widened = (Radius + ChordDeviation(fromProgress: fromProgress, toProgress: toProgress));
                var radius = (FixedDirectedRounding.TryCeilingProduct(a: widened.Value, b: reach.Value, fractionBitsA: FixedQ4816.FractionBitCount,
                        fractionBitsB: FixedQ4816.FractionBitCount, fractionBitsOut: FixedQ4816.FractionBitCount, result: out var scaled)
                    ? FixedQ4816.FromRawBits(value: scaled.AddSaturating(right: PlacementSlack))
                    : FixedQ4816.MaxValue);
                var capsule = new FixedStrikeCapsule(End: toPoint, Radius: radius, Start: fromPoint);

                capsules[count++] = capsule;
                bounds = bounds.Enclose(other: capsule.Bounds);
            }
            from = to;
            fromProgress = toProgress;
            fromPoint = toPoint;
        }
        return count;
    }
}
/// <summary>One capsule of a strike's predicted sweep: the segment between two of its centre's samples and the radius
/// that holds the sphere along the path between them.</summary>
/// <param name="Start">The earlier sample's centre, in world units.</param>
/// <param name="End">The later sample's centre, in world units.</param>
/// <param name="Radius">The sphere's radius widened by the path's deviation from the segment, in world units.</param>
public readonly record struct FixedStrikeCapsule(FixedVector3 Start, FixedVector3 End, FixedQ4816 Radius) {
    /// <summary>Gets the capsule's world-axis bounds.</summary>
    public FixedAabb Bounds => FixedAabb.Around(center: Start, radius: Radius).Enclose(other: FixedAabb.Around(center: End, radius: Radius));
}
