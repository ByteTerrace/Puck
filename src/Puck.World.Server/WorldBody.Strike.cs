using System.Collections.Immutable;
using System.Numerics;
using Puck.Maths;
using Puck.Networking;
using Puck.Physics;
using Puck.Physics.Motion;

namespace Puck.World.Server;

/// <summary>The body a strike's meetings name as their striker in place of the body holding it (a flight's thrower): a
/// population slot and the generation of the occupant that stood in it when it threw. A slot is reused by later
/// occupants, each under a higher generation (<see cref="Protocol.WorldAdmissionFacts.Generation"/>), so the pair names one body
/// for as long as it stands and none after it leaves; <see cref="WorldPopulation"/>'s strike stage reads it only while
/// that occupant still stands. The default names no body.</summary>
public readonly record struct WorldStrikeOwner {
    private readonly int m_indexPlusOne;

    /// <summary>Initializes a new instance of the <see cref="WorldStrikeOwner"/> struct.</summary>
    /// <param name="index">The owner's population index, nonnegative.</param>
    /// <param name="generation">The generation of the occupant of that slot, nonnegative.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> or <paramref name="generation"/> is
    /// negative.</exception>
    public WorldStrikeOwner(int index, int generation) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: index);
        ArgumentOutOfRangeException.ThrowIfNegative(value: generation);
        m_indexPlusOne = checked(index + 1);
        Generation = generation;
    }

    /// <summary>Gets the owner's population index, or -1 for none.</summary>
    public int Index => (m_indexPlusOne - 1);
    /// <summary>Gets the generation of the slot's occupant that owns the strike; 0 for none.</summary>
    public int Generation { get; }
    /// <summary>Gets whether the strike has an owner.</summary>
    public bool IsSome => (m_indexPlusOne != 0);
}

/// <summary>The strike a body holds: what it reaches with (<see cref="FixedStrike"/>), its serial, how far into it the
/// body's own clock stood where its latest step began and where it ended, and the bodies it has met, each met once. It
/// rides the body's motion section (<see cref="BodyMotionSection.Strike"/>), so a checkpoint, a replay and a refused
/// step's rewind carry it.</summary>
/// <remarks>
/// <para>The body's own step writes the clock and starts a strike; the population's strike stage
/// (<see cref="WorldPopulation.ResolveStrikes"/>) is the one writer of the met set, and its one reader. A crossing to
/// another world ends the strike.</para>
/// <para>The serial counts the strikes the body has started, so one strike is named by its striker and serial alone;
/// it outlives the strike, so the next one counts on from it. A client's prediction of its own body runs the step and
/// not the stage, so it compares the strike without its met set
/// (<see cref="BodyMotionSection.Predicted(in BodyMotionSection)"/>).</para>
/// <para>The clock is signed: a strike an action starts inside a step, at its press's judged time, stood at a negative
/// time where that step began (<see cref="PreviousTicks"/> below zero), so the stage searches only the part of the step
/// after the press; a press judged in an earlier tick than the one that took it starts the strike that much earlier,
/// and the stage searches what is left of it from this step on.</para>
/// <para>The met set is a bitset over population slots, one bit a body, as long as the highest slot met needs and no
/// longer, so a strike meets every body in its reach however many there are. It is immutable: a meeting copies it.</para>
/// <para>A rigid body's strike is its flight (<see cref="FixedWorldRigid.Flight"/>): it holds one from the throw or the
/// tick it first moves past its flight speed to the tick it moves no faster, and its <see cref="Owner"/> is the body
/// that threw it, by slot and generation.</para>
/// </remarks>
public readonly struct WorldBodyStrike : IEquatable<WorldBodyStrike> {
    private readonly ImmutableArray<ulong> m_met;
    private readonly WorldStrikeOwner m_owner;

    /// <summary>Initializes a new instance of the <see cref="WorldBodyStrike"/> struct.</summary>
    /// <param name="strike">The strike, or <see langword="null"/> for none.</param>
    /// <param name="previousTicks">The body's engine ticks since the strike started, where its latest step began.</param>
    /// <param name="elapsedTicks">The body's engine ticks since the strike started, where its latest step ended, at
    /// least <paramref name="previousTicks"/>.</param>
    /// <param name="met">The met set's words, its last word nonzero; default or empty for none met.</param>
    /// <param name="serial">The count of strikes the body has started, this one included.</param>
    /// <param name="owner">The body a meeting names as its striker in place of this one (a flight's thrower), or none
    /// for this body itself.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="elapsedTicks"/> is below
    /// <paramref name="previousTicks"/>.</exception>
    public WorldBodyStrike(FixedStrike? strike, long previousTicks, long elapsedTicks, ImmutableArray<ulong> met, ulong serial, WorldStrikeOwner owner = default) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: elapsedTicks, other: previousTicks);

        Strike = strike;
        PreviousTicks = previousTicks;
        ElapsedTicks = elapsedTicks;
        m_met = met;
        Serial = serial;
        m_owner = owner;
    }

    /// <summary>Gets the strike, or <see langword="null"/> when the body holds none.</summary>
    public FixedStrike? Strike { get; }
    /// <summary>Gets the count of strikes the body has started: the serial of the strike it holds, or of its last one
    /// when it holds none.</summary>
    public ulong Serial { get; }
    /// <summary>Gets the body a meeting names as its striker in place of the body holding the strike (the body that threw
    /// a flying one), while it still stands; none for the holder itself.</summary>
    public WorldStrikeOwner Owner => m_owner;
    /// <summary>Gets the body's engine ticks since the strike started, where its latest step began: negative for a
    /// strike that started inside that step.</summary>
    public long PreviousTicks { get; }
    /// <summary>Gets the body's engine ticks since the strike started, where its latest step ended.</summary>
    public long ElapsedTicks { get; }
    /// <summary>Gets the met set's words: bit <c>i % 64</c> of word <c>i / 64</c> marks body <c>i</c> met.</summary>
    public ReadOnlySpan<ulong> MetWords => (m_met.IsDefault ? [] : m_met.AsSpan());
    /// <summary>Gets whether the body holds a strike.</summary>
    public bool IsActive => (Strike is not null);
    /// <summary>Gets how many bodies the strike has met.</summary>
    public int MetCount {
        get {
            var count = 0;

            foreach (var word in MetWords) { count += BitOperations.PopCount(value: word); }
            return count;
        }
    }

    /// <summary>Returns whether the strike has met a body.</summary>
    /// <param name="body">The body's population index.</param>
    /// <returns><see langword="true"/> when the met set holds it.</returns>
    public bool HasMet(int body) => ((body >= 0) && ((body >> 6) < MetWords.Length) && ((MetWords[(body >> 6)] & (1UL << (body & 63))) != 0UL));
    /// <summary>Returns the strike one step of the body's own clock later: ended (<see cref="Ended"/>) once the step
    /// begins at or past the window's close, so the stage that read the closing step has met what it met.</summary>
    /// <param name="stepTicks">The body's engine ticks this step.</param>
    /// <returns>The advanced strike.</returns>
    public WorldBodyStrike Advance(ulong stepTicks) => ((Strike is not { } strike) || (ElapsedTicks < 0L) || (((ulong)ElapsedTicks) >= strike.EndTicks))
        ? Ended()
        : new(elapsedTicks: ElapsedTicks.AddSaturating(right: ((stepTicks > long.MaxValue) ? long.MaxValue : (long)stepTicks)), met: m_met, owner: Owner, previousTicks: ElapsedTicks, serial: Serial, strike: strike);
    /// <summary>Returns no strike, keeping the serial so the body's next strike counts on from this one.</summary>
    /// <returns>The ended strike.</returns>
    public WorldBodyStrike Ended() => new(elapsedTicks: 0L, met: default, previousTicks: 0L, serial: Serial, strike: null);
    /// <summary>Returns the next strike the body starts: <paramref name="strike"/> afresh, nothing met, with the next
    /// serial.</summary>
    /// <param name="strike">The strike.</param>
    /// <param name="previousTicks">The body's engine ticks since the strike started, where the step that starts it began.</param>
    /// <param name="elapsedTicks">The body's engine ticks since the strike started, where that step ended.</param>
    /// <param name="owner">The body its meetings name as their striker (a flight's thrower), or none for the body holding
    /// it.</param>
    /// <returns>The started strike.</returns>
    public WorldBodyStrike Next(FixedStrike strike, long previousTicks, long elapsedTicks, WorldStrikeOwner owner = default) =>
        new(elapsedTicks: elapsedTicks, met: default, owner: owner, previousTicks: previousTicks, serial: (Serial + 1UL), strike: strike);
    /// <summary>Returns the strike as a client's prediction compares it: without its met set, which only the strike
    /// stage reads and writes, and a prediction runs no strike stage.</summary>
    /// <returns>The strike without its met set; this one when it has met nothing.</returns>
    public WorldBodyStrike WithoutMet() => (MetWords.IsEmpty ? this : new(elapsedTicks: ElapsedTicks, met: default, owner: Owner, previousTicks: PreviousTicks, serial: Serial, strike: Strike));
    /// <summary>Returns the strike with one more body met.</summary>
    /// <param name="body">The body's population index, nonnegative.</param>
    /// <returns>The strike; this one when its met set already holds the body.</returns>
    public WorldBodyStrike WithMet(int body) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: body);
        if (HasMet(body: body)) { return this; }

        var met = new ulong[Math.Max(val1: MetWords.Length, val2: ((body >> 6) + 1))];

        MetWords.CopyTo(destination: met);
        met[(body >> 6)] |= (1UL << (body & 63));
        return new(elapsedTicks: ElapsedTicks, met: ImmutableArray.Create(items: met), owner: Owner, previousTicks: PreviousTicks, serial: Serial, strike: Strike);
    }

    /// <inheritdoc/>
    public bool Equals(WorldBodyStrike other) =>
        (Nullable.Equals(n1: Strike, n2: other.Strike) && (Serial == other.Serial) && (PreviousTicks == other.PreviousTicks) && (ElapsedTicks == other.ElapsedTicks) &&
            (m_owner == other.m_owner) && MetWords.SequenceEqual(other: other.MetWords));
    /// <inheritdoc/>
    public override bool Equals(object? obj) => ((obj is WorldBodyStrike other) && Equals(other: other));
    /// <inheritdoc/>
    public override int GetHashCode() {
        var hash = new HashCode();

        hash.Add(value: Strike);
        hash.Add(value: Serial);
        hash.Add(value: PreviousTicks);
        hash.Add(value: ElapsedTicks);
        hash.Add(value: m_owner);
        foreach (var word in MetWords) { hash.Add(value: word); }
        return hash.ToHashCode();
    }
    /// <summary>Returns whether two strikes are equal.</summary>
    /// <param name="left">The first strike.</param>
    /// <param name="right">The second strike.</param>
    /// <returns><see langword="true"/> when they hold the same strike, serial, clock and met set.</returns>
    public static bool operator ==(WorldBodyStrike left, WorldBodyStrike right) => left.Equals(other: right);
    /// <summary>Returns whether two strikes differ.</summary>
    /// <param name="left">The first strike.</param>
    /// <param name="right">The second strike.</param>
    /// <returns><see langword="true"/> when they differ.</returns>
    public static bool operator !=(WorldBodyStrike left, WorldBodyStrike right) => !left.Equals(other: right);

    // The most words a met set holds: one bit for every body index a world can name.
    private const int MaxMetWords = (WorldBodiesLimits.IndexLimit / 64);

    internal static void Write(WireWriter writer, in WorldBodyStrike value) {
        writer.WriteUInt64(value: value.Serial);
        writer.WriteBoolean(value: value.IsActive);
        if (value.Strike is not { } strike) { return; }

        writer.WriteString(value: strike.Name);
        writer.WriteFixed(value: strike.Radius);
        writer.WriteFixedVector(value: strike.From);
        writer.WriteFixedVector(value: strike.To);
        writer.WriteFixedVector(value: strike.Arc);
        writer.WriteFixed(value: strike.Yaw);
        writer.WriteByte(value: ((byte)strike.Curve));
        writer.WriteUInt64(value: strike.StartupTicks);
        writer.WriteUInt64(value: strike.ActiveTicks);
        writer.WriteInt64(value: value.PreviousTicks);
        writer.WriteInt64(value: value.ElapsedTicks);
        writer.WriteInt32(value: value.Owner.Index);
        writer.WriteInt32(value: value.Owner.Generation);
        writer.WriteInt32(value: value.MetWords.Length);
        foreach (var word in value.MetWords) { writer.WriteUInt64(value: word); }
    }
    // The bytes Write writes: the serial and the active flag, then an active strike's name, lanes, curve, clocks, owner and
    // met set.
    internal static int Size(in WorldBodyStrike value) => (sizeof(ulong) + ((value.Strike is { } strike)
        ? (1 + WireRecordSupport.StringSize(value: strike.Name) + (2 * sizeof(long)) + (3 * Vector) + 1 + (4 * sizeof(ulong)) + (3 * sizeof(int)) + (value.MetWords.Length * sizeof(ulong)))
        : 1));
    private const int Vector = (3 * sizeof(long));

    internal static WorldBodyStrike Read(ref WireReader reader) {
        var serial = reader.ReadUInt64();

        if (!reader.ReadBoolean()) { return new(elapsedTicks: 0L, met: default, previousTicks: 0L, serial: serial, strike: null); }

        var name = reader.ReadString(field: "strike name");
        var radius = reader.ReadFixed();
        var from = reader.ReadFixedVector();
        var to = reader.ReadFixedVector();
        var arc = reader.ReadFixedVector();
        var yaw = reader.ReadFixed();
        var curve = ((BodyMotionCurve)reader.ReadByte());
        var startup = reader.ReadUInt64();
        var active = reader.ReadUInt64();
        var previous = reader.ReadInt64();
        var elapsed = reader.ReadInt64();
        var owner = reader.ReadInt32();
        var ownerGeneration = reader.ReadInt32();
        var count = reader.ReadInt32();

        // An owner is a slot and a generation, or none: -1 at generation 0, the one form an unowned strike writes.
        if ((count < 0) || (count > MaxMetWords) || !Enum.IsDefined(value: curve) || (active == 0UL) || (radius <= FixedQ4816.Zero) ||
            (startup > (ulong.MaxValue - active)) || (elapsed < previous) || (owner < -1) || (owner >= WorldBodiesLimits.IndexLimit) ||
            (ownerGeneration < 0) || ((owner == -1) && (ownerGeneration != 0))) {
            reader.Fail(detail: "invalid strike continuation", refusal: WireRefusal.PayloadMalformed);
            return default;
        }

        var met = new ulong[count];

        for (var index = 0; (index < count); index++) {
            met[index] = reader.ReadUInt64();
        }
        if ((count != 0) && (met[^1] == 0UL)) {
            reader.Fail(detail: "invalid strike met set", refusal: WireRefusal.PayloadMalformed);
            return default;
        }
        return new(
            elapsedTicks: elapsed,
            met: ImmutableArray.Create(items: met),
            owner: ((owner < 0) ? default : new WorldStrikeOwner(generation: ownerGeneration, index: owner)),
            previousTicks: previous,
            serial: serial,
            strike: new FixedStrike(ActiveTicks: active, Arc: arc, Curve: curve, From: from, Name: name, Radius: radius, StartupTicks: startup, To: to, Yaw: yaw)
        );
    }
}

public sealed partial class WorldBody {

    /// <summary>Gets the strike the body holds.</summary>
    public ref readonly WorldBodyStrike Strike => ref MotionEdit.Strike;
    /// <summary>Gets the factor the body's strikes scale by: its reach, as a timed move's travel scales.</summary>
    public FixedQ4816 StrikeReach => MotionFactor(m_tuning.Factors.Reach);

    // A strike effect starts the strike afresh, nothing met and under the next serial, replacing the one the body held:
    // it starts `lead` engine ticks into the step (its firing's judged time), so the step ends that much short of a whole
    // step into it, or, for a press judged before the step began (a negative lead), that much past it.
    private void StartStrike(FixedStrike strike, ulong stepTicks, long lead) {
        var step = ((stepTicks > (long.MaxValue / 2)) ? (long.MaxValue / 2) : (long)stepTicks);
        var started = Math.Min(val1: lead, val2: step);

        MotionEdit.Strike = Motion.Strike.Next(elapsedTicks: (step - started), previousTicks: -started, strike: strike);
    }
    // Runs at the top of the body's program, before its triggers, so a strike started this step counts from its start.
    // A flight holds its clock: its window never closes, and the stage searches it over the whole tick.
    private void AdvanceStrike(ulong stepTicks) {
        if (Motion.Strike.IsActive && !IsRigid) { MotionEdit.Strike = Motion.Strike.Advance(stepTicks: stepTicks); }
    }
    /// <summary>Gets whether the body is a rigid body flying past its flight speed, its strike its flight.</summary>
    internal bool IsFlying => (IsRigid && Motion.Strike.IsActive);
    // Whether a rigid body authoring a flight moves past its flight speed, and what it flies with.
    private bool FliesPast(out FixedStrike flight) {
        if ((m_rigid is { Flight: { } authored } rigid) && (Motion.CarriedBy < 0) && (Motion.RigidVelocity.Length > rigid.FlightSpeed)) {
            flight = authored;
            return true;
        }

        flight = default;
        return false;
    }
    /// <summary>Settles a rigid body's flight as a tick begins, from the velocity it enters the tick with: a body moving
    /// past its flight speed holds its flight, starting one nothing threw if it holds none, and a body moving no faster
    /// ends the one it holds. The strike stage's opening is the one caller.</summary>
    internal void SettleFlight() {
        if (!IsRigid) { return; }
        if (!FliesPast(flight: out var flight)) {
            if (Motion.Strike.IsActive) { MotionEdit.Strike = Motion.Strike.Ended(); }
        } else if (!Motion.Strike.IsActive) {
            MotionEdit.Strike = Motion.Strike.Next(elapsedTicks: 0L, previousTicks: 0L, strike: flight);
        }
    }
    // Starts a rigid body's flight afresh, nothing met and under the next serial, as a throw leaves it moving past its
    // flight speed: the thrower is the flight's striker and is never met by it while it stands. The two doors that set
    // a rigid body's velocity by a throw (TryApplyRigidImpulse and EndCarry's release) are the callers, after the
    // velocity is set.
    private void LaunchFlight(WorldStrikeOwner thrower) {
        if (FliesPast(flight: out var flight)) {
            MotionEdit.Strike = Motion.Strike.Next(elapsedTicks: 0L, owner: thrower, previousTicks: 0L, strike: flight);
        }
    }
    /// <summary>Returns where a flight's straight path over a tick ends against static geometry: the body's static
    /// contact volumes swept from <paramref name="start"/> toward <paramref name="start"/> + <paramref name="travel"/>
    /// through its contact field, which stops them at a wall or slides them along it. It is a probe, as
    /// <see cref="IsPenetratingStaticGeometry"/> is: it names no body, so the field answers from its static geometry
    /// alone, never another body's, and moves nothing; a body the flight meets therefore does not cut its path short.
    /// A sweep that proves nothing either way (a refusal), or an end the fixed-point carrier cannot hold, holds the
    /// flight where it began, as the sweep holds a step it cannot represent. The strike stage is the one caller.</summary>
    /// <param name="start">The body's root as the tick began, in world units.</param>
    /// <param name="orientation">The body's orientation as the tick began, held along the path.</param>
    /// <param name="travel">The displacement its velocity carries it over the tick, in world units.</param>
    /// <param name="velocity">The velocity it entered the tick with, in world units a second.</param>
    /// <returns>The root where the path ends.</returns>
    internal FixedVector3 FlightPathEnd(FixedVector3 start, FixedQuaternion orientation, FixedVector3 travel, FixedVector3 velocity) {
        if (!FixedVector3.TryAdd(left: start, right: travel, sum: out var end)) { return start; }
        if ((m_contactField is not { } field) || (m_collider is null)) { return end; }

        var resolution = field.ResolveSweep(
            orientation: in orientation,
            position: ref end,
            previousPosition: in start,
            scratch: ContactScratch,
            up: FixedVector3.UnitY,
            velocity: ref velocity,
            volumes: StaticContactVolumes()
        );

        return ((resolution.Refusal == ContactRefusal.None) ? end : start);
    }
    // The body.where fragment: the strike, its clock, what it met and its predicted sweep's box from this pose over what is
    // left of its window, sampled in eighths of the window.
    private string DescribeStrike() {
        if (Motion.Strike.Strike is not { } strike) { return string.Empty; }
        if (IsRigid) {
            return string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $" flight={strike.Name} serial={Motion.Strike.Serial} thrower={Motion.Strike.Owner.Index}@{Motion.Strike.Owner.Generation} met=[{string.Join(separator: ',', values: MetBodies())}]");
        }

        var elapsed = Math.Max(val1: 0L, val2: Motion.Strike.ElapsedTicks);
        var horizon = (strike.EndTicks - Math.Min(val1: ((ulong)elapsed), val2: strike.EndTicks));
        var step = Math.Max(val1: 1UL, val2: ((strike.ActiveTicks + 7UL) / 8UL));
        Span<FixedStrikeCapsule> capsules = stackalloc FixedStrikeCapsule[FixedStrike.SweepCapacity(horizonTicks: horizon, stepTicks: step)];
        var written = strike.Sweep(bounds: out var bounds, capsules: capsules, elapsedTicks: elapsed, horizonTicks: horizon,
            orientation: PoseSection.Orientation, position: PoseSection.Position, reach: StrikeReach, stepTicks: step);
        var sweep = ((written == 0)
            ? "none"
            : string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $"{new VectorText(decimals: 2, padded: false, value: bounds.Minimum.ToVector3())}..{new VectorText(decimals: 2, padded: false, value: bounds.Maximum.ToVector3())}"));
        return string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
            handler: $" strike={strike.Name} serial={Motion.Strike.Serial} at={((double)FixedTickConversion.SecondsOf(ratePerSecond: FixedTickConversion.TicksPerSecond, ticks: ((ulong)elapsed))):0.###}s met=[{string.Join(separator: ',', values: MetBodies())}] sweep={sweep}");
    }
    private List<int> MetBodies() {
        var met = new List<int>();

        for (var word = 0; (word < Motion.Strike.MetWords.Length); word++) {
            for (var bits = Motion.Strike.MetWords[word]; (bits != 0UL); bits &= (bits - 1UL)) { met.Add(item: ((word << 6) + BitOperations.TrailingZeroCount(value: bits))); }
        }
        return met;
    }
    /// <summary>Records that the body's strike met another body. The population's strike stage is the one caller.</summary>
    /// <param name="body">The met body's population index.</param>
    internal void NoteStrikeMet(int body) => MotionEdit.Strike = Motion.Strike.WithMet(body: body);
}
