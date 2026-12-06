using System.Numerics;
using Puck.Maths;
using Puck.Networking;
using Puck.Physics;

namespace Puck.World.Server;

/// <summary>What a body's ground line (<see cref="BodyGroundLine"/>) is doing.</summary>
public enum BodyGroundLineKind : byte {
    /// <summary>No line: the body is drawn where it is.</summary>
    None = 0,
    /// <summary>The drawn body closes on the body at the line's grade by the distance walked, from where a riser, a
    /// landing or a line that ran out left it; no nosing anchors it.</summary>
    Closing,
    /// <summary>The line runs through a lone step's nosing, its riser spread over the body's footprint: no flight sets
    /// its pitch, and the walk keeps its speed.</summary>
    Eased,
    /// <summary>The line runs through a nosing at the flight's pitch, read ahead to its next nosing
    /// (<see cref="FixedStepUp.TryNextNosing"/>), and the walk takes the pitch's share as it does a ramp's
    /// (<see cref="WorldSlope"/>).</summary>
    Pitched,
    /// <summary>The line runs its flight's last stretch at the flight's pitch: up to a climb's top nosing, or from a
    /// descent's last nosing on down to the ground, where it ends.</summary>
    Last,
}

/// <summary>The line a walking body is drawn along over a run of steps, as over a ramp of the run's pitch. The body
/// itself climbs a stair a riser at a time (a step-up, or a snap down a riser once its collider clears the nosing it
/// stands level on); the line runs through the stair's nosings, so the drawn body and every camera following it rise
/// and fall with the distance walked, and the walk's speed and slope share (<see cref="WorldSlope"/>) read the stair's
/// pitch as they read a ramp's.</summary>
/// <remarks>It is part of the body's motion section (<see cref="BodyMotionSection.GroundLine"/>), so a checkpoint carries
/// it and a prediction replays it as the authority does. Every term is fixed point and moves only with distance walked,
/// never with time.</remarks>
/// <param name="Offset">How far, in metres along the body's up, its drawn foot point stands from its simulated one:
/// negative where the drawn body is below it, positive where above.</param>
/// <param name="Grade">The line's rise per planar metre of travel, positive climbing.</param>
/// <param name="Run">How far, in planar metres along its travel, the body's axis has passed the nosing the line runs
/// through: negative while that nosing still lies ahead of it, as just after a step up.</param>
/// <param name="Height">How far, in metres along the body's up, a foot standing level on that nosing stands above the
/// body's foot point.</param>
/// <param name="Extent">How far past that nosing, in planar metres, the line runs: to the flight's next nosing, on down to
/// the ground below a flight's last, or nowhere past its top.</param>
/// <param name="Kind">What the line is doing.</param>
[WireRecord]
public readonly partial record struct BodyGroundLine(
    [WireSent] FixedQ4816 Offset,
    [WireSent] FixedQ4816 Grade,
    [WireSent] FixedQ4816 Run,
    [WireSent] FixedQ4816 Height,
    [WireSent] FixedQ4816 Extent,
    [WireSent] BodyGroundLineKind Kind
) {
    /// <summary>Gets whether a nosing anchors the line.</summary>
    public bool Anchored => (Kind >= BodyGroundLineKind.Eased);
    /// <summary>Gets whether the line runs at a flight's pitch, whose share the walk takes.</summary>
    public bool Pitched => (Kind >= BodyGroundLineKind.Pitched);
    /// <summary>Gets whether the line grades the walk where the body stands: pitched, and not yet run past its extent.</summary>
    public bool Grades => (Pitched && (Run <= Extent));

    /// <summary>Gets the rise, per metre across up, of the ground a walk on ground rising <paramref name="ground"/> per
    /// metre follows: the line's grade where the line grades the walk on level ground (a stair's tread), else the
    /// ground's own.</summary>
    /// <param name="ground">The rise of the ground itself along the walk, per metre across up.</param>
    public FixedQ4816 WalkSlope(FixedQ4816 ground) => (((ground == FixedQ4816.Zero) && Grades) ? Grade : ground);
}

public sealed partial class WorldBody {
    // The most nosings one step's line moves on past; a step that passes more leaves the line to close on the body.
    private const int MaxNosingsPassed = 4;
    // The least difference in rise per metre between two grounds that WalkPastFold walks as a fold: below it the two
    // are one ground, whatever rounding their normals carry.
    private static readonly FixedQ4816 FoldBend = FixedQ4816.FromRawBits(value: (1L << (FixedQ4816.FractionBitCount - 8)));

    private BodyGroundLine m_groundLine;
    // The unit normal of the walkable ground the body stood on when its last contact phase ended, or zero when it stood
    // on none: what the next step's walk is aimed along (FixedStepUp.TryFollowSupport) and what the ground line measures
    // a riser against.
    private FixedVector3 m_groundNormal;

    /// <summary>Gets the line the body is drawn along over a run of steps (<see cref="BodyGroundLine"/>).</summary>
    public BodyGroundLine GroundLine => m_groundLine;
    /// <summary>Gets where a presentation draws the body's foot point: its simulated foot point moved along its up onto
    /// the line it walks (<see cref="BodyGroundLine.Offset"/>). Presentation only; contact, rules and every query read
    /// <see cref="FixedPosition"/>.</summary>
    public FixedVector3 PresentedFixedPosition => (m_position + (m_up * m_groundLine.Offset));
    /// <summary>Gets <see cref="PresentedFixedPosition"/> for rendering.</summary>
    public Vector3 PresentedPosition => PresentedFixedPosition.ToVector3();

    // How far the body's volumes reach from its axis toward a planar direction, in metres: where its collider meets a
    // riser ahead of its axis, the tread a lone step's line spreads its riser over, and the most a flight's tread is
    // searched across.
    private FixedQ4816 Footprint(in FixedVector3 direction) {
        var reach = FixedQ4816.Zero;

        foreach (var volume in ScaledColliderVolumes()) {
            reach = FixedQ4816.Max(x: reach, y: -FixedColliderBounds.MinimumProjection(normal: -direction, orientation: in m_orientation,
                position: FixedVector3.Zero, volume: in volume));
        }
        return reach;
    }

    // Folds one walking step into the ground line, once the contact phase has its grounded verdict and before the pose
    // commits.
    //
    // A nosing the body stands level on over a riser (FixedStepUp.TryFoot's foothold, with the drop to the ground under
    // its axis) anchors the line the first time the line meets it: the flight's next nosing is read ahead of it
    // (FixedStepUp.TryNextNosing), so the line runs at the flight's own pitch from its first tread, and moves on to each
    // next nosing where the walk passes it, reading the one beyond. Where the flight goes no further, the line ends at a
    // climb's last nosing and runs on at the pitch to the ground below a descent's; a lone step's line spreads its riser
    // over the body's footprint, and the walk keeps its speed. The drawn foot point stands on the line by how far the axis
    // has passed the nosing; on a lone step's line, or one past its extent, never below the ground under the axis, and
    // descending, never below the body once it stands clear of the nosing.
    //
    // A rise the ground the body stood on does not account for (the start's normal carried along the step) is a riser
    // when the body walked onto it: the drawn foot point keeps where it stood (the offset takes the riser back). The
    // offset then moves onto the line at no more than twice its grade by the planar distance walked, so the line's first
    // riser and its end ease in and out; a line no nosing anchors closes onto the body at its grade, and a body standing
    // still closes it at its walking pace.
    // The nosing the line runs through: the foothold the step stands level on, else the edge a grounded body's collider
    // rests on.
    private FixedVector3? StoodNosing(FixedVector3? foothold, in ContactResolution resolution) =>
        (foothold ?? ((m_grounded && (resolution.Support is { Push.IsEdge: true } stood)) ? stood.StandPoint : null));

    private void FollowGroundLine(IContactField field, in BodyMotionScratch scratch, bool wasGrounded, in FixedVector3 startNormal, FixedVector3? nosing,
        FixedQ4816 drop) {
        var line = m_groundLine;
        var up = scratch.Up;
        var next = scratch.NextPosition;
        var moved = (next - m_position);
        var rise = FixedVector3.Dot(left: moved, right: up);
        var across = (moved - (up * rise));
        var run = across.Length;
        var tolerance = FixedStepUp.StepTolerance;

        // In the air no line is walked. The drawn body holds its height while the body rises or falls toward it, closes
        // on it along the line as walked only where the line leads toward it, and otherwise moves with it, so the gap
        // never grows. The grade stays until the gap closes, so a landing that leaves one closes it as it walks.
        if (!wasGrounded || !m_grounded) {
            var toward = ((FixedQ4816.Sign(value: rise) == FixedQ4816.Sign(value: line.Offset)) ? FixedQ4816.Abs(value: rise) : FixedQ4816.Zero);
            var along = ((FixedQ4816.Sign(value: line.Grade) == -FixedQ4816.Sign(value: line.Offset)) ? (FixedQ4816.Abs(value: line.Grade) * run) : FixedQ4816.Zero);
            var closed = FixedQ4816.MoveToward(current: line.Offset, maxDelta: (toward + along), target: FixedQ4816.Zero);

            m_groundLine = ((closed == FixedQ4816.Zero) ? default : Closing(offset: closed, grade: line.Grade));
            return;
        }

        var normal = ((startNormal == FixedVector3.Zero) ? up : startNormal);
        var riser = (rise + (FixedVector3.Dot(left: normal, right: across) / FixedVector3.Dot(left: normal, right: up)));
        var heading = ((run > FixedQ4816.Zero) ? (across / run) : m_orientation.Rotate(vector: -FixedVector3.UnitZ).RejectFrom(unitAxis: up));
        var footprint = FixedQ4816.Max(x: Footprint(direction: in heading), y: tolerance);
        var held = ((nosing is not null) ? FixedQ4816.Max(x: drop, y: FixedQ4816.Zero) : FixedQ4816.Zero);

        line = (line with { Run = (line.Run + run), Height = (line.Height - rise) });

        var reach = (footprint + footprint);

        if (nosing is { } edge) {
            var past = FixedVector3.Dot(left: heading, right: (next - edge));
            var height = FixedVector3.Dot(left: (edge - next), right: up);

            if (line.Anchored && (FixedQ4816.Abs(value: (line.Run - past)) <= tolerance)) {
                line = (line with { Run = past, Height = height });
            } else if ((line.Kind == BodyGroundLineKind.Pitched) && (FixedQ4816.Abs(value: ((line.Run - line.Extent) - past)) <= tolerance)) {
                line = PassNosing(field: field, heading: in heading, height: height, line: in line, nosing: in edge, past: past, reach: reach, up: in up);
            } else if ((held > tolerance) && (run > FixedQ4816.Zero)) {
                // A nosing over a riser the line has not met: the body comes onto its tread climbing, or walks off it. With
                // no flight beyond it, it is a lone step.
                var climbing = (past < FixedQ4816.Zero);

                if (FixedStepUp.TryNextNosing(field: field, heading: in heading, next: out var following, nosing: in edge, reach: reach,
                    rise: (climbing ? held : -held), up: in up)) {
                    var extent = FixedVector3.Dot(left: heading, right: (following - edge));

                    line = new BodyGroundLine(Offset: line.Offset, Grade: (FixedVector3.Dot(left: (following - edge), right: up) / extent), Run: past,
                        Height: height, Extent: extent, Kind: BodyGroundLineKind.Pitched);
                } else {
                    var grade = (held / footprint);

                    line = new BodyGroundLine(Offset: line.Offset, Grade: (climbing ? grade : -grade), Run: past, Height: height,
                        Extent: (climbing ? FixedQ4816.Zero : footprint), Kind: BodyGroundLineKind.Eased);
                }
            }
        }
        // The walk passes the flight's next nosing where the line measured it, whether or not the body stands on it there;
        // a step long enough passes more than one.
        for (var passed = 0; (passed < MaxNosingsPassed) && (line.Kind == BodyGroundLineKind.Pitched) && (line.Run > line.Extent); passed++) {
            var anchor = ((next + (up * line.Height)) - (heading * line.Run));

            line = PassNosing(field: field, heading: in heading, height: (line.Height + (line.Grade * line.Extent)), line: in line,
                nosing: ((anchor + (heading * line.Extent)) + (up * (line.Grade * line.Extent))), past: (line.Run - line.Extent), reach: reach, up: in up);
        }

        // A rise with no walk under it climbed no step: an arrival settling onto ground above where it was set down, a
        // push out of a surface or a support lifting the body. The drawn body takes it with the body.
        if ((FixedQ4816.Abs(value: riser) > tolerance) && (run > FixedQ4816.Zero)) {
            line = (line with { Offset = (line.Offset - riser) });
            if (line.Kind == BodyGroundLineKind.None) {
                line = Closing(offset: line.Offset, grade: (riser / footprint));
            }
        }

        var target = FixedQ4816.Zero;

        // Past its extent the line has run out, and the drawn body closes on the body.
        if (line.Anchored && (line.Run > line.Extent)) {
            line = Closing(offset: line.Offset, grade: line.Grade);
        }
        // A line grading the walk runs from nosing to nosing above every tread between, so only a lone step's or a
        // closing line is kept from passing below the ground under the axis.
        if (line.Anchored) {
            target = (line.Height + (line.Grade * line.Run));
            if (!line.Grades && ((held > FixedQ4816.Zero) || (line.Grade < FixedQ4816.Zero))) {
                target = FixedQ4816.Max(x: target, y: -held);
            }
        }

        // A body that stops on a closing line finishes closing it as its walk would have, at its walking pace, so a stop
        // just after a riser leaves no drawn body sunk below its feet.
        var walked = (((run > FixedQ4816.Zero) || line.Anchored) ? run
            : ((scratch.MoveSpeed * FixedQ4816.FromInteger(value: (long)scratch.StepTicks)) / FixedQ4816.FromInteger(value: EngineTicksPerSecond)));
        var rate = (FixedQ4816.Abs(value: line.Grade) * walked);
        var offset = FixedQ4816.MoveToward(current: line.Offset, maxDelta: (line.Anchored ? (rate + rate) : rate), target: target);

        m_groundLine = (((offset == FixedQ4816.Zero) && !line.Anchored) ? default : (line with { Offset = offset }));
    }

    // Moves a pitched line on to the flight's next nosing, which the body has reached (past it and the height a foot stands
    // on it above the body's foot point), and reads the flight ahead of it: its next nosing, or else the flight's last
    // stretch, which ends at a climb's top and runs one more tread down to the ground below a descent's last nosing.
    private static BodyGroundLine PassNosing(IContactField field, in BodyGroundLine line, in FixedVector3 nosing, FixedQ4816 past, FixedQ4816 height,
        in FixedVector3 heading, in FixedVector3 up, FixedQ4816 reach) {
        var riser = (line.Grade * line.Extent);

        if (FixedStepUp.TryNextNosing(field: field, heading: in heading, next: out var following, nosing: in nosing, reach: reach, rise: riser, up: in up)) {
            var extent = FixedVector3.Dot(left: heading, right: (following - nosing));

            return new BodyGroundLine(Offset: line.Offset, Grade: (FixedVector3.Dot(left: (following - nosing), right: up) / extent), Run: past,
                Height: height, Extent: extent, Kind: BodyGroundLineKind.Pitched);
        }
        return new BodyGroundLine(Offset: line.Offset, Grade: line.Grade, Run: past, Height: height,
            Extent: ((riser > FixedQ4816.Zero) ? FixedQ4816.Zero : line.Extent), Kind: BodyGroundLineKind.Last);
    }

    private static BodyGroundLine Closing(FixedQ4816 offset, FixedQ4816 grade) =>
        new(Offset: offset, Grade: grade, Run: FixedQ4816.Zero, Height: FixedQ4816.Zero, Extent: FixedQ4816.Zero, Kind: BodyGroundLineKind.Closing);

    // Walks the part of a step past a fold in the ground the body is drawn walking (where a ramp meets the level at its
    // foot or its top, two slopes meet, or a stair's line meets the floor or the landing) at the walk's pace on the
    // ground past it. The step was aimed along the ground it began on at that ground's pace (AlongGround), so the part
    // past the fold crossed the ground past it at the first ground's planar pace. Each ground is the body's own, or on a
    // stair's tread the flight's line where that grades the walk (BodyGroundLine.WalkSlope); the step's rise is where it
    // is drawn, its own with the change in its line's offset. The fold lies where the two grounds meet along the step's
    // heading: the walk reaches it in the share of the step's ground (intended, the step as aimed) the first ground takes
    // to it, and walks the rest of the step's time on the second ground at that ground's pace. The body moves along its
    // own ground through one sweep settled as a snap settles a step (FixedStepUp.TrySnap, which stands it on an edge as
    // TryFoot does), kept only where it stands the body on ground and leaves uncertain only pairs the step's own sweep
    // did (uncertain). Over a crest the body's ground is the tangent of its collider's round over the edge (TryFoot), so
    // the walk keeps its pace around the round. Returns whether it moved the body, whose line the caller then follows
    // again from where the step began (lineBefore).
    private bool WalkPastFold(ref BodyContactStep step, ref BodyMotionScratch scratch, ref ContactResolution resolution, ref FixedVector3? foothold,
        ref FixedQ4816 drop, in FixedVector3 intended, in ContactUncertainty uncertain, in BodyGroundLine lineBefore) {
        var up = scratch.Up;
        var first = m_groundNormal;
        var second = resolution.GroundNormal;
        var firstUp = FixedVector3.Dot(left: first, right: up);
        var secondUp = FixedVector3.Dot(left: second, right: up);

        if ((firstUp <= FixedQ4816.Zero) || (secondUp <= FixedQ4816.Zero)) { return false; }

        var moved = (scratch.NextPosition - m_position);
        var rise = FixedVector3.Dot(left: moved, right: up);
        var across = (moved - (up * rise));
        var run = across.Length;

        if (run <= FixedQ4816.Epsilon) { return false; }

        // Each ground's rise per metre along the heading, the first where the step began and the second where it ended,
        // and where along the heading they meet.
        var heading = (across / run);
        var began = (-FixedVector3.Dot(left: first, right: heading) / firstUp);
        var standing = (-FixedVector3.Dot(left: second, right: heading) / secondUp);
        var firstSlope = lineBefore.WalkSlope(ground: began);
        var secondSlope = m_groundLine.WalkSlope(ground: standing);
        var bend = (firstSlope - secondSlope);

        if (FixedQ4816.Abs(value: bend) <= FoldBend) { return false; }

        // Where a line is one of the grounds, the step's rise is where the body is drawn on it.
        var shown = (((firstSlope != began) || (secondSlope != standing)) ? (rise + (m_groundLine.Offset - lineBefore.Offset)) : rise);
        var fold = ((shown - (secondSlope * run)) / bend);
        var firstSecant = new FixedVector2(X: FixedQ4816.One, Y: firstSlope).Length;
        var secondSecant = new FixedVector2(X: FixedQ4816.One, Y: secondSlope).Length;
        var ground = ((intended - m_position).RejectFrom(unitAxis: up).Length * firstSecant);
        var toFold = (fold * firstSecant);
        var firstPace = GroundPace(grade: (firstSlope / firstSecant));

        if ((fold < FixedQ4816.Zero) || (fold >= run) || (toFold >= ground) || (firstPace <= FixedQ4816.Zero)) { return false; }

        // How far across up the rest of the step's time carries the walk along the second ground, against how far the
        // step carried it.
        var past = ((((ground - toFold) * GroundPace(grade: (secondSlope / secondSecant))) / firstPace) / secondSecant);
        var shift = (past - (run - fold));

        if (FixedQ4816.Abs(value: shift) <= FixedQ4816.Epsilon) { return false; }

        var from = scratch.NextPosition;
        var walked = (from + ((heading + (up * standing)) * shift));
        var velocity = scratch.Velocity;
        var swept = step.Sweep(position: ref walked, previousPosition: in from, velocity: ref velocity);

        // The walk stays on the ground it walked: a settle that lowers or raises it by more than a step's tolerance found
        // other ground (a walk back off the nosing it stepped up onto lands on the floor below), and is refused.
        if ((swept.Refusal != ContactRefusal.None) || !swept.Uncertainty.IsWithin(earlier: uncertain) ||
            !FixedStepUp.TrySnap(step: ref step, start: in walked, velocity: in velocity, up: in up, distance: GroundSnap, result: out var settled,
                uncertain: uncertain, footReach: FootReach) ||
            (FixedQ4816.Abs(value: FixedVector3.Dot(left: (settled.Position - walked), right: up)) > FixedStepUp.StepTolerance)) {
            return false;
        }

        scratch.NextPosition = settled.Position;
        resolution = (settled.Resolution with { ObstructionNormal = resolution.ObstructionNormal });
        foothold = settled.Foothold;
        drop = settled.Drop;
        return true;
    }

    // How far a flight the body walks down falls at its pitch over the planar run of a step ending at next: what a ground
    // snap reaches beyond the kit's own, since over a stair the walk stays level where down a ramp it follows the slope.
    private FixedQ4816 PitchFall(in FixedVector3 next, in FixedVector3 up) =>
        ((m_groundLine.Pitched && (m_groundLine.Grade < FixedQ4816.Zero))
            ? (-m_groundLine.Grade * (next - m_position).RejectFrom(unitAxis: up).Length)
            : FixedQ4816.Zero);

    // The walk's path length and grade along a level support, read off the line the body walks: a flight is walked as a
    // ramp of its pitch while the line runs. Answers false where no flight's pitch is walked.
    private bool TryLineGrade(FixedQ4816 level, out FixedQ4816 path, out FixedQ4816 grade) {
        path = level;
        grade = FixedQ4816.Zero;
        if (!m_groundLine.Grades) {
            return false;
        }

        var secant = new FixedVector2(X: FixedQ4816.One, Y: m_groundLine.Grade).Length;

        path = (level * secant);
        grade = (m_groundLine.Grade / secant);
        return true;
    }
}
