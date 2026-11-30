using System.Numerics;
using Puck.Maths;
using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World.Client;

/// <summary>What a play in pieces does with one slot of a form (<see cref="WorldFormPieces"/>).</summary>
public enum WorldFormPieceRole : byte {
    /// <summary>The play leaves the slot alone: the pool draws it where the form puts it.</summary>
    Still,
    /// <summary>The slot is a piece: it rides the piece above it until its layer comes due, then flies on its own (shed) or
    /// flies in and rides from the moment it locks (assembled).</summary>
    Flies,
    /// <summary>The slot moves with the piece above it, as part of it, and never flies on its own.</summary>
    Rides,
    /// <summary>The slot is drawn nowhere for the whole play, from its first frame and with no motes.</summary>
    Hidden,
}

/// <summary>
/// A form, or some of its pieces, shed or assembled piece by piece (<see cref="WorldFormEffect.Pieces"/>): each slot plays
/// its <see cref="WorldFormPieceRole"/>, so a flying piece carries a band of its own over itself and the rest of the form is
/// the body the pieces leave or arrive on.
/// <para>
/// Pieces hang in a tree (each slot's parent is the nearest piece above it, or none) and come off in layers: a shed starts
/// layer 0 first and each later layer <see cref="WorldFormEffect.PieceLayerSeconds"/> after it, an assembly lands the
/// highest layer first. A piece rides its parent until it launches, so a later layer leaves still riding an earlier one and
/// separates in flight; an assembling piece flies to where its parent stands this frame, wherever that is, and rides it
/// once it locks, so assembly is the shed played backwards. A slot that rides takes the pose
/// <c>parentNow · parentForm⁻¹ · slotForm</c>: the form's own pose of the slot carried by however far the play has moved
/// its parent off the form's.
/// </para>
/// <para>
/// Shedding launches each piece, after its start, from the pose it is drawn at, with its parent's velocity when its parent
/// is already flying and a seeded impulse of its own (out from the body's root, leaning up by the effect's lift, spread by
/// the stream) and a seeded tumble, then steps it under gravity, sweeping a sphere about its centre through the world's real
/// contact field (<see cref="WorldQueryField.SphereCast"/>) so it strikes and bounces off floors and walls, keeping the
/// effect's share of its speed; its band dissolves it once it has flown <see cref="WorldFormEffect.PieceSeconds"/>, and
/// whatever rides it dissolves with it. Assembling starts each piece at a seeded point the effect's reach out from its
/// place, turned by a seeded twist, and flies it in along an arc, overshooting and settling as it locks
/// (<see cref="WorldFormEffects.LockIn"/>, the turn along <see cref="VectorFunctions.Arc"/>); its band builds it while it
/// flies.
/// </para>
/// <para>
/// The pieces write their slots after the stamp pool has packed them, so they are the last writer of the frame. Each frame
/// reads the form's own pose of a slot as whatever the pool last wrote there, telling the pool's write from the play's own by
/// the exact transform the play wrote, so a pose the pool held still is never carried twice. Presentation only: every draw
/// is a <see cref="Pcg32XshRr"/> stream of the effect's seed, one stream a piece.
/// </para>
/// </summary>
public sealed class WorldFormPieces {
    // The longest step a piece takes in one frame, seconds: a frame that hitches past it slows the flight rather than
    // tunnelling through a wall.
    private const float LongestStep = (1f / 30f);
    // The speed under which a piece that struck a surface comes to rest, metres a second.
    private const float RestSpeed = 0.25f;

    private readonly WorldFormEffect m_effect;
    private readonly bool m_arriving;
    private readonly uint m_seed;
    private readonly Piece[] m_pieces;
    private readonly float m_lastStart;

    private struct Piece {
        public WorldFormPieceRole Role;
        public int Parent;
        public float Radius;
        public Vector3 Centre;
        public float Start;
        public Vector3 Heading;
        public float Speed;
        public Vector3 SpinAxis;
        public float SpinRate;
        public Quaternion Twist;
        public bool Launched;
        public bool Clear;
        public bool Resting;
        public Vector3 Position;
        public Vector3 Velocity;
        public Quaternion Turn;
        public Quaternion Rest;
        public DynamicTransform Base;
        public DynamicTransform Form;
        public DynamicTransform Written;
        public bool Wrote;
        public float BandElapsed;
    }

    /// <summary>Initializes a new instance of the <see cref="WorldFormPieces"/> class: one entry a slot of the run, each
    /// flying piece drawing its stagger, heading, speed, tumble and twist from its own stream of the seed.</summary>
    /// <param name="effect">The effect.</param>
    /// <param name="arriving">Whether the pieces assemble (fly in) or are shed (fly off).</param>
    /// <param name="seed">The effect's seed.</param>
    /// <param name="radii">Each slot's reach about its centre, metres; zero for a slot that carries no geometry, which the
    /// play leaves alone.</param>
    /// <param name="centres">Each slot's centre in its own frame, metres.</param>
    /// <param name="outward">Each slot's way out from the body's root, in the root's frame (unit, or zero to draw one).</param>
    /// <param name="roles">Each slot's role; empty when every slot carrying geometry flies, at layer 0 with no parent.</param>
    /// <param name="layers">Each slot's layer, read for a slot that flies; empty for layer 0 everywhere.</param>
    /// <param name="parents">Each slot's parent slot (the nearest piece above it, always a lower slot), or -1; empty for
    /// none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="effect"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The spans differ in length, or a parent is not a lower slot.</exception>
    public WorldFormPieces(WorldFormEffect effect, bool arriving, uint seed, ReadOnlySpan<float> radii, ReadOnlySpan<Vector3> centres, ReadOnlySpan<Vector3> outward,
        ReadOnlySpan<WorldFormPieceRole> roles = default, ReadOnlySpan<int> layers = default, ReadOnlySpan<int> parents = default) {
        ArgumentNullException.ThrowIfNull(argument: effect);
        if ((radii.Length != centres.Length) || (radii.Length != outward.Length) || (!roles.IsEmpty && (roles.Length != radii.Length)) ||
            (!layers.IsEmpty && (layers.Length != radii.Length)) || (!parents.IsEmpty && (parents.Length != radii.Length))) {
            throw new ArgumentException(message: "One radius, centre, way out, role, layer and parent a slot.", paramName: nameof(centres));
        }

        m_effect = effect;
        m_arriving = arriving;
        m_seed = seed;
        m_pieces = new Piece[radii.Length];

        var lastLayer = 0;

        for (var index = 0; (index < m_pieces.Length); index++) {
            if (RoleOf(index: index, radii: radii, roles: roles) == WorldFormPieceRole.Flies) { lastLayer = Math.Max(val1: lastLayer, val2: LayerOf(index: index, layers: layers)); }
        }
        for (var index = 0; (index < m_pieces.Length); index++) {
            var parent = (parents.IsEmpty ? -1 : parents[index]);

            if (parent >= index) { throw new ArgumentException(message: "A parent is always a lower slot.", paramName: nameof(parents)); }

            var stream = Pcg32XshRr.Create(state: seed, stream: (ulong)index);
            var random = LowDiscrepancy.SphereAt(u: Unit(stream: ref stream), v: Unit(stream: ref stream));
            var away = ((outward[index].LengthSquared() > 1e-8f) ? Vector3.Normalize(value: outward[index]) : random);
            var level = new Vector3(x: away.X, y: 0f, z: away.Z);

            level = ((level.LengthSquared() > 1e-6f) ? Vector3.Normalize(value: level) : random);

            var lift = Math.Clamp(value: effect.PieceLift, min: 0f, max: 1f);
            var heading = Vector3.Normalize(value: ((level * (1f - lift)) + (Vector3.UnitY * lift) + (random * 0.35f)));
            var spinAxis = LowDiscrepancy.SphereAt(u: Unit(stream: ref stream), v: Unit(stream: ref stream));
            var twistAngle = ((0.6f + (0.6f * Unit(stream: ref stream))) * MathF.PI * 0.5f);
            var layer = LayerOf(index: index, layers: layers);
            var role = RoleOf(index: index, radii: radii, roles: roles);
            var stagger = (MathF.Max(x: effect.PieceStagger, y: 0f) * Unit(stream: ref stream));
            var layerDelay = (MathF.Max(x: effect.PieceLayerSeconds, y: 0f) * (arriving ? (lastLayer - layer) : layer));

            m_pieces[index] = new Piece {
                Role = role,
                Parent = parent,
                Radius = radii[index],
                Centre = centres[index],
                Start = (layerDelay + stagger),
                Heading = (arriving ? Vector3.Normalize(value: (away + (random * 0.5f))) : heading),
                Speed = (effect.PieceSpeed * (0.7f + (0.6f * Unit(stream: ref stream)))),
                SpinAxis = spinAxis,
                SpinRate = (effect.PieceSpin * (0.5f + Unit(stream: ref stream))),
                Twist = Quaternion.CreateFromAxisAngle(axis: spinAxis, angle: twistAngle),
                Turn = Quaternion.Identity,
            };
            if (role == WorldFormPieceRole.Flies) { m_lastStart = MathF.Max(x: m_lastStart, y: m_pieces[index].Start); }
        }
    }

    /// <summary>Gets the seconds from the effect's start (its delay past) after which every piece has finished: flown,
    /// swept and its last motes faded.</summary>
    public float Length => (m_lastStart + (m_arriving
        ? MathF.Max(x: m_effect.PieceSeconds, y: m_effect.Seconds)
        : (m_effect.PieceSeconds + m_effect.Seconds)) + ((m_effect.Motes > 0) ? m_effect.MoteSeconds : 0f));

    /// <summary>Steps every slot to a moment and writes the ones the play moves: a shed piece's flight from where it was
    /// launched, an assembling piece's flight onto where it belongs this frame, and whatever rides either; and appends each
    /// moved or hidden slot's band.</summary>
    /// <param name="elapsed">The seconds since the effect started, its delay past; negative before it starts.</param>
    /// <param name="deltaSeconds">The seconds since the previous step.</param>
    /// <param name="table">The whole dynamic-transform table, which holds the pool's pose of the run this frame.</param>
    /// <param name="firstSlot">The run's first absolute slot; entry <c>k</c> is slot <c>firstSlot + k</c>.</param>
    /// <param name="root">The run's root pose this frame, which assembling pieces scatter about.</param>
    /// <param name="field">The world's contact field, or <see langword="null"/> where none is resolved, which lets shed
    /// pieces fall through.</param>
    /// <param name="moved">The frame's moved set, which every slot the play moves is owed to.</param>
    /// <param name="bands">The frame's bands, which each slot's band is appended to.</param>
    /// <exception cref="ArgumentNullException"><paramref name="moved"/> or <paramref name="bands"/> is
    /// <see langword="null"/>.</exception>
    public void Step(float elapsed, float deltaSeconds, Span<DynamicTransform> table, int firstSlot, in DynamicTransform root, WorldQueryField? field, SdfMovedTransforms moved, List<SdfFormBand> bands) {
        ArgumentNullException.ThrowIfNull(argument: moved);
        ArgumentNullException.ThrowIfNull(argument: bands);

        var step = Math.Clamp(value: deltaSeconds, min: 0f, max: LongestStep);

        // The form's own pose of every slot this frame, before the play writes any.
        for (var index = 0; (index < m_pieces.Length); index++) {
            ref var piece = ref m_pieces[index];
            var slot = (firstSlot + index);

            // Whole until the play moves the slot: what a slot riding one the play leaves alone is drawn as.
            piece.BandElapsed = (m_arriving ? float.PositiveInfinity : float.NegativeInfinity);
            if ((slot < 0) || (slot >= table.Length)) { continue; }
            if (!piece.Wrote || !table[slot].Equals(other: piece.Written)) { piece.Form = table[slot]; }
        }
        for (var index = 0; (index < m_pieces.Length); index++) {
            ref var piece = ref m_pieces[index];
            var slot = (firstSlot + index);

            if ((slot < 0) || (slot >= table.Length) || (piece.Role == WorldFormPieceRole.Still)) { continue; }
            if (piece.Role == WorldFormPieceRole.Hidden) {
                bands.Add(item: Hidden(effect: m_effect, seed: m_seed, slot: slot, pose: table[slot], centre: piece.Centre, radius: piece.Radius));
                continue;
            }

            var carried = Carried(index: index, table: table, firstSlot: firstSlot);
            var parentBand = ((piece.Parent >= 0) ? m_pieces[piece.Parent].BandElapsed : piece.BandElapsed);
            DynamicTransform pose;

            if (piece.Role == WorldFormPieceRole.Rides) {
                pose = carried;
                if (piece.Parent >= 0) { piece.BandElapsed = parentBand; }
            } else {
                var since = (elapsed - piece.Start);

                if (m_arriving) {
                    pose = Assemble(piece: ref piece, since: since, target: carried, root: in root);
                    piece.BandElapsed = since;
                } else {
                    pose = Shed(piece: ref piece, since: since, step: step, carried: carried, field: field);
                    // A piece still riding its parent goes with it if the parent's band reaches it first.
                    piece.BandElapsed = (piece.Launched ? (since - m_effect.PieceSeconds) : MathF.Max(x: (since - m_effect.PieceSeconds), y: parentBand));
                }
            }
            if (SdfMovedTransforms.Write(slot: slot, table: table, value: pose)) { moved.Owe(count: 1, start: slot); }
            piece.Written = pose;
            piece.Wrote = true;
            if (piece.Radius <= 0f) { continue; }
            bands.Add(item: WorldFormEffects.Band(effect: m_effect, arriving: m_arriving, seed: unchecked(m_seed + (uint)(index * 0x9E3779B9u)), firstSlot: slot, slotCount: 1,
                origin: Centre(piece: in piece, pose: pose), rotation: pose.Orientation, low: -piece.Radius, high: piece.Radius, elapsed: BandMoment(elapsed: piece.BandElapsed), parted: true));
        }
    }
    /// <summary>Returns the band that draws one slot nowhere: a sweep already past its end, so the slot is gone from the first
    /// frame it is drawn under and sheds no motes.</summary>
    /// <param name="effect">The effect whose band it is.</param>
    /// <param name="seed">The band's seed.</param>
    /// <param name="slot">The absolute slot.</param>
    /// <param name="pose">The slot's pose this frame.</param>
    /// <param name="centre">The slot's centre in its own frame, metres.</param>
    /// <param name="radius">The slot's reach about its centre, metres.</param>
    /// <returns>The band.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="effect"/> is <see langword="null"/>.</exception>
    public static SdfFormBand Hidden(WorldFormEffect effect, uint seed, int slot, DynamicTransform pose, Vector3 centre, float radius) {
        ArgumentNullException.ThrowIfNull(argument: effect);

        return (WorldFormEffects.Band(effect: effect, arriving: false, seed: seed, firstSlot: slot, slotCount: 1, origin: (pose.Position + Vector3.Transform(value: centre, rotation: pose.Orientation)),
            rotation: pose.Orientation, low: -radius, high: radius, elapsed: 1f, parted: true, seconds: 1e-3f) with { MoteCount = 0 });
    }
    // The form's own pose of a slot carried by however far the play has moved its parent off the form's own pose this frame:
    // parentNow · parentForm⁻¹ · slotForm, which is the form's pose itself while the parent stands where the form puts it.
    private DynamicTransform Carried(int index, Span<DynamicTransform> table, int firstSlot) {
        ref var piece = ref m_pieces[index];

        if (piece.Parent < 0) { return piece.Form; }

        var parentForm = m_pieces[piece.Parent].Form;
        var parentNow = table[(firstSlot + piece.Parent)];

        if (parentNow.Equals(other: parentForm)) { return piece.Form; }

        var inverse = Quaternion.Inverse(value: parentForm.Orientation);
        var offset = Vector3.Transform(value: (piece.Form.Position - parentForm.Position), rotation: inverse);
        var turn = (inverse * piece.Form.Orientation);

        return new DynamicTransform(Position: (parentNow.Position + Vector3.Transform(value: offset, rotation: parentNow.Orientation)),
            Orientation: Quaternion.Normalize(value: (parentNow.Orientation * turn)), Lanes: piece.Form.Lanes) {
            MaterialScale = piece.Form.MaterialScale,
            Scale = piece.Form.Scale,
        };
    }
    // A shed piece's pose at a moment: carried by its parent before its launch, then its flight from the pose it was drawn
    // at when it launched, with its parent's velocity if its parent was flying.
    private DynamicTransform Shed(ref Piece piece, float since, float step, DynamicTransform carried, WorldQueryField? field) {
        if (since < 0f) { return carried; }
        if (!piece.Launched) {
            piece.Launched = true;
            piece.Rest = carried.Orientation;
            piece.Position = Centre(piece: in piece, pose: carried);
            piece.Velocity = (piece.Heading * piece.Speed);
            if ((piece.Parent >= 0) && m_pieces[piece.Parent] is { Launched: true, Resting: false } parent) { piece.Velocity += parent.Velocity; }
            piece.Base = carried;
        }
        if (!piece.Resting && (step > 0f)) {
            piece.Velocity -= (Vector3.UnitY * (m_effect.PieceGravity * step));

            var travel = (piece.Velocity * step);
            var length = travel.Length();
            var radius = MathF.Max(x: (piece.Radius * 0.4f), y: 0.02f);

            // A piece launched from where it overlaps the world (a boot on the floor) flies free until it is clear of it,
            // so its first sweep does not strike the surface it started in.
            if (!piece.Clear) {
                piece.Clear = ((field is null) || !field.Overlap(center: FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: piece.Position)), radius: FixedQ4816.FromDouble(value: radius)));
            }
            if (length > 1e-6f) {
                var direction = (travel / length);

                if (piece.Clear && (field is not null) && field.SphereCast(origin: FixedPosition.FromLocal(local: FixedVector3.FromVector3(value: piece.Position)),
                    dir: FixedVector3.FromVector3(value: direction), radius: FixedQ4816.FromDouble(value: radius), maxDist: FixedQ4816.FromDouble(value: length), hit: out var hit)) {
                    var normal = hit.Normal.ToVector3();

                    normal = ((normal.LengthSquared() > 1e-8f) ? Vector3.Normalize(value: normal) : -direction);
                    piece.Position += (direction * (float)(double)hit.Distance);

                    // The strike keeps the effect's share of the speed into the surface and a little more along it.
                    var into = (Vector3.Dot(vector1: piece.Velocity, vector2: normal) * normal);
                    var along = (piece.Velocity - into);
                    var bounce = Math.Clamp(value: m_effect.PieceBounce, min: 0f, max: 1f);

                    piece.Velocity = ((along * (0.5f + (0.5f * bounce))) - (into * bounce));
                    piece.SpinRate *= (0.5f + (0.5f * bounce));
                    if (piece.Velocity.Length() < RestSpeed) {
                        piece.Velocity = Vector3.Zero;
                        piece.Resting = true;
                    }
                } else {
                    piece.Position += travel;
                }
            }
            piece.Turn = Quaternion.Normalize(value: (Quaternion.CreateFromAxisAngle(axis: piece.SpinAxis, angle: (piece.SpinRate * step)) * piece.Turn));
        }

        var orientation = Quaternion.Normalize(value: (piece.Turn * piece.Rest));

        return new DynamicTransform(Position: (piece.Position - Vector3.Transform(value: piece.Centre, rotation: orientation)), Orientation: orientation, Lanes: piece.Base.Lanes) {
            MaterialScale = piece.Base.MaterialScale,
            Scale = piece.Base.Scale,
        };
    }
    // An assembling piece's pose at a moment: held scattered before its start, flown along an arc onto where it belongs this
    // frame (its target: the form's pose carried by its parent), and the target itself once it has locked.
    private DynamicTransform Assemble(ref Piece piece, float since, DynamicTransform target, in DynamicTransform root) {
        var share = ((m_effect.PieceSeconds > 0f) ? Math.Clamp(value: (since / m_effect.PieceSeconds), min: 0f, max: 1f) : 1f);

        if (share >= 1f) { return target; }

        var eased = WorldFormEffects.LockIn(share: share);
        var scatter = Vector3.Transform(value: (piece.Heading * m_effect.PieceReach), rotation: root.Orientation);
        var arc = (Vector3.Transform(value: Vector3.UnitY, rotation: root.Orientation) * (MathF.Sin(x: (MathF.PI * share)) * (0.25f * m_effect.PieceReach)));
        var from = VectorFunctions.WithPositiveScalar(turn: (piece.Twist * target.Orientation));
        var to = VectorFunctions.WithPositiveScalar(turn: target.Orientation);

        if (Quaternion.Dot(quaternion1: from, quaternion2: to) < 0f) { from = Quaternion.Negate(value: from); }

        var orientation = VectorFunctions.Arc(from: from, to: to, amount: Math.Clamp(value: eased, min: 0f, max: 1f));
        var centreAt = (Centre(piece: in piece, pose: target) + (scatter * (1f - eased)) + arc);

        return new DynamicTransform(Position: (centreAt - Vector3.Transform(value: piece.Centre, rotation: orientation)), Orientation: orientation, Lanes: target.Lanes) {
            MaterialScale = target.MaterialScale,
            Scale = target.Scale,
        };
    }
    // A band's moment for an elapsed that may be unbounded: a slot riding nothing that moves is drawn whole.
    private float BandMoment(float elapsed) => (float.IsFinite(f: elapsed) ? elapsed : (m_arriving ? (MathF.Max(x: m_effect.Seconds, y: 0f) + 1f) : -1f));
    // A slot's centre in the world at a pose of the slot.
    private static Vector3 Centre(in Piece piece, DynamicTransform pose) => (pose.Position + Vector3.Transform(value: piece.Centre, rotation: pose.Orientation));
    // A slot's role: its authored one, or, with none given, a flying piece wherever the slot carries geometry.
    private static WorldFormPieceRole RoleOf(int index, ReadOnlySpan<float> radii, ReadOnlySpan<WorldFormPieceRole> roles) =>
        (!roles.IsEmpty ? roles[index] : ((radii[index] > 0f) ? WorldFormPieceRole.Flies : WorldFormPieceRole.Still));
    // A slot's layer, 0 with none given.
    private static int LayerOf(int index, ReadOnlySpan<int> layers) => (layers.IsEmpty ? 0 : Math.Max(val1: layers[index], val2: 0));
    // A uniform number in [0, 1) from the stream.
    private static float Unit(ref Pcg32XshRr stream) => (float)(double)stream.NextUnitFraction32();
}
