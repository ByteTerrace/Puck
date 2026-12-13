using Puck.Abstractions.Memory;

namespace Puck.State;

/// <summary>The working storage one arena's evaluation borrows and returns (<see cref="ScratchContext"/>): the buffers
/// a board transform, a sort, a vector ranking, or an expression's value stack would otherwise size from the document on
/// the machine stack. A borrow is as wide as the document asks, so a ceiling bounds work and memory rather than stack
/// depth. It serves the one evaluation its owner has in flight and is not thread-safe.</summary>
/// <remarks>An arena's own scratch (<see cref="StateArena.Scratch"/>) leases every element type that holds no reference
/// from native storage charged to the arena account (<see cref="ArenaMemory.Account"/>), freed with its arena; leases of
/// an element type that holds a reference stay managed. A scratch made on its own (<see cref="ArenaScratch()"/>) is
/// managed throughout.</remarks>
[Replaceable(root: typeof(StateArena))]
public sealed class ArenaScratch : ScratchContext {
    /// <summary>Initializes a scratch whose leases are managed arrays.</summary>
    public ArenaScratch() { }
    // An arena's own scratch: unmanaged leases are native, charged to the arena account as it stands now.
    internal ArenaScratch(IAllocationObserver? observer) : base(allocator: null, observer: observer) { }

    /// <summary>Gets or sets the destination key while a state write evaluates its value.</summary>
    public CellKey WriteKey { get; set; }
}
