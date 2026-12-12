using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Motion;

namespace Puck.World.Server;

/// <summary>One strike meeting a body: what a rule sweeping <c>forEach: strikes()</c> reads.</summary>
/// <param name="Striker">The striker's population index: the body whose strike met, or the body that threw a flying one
/// (<see cref="WorldBodyStrike.Owner"/>) while it still stands.</param>
/// <param name="Struck">The struck body's population index.</param>
/// <param name="Strike">The strike's name.</param>
/// <param name="Tick">The authority tick the meeting happened in.</param>
/// <param name="Fraction">The fraction of that tick at the first touch, in <c>[0, 1]</c>.</param>
/// <param name="Point">The strike's point nearest the struck body at the touch, in world units.</param>
/// <param name="Normal">The struck body's unit surface normal at the touch, toward the striker.</param>
/// <param name="RelativeVelocity">The strike's centre's velocity less the struck body's over the sub-step the touch lies
/// in, in world units a second.</param>
/// <param name="Bearing">The signed angle from the struck body's facing to where it was met, about its up, in radians
/// (<see cref="FixedStrikeMeeting.Bearing"/>).</param>
/// <param name="Body">The population index of the body that met: the striker for a kit's strike, the flying body for a
/// thrown one.</param>
public readonly record struct WorldStrikeWitness(int Striker, int Struck, string Strike, ulong Tick, FixedQ4816 Fraction, FixedVector3 Point,
    FixedVector3 Normal, FixedVector3 RelativeVelocity, FixedQ4816 Bearing, int Body);

/// <summary>The strike stage: the one place a strike meets a body. It runs once per authority tick, after the bodies'
/// motion step (<see cref="StepBodies"/>) and before the world's rules, and writes the tick's meetings
/// (<see cref="StrikeWitnesses"/>) and each striker's met set, and nothing else writes either.</summary>
/// <remarks>
/// <para>The invariant: the meetings are a function of the state and the admitted inputs alone. The stage reads the
/// poses every body held as the tick began (<see cref="BeginStrikes"/>, or where a body entered the population after
/// that) and as its step ended (or where it left), and each striker's clock as its step left it, takes every meeting in
/// fixed point before any rule writes, and is reached from the authority's tick alone (<c>WorldTick</c>); a client's
/// prediction of its own body steps its strike's clock and meets nothing. The strikes and their met sets ride the
/// body's motion section, so a checkpoint and a replay carry them, and the meetings themselves live for the tick that
/// took them.</para>
/// <para>What is searched: the part of the tick the strike's window is open over, from the striker's clock where its
/// step began (<see cref="WorldBodyStrike.PreviousTicks"/>, negative for a strike its press started inside the tick) to
/// where it ended, clipped to the window (<see cref="FixedStrike.TryClip"/>), as fractions of the tick; a body that did
/// not step this tick holds its clock, and its open window is searched over the whole tick with the sphere held. Every
/// body's pose is taken as moving straight, and turning at a steady rate, through the tick.</para>
/// <para>How: the searched span is cut into sub-steps, as many as make every path stray from straight motion in the
/// struck body's frame by less than a sixteenth of the strike's radius: the strike's own path in time
/// (<see cref="FixedStrike.TimeBounds"/>), the striker's turn carrying it, and the struck body's turn. Each bound is a
/// closed-form chord bound, <c>M·h²/8</c> for a sub-step of length <c>h</c>, so the count is the least <c>n</c> with
/// <c>M/(8n²)</c> under the tolerance, at most <see cref="MaxSubSteps"/>. The candidates come from one
/// <see cref="FixedSweepGrid"/> over every body's path, queried with the box of the strike's samples widened by its
/// radius and the tolerance, and each is met by <see cref="FixedStrikeContact"/> over the sub-steps.</para>
/// <para>A strike meets each body once over its whole window and every body it reaches: its met set is a bitset over
/// population slots, and the tick's meetings are every meeting, at most the strikers times the bodies, in the total
/// order striking body, strike, struck body.</para>
/// <para>A rigid body flying past its flight speed (<see cref="FixedWorldRigid.Flight"/>) is one more striker: its
/// flight is settled as the tick begins (<see cref="WorldBody.SettleFlight"/>) or started by the throw that sent it
/// (<see cref="WorldBody.LaunchFlight"/>), it is a sphere of its bounding radius about its centre moving the straight
/// path its velocity held as the tick began, cut short where static geometry stops it, searched over the whole tick,
/// and its thrower (<see cref="WorldBodyStrike.Owner"/>) is the meeting's striker and is never met while the occupant
/// that threw it still stands in its slot.</para>
/// </remarks>
public sealed partial class WorldPopulation {
    /// <summary>The most sub-steps a strike's searched span is cut into for one body.</summary>
    public const int MaxSubSteps = 64;

    private readonly List<WorldStrikeWitness> m_strikeWitnesses = [];
    // Each body's pose and strike as the tick began, valid where m_strikeStarted holds the tick's mark: kept by
    // BeginStrikes, or where the body entered since.
    private StrikeStart[] m_strikeStarts = [];
    private int[] m_strikeStarted = [];
    private int m_strikeMark;
    // Whether the stage is open: from BeginStrikes to the end of ResolveStrikes, while membership changes are noted.
    private bool m_strikeStageOpen;
    // Whether any kit's action can start a strike, from the compiled kits: a world whose kits strike keeps every pose as
    // its tick begins, so a strike started this tick meets bodies at once.
    private bool m_kitsStrike;
    // Whether any kit's rigid facet flies (FixedWorldRigid.Flight): a world whose kits do settles every rigid body's
    // flight as its tick begins.
    private bool m_rigidsStrike;
    // The bodies that left the population while the stage was open, each on the path it took before it left.
    private readonly List<StrikeDeparture> m_strikeDepartures = [];
    private FixedSweepGrid? m_strikeGrid;
    private FixedSweepSphere[] m_strikeSpheres = [];
    private StrikeTarget[] m_strikeTargets = [];
    private int[] m_strikeHits = [];
    private readonly StrikeSamples m_strikeSamples = new();
    private readonly StrikeSamples m_strikePairSamples = new();

    // A flying body's velocity as the tick began is the path its flight is searched along.
    private readonly record struct StrikeStart(FixedVector3 Position, FixedQuaternion Orientation, WorldBodyStrike Strike, FixedVector3 Velocity);
    private sealed record StrikeDeparture(int Slot, FixedVector3 StartPosition, FixedQuaternion StartOrientation, FixedVector3 EndPosition,
        FixedQuaternion EndOrientation, FixedBodyColliderVolume[] Volumes, FixedQ4816 BroadphaseRadius);
    // One candidate for the stage: a live body or a departed one, on its path over the tick.
    private readonly record struct StrikeTarget(int Slot, FixedVector3 StartPosition, FixedQuaternion StartOrientation, FixedVector3 EndPosition,
        FixedQuaternion EndOrientation, StrikeDeparture? Departed);
    // The instants a strike is sampled at, the striker's centre and the struck body's pose at each: the stage's own
    // scratch, rewritten for every pair.
    private sealed class StrikeSamples {
        public readonly FixedQ4816[] Times = new FixedQ4816[(MaxSubSteps + 1)];
        public readonly FixedVector3[] Centres = new FixedVector3[(MaxSubSteps + 1)];
        public readonly FixedVector3[] Positions = new FixedVector3[(MaxSubSteps + 1)];
        public readonly FixedQuaternion[] Orientations = new FixedQuaternion[(MaxSubSteps + 1)];
        public int Count;
    }

    /// <summary>Gets the strike meetings the latest tick's strike stage took, in their total order: by striker, then
    /// strike name, then struck body. Empty on a tick no strike's window was open.</summary>
    public IReadOnlyList<WorldStrikeWitness> StrikeWitnesses => m_strikeWitnesses;

    /// <summary>Opens the tick's strike stage before the bodies step: clears the last tick's meetings and, when any kit
    /// can strike or any body holds a strike, keeps every body's pose and strike as the tick begins.</summary>
    public void BeginStrikes() {
        m_strikeWitnesses.Clear();
        m_strikeDepartures.Clear();
        m_strikeStageOpen = m_kitsStrike;
        for (var index = 0; (index < m_entries.Length); index++) {
            if (!m_entries[index].Active || (m_entries[index].Body is not { } body)) { continue; }
            // A rigid body's flight is settled from the velocity it enters the tick with; one a kit no longer flies with
            // (a live edit took its strike away) ends here too.
            if (body.IsRigid && (m_rigidsStrike || body.IsFlying)) { body.SettleFlight(); }
            m_strikeStageOpen |= body.Strike.IsActive;
        }
        if (!m_strikeStageOpen) { return; }

        if (m_strikeStarts.Length != m_entries.Length) {
            m_strikeStarts = new StrikeStart[m_entries.Length];
            m_strikeStarted = new int[m_entries.Length];
            m_strikeMark = 0;
        }
        m_strikeMark++;
        for (var index = 0; (index < m_entries.Length); index++) {
            if (m_entries[index].Active && (m_entries[index].Body is { } body)) { KeepStrikeStart(index: index, body: body); }
        }
    }
    /// <summary>Takes the tick's strike meetings after the bodies step and before the rules: every strike whose window
    /// is open over the tick meets every other body its sphere's path first touches, in fixed point, against the paths
    /// the bodies took through the tick.</summary>
    /// <param name="tick">The authority tick being advanced.</param>
    /// <param name="stepTicks">The tick's duration, in engine ticks, positive.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stepTicks"/> is zero.</exception>
    public void ResolveStrikes(ulong tick, ulong stepTicks) {
        ArgumentOutOfRangeException.ThrowIfZero(value: stepTicks);
        if (!m_strikeStageOpen) { return; }

        try {
            GatherStrikeTargets();

            for (var striker = 0; (striker < m_entries.Length); striker++) {
                if (m_entries[striker].Active && (m_entries[striker].Body is { Strike.Strike: { } strike } body) && (m_strikeStarted[striker] == m_strikeMark)) {
                    ResolveStriker(body: body, stepTicks: stepTicks, strike: strike, striker: striker, tick: tick);
                }
            }
        } finally {
            m_strikeStageOpen = false;
            m_strikeDepartures.Clear();
        }
    }

    // The tick's candidates on their paths, live bodies by slot and then the departed, with the grid over their path
    // spheres: the sphere about each path's middle that holds its collider at either end.
    private void GatherStrikeTargets() {
        var capacity = (m_entries.Length + m_strikeDepartures.Count);

        if (m_strikeTargets.Length < capacity) {
            m_strikeTargets = new StrikeTarget[capacity];
            m_strikeSpheres = new FixedSweepSphere[capacity];
            m_strikeHits = new int[capacity];
            m_strikeGrid = new FixedSweepGrid(capacity: capacity);
        }

        var count = 0;

        for (var index = 0; (index < m_entries.Length); index++) {
            if (!m_entries[index].Active || (m_entries[index].Body is not { Collider: not null } body)) { continue; }

            var (position, orientation) = StrikeStartPose(index: index, body: body);

            AddStrikeTarget(count: ref count, radius: body.BroadphaseRadius, target: new StrikeTarget(Departed: null, EndOrientation: body.FixedOrientation,
                EndPosition: body.FixedPosition, Slot: index, StartOrientation: orientation, StartPosition: position));
        }
        foreach (var departed in m_strikeDepartures) {
            AddStrikeTarget(count: ref count, radius: departed.BroadphaseRadius, target: new StrikeTarget(Departed: departed, EndOrientation: departed.EndOrientation,
                EndPosition: departed.EndPosition, Slot: departed.Slot, StartOrientation: departed.StartOrientation, StartPosition: departed.StartPosition));
        }
        m_strikeGrid!.Rebuild(spheres: m_strikeSpheres.AsSpan(length: count, start: 0));
    }
    private void AddStrikeTarget(StrikeTarget target, FixedQ4816 radius, ref int count) {
        var middle = (target.StartPosition + ((target.EndPosition - target.StartPosition) * Half));

        m_strikeTargets[count] = target;
        m_strikeSpheres[count] = new FixedSweepSphere(Center: middle, Index: count, Radius: ((radius + (middle - target.StartPosition).Length) + PathSlack));
        count++;
    }
    // One striker's meetings this tick.
    private void ResolveStriker(int striker, WorldBody body, FixedStrike strike, ulong tick, ulong stepTicks) {
        var began = m_strikeStarts[striker];
        var clock = body.Strike;
        var flight = body.IsFlying;
        // The body the meetings name as their striker: the strike's owner while it still stands, else the holder.
        var striking = (OwnerStands(owner: clock.Owner) ? clock.Owner.Index : striker);
        // A body that did not step this tick holds its clock where it stood, as a flight always does.
        var held = (flight || (began.Strike == clock));
        var (from, to) = (held ? (clock.ElapsedTicks, clock.ElapsedTicks) : (clock.PreviousTicks, clock.ElapsedTicks));

        if (!strike.TryClip(end: out var end, fromElapsed: from, start: out var start, toElapsed: to)) { return; }

        // The searched span as fractions of the tick: its start rounded down and its end up, so it covers the window.
        var spanStart = (held ? FixedQ4816.Zero : FixedQ4816.FromRawBits(value: (long)FixedDirectedRounding.FloorQuotient(numerator: (((Int128)(start - from)) << FixedQ4816.FractionBitCount), denominator: (to - from))));
        var spanEnd = (held ? FixedQ4816.One : FixedQ4816.FromRawBits(value: (long)FixedDirectedRounding.CeilingQuotient(numerator: (((Int128)(end - from)) << FixedQ4816.FractionBitCount), denominator: (to - from))));
        var share = (spanEnd - spanStart);
        // A flight is a sphere of the body's bounding radius about its centre, padded by the band its contacts rest in,
        // moving the straight path its velocity held as the tick began: the path it was thrown along, which the solve's
        // own bounce off what it met does not take back.
        var reach = (flight ? FixedQ4816.One : body.StrikeReach);
        var radius = (flight ? (body.RigidBoundingRadius + RigidRestBand) : (strike.Radius * reach));
        var tolerance = FixedQ4816.Max(x: FixedQ4816.FromRawBits(value: (radius.Value >> 4)), y: MinimumTolerance);
        // That path ends where static geometry stops it (WorldBody.FlightPathEnd), so a flight never meets a body through
        // a wall.
        var centre = (flight ? began.Orientation.Rotate(vector: body.RigidCenterOffset) : FixedVector3.Zero);
        var (startPosition, startOrientation) = (flight
            ? ((began.Position + centre), FixedQuaternion.Identity)
            : (began.Position, began.Orientation));
        var (endPosition, endOrientation) = (flight
            ? ((body.FlightPathEnd(orientation: began.Orientation, start: began.Position, travel: Travel(velocity: began.Velocity, stepTicks: stepTicks),
                velocity: began.Velocity) + centre), FixedQuaternion.Identity)
            : (body.FixedPosition, body.FixedOrientation));
        // The strike's own path in time, and the striker's turn carrying it, over the span.
        var (slope, curvature) = strike.TimeBounds(spanTicks: (ulong)(end - start));
        var lever = Product(left: strike.Bounds.Reach.Value, right: reach.Value);
        var turn = Product(left: TurnBound(from: startOrientation, to: endOrientation), right: share.Value);
        var speed = Product(left: slope.Value, right: reach.Value);
        var strikerBend = Sum(
            left: Sum(left: Product(left: curvature.Value, right: reach.Value), right: Product(left: Product(left: turn, right: turn), right: lever)),
            right: Product(left: (2L << FixedQ4816.FractionBitCount), right: Product(left: turn, right: speed))
        );
        var steps = SubSteps(bend: strikerBend, tolerance: tolerance.Value);

        SampleStriker(end: end, endOrientation: endOrientation, endPosition: endPosition, reach: reach, samples: m_strikeSamples, spanEnd: spanEnd,
            spanStart: spanStart, start: start, startOrientation: startOrientation, startPosition: startPosition, steps: steps, strike: strike);

        var box = FixedAabb.Empty;

        for (var index = 0; (index < m_strikeSamples.Count); index++) {
            box = box.Enclose(other: FixedAabb.Around(center: m_strikeSamples.Centres[index], radius: (radius + tolerance)));
        }

        var hits = m_strikeHits.AsSpan(length: m_strikeGrid!.Query(box: in box, destination: m_strikeHits), start: 0);

        // The grid answers cells in key order: the struck bodies are taken in slot order, a departed body after a live
        // one of its slot.
        hits.Sort();
        foreach (var candidate in hits) {
            var target = m_strikeTargets[candidate];

            if ((target.Slot == striker) || (target.Slot == striking) || body.Strike.HasMet(body: target.Slot)) { continue; }

            var volumes = ((target.Departed is { } departed) ? departed.Volumes : m_entries[target.Slot].Body!.ScaledColliderVolumes());
            var samples = m_strikeSamples;

            SampleTarget(samples: samples, target: in target);
            // The struck body's turn carries the strike's path in its frame: bend it by the turn at the distance the
            // samples stand from the body and the speed they move at in its frame.
            var targetTurn = Product(left: TurnBound(from: target.StartOrientation, to: target.EndOrientation), right: share.Value);
            var pairBend = strikerBend;

            if (targetTurn != 0L) {
                var (distance, motion) = RelativeReach(samples: samples);
                var targetBend = Sum(
                    left: Product(left: Product(left: targetTurn, right: targetTurn), right: distance),
                    right: Product(left: (2L << FixedQ4816.FractionBitCount), right: Product(left: targetTurn, right: motion))
                );

                pairBend = Sum(left: strikerBend, right: targetBend);

                var pairSteps = SubSteps(bend: pairBend, tolerance: tolerance.Value);

                if (pairSteps > steps) {
                    samples = m_strikePairSamples;
                    SampleStriker(end: end, endOrientation: endOrientation, endPosition: endPosition, reach: reach, samples: samples, spanEnd: spanEnd,
                        spanStart: spanStart, start: start, startOrientation: startOrientation, startPosition: startPosition, steps: pairSteps, strike: strike);
                    SampleTarget(samples: samples, target: in target);
                }
            }
            // A pair whose bend the most sub-steps cannot hold to the tolerance is searched at the cap, and counted.
            if (!WithinTolerance(bend: pairBend, steps: MaxSubSteps, tolerance: tolerance.Value)) { FixedStaticContactWork.Process.CountStrikeCapped(); }
            if (!FixedStrikeContact.TryFirstContact(
                centres: samples.Centres.AsSpan(length: samples.Count, start: 0),
                meeting: out var meeting,
                orientations: samples.Orientations.AsSpan(length: samples.Count, start: 0),
                positions: samples.Positions.AsSpan(length: samples.Count, start: 0),
                radius: radius,
                step: out var step,
                times: samples.Times.AsSpan(length: samples.Count, start: 0),
                volumes: volumes
            )) {
                continue;
            }

            var relative = ((samples.Centres[(step + 1)] - samples.Centres[step]) - (samples.Positions[(step + 1)] - samples.Positions[step]));

            m_strikeWitnesses.Add(item: new WorldStrikeWitness(
                Body: striker,
                Bearing: meeting.Bearing,
                Fraction: meeting.Fraction,
                Normal: meeting.Normal,
                Point: meeting.Point,
                RelativeVelocity: PerSecond(displacement: relative, share: (samples.Times[(step + 1)] - samples.Times[step]), stepTicks: stepTicks),
                Strike: strike.Name,
                Struck: target.Slot,
                Striker: striking,
                Tick: tick
            ));
            body.NoteStrikeMet(body: target.Slot);
        }
    }
    // Samples the striker's centre at steps + 1 instants evenly over the searched span: the strike's clock at whole
    // engine ticks across [start, end], and the striker's pose moving straight and turning steadily through the tick.
    private static void SampleStriker(FixedStrike strike, FixedQ4816 reach, long start, long end, FixedQ4816 spanStart, FixedQ4816 spanEnd,
        FixedVector3 startPosition, FixedQuaternion startOrientation, FixedVector3 endPosition, FixedQuaternion endOrientation, int steps, StrikeSamples samples) {
        var share = (spanEnd - spanStart);

        for (var index = 0; (index <= steps); index++) {
            var time = ((index == steps) ? spanEnd : FixedQ4816.FromRawBits(value: (spanStart.Value + (long)((((Int128)share.Value) * index) / steps))));
            var elapsed = ((index == steps) ? end : (start + (long)((((Int128)(end - start)) * index) / steps)));
            var (position, orientation) = PoseAt(endOrientation: endOrientation, endPosition: endPosition, startOrientation: startOrientation, startPosition: startPosition, time: time);

            samples.Times[index] = time;
            samples.Centres[index] = FixedStrike.Place(centre: strike.Centre(elapsedTicks: elapsed), orientation: orientation, position: position, reach: reach);
        }
        samples.Count = (steps + 1);
    }
    // Samples the struck body's pose at the instants the striker's samples hold.
    private static void SampleTarget(StrikeSamples samples, in StrikeTarget target) {
        for (var index = 0; (index < samples.Count); index++) {
            var (position, orientation) = PoseAt(endOrientation: target.EndOrientation, endPosition: target.EndPosition, startOrientation: target.StartOrientation,
                startPosition: target.StartPosition, time: samples.Times[index]);

            samples.Positions[index] = position;
            samples.Orientations[index] = orientation;
        }
    }
    // How far the strike's samples stand from the struck body at most, and how fast they move in its frame across the
    // span at most: the lever and the speed its turn bends the relative path by.
    private static (long Distance, long Motion) RelativeReach(StrikeSamples samples) {
        var distance = 0L;
        var motion = 0L;
        var previous = FixedVector3.Zero;

        for (var index = 0; (index < samples.Count); index++) {
            var local = samples.Orientations[index].RotateInverse(vector: (samples.Centres[index] - samples.Positions[index]));

            distance = Math.Max(val1: distance, val2: Norm(vector: local));
            if (index > 0) { motion = Math.Max(val1: motion, val2: Norm(vector: (local - previous))); }
            previous = local;
        }
        return (distance, (long)Int128.Min(x: (((Int128)motion) * Math.Max(val1: 1, val2: (samples.Count - 1))), y: long.MaxValue));
    }
    private static (FixedVector3 Position, FixedQuaternion Orientation) PoseAt(FixedVector3 startPosition, FixedQuaternion startOrientation, FixedVector3 endPosition,
        FixedQuaternion endOrientation, FixedQ4816 time) => (
            (startPosition + ((endPosition - startPosition) * time)),
            ((startOrientation == endOrientation) ? endOrientation : FixedQuaternion.Slerp(amount: time, from: startOrientation, to: endOrientation))
        );
    // The bounds' arithmetic (FixedDirectedRounding's saturating ceilings), named as the chord bounds read it.
    private static long Norm(FixedVector3 vector) => FixedDirectedRounding.SaturatingCeilingMagnitude(vector: vector);
    private static long Product(long left, long right) => FixedDirectedRounding.SaturatingCeilingProduct(a: left, b: right);
    private static long Sum(long left, long right) => left.AddSaturating(right: right);
    // The least sub-step count whose chord bound bend/(8n²) is within the tolerance, at most MaxSubSteps.
    private static int SubSteps(long bend, long tolerance) {
        for (var steps = 1; (steps < MaxSubSteps); steps++) {
            if (WithinTolerance(bend: bend, steps: steps, tolerance: tolerance)) { return steps; }
        }
        return MaxSubSteps;
    }
    private static bool WithinTolerance(long bend, int steps, long tolerance) => (((Int128)bend) <= ((((Int128)tolerance) * 8) * (steps * steps)));
    // A bound on the angle, in radians, between two orientations: the angle θ of their difference satisfies
    // |q₁ − q₀| = 2·sin(θ/4) with q₀'s sign chosen nearer q₁, and sin x ≥ 2x/π on [0, π/2], so θ ≤ π·|q₁ − q₀|.
    private static long TurnBound(FixedQuaternion from, FixedQuaternion to) {
        if (from == to) { return 0L; }

        var near = ((FixedQuaternion.Dot(left: from, right: to) < FixedQ4816.Zero) ? new FixedQuaternion(W: -from.W, X: -from.X, Y: -from.Y, Z: -from.Z) : from);
        var length = (FixedDirectedRounding.TryCeilingMagnitude(result: out var xyz, x: (to.X - near.X).Value, y: (to.Y - near.Y).Value, z: (to.Z - near.Z).Value) &&
            FixedDirectedRounding.TryCeilingMagnitude(result: out var all, x: xyz, y: (to.W - near.W).Value))
            ? all
            : long.MaxValue;

        return Product(left: (FixedQ4816.Pi.Value + 1L), right: length);
    }

    /// <summary>Returns the identity a strike names a body by as its owner: its slot and the generation of the occupant
    /// standing in it now.</summary>
    /// <param name="index">The body's population index.</param>
    /// <returns>The body's identity; none when no body stands in the slot.</returns>
    internal WorldStrikeOwner StrikeOwnerOf(int index) => (((((uint)index) < ((uint)m_entries.Length)) && m_entries[index] is { Active: true, Body: not null })
        ? new WorldStrikeOwner(generation: m_entries[index].Admission.Generation, index: index)
        : default);
    // Whether a strike's owner still stands: the occupant of its slot is the one, by generation, that threw.
    private bool OwnerStands(WorldStrikeOwner owner) =>
        (owner.IsSome && (owner.Index < m_entries.Length) && m_entries[owner.Index] is { Active: true, Body: not null } entry && (entry.Admission.Generation == owner.Generation));

    /// <summary>Keeps where a body entered the population while the strike stage is open, as the start of its path
    /// over the tick. The entry's activation and body doors are the callers.</summary>
    /// <param name="index">The body's population index.</param>
    private void NoteStrikeArrival(int index) {
        if (m_strikeStageOpen && (index < m_strikeStarts.Length) && (m_entries[index] is { Active: true, Body: { } body })) {
            KeepStrikeStart(index: index, body: body);
        }
    }
    /// <summary>Keeps the path a body took over the tick when it leaves the population while the strike stage is open,
    /// so the strikes still meet it there. The entry's activation and body doors are the callers, while the slot still
    /// holds the body.</summary>
    /// <param name="index">The body's population index.</param>
    /// <param name="body">The leaving body.</param>
    private void NoteStrikeDeparture(int index, WorldBody body) {
        if (!m_strikeStageOpen || (index >= m_strikeStarted.Length) || (m_strikeStarted[index] != m_strikeMark) || (body.Collider is null)) { return; }

        var start = m_strikeStarts[index];

        m_strikeDepartures.Add(item: new StrikeDeparture(
            BroadphaseRadius: body.BroadphaseRadius,
            EndOrientation: body.FixedOrientation,
            EndPosition: body.FixedPosition,
            Slot: index,
            StartOrientation: start.Orientation,
            StartPosition: start.Position,
            Volumes: body.ScaledColliderVolumes().ToArray()
        ));
        m_strikeStarted[index] = 0;
    }
    private void KeepStrikeStart(int index, WorldBody body) {
        m_strikeStarts[index] = new StrikeStart(Orientation: body.FixedOrientation, Position: body.FixedPosition, Strike: body.Strike, Velocity: body.RigidVelocity);
        m_strikeStarted[index] = m_strikeMark;
    }

    // A path sphere's radius carries the roundings of its middle and length.
    private static readonly FixedQ4816 PathSlack = FixedQ4816.FromRawBits(value: 4L);
    private static readonly FixedQ4816 Half = FixedQ4816.FromRawBits(value: (FixedQ4816.One.Value >> 1));
    // The least tolerance a sub-step count is chosen for, so a tiny sphere does not ask for the cap on every tick.
    private static readonly FixedQ4816 MinimumTolerance = FixedQ4816.FromRawBits(value: 16L);

    // Where a body stood as the tick began: kept by BeginStrikes or its arrival, or its pose now when neither ran.
    private (FixedVector3 Position, FixedQuaternion Orientation) StrikeStartPose(int index, WorldBody body) => ((m_strikeStarted[index] == m_strikeMark)
        ? (m_strikeStarts[index].Position, m_strikeStarts[index].Orientation)
        : (body.FixedPosition, body.FixedOrientation));
    // How far a velocity carries over a tick of stepTicks engine ticks, lane by lane (FixedTickConversion.ShareOfStep).
    private static FixedVector3 Travel(FixedVector3 velocity, ulong stepTicks) => new(
        X: FixedTickConversion.ShareOfStep(perSecond: velocity.X, stepTicks: stepTicks),
        Y: FixedTickConversion.ShareOfStep(perSecond: velocity.Y, stepTicks: stepTicks),
        Z: FixedTickConversion.ShareOfStep(perSecond: velocity.Z, stepTicks: stepTicks)
    );
    // A displacement over a share of a tick as a velocity, each lane's exact quotient truncated toward zero.
    private static FixedVector3 PerSecond(FixedVector3 displacement, FixedQ4816 share, ulong stepTicks) {
        var duration = ((((Int128)share.Value) * stepTicks));

        return ((duration <= 0)
            ? FixedVector3.Zero
            : new FixedVector3(
                X: Lane(duration: duration, raw: displacement.X.Value),
                Y: Lane(duration: duration, raw: displacement.Y.Value),
                Z: Lane(duration: duration, raw: displacement.Z.Value)
            ));

        static FixedQ4816 Lane(long raw, Int128 duration) =>
            FixedQ4816.FromRawBits(value: ((long)Int128.Clamp(value: (((((Int128)raw) * FixedTickConversion.TicksPerSecond) << FixedQ4816.FractionBitCount) / duration), min: long.MinValue, max: long.MaxValue)));
    }
}
