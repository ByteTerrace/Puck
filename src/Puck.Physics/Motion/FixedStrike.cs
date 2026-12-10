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
/// engine ticks, so a body whose local time runs slow holds its strike with it; an elapsed time is signed, since a
/// strike that starts inside a step stood before its start where that step began. Where the strike meets a body is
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
    private const int Bits = FixedQ4816.FractionBitCount;

    /// <summary>Gets the engine ticks from the strike's start to its window closing.</summary>
    public ulong EndTicks => (StartupTicks + ActiveTicks);
    /// <summary>Gets the timed move whose progress, travel and turn the centre follows: the travel from
    /// <see cref="From"/> to <see cref="To"/>, the turn and the arc over the active window.</summary>
    public FixedTimedMove Path => new(Displacement: (To - From), Yaw: Yaw, DurationTicks: ActiveTicks, Curve: Curve, Arc: Arc);

    /// <summary>Returns the span of the strike's own clock a step searches for meetings: the part of the step's span
    /// that lies in the window, or, for a step that held the clock still, that instant while the window is open.</summary>
    /// <param name="fromElapsed">The engine ticks since the start where the step began; negative for a strike that
    /// started inside it.</param>
    /// <param name="toElapsed">The engine ticks since the start where the step ended, at least
    /// <paramref name="fromElapsed"/>.</param>
    /// <param name="start">The first instant searched.</param>
    /// <param name="end">The last instant searched.</param>
    /// <returns><see langword="true"/> when the step meets bodies: a moving clock's span overlaps the window
    /// <c>[StartupTicks, EndTicks]</c> over a positive length, or a held clock stands in <c>[StartupTicks, EndTicks)</c>.</returns>
    public bool TryClip(long fromElapsed, long toElapsed, out long start, out long end) {
        var opens = ((StartupTicks > long.MaxValue) ? long.MaxValue : (long)StartupTicks);
        var closes = ((EndTicks > long.MaxValue) ? long.MaxValue : (long)EndTicks);

        if (fromElapsed == toElapsed) {
            start = fromElapsed;
            end = toElapsed;
            return ((fromElapsed >= opens) && (fromElapsed < closes));
        }
        start = Math.Max(val1: fromElapsed, val2: opens);
        end = Math.Min(val1: toElapsed, val2: closes);
        return (start < end);
    }
    /// <summary>Returns how far into the window an elapsed time stands, clamped to it.</summary>
    /// <param name="elapsedTicks">The engine ticks since the start, negative before it.</param>
    /// <returns>Zero up to the window's opening, <see cref="ActiveTicks"/> from its close on.</returns>
    public ulong Phase(long elapsedTicks) => (((elapsedTicks <= 0L) || (((ulong)elapsedTicks) <= StartupTicks))
        ? 0UL
        : Math.Min(val1: (((ulong)elapsedTicks) - StartupTicks), val2: ActiveTicks));
    /// <summary>Returns the centre at an elapsed time, in the body's frame.</summary>
    /// <param name="elapsedTicks">The engine ticks since the start; outside the window the centre stands at its nearer
    /// end.</param>
    /// <returns>The centre, in body-sized units.</returns>
    public FixedVector3 Centre(long elapsedTicks) => CentreAt(progress: Path.Progress(elapsedTicks: Phase(elapsedTicks: elapsedTicks)));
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
    /// <summary>Gets the bounds the path's own law gives, each rounded up and saturating: how far the centre stands from
    /// the body's origin, how fast it moves per unit of progress and how fast that changes.</summary>
    /// <remarks>
    /// <para>The path is <c>P(p) = R(Yaw·p)·Q(p)</c> with <c>Q(p) = From + D·p + Arc·4p(1 − p)</c> and <c>D = To − From</c>,
    /// so over the whole window <c>|P| ≤ |From| + |D| + |Arc|</c> (the reach), <c>|P'| ≤ |D| + 4|Arc| + |Yaw|·reach</c>
    /// (the slope) and <c>|P''| ≤ 8|Arc| + 2|Yaw|(|D| + 4|Arc|) + Yaw²·reach</c> (the curvature), from <c>|Q''| = 8|Arc|</c>,
    /// <c>|Q'| ≤ |D| + 4|Arc|</c> and the turn's own derivatives.</para>
    /// </remarks>
    public FixedStrikeBounds Bounds {
        get {
            var arc = Norm(vector: Arc);
            var travel = Norm(vector: (To - From));
            var start = Norm(vector: From);
            var yaw = ((Yaw.Value == long.MinValue) ? long.MaxValue : Math.Abs(value: Yaw.Value));
            var reach = Sum(left: Sum(left: start, right: travel), right: arc);
            var straight = Sum(left: travel, right: Product(left: (4L << Bits), right: arc));
            var slope = Sum(left: straight, right: Product(left: yaw, right: reach));
            var curvature = Sum(
                left: Sum(left: Product(left: (8L << Bits), right: arc), right: Product(left: Product(left: (2L << Bits), right: yaw), right: straight)),
                right: Product(left: Product(left: yaw, right: yaw), right: reach)
            );

            return new FixedStrikeBounds(
                Curvature: FixedQ4816.FromRawBits(value: curvature),
                Reach: FixedQ4816.FromRawBits(value: reach),
                Slope: FixedQ4816.FromRawBits(value: slope)
            );
        }
    }
    /// <summary>Gets a bound on how far one fixed-point sample of the centre (<see cref="CentreAt"/>) stands off the
    /// exact path at the same progress, in body-sized raws: the progress's own rounding times the slope, the rounding of
    /// <c>p(1 − p)</c> times <c>4|Arc|</c>, the turn's rounding times the reach, and the products' own.</summary>
    public FixedQ4816 SampleSlack {
        get {
            var bounds = Bounds;
            var arc = Norm(vector: Arc);
            // One raw of progress moves the centre by the slope's raws; one raw of p(1 − p) by four arcs' raws; the turn's
            // angle and its sine and cosine each by a few raws times the reach.
            var raws = Sum(left: Sum(left: bounds.Slope.Value, right: Product(left: (4L << Bits), right: arc)), right: Product(left: (4L << Bits), right: bounds.Reach.Value));

            return FixedQ4816.FromRawBits(value: Sum(left: CeilingShift(value: raws), right: 8L));
        }
    }
    /// <summary>Returns a bound on how far the centre's path strays from the chord between its centres at two
    /// progresses, in the body's frame: the predicted sweep widens each capsule by it.</summary>
    /// <param name="fromProgress">The progress at the chord's start.</param>
    /// <param name="toProgress">The progress at the chord's end.</param>
    /// <returns>The bound, in body-sized units, rounded up; <see cref="FixedQ4816.MaxValue"/> when it does not fit.</returns>
    /// <remarks>
    /// <para>A function with <c>|f''| ≤ M</c> strays from its chord over a span <c>Δ</c> by at most <c>M·Δ²/8</c>: along
    /// any unit direction <c>u</c>, the error <c>u·(f − chord)</c> vanishes at both ends with second derivative at most
    /// <c>M</c>, so it is at most <c>M·t(Δ − t)/2</c>; taking <c>u</c> along the error bounds its length. The point on the
    /// chord at the same parameter is on the chord, so the distance to the chord is no more. <c>M</c> is
    /// <see cref="Bounds"/>' curvature.</para>
    /// <para>Every product and norm rounds up (<see cref="FixedDirectedRounding"/>), so the bound holds on the exact
    /// path. The fixed-point samples stray from the exact path by <see cref="SampleSlack"/> more, which the sweep adds.</para>
    /// </remarks>
    public FixedQ4816 ChordDeviation(FixedQ4816 fromProgress, FixedQ4816 toProgress) {
        var span = Math.Abs(value: (toProgress.Value - fromProgress.Value));

        return ((span == 0L) ? FixedQ4816.Zero : FixedQ4816.FromRawBits(value: ChordBound(curvature: Bounds.Curvature.Value, span: span)));
    }
    /// <summary>Returns the bounds the path takes as a function of time over a span of the strike's clock, with time
    /// counted from zero to one across the span: <c>d/dτ P(p(τ))</c> and <c>d²/dτ² P(p(τ))</c>, in body-sized units, rounded
    /// up and saturating. A sub-step of a fraction <c>h</c> of the span then strays from its chord by at most
    /// <c>curvature·h²/8</c>.</summary>
    /// <param name="spanTicks">The span's length on the strike's clock, in engine ticks.</param>
    /// <returns>The slope and the curvature in time; zero for an empty span.</returns>
    /// <remarks>The progress covers at most <c>q = min(span, ActiveTicks)/ActiveTicks</c> of the window, and the curve's
    /// own derivatives are at most <c>c₁ = 1</c>, <c>c₂ = 0</c> for <see cref="BodyMotionCurve.Linear"/> and
    /// <c>c₁ = 3/2</c>, <c>c₂ = 6</c> for <see cref="BodyMotionCurve.Smoothstep"/>, so <c>|dp/dτ| ≤ c₁q</c> and
    /// <c>|d²p/dτ²| ≤ c₂q²</c>; the chain rule gives <c>|P'|·c₁q</c> and <c>|P''|·c₁²q² + |P'|·c₂q²</c>.</remarks>
    public (FixedQ4816 Slope, FixedQ4816 Curvature) TimeBounds(ulong spanTicks) {
        if ((spanTicks == 0UL) || (ActiveTicks == 0UL)) { return (FixedQ4816.Zero, FixedQ4816.Zero); }

        var share = ((long)FixedDirectedRounding.CeilingQuotient(
            numerator: (((Int128)Math.Min(val1: spanTicks, val2: ActiveTicks)) << Bits),
            denominator: ActiveTicks
        ));
        var (first, second) = ((Curve == BodyMotionCurve.Smoothstep) ? ((3L << Bits) / 2L, (6L << Bits)) : ((1L << Bits), 0L));
        var bounds = Bounds;
        var rate = Product(left: first, right: share);
        var shareSquared = Product(left: share, right: share);
        var slope = Product(left: bounds.Slope.Value, right: rate);
        var curvature = Sum(
            left: Product(left: bounds.Curvature.Value, right: Product(left: rate, right: rate)),
            right: Product(left: bounds.Slope.Value, right: Product(left: second, right: shareSquared))
        );

        return (FixedQ4816.FromRawBits(value: slope), FixedQ4816.FromRawBits(value: curvature));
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
    /// <summary>Returns a bound on how far a function strays from its chord over a span: <c>curvature·span²/8</c>, rounded
    /// up and saturating, every value a nonnegative Q48.16 raw.</summary>
    /// <param name="curvature">The bound on the function's second derivative.</param>
    /// <param name="span">The span's length, in the function's parameter.</param>
    /// <returns>The bound's raw.</returns>
    public static long ChordBound(long curvature, long span) {
        var bound = Product(left: curvature, right: Product(left: span, right: span));

        // One eighth, rounded up.
        return ((bound == long.MaxValue) ? long.MaxValue : ((bound >> 3) + (((bound & 7L) != 0L) ? 1L : 0L)));
    }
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
    /// (<see cref="ChordDeviation"/>) and by twice how far a sample strays from the exact path
    /// (<see cref="SampleSlack"/>), with the conservative box of the whole.</summary>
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
    /// <remarks>Every centre the strike reaches over the horizon from this pose, at any engine tick, lies inside a
    /// capsule: the fixed-point samples between two capsule ends stray from the exact path by the sample slack, and the
    /// ends themselves by as much again. A presentation bound reads <paramref name="bounds"/>; a contact never reads
    /// it.</remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stepTicks"/> is zero.</exception>
    /// <exception cref="ArgumentException"><paramref name="capsules"/> is shorter than the horizon needs.</exception>
    public int Sweep(long elapsedTicks, ulong horizonTicks, ulong stepTicks, FixedVector3 position, FixedQuaternion orientation,
        FixedQ4816 reach, Span<FixedStrikeCapsule> capsules, out FixedAabb bounds) {
        if (capsules.Length < SweepCapacity(horizonTicks: horizonTicks, stepTicks: stepTicks)) {
            throw new ArgumentException(message: "The span holds fewer capsules than the horizon needs.", paramName: nameof(capsules));
        }

        var path = Path;
        var count = 0;
        var horizon = ((horizonTicks > long.MaxValue) ? long.MaxValue : (long)horizonTicks);
        var end = Math.Min(val1: elapsedTicks.AddSaturating(right: horizon), val2: ((EndTicks > long.MaxValue) ? long.MaxValue : (long)EndTicks));
        var from = elapsedTicks;
        var fromProgress = path.Progress(elapsedTicks: Phase(elapsedTicks: from));
        var fromPoint = Place(centre: CentreAt(progress: fromProgress), orientation: orientation, position: position, reach: reach);
        var slack = (SampleSlack.Value * 2L);
        var step = ((stepTicks > long.MaxValue) ? long.MaxValue : (long)stepTicks);

        bounds = FixedAabb.Empty;
        while (from < end) {
            var to = Math.Min(val1: from.AddSaturating(right: step), val2: end);
            var toProgress = path.Progress(elapsedTicks: Phase(elapsedTicks: to));
            var toPoint = Place(centre: CentreAt(progress: toProgress), orientation: orientation, position: position, reach: reach);

            if (TryClip(end: out _, fromElapsed: from, start: out _, toElapsed: to)) {
                var widened = Sum(left: Sum(left: Radius.Value, right: ChordDeviation(fromProgress: fromProgress, toProgress: toProgress).Value), right: slack);
                var radius = FixedQ4816.FromRawBits(value: Product(left: widened, right: reach.Value).AddSaturating(right: PlacementSlack));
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

    // The arithmetic every bound above runs on: nonnegative Q48.16 raws, each product rounded up once, saturating at the
    // carrier's top, so a bound that does not fit reads as the largest raw.
    private static long Norm(FixedVector3 vector) =>
        (FixedDirectedRounding.TryCeilingMagnitude(result: out var norm, x: vector.X.Value, y: vector.Y.Value, z: vector.Z.Value) ? norm : long.MaxValue);
    private static long Product(long left, long right) =>
        (FixedDirectedRounding.TryCeilingProduct(a: left, b: right, fractionBitsA: Bits, fractionBitsB: Bits, fractionBitsOut: Bits, result: out var product)
            ? product
            : long.MaxValue);
    private static long Sum(long left, long right) => left.AddSaturating(right: right);
    // A Q48.16 raw read as that many raws, rounded up: one raw of a unit quantity times a length of `value` metres moves
    // a point by `value` raws.
    private static long CeilingShift(long value) => ((value >> Bits) + (((value & ((1L << Bits) - 1L)) != 0L) ? 1L : 0L));
}
/// <summary>The bounds a strike's path law gives over its whole window, in the body's frame and body-sized units, each
/// rounded up (<see cref="FixedStrike.Bounds"/>).</summary>
/// <param name="Reach">How far the centre stands from the body's origin at most.</param>
/// <param name="Slope">How fast the centre moves per unit of progress at most.</param>
/// <param name="Curvature">How fast that motion changes per unit of progress at most.</param>
public readonly record struct FixedStrikeBounds(FixedQ4816 Reach, FixedQ4816 Slope, FixedQ4816 Curvature);
/// <summary>One capsule of a strike's predicted sweep: the segment between two of its centre's samples and the radius
/// that holds the sphere along the path between them.</summary>
/// <param name="Start">The earlier sample's centre, in world units.</param>
/// <param name="End">The later sample's centre, in world units.</param>
/// <param name="Radius">The sphere's radius widened by the path's deviation from the segment, in world units.</param>
public readonly record struct FixedStrikeCapsule(FixedVector3 Start, FixedVector3 End, FixedQ4816 Radius) {
    /// <summary>Gets the capsule's world-axis bounds.</summary>
    public FixedAabb Bounds => FixedAabb.Around(center: Start, radius: Radius).Enclose(other: FixedAabb.Around(center: End, radius: Radius));
}
