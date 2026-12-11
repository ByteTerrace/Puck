namespace Puck.World;

/// <summary>What a recipient may read of a world's field rows, as a stream's lattice disclosure asks it: whether a row
/// reaches it whole, and otherwise which of its cells do. <see cref="WorldRecipientView"/> answers it for a live
/// recipient.</summary>
public interface IWorldFieldDisclosure {
    /// <summary>Returns whether a named row reaches the recipient whole.</summary>
    /// <param name="row">The row's name.</param>
    /// <returns><see langword="true"/> when every cell of the row reaches the recipient.</returns>
    bool ReadsWhole(string row);
    /// <summary>Resolves a row's name to its catalog ordinal.</summary>
    /// <param name="row">The row's name.</param>
    /// <param name="ordinal">The row's ordinal, or -1 when no such row is declared.</param>
    /// <returns><see langword="true"/> when the row resolves.</returns>
    bool TryResolveRow(string row, out int ordinal);
    /// <summary>Returns whether a row reaches the recipient whole.</summary>
    /// <param name="row">The row's catalog ordinal.</param>
    /// <returns><see langword="true"/> when every cell of the row reaches the recipient.</returns>
    bool ReadsWhole(int row);
    /// <summary>Returns whether one cell of a row reaches the recipient.</summary>
    /// <param name="row">The row's catalog ordinal.</param>
    /// <param name="key">The cell's key, or <see langword="null"/> for the row's slot cell.</param>
    /// <returns><see langword="true"/> when the cell reaches the recipient.</returns>
    bool Discloses(int row, string? key);
}
