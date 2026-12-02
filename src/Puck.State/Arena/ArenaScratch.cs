using Puck.Abstractions.Memory;

namespace Puck.State;

/// <summary>The working storage one arena's evaluation borrows and returns (<see cref="ScratchContext"/>): the buffers
/// a board transform, a sort, a vector ranking, or an expression's value stack would otherwise size from the document on
/// the machine stack. A borrow is as wide as the document asks, so a ceiling bounds work and memory rather than stack
/// depth. It serves the one evaluation its owner has in flight and is not thread-safe.</summary>
[Replaceable(root: typeof(StateArena))]
public sealed class ArenaScratch : ScratchContext {
    /// <summary>Gets or sets the destination key while a state write evaluates its value.</summary>
    public CellKey WriteKey { get; set; }
}
