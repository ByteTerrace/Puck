namespace Puck.World;

/// <summary>The world's host facet: one read per world operand fact, the two resolutions the world's body
/// references need, and the reads of the rows the world's own storage serves instead of the arena. The evaluator
/// that owns bodies, regions, machines, and channels implements it, and a fact naming
/// <see cref="IWorldFacts"/> as its facet type receives the instance as an argument.</summary>
/// <remarks>Every member is read on the tick path and allocates nothing.</remarks>
public interface IWorldFacts : IFacet {
    /// <summary>Reads bounded semantic input history or held continuation.</summary>
    Fact Read(WorldInputOperand operand);
    /// <summary>Returns the active body count.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(PopulationOperand operand);
    /// <summary>Returns whether every rigid body is at rest.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(PhysicsQuiescentOperand operand);
    /// <summary>Returns the music clock's phase error.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(ClockOperand operand);
    /// <summary>Returns a region placement's occupant count.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(RegionOccupancyOperand operand);
    /// <summary>Returns a placement's coverage by a spatial influence channel.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(PlacementInfluenceOperand operand);
    /// <summary>Returns one byte of a screen's machine memory.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(MachineMemoryOperand operand);
    /// <summary>Returns the body whose keyed-row cell is the extreme.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(ArgBodyOperand operand);
    /// <summary>Returns the distance between two bodies.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(BodyDistanceOperand operand);
    /// <summary>Returns whether two bodies see each other.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(LineOfSightOperand operand);
    /// <summary>Returns the ticks a parked body has left, or forever.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(ParkedOperand operand);
    /// <summary>Returns a body's uprightness.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(UprightOperand operand);
    /// <summary>Returns whether a body's fact bit holds.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(BodyFactOperand operand);
    /// <summary>Returns one world axis of a body's live position.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(BodyPositionOperand operand);
    /// <summary>Returns a number an aim answers for a body, solved along the aim its seat sent with this tick's input.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact; zero for a body that sends no aim.</returns>
    Fact Read(AimOperand operand);
    /// <summary>Returns a name an aim answers for a body.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The name, empty when there is none.</returns>
    Resolved<string> ReadName(AimNameOperand operand);
    /// <summary>Returns the identity of the occupant of a body as a number the host versions the read by: the body's
    /// index and admission generation, or zero for no body.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(PrincipalOperand operand);
    /// <summary>Returns the principal a body stands for, as the token a state row's audience names it by.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The token, empty when no body answers.</returns>
    Resolved<string> ReadName(PrincipalOperand operand);
    /// <summary>Returns one kinematic witness of a body's own step.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(BodyKinematicsOperand operand);
    /// <summary>Returns when the press action a body's kit binds to a channel last fired.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(BodyFiringOperand operand);
    /// <summary>Returns one read of the record store on the identity a body drives under.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(IdentityRecordOperand operand);
    /// <summary>Returns whether the principal holding a body is a member of a declared group.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(GroupMemberOperand operand);
    /// <summary>Returns one reading of the net a placement carries.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(NetOperand operand);
    /// <summary>Returns whether a body's participant holds a control application onto a screen.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(EngagedOperand operand);
    /// <summary>Returns one of a body's action-state slots.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(BodyStateOperand operand);
    /// <summary>Returns an adjacency link's staleness, in ticks.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(LinkStalenessOperand operand);
    /// <summary>Returns a seat's live composition-channel value.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(ChannelOperand operand);
    /// <summary>Returns a seat's pointer ray mapped through a screen.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(PointerOperand operand);
    /// <summary>Returns one facet of the contact event a <c>$contacts:</c> sweep bound to <c>$each</c>.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact; absent when no contact event is bound.</returns>
    Fact Read(ContactOperand operand);
    /// <summary>Returns one facet of the strike meeting a <c>strikes()</c> sweep bound to <c>$each</c>.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact; absent when no meeting is bound.</returns>
    Fact Read(StrikeOperand operand);
    /// <summary>Returns the body a tag-row walk chooses: the nearest tagged body, or a target query's pick.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(NearestOperand operand);
    /// <summary>Returns one facet of a body's navigation state.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(NavigationOperand operand);
    /// <summary>Returns whether a body's producer stands down for any of the operand's reasons.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(ProducerOperand operand);
    /// <summary>Returns one side of a body's carry: the other party's index, or -1 for none.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(CarryOperand operand);
    /// <summary>Returns the board cell under a body, or -1 off the board.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(BoardCellOfOperand operand);
    /// <summary>Returns one seat's engagement, pointed cell, or side at a tabletop.</summary>
    /// <param name="operand">The operand.</param>
    /// <returns>The fact.</returns>
    Fact Read(BoardSeatOperand operand);
    /// <summary>Returns the body index a compiled reference names for the evaluation in flight, or -1.</summary>
    /// <param name="bodyRef">The reference.</param>
    /// <returns>The index, or -1.</returns>
    int ResolveBody(in CompiledBodyRef bodyRef);
    /// <summary>Returns an already-admitted cell key a <c>$pair:</c> indirection names for the evaluation in flight.
    /// A writing effect admits a missing pair key inside its journal scope.</summary>
    /// <param name="key">The pair key.</param>
    /// <returns>The interned key.</returns>
    CellKey PairKey(PairKeyFact key);
    /// <summary>Returns one cell of a host-owned lattice row, whose values the world's own storage holds instead of
    /// the arena.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="cell">The cell's index in the row's topology.</param>
    /// <param name="value">The value, in the row's cell kind.</param>
    /// <returns><see langword="true"/> when the row is one this host serves and the index names a cell.</returns>
    bool TryReadHostOwnedCell(int rowOrdinal, int cell, out long value);
    /// <summary>Returns the one value a host-owned slot row holds.</summary>
    /// <param name="rowOrdinal">The row's catalog ordinal.</param>
    /// <param name="value">The value.</param>
    /// <returns><see langword="true"/> when the row is one this host serves.</returns>
    bool TryReadHostOwnedSlot(int rowOrdinal, out CellValue value);
}
