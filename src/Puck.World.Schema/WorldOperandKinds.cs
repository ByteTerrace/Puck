using Puck.Commands;
using Puck.Physics.Motion;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World;

/// <summary>The payload of one operand fact only a world answers — what a <see cref="WorldFactOperand"/> hands to
/// <see cref="IWorldFacts"/>. A payload carries the read's own addressing and nothing about performing it: the
/// compiled operand owns the cost, the read set and the facet.</summary>
public abstract class WorldOperandFact {
    private protected WorldOperandFact(CellKind valueKind) => ValueKind = valueKind;

    /// <summary>Gets the raw encoding this operand's value is returned in.</summary>
    public CellKind ValueKind { get; }
}
/// <summary>The active body count (<see cref="WorldRuleFacts.Population"/>).</summary>
public sealed class PopulationOperand : WorldOperandFact {
    public static readonly PopulationOperand Instance = new();

    private PopulationOperand() : base(CellKind.Int) { }
}
/// <summary>Whether every active rigid body in the world, a replay body scope or a placement roster rests uncarried.</summary>
public sealed class PhysicsQuiescentOperand : WorldOperandFact {
    public static readonly PhysicsQuiescentOperand Instance = new();

    private PhysicsQuiescentOperand() : base(CellKind.Bool) { }

    /// <summary>Creates a census over stable body ordinals.</summary>
    public static PhysicsQuiescentOperand ForBodies(IReadOnlyList<int> bodies) {
        ArgumentNullException.ThrowIfNull(argument: bodies);

        return new PhysicsQuiescentOperand { Bodies = bodies };
    }
    /// <summary>Creates a census over the inhabitants of compiled placement ordinals.</summary>
    public static PhysicsQuiescentOperand ForPlacements(IReadOnlyList<int> placementOrdinals) {
        ArgumentNullException.ThrowIfNull(argument: placementOrdinals);

        return new PhysicsQuiescentOperand { PlacementOrdinals = placementOrdinals };
    }

    /// <summary>Gets the selected stable body ordinals, or null for a placement or population census.</summary>
    public IReadOnlyList<int>? Bodies { get; private init; }
    /// <summary>Gets the selected placement ordinals, or null for a body or population census.</summary>
    public IReadOnlyList<int>? PlacementOrdinals { get; private init; }
}
/// <summary>What a <see cref="ClockOperand"/> reads from the music clock.</summary>
public enum ClockFacet : byte {
    /// <summary>The signed distance to the nearest beat.</summary>
    PhaseError,
    /// <summary>The beat index since the music began.</summary>
    Beat,
    /// <summary>The bar index since the music began.</summary>
    Bar,
    /// <summary>The zero-based beat within its bar.</summary>
    BeatInBar,
}
/// <summary>The music clock's position (<see cref="WorldRuleFacts.ClockPrefix"/>): its phase error, beat, bar or beat in
/// bar, read either at the clock's current position or at an input event's captured time.</summary>
public sealed class ClockOperand : WorldOperandFact {
    /// <summary>Reads the clock's current position: integer engine ticks for the phase error, an index otherwise.</summary>
    public ClockOperand(ClockFacet facet) : base(CellKind.Int) => Facet = facet;

    /// <summary>Reads the clock at an input event's historical music segment, captured time and calibration: fixed
    /// seconds for the phase error, an index otherwise.</summary>
    public ClockOperand(ClockFacet facet, WorldInputOperand input) : base((facet == ClockFacet.PhaseError) ? CellKind.Fixed : CellKind.Int) {
        Facet = facet;
        Input = input;
    }

    /// <summary>The value read.</summary>
    public ClockFacet Facet { get; }
    /// <summary>The guarded event, or null for the clock's current position.</summary>
    public WorldInputOperand? Input { get; }
}
/// <summary>The occupant count of a region placement (<see cref="WorldRuleFacts.RegionPrefix"/>).</summary>
public sealed class RegionOccupancyOperand : WorldOperandFact {
    public RegionOccupancyOperand(string placementId) : base(CellKind.Int) => PlacementId = placementId;

    public string PlacementId { get; }
}
/// <summary>One byte of a screen's machine memory (<see cref="WorldRuleFacts.MachinePrefix"/>).</summary>
public sealed class MachineMemoryOperand : WorldOperandFact {
    public MachineMemoryOperand(int screen, int address) : base(CellKind.Int) {
        Screen = screen;
        Address = address;
    }

    public int Address { get; }
    public int Screen { get; }
}
/// <summary>The body whose keyed-row cell is the extreme (<see cref="WorldRuleFacts.ArgMaxPrefix"/> /
/// <see cref="WorldRuleFacts.ArgMinPrefix"/>), optionally filtered by a second keyed row.</summary>
public sealed class ArgBodyOperand : WorldOperandFact {
    public ArgBodyOperand(string row, StateHandle stateHandle, StateReduceOp reduce, string? filterRow, StateHandle filterHandle) : base(CellKind.Int) {
        Row = row;
        StateHandle = stateHandle;
        Reduce = reduce;
        FilterRow = filterRow;
        FilterHandle = filterHandle;
    }

    public StateHandle FilterHandle { get; }
    public string? FilterRow { get; }
    public StateReduceOp Reduce { get; }
    public string Row { get; }
    public StateHandle StateHandle { get; }
}
/// <summary>The distance between two bodies (<see cref="WorldRuleFacts.DistancePrefix"/>).</summary>
public sealed class BodyDistanceOperand : WorldOperandFact {
    public BodyDistanceOperand(CompiledBodyRef bodyA, CompiledBodyRef bodyB) : base(CellKind.Fixed) {
        BodyA = bodyA;
        BodyB = bodyB;
    }

    public CompiledBodyRef BodyA { get; }
    public CompiledBodyRef BodyB { get; }
}
/// <summary>Whether two bodies see each other (<see cref="WorldRuleFacts.LineOfSightPrefix"/>).</summary>
public sealed class LineOfSightOperand : WorldOperandFact {
    public LineOfSightOperand(CompiledBodyRef bodyA, CompiledBodyRef bodyB) : base(CellKind.Bool) {
        BodyA = bodyA;
        BodyB = bodyB;
    }

    public CompiledBodyRef BodyA { get; }
    public CompiledBodyRef BodyB { get; }
}
/// <summary>The ticks a parked body has left, or forever (<see cref="WorldRuleFacts.ParkedPrefix"/>).</summary>
public sealed class ParkedOperand : WorldOperandFact {
    public ParkedOperand(CompiledBodyRef bodyA) : base(CellKind.Int) => BodyA = bodyA;

    public CompiledBodyRef BodyA { get; }
}
/// <summary>A body's uprightness (<see cref="WorldRuleFacts.UprightPrefix"/>).</summary>
public sealed class UprightOperand : WorldOperandFact {
    public UprightOperand(CompiledBodyRef bodyA) : base(CellKind.Fixed) => BodyA = bodyA;

    public CompiledBodyRef BodyA { get; }
}
/// <summary>One live body fact (<see cref="WorldRuleFacts.FactPrefix"/>): <c>1</c> while the body's fact bit holds,
/// <c>0</c> otherwise or for a reference resolving to no live body.</summary>
public sealed class BodyFactOperand : WorldOperandFact {
    public BodyFactOperand(CompiledBodyRef body, BodyFacts fact) : base(CellKind.Int) {
        Body = body;
        Fact = fact;
    }

    public CompiledBodyRef Body { get; }
    public BodyFacts Fact { get; }
}
/// <summary>One kinematic witness of a body's own step (<see cref="WorldRuleFacts.KinematicsPrefix"/>); a reference
/// resolving to no live body reads <c>0</c>.</summary>
public sealed class BodyKinematicsOperand : WorldOperandFact {
    /// <summary>Initializes a new instance of the <see cref="BodyKinematicsOperand"/> class.</summary>
    /// <param name="body">The compiled body reference.</param>
    /// <param name="witness">The witness read.</param>
    public BodyKinematicsOperand(CompiledBodyRef body, WorldKinematicsWitness witness) : base(WorldKinematicsVocabulary.KindOf(witness: witness)) {
        Body = body;
        Witness = witness;
    }

    /// <summary>Gets the compiled body reference.</summary>
    public CompiledBodyRef Body { get; }
    /// <summary>Gets the witness read.</summary>
    public WorldKinematicsWitness Witness { get; }
}
/// <summary>When the press action a body's kit binds to a channel last fired (<see cref="WorldRuleFacts.FiredPrefix"/>):
/// the authority tick, or the fraction of it at the press's admitted instant.</summary>
public sealed class BodyFiringOperand : WorldOperandFact {
    /// <summary>Initializes a new instance of the <see cref="BodyFiringOperand"/> class.</summary>
    /// <param name="body">The compiled body reference.</param>
    /// <param name="channel">The channel the action is bound to, by name.</param>
    /// <param name="time">Whether the read is the fraction of the tick rather than the tick.</param>
    public BodyFiringOperand(CompiledBodyRef body, string channel, bool time) : base(time ? CellKind.Fixed : CellKind.Int) {
        ArgumentException.ThrowIfNullOrEmpty(argument: channel);

        Body = body;
        Channel = channel;
        Time = time;
    }

    /// <summary>Gets the compiled body reference.</summary>
    public CompiledBodyRef Body { get; }
    /// <summary>Gets the channel the action is bound to, by name.</summary>
    public string Channel { get; }
    /// <summary>Gets whether the read is the fraction of the tick rather than the tick.</summary>
    public bool Time { get; }
}
/// <summary>One world axis of a body's live pose (<see cref="WorldRuleFacts.BodyPositionPrefix"/>,
/// <see cref="WorldRuleFacts.BodyForwardPrefix"/>): its position in metres, or its forward axis (local -Z under its
/// orientation) as a unit vector. A reference resolving to no live body reads <c>0</c>.</summary>
public sealed class BodyPositionOperand : WorldOperandFact {
    /// <summary>The first <see cref="Axis"/> value that reads the forward axis rather than the position.</summary>
    public const int ForwardAxis = 3;

    /// <summary>Initializes a new instance of the <see cref="BodyPositionOperand"/> class.</summary>
    /// <param name="body">The compiled body reference.</param>
    /// <param name="axis">The world axis read: <c>0</c> to <c>2</c> for the position's x, y and z, and
    /// <see cref="ForwardAxis"/> plus <c>0</c> to <c>2</c> for the forward axis's.</param>
    public BodyPositionOperand(CompiledBodyRef body, int axis) : base(CellKind.Fixed) {
        Axis = axis;
        Body = body;
    }

    /// <summary>Gets the world axis read: <c>0</c> to <c>2</c> for the position, <see cref="ForwardAxis"/> plus
    /// <c>0</c> to <c>2</c> for the forward axis.</summary>
    public int Axis { get; }
    /// <summary>Gets the compiled body reference.</summary>
    public CompiledBodyRef Body { get; }
}
/// <summary>Whether a body's participant holds a control application onto a declared screen
/// (<see cref="WorldRuleFacts.EngagedPrefix"/>): <c>1</c> while it does, <c>0</c> otherwise or for a reference
/// resolving to no live body.</summary>
public sealed class EngagedOperand : WorldOperandFact {
    /// <summary>Initializes a new instance of the <see cref="EngagedOperand"/> class.</summary>
    /// <param name="body">The compiled body reference.</param>
    /// <param name="screen">The declared screen's index.</param>
    public EngagedOperand(CompiledBodyRef body, int screen) : base(CellKind.Int) {
        Body = body;
        Screen = screen;
    }

    /// <summary>Gets the compiled body reference.</summary>
    public CompiledBodyRef Body { get; }
    /// <summary>Gets the declared screen's index.</summary>
    public int Screen { get; }
}
/// <summary>One of a body's action-state slots (<see cref="WorldRuleFacts.BodyStatePrefix"/>), answered as
/// <see cref="WorldBodyStateReads.Presented"/> defines; a reference resolving to no live body reads <c>0</c>.</summary>
public sealed class BodyStateOperand : WorldOperandFact {
    public BodyStateOperand(CompiledBodyRef body, int slot, ActionStateKind kind) : base(CellKind.Fixed) {
        Body = body;
        Kind = kind;
        Slot = slot;
    }

    public CompiledBodyRef Body { get; }
    /// <summary>Gets whether the slot is a counter or a timer.</summary>
    public ActionStateKind Kind { get; }
    /// <summary>Gets the slot's index in the world's register file (<c>state.body</c>, then
    /// <c>state.identity</c>).</summary>
    public int Slot { get; }
}
/// <summary>The staleness of an adjacency link, in ticks (<see cref="WorldRuleFacts.LinkPrefix"/>).</summary>
public sealed class LinkStalenessOperand : WorldOperandFact {
    public LinkStalenessOperand(string adjacencyName) : base(CellKind.Int) => AdjacencyName = adjacencyName;

    public string AdjacencyName { get; }
}
/// <summary>A human-occupied body's live composition-channel value (<see cref="WorldRuleFacts.ChannelPrefix"/>).</summary>
public sealed class ChannelOperand : WorldOperandFact {
    public ChannelOperand(CompiledBodyRef body, int channelOrdinal) : base(CellKind.Fixed) {
        Body = body;
        ChannelOrdinal = channelOrdinal;
    }

    public ChannelOperand(int seat, int channelOrdinal)
        : this(new CompiledBodyRef(Index: seat, Kind: CompiledBodyRefKind.Literal, Row: null), channelOrdinal) { }

    /// <summary>Gets the compiled body reference.</summary>
    public CompiledBodyRef Body { get; }
    public int ChannelOrdinal { get; }
    /// <summary>Gets the zero-based literal body index, or <c>-1</c> when <see cref="Body"/> is dynamic.</summary>
    public int Seat => ((Body.Kind == CompiledBodyRefKind.Literal) ? Body.Index : -1);
}
/// <summary>What a <see cref="WorldRuleFacts.PointerPrefix"/> read reports of a seat's mapped pointer ray.</summary>
public enum PointerFacet : byte {
    /// <summary>The source-normalized horizontal fraction, <c>x</c> right, in <c>[0, 1)</c> while the ray is on the source.</summary>
    X,
    /// <summary>The source-normalized vertical fraction, <c>y</c> down, in <c>[0, 1)</c> while the ray is on the source.</summary>
    Y,
    /// <summary><c>1</c> while the ray lands on the source, <c>0</c> otherwise.</summary>
    On,
    /// <summary>The pointing participant's value of one channel while its ray lands on the source, <c>0</c> otherwise.</summary>
    Press,
    /// <summary><c>1</c> while the ray lands inside one named region of the surface, <c>0</c> otherwise.</summary>
    Region,
    /// <summary>The row of one named region the ray lands in, counted from the top (<see cref="WorldPointerRegion.RowOf"/>),
    /// or <c>-1</c> while it lands outside the region or off the surface.</summary>
    Row,
}
/// <summary>A seat's pointer ray mapped onto one pointer surface (<see cref="WorldRuleFacts.PointerPrefix"/>): a
/// <c>Simulation</c> screen's face, or a placement's <see cref="WorldPointerSurface"/> where its resolved frame puts it.
/// The mapping is built from the document alone when the rule compiles, so every read maps in fixed point from document
/// data.</summary>
public sealed class PointerOperand : WorldOperandFact {
    /// <summary>The <see cref="Seat"/> value that reads every participant allowed to point at the surface: the first
    /// human-occupied body by index (the local seats, then admitted remote peers), then the first live session by
    /// ordinal, that holds <c>Control</c> over the surface's subject and whose ray lands on it.</summary>
    public const int AnyParticipant = -1;

    /// <summary>Initializes a new instance of the <see cref="PointerOperand"/> class.</summary>
    /// <param name="seat">The zero-based seat, or <see cref="AnyParticipant"/>.</param>
    /// <param name="mapping">The surface's source-normalized mapping, already validated.</param>
    /// <param name="facet">The facet the read reports.</param>
    /// <param name="subject">What a participant must hold <c>Control</c> over to point at the surface: the screen, or
    /// the placement carrying it.</param>
    /// <param name="pressChannel">The channel ordinal a <see cref="PointerFacet.Press"/> read reports, or <c>-1</c>.</param>
    /// <param name="region">The region a <see cref="PointerFacet.Region"/> or <see cref="PointerFacet.Row"/> read
    /// hit-tests, or <see langword="null"/> for any other facet.</param>
    /// <exception cref="ArgumentException"><paramref name="facet"/> is <see cref="PointerFacet.Region"/> or
    /// <see cref="PointerFacet.Row"/> and <paramref name="region"/> is <see langword="null"/>.</exception>
    public PointerOperand(int seat, SourceMapping mapping, PointerFacet facet, GrantSubject subject, int pressChannel = -1, WorldPointerRegion? region = null) : base(((facet is PointerFacet.On or PointerFacet.Region or PointerFacet.Row)
        ? CellKind.Int
        : CellKind.Fixed)) {
        if ((facet is PointerFacet.Region or PointerFacet.Row) && (region is null)) {
            throw new ArgumentException(message: $"A {facet} read names the region it hit-tests.", paramName: nameof(region));
        }

        Seat = seat;
        Mapping = mapping;
        Facet = facet;
        Subject = subject;
        PressChannel = pressChannel;
        Region = region;
    }

    /// <summary>Gets the channel ordinal a <see cref="PointerFacet.Press"/> read reports, or <c>-1</c>.</summary>
    public int PressChannel { get; }
    /// <summary>Gets the region a <see cref="PointerFacet.Region"/> or <see cref="PointerFacet.Row"/> read hit-tests,
    /// or <see langword="null"/>.</summary>
    public WorldPointerRegion? Region { get; }
    /// <summary>Gets what a participant must hold <c>Control</c> over to point at the surface.</summary>
    public GrantSubject Subject { get; }

    /// <summary>Determines whether a ray lands on the screen's source.</summary>
    /// <param name="ray">The ray, or <see langword="null"/> for none.</param>
    /// <returns><see langword="true"/> when the ray maps onto the source.</returns>
    public bool Lands(SourceRay? ray) => (
        (ray is { } pointer) &&
        Mapping.MapRay(ray: pointer).IsOnSource
    );

    /// <summary>Gets the facet the read reports.</summary>
    public PointerFacet Facet { get; }
    /// <summary>Gets the surface's source-normalized mapping.</summary>
    public SourceMapping Mapping { get; }
    /// <summary>Gets the zero-based seat, or <see cref="AnyParticipant"/>.</summary>
    public int Seat { get; }

    /// <summary>Returns the fact a mapped hit reads as: the facet's value while the hit lies on the surface, and the
    /// facet's off value otherwise, including for no ray at all: <c>-1</c> for a <see cref="PointerFacet.Row"/> read and
    /// zero for every other.</summary>
    /// <param name="ray">The participant's pointer ray this tick, or <see langword="null"/> for none.</param>
    /// <param name="press">The participant's value of <see cref="PressChannel"/>, read for a
    /// <see cref="PointerFacet.Press"/> facet.</param>
    /// <returns>The raw value, in <see cref="WorldOperandFact.ValueKind"/>'s encoding.</returns>
    public long Read(SourceRay? ray, FixedQ4816 press = default) {
        var off = ((Facet == PointerFacet.Row) ? -1L : 0L);

        if (ray is not { } pointer) {
            return off;
        }

        var hit = Mapping.MapRay(ray: pointer);

        if (!hit.IsOnSource) {
            return off;
        }

        return Facet switch {
            PointerFacet.X => hit.Coordinate.X.Value,
            PointerFacet.Y => hit.Coordinate.Y.Value,
            PointerFacet.Press => press.Value,
            PointerFacet.Region => ((Region!.RowOf(point: hit.Coordinate) >= 0L) ? 1L : 0L),
            PointerFacet.Row => Region!.RowOf(point: hit.Coordinate),
            _ => 1L,
        };
    }
}
/// <summary>The body a tag-row walk chooses (<see cref="WorldRuleFacts.NearestPrefix"/>,
/// <see cref="WorldRuleFacts.TargetPrefix"/>): the nearest tagged body, or, under a <see cref="WorldTargetEnvelope"/>,
/// the tagged body a target query picks inside the origin's range and forward cone. Walks the tag row's held
/// cells.</summary>
public sealed class NearestOperand : WorldOperandFact {
    /// <summary>Initializes a new instance of the <see cref="NearestOperand"/> class.</summary>
    /// <param name="bodyA">The origin body.</param>
    /// <param name="row">The keyed tag row whose nonzero cells name the candidates.</param>
    /// <param name="stateHandle">The tag row's compiled handle.</param>
    /// <param name="envelope">The target query's range, cone and current target, or <see langword="null"/> for the
    /// plain nearest body.</param>
    public NearestOperand(CompiledBodyRef bodyA, string row, StateHandle stateHandle, WorldTargetEnvelope? envelope = null) : base(CellKind.Int) {
        BodyA = bodyA;
        Row = row;
        StateHandle = stateHandle;
        Envelope = envelope;
    }

    /// <summary>Gets the origin body.</summary>
    public CompiledBodyRef BodyA { get; }
    /// <summary>Gets the target query's envelope, or <see langword="null"/> for the plain nearest body.</summary>
    public WorldTargetEnvelope? Envelope { get; }
    /// <summary>Gets the keyed tag row's name.</summary>
    public string Row { get; }
    /// <summary>Gets the tag row's compiled handle.</summary>
    public StateHandle StateHandle { get; }
}
/// <summary>What a target query admits and how it orders: a candidate stands within <paramref name="Range"/> metres of
/// the origin and within <paramref name="HalfAngle"/> of its planar forward axis. With no current target the query picks
/// the candidate whose distance, weighted by one plus its bearing off forward in radians, is least; with one it cycles,
/// picking the next candidate to the origin's right by bearing after the current target and wrapping to the leftmost.
/// Ties resolve to the lowest body index.</summary>
/// <param name="Range">The greatest distance, in metres.</param>
/// <param name="HalfAngle">The widest bearing off the origin's planar forward axis, in radians.</param>
/// <param name="Current">The body the query cycles from, or <see langword="null"/> to pick afresh.</param>
public sealed record WorldTargetEnvelope(FixedQ4816 Range, FixedQ4816 HalfAngle, CompiledBodyRef? Current);
/// <summary>Why a body's producer stands down. A body whose producer stands down for any reason runs none of its
/// producer program: it stages the inert intent, as a body naming no producer does, and its producer runtime (the
/// route, the curve station, the flock seed) is cleared. When every reason has gone the producer starts again from
/// where the body stands, as selecting any producer does: a curve follower joins its curve at the station nearest the
/// body, a navigated one routes again to its register's goal, a flock seeds again.</summary>
[Flags]
public enum BodyProducerStandDown : byte {
    /// <summary>The producer runs.</summary>
    None = 0,

    /// <summary>A world rule holds the body (<see cref="WorldEffect.HoldProducer"/>) until a rule releases it
    /// (<see cref="WorldEffect.ReleaseProducer"/>).</summary>
    Held = 1,

    /// <summary>A participant other than the body's own drives it: that participant's control set names the body
    /// and it holds Drive over it. The authority derives this from the grant table every tick.</summary>
    Possessed = 2,
}
/// <summary>Whether a body's producer stands down for any of <see cref="Reasons"/>
/// (<see cref="WorldRuleFacts.ProducerPrefix"/>): <c>1</c> when it does, <c>0</c> otherwise.</summary>
public sealed class ProducerOperand : WorldOperandFact {
    /// <summary>Initializes a new instance of the <see cref="ProducerOperand"/> class.</summary>
    /// <param name="bodyA">The body read.</param>
    /// <param name="reasons">The reasons the read tests, any of which reads <c>1</c>.</param>
    public ProducerOperand(CompiledBodyRef bodyA, BodyProducerStandDown reasons) : base(CellKind.Int) {
        BodyA = bodyA;
        Reasons = reasons;
    }

    /// <summary>Gets the body read.</summary>
    public CompiledBodyRef BodyA { get; }
    /// <summary>Gets the reasons the read tests.</summary>
    public BodyProducerStandDown Reasons { get; }
}
/// <summary>Which side of a carry a <see cref="CarryOperand"/> reads.</summary>
public enum CarryParty : byte {
    /// <summary>The body the named body carries.</summary>
    Carrying,
    /// <summary>The body carrying the named body.</summary>
    CarriedBy,
}
/// <summary>One side of a body's carry (<see cref="WorldRuleFacts.CarryPrefix"/>): the other party's population index,
/// or -1 for none.</summary>
public sealed class CarryOperand : WorldOperandFact {
    /// <summary>Initializes a new instance of the <see cref="CarryOperand"/> class.</summary>
    /// <param name="body">The body read.</param>
    /// <param name="party">The side read.</param>
    public CarryOperand(CompiledBodyRef body, CarryParty party) : base(CellKind.Int) {
        Body = body;
        Party = party;
    }

    /// <summary>Gets the body read.</summary>
    public CompiledBodyRef Body { get; }
    /// <summary>Gets the side read.</summary>
    public CarryParty Party { get; }
}
/// <summary>One facet of a body's navigation state (<see cref="WorldRuleFacts.NavigationPrefix"/>).</summary>
public sealed class NavigationOperand : WorldOperandFact {
    public NavigationOperand(CompiledBodyRef bodyA, string facet) : base(CellKind.Int) {
        BodyA = bodyA;
        Facet = facet;
    }

    public CompiledBodyRef BodyA { get; }
    public string Facet { get; }
}
/// <summary>The board cell under a body (<c>$board:cellOf:&lt;row&gt;:&lt;bodyRef&gt;</c>), or -1 off the board — the one
/// board query that needs a body's position, so it is the world's rather than the library's.</summary>
public sealed class BoardCellOfOperand : WorldOperandFact {
    public BoardCellOfOperand(string row, string topology, CompiledBodyRef bodyA) : base(CellKind.Int) {
        Row = row;
        Topology = topology;
        BodyA = bodyA;
    }

    public CompiledBodyRef BodyA { get; }
    public string Row { get; }
    public string Topology { get; }
}
/// <summary>What a <see cref="BoardSeatOperand"/> read reports of one seat at an engageable tabletop.</summary>
public enum BoardSeatFacet : byte {
    /// <summary><c>1</c> while the player's control applications name the tabletop's placement, <c>0</c> otherwise.</summary>
    Engaged,
    /// <summary>The cell the player's pointer ray meets on the playing surface (<see cref="WorldTabletopFrame.TryPointerCell"/>),
    /// or <c>-1</c> for no ray or a ray off the board.</summary>
    Pointer,
    /// <summary>The side of the board the player plays from: the chair it holds, or before it sits the edge of the
    /// authored chair nearest its body (<see cref="WorldTabletopFrame.SeatSide"/>), 0 through 3, or <c>-1</c> for no
    /// live body.</summary>
    Side,
}
/// <summary>One player at an engageable tabletop (<c>$board:engaged|pointer|side:&lt;row&gt;:&lt;seat&gt;|&lt;bodyRef&gt;</c>):
/// whether it sits at the board, the cell it points at, or the side it plays from — the reads a world's own rules turn
/// a player's input into play with. The player is a body, named by a local seat's number or any body reference, a
/// chair's holder (<see cref="CompiledBodyRefKind.Chair"/>) among them, and is read through the identity that occupies
/// that body, a local seat's or a remote peer's alike. Every value derives in fixed point from the document, that
/// identity's application set, the body's position and its pointer ray.</summary>
public sealed class BoardSeatOperand : WorldOperandFact {
    /// <summary>Initializes a new instance of the <see cref="BoardSeatOperand"/> class.</summary>
    /// <param name="row">The board row the read names.</param>
    /// <param name="placementId">The id of the placement whose board facet carries the row's topology and an
    /// engagement.</param>
    /// <param name="body">The body that plays.</param>
    /// <param name="facet">The facet the read reports.</param>
    public BoardSeatOperand(string row, string placementId, CompiledBodyRef body, BoardSeatFacet facet) : base(CellKind.Int) {
        Row = row;
        PlacementId = placementId;
        Body = body;
        Facet = facet;
    }

    /// <summary>Gets the body that plays.</summary>
    public CompiledBodyRef Body { get; }
    /// <summary>Gets the facet the read reports.</summary>
    public BoardSeatFacet Facet { get; }
    /// <summary>Gets the id of the placement carrying the tabletop.</summary>
    public string PlacementId { get; }
    /// <summary>Gets the board row the read names.</summary>
    public string Row { get; }
}
/// <summary>A <c>$pair:&lt;bodyRefA&gt;:&lt;bodyRefB&gt;</c> cell key, resolved from the two bodies' indices at evaluation.</summary>
public sealed class PairKeyFact {
    public PairKeyFact(CompiledBodyRef bodyA, CompiledBodyRef bodyB) {
        BodyA = bodyA;
        BodyB = bodyB;
    }

    public CompiledBodyRef BodyA { get; }
    public CompiledBodyRef BodyB { get; }
}
/// <summary>What one identity record read answers (<see cref="IdentityRecordOperand"/>).</summary>
public enum IdentityRecordRead : byte {
    /// <summary>One field of the live instance in a slot (<see cref="WorldRuleFacts.RecordPrefix"/>).</summary>
    Field,
    /// <summary>One field of the lowest live instance whose key field holds a literal, or that instance's slot when no
    /// field is named (<see cref="WorldRuleFacts.RecordFindPrefix"/>).</summary>
    Find,
    /// <summary>The live instances of a pool, or those whose key field holds a literal
    /// (<see cref="WorldRuleFacts.RecordCountPrefix"/>).</summary>
    Count,
    /// <summary>The slot the next claim of a pool takes (<see cref="WorldRuleFacts.RecordFreePrefix"/>).</summary>
    Free,
}
/// <summary>One read of the record store on the identity a body drives under: a field, a match, a count or the next free
/// slot of one of its pools.</summary>
/// <remarks>A field reads in fixed point: an integer as itself, a fixed-point value exactly, a flag as <c>0</c> or
/// <c>1</c>, and a text field compared with <see cref="Text"/> as <c>1</c> when equal and <c>0</c> otherwise. A field read
/// is absent for a body under no identity, a slot holding no live instance, a pool or field the store does not hold, or a
/// text field read with no text. A slot (a match with no field, or the next free slot) reads <c>-1</c> for none, and a
/// count reads <c>0</c>.</remarks>
public sealed class IdentityRecordOperand : WorldOperandFact {
    /// <summary>The <see cref="Slot"/> value naming the swept key, read as a slot index.</summary>
    public const int EachSlot = -1;

    /// <summary>Initializes a new instance of the <see cref="IdentityRecordOperand"/> class.</summary>
    /// <param name="body">The compiled body reference.</param>
    /// <param name="read">What the read answers.</param>
    /// <param name="pool">The pool on the identity's own document.</param>
    /// <param name="slot">The non-negative slot a <see cref="IdentityRecordRead.Field"/> read names, or
    /// <see cref="EachSlot"/> for the swept key; ignored by the other reads.</param>
    /// <param name="field">The field read, or <see langword="null"/> for a read that answers a slot or a count.</param>
    /// <param name="keyField">The field a match compares, or <see langword="null"/> for none.</param>
    /// <param name="keyValue">The literal a match compares the key field with, or <see langword="null"/> for none.</param>
    /// <param name="text">The text a text field read is compared with, or <see langword="null"/> to read a number.</param>
    public IdentityRecordOperand(CompiledBodyRef body, IdentityRecordRead read, CellName pool, int slot, CellName? field, CellName? keyField, string? keyValue, string? text = null) : base(((field is not null) ? CellKind.Fixed : CellKind.Int)) {
        Body = body;
        Field = field;
        KeyField = keyField;
        KeyValue = keyValue;
        Pool = pool;
        Read = read;
        Slot = slot;
        Text = text;
    }

    /// <summary>Gets the compiled body reference.</summary>
    public CompiledBodyRef Body { get; }
    /// <summary>Gets the field read, or <see langword="null"/> for a read that answers a slot or a count.</summary>
    public CellName? Field { get; }
    /// <summary>Gets the field a match compares, or <see langword="null"/> for none.</summary>
    public CellName? KeyField { get; }
    /// <summary>Gets the literal a match compares the key field with, or <see langword="null"/> for none.</summary>
    public string? KeyValue { get; }
    /// <summary>Gets the pool on the identity's own document.</summary>
    public CellName Pool { get; }
    /// <summary>Gets what the read answers.</summary>
    public IdentityRecordRead Read { get; }
    /// <summary>Gets the slot a <see cref="IdentityRecordRead.Field"/> read names, or <see cref="EachSlot"/>.</summary>
    public int Slot { get; }
    /// <summary>Gets the text a text field read is compared with, or <see langword="null"/> to read a number.</summary>
    public string? Text { get; }

    /// <summary>Answers this read from an identity's record store as it stands.</summary>
    /// <param name="identity">The identity the addressed body drives under, or <see langword="null"/> for none.</param>
    /// <param name="slot">The slot a <see cref="IdentityRecordRead.Field"/> read names, its <see cref="EachSlot"/>
    /// resolved to the swept key's index by the host; ignored by the other reads.</param>
    /// <returns>The fact, as this type's remarks describe.</returns>
    public Fact Answer(WorldIdentity? identity, int slot) {
        switch (Read) {
            case IdentityRecordRead.Count:
                return Fact.Finite(kind: CellKind.Int, value: ((identity is null)
                    ? 0L
                    : (((KeyField is { } countField) && (KeyValue is { } countValue))
                        ? identity.MatchRecords(count: true, field: countField, literal: countValue, pool: Pool)
                        : identity.CountRecords(pool: Pool))));
            case IdentityRecordRead.Free:
                return Fact.Finite(kind: CellKind.Int, value: ((identity is null) ? -1L : identity.FreeRecordSlot(pool: Pool)));
            case IdentityRecordRead.Find: {
                var found = (((identity is not null) && (KeyField is { } findField) && (KeyValue is { } findValue))
                    ? identity.MatchRecords(count: false, field: findField, literal: findValue, pool: Pool)
                    : -1);

                return (Field is { } read)
                    ? FieldAt(identity: identity, slot: found, field: read)
                    : Fact.Finite(kind: CellKind.Int, value: found);
            }
            default:
                return (Field is { } field) ? FieldAt(identity: identity, slot: slot, field: field) : Fact.Absent(kind: CellKind.Fixed);
        }
    }

    private Fact FieldAt(WorldIdentity? identity, int slot, CellName field) {
        if ((identity is null) || (slot < 0) || !identity.TryReadRecord(field: field, pool: Pool, slot: slot, value: out var value)) {
            return Fact.Absent(kind: CellKind.Fixed);
        }
        if (Text is { } text) {
            return ((value.Kind == CellKind.Text)
                ? Fact.Finite(value: (string.Equals(a: value.AsText, b: text, comparisonType: StringComparison.Ordinal) ? FixedQ4816.One : FixedQ4816.Zero))
                : Fact.Absent(kind: CellKind.Fixed));
        }

        return value.Kind switch {
            CellKind.Int => Fact.Finite(value: FixedQ4816.FromInteger(value: value.AsInt)),
            CellKind.Fixed => Fact.Finite(value: FixedQ4816.FromRawBits(value: value.AsFixed)),
            CellKind.Bool => Fact.Finite(value: (value.AsBool ? FixedQ4816.One : FixedQ4816.Zero)),
            _ => Fact.Absent(kind: CellKind.Fixed),
        };
    }
}
/// <summary>Whether the principal holding a body (a local seat's, or a remote participant's) holds a membership row in a
/// group of the world's own <c>groups</c> section (<see cref="WorldRuleFacts.InGroupPrefix"/>): <c>1</c> while it does,
/// <c>0</c> otherwise, for a group the document does not declare, or for a reference resolving to no live body.</summary>
public sealed class GroupMemberOperand : WorldOperandFact {
    /// <summary>Initializes a new instance of the <see cref="GroupMemberOperand"/> class.</summary>
    /// <param name="body">The compiled body reference.</param>
    /// <param name="group">The group's id.</param>
    public GroupMemberOperand(CompiledBodyRef body, string group) : base(CellKind.Int) {
        Body = body;
        Group = group;
    }

    /// <summary>Gets the compiled body reference.</summary>
    public CompiledBodyRef Body { get; }
    /// <summary>Gets the group's id.</summary>
    public string Group { get; }
}/// <summary>The index of the body a reference names (<see cref="WorldRuleFacts.BodyIndexPrefix"/>): a literal index, the
/// index a sweep bound, or the index a cell holds; <c>-1</c> for a reference that names no body.</summary>
public sealed class BodyIndexOperand : WorldOperandFact {
    /// <summary>Initializes a new instance of the <see cref="BodyIndexOperand"/> class.</summary>
    /// <param name="body">The compiled body reference.</param>
    public BodyIndexOperand(CompiledBodyRef body) : base(CellKind.Int) => Body = body;

    /// <summary>Gets the compiled body reference.</summary>
    public CompiledBodyRef Body { get; }
}