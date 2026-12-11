namespace Puck.World;

/// <summary>What a recipient may read of a world's field rows, as a stream's lattice disclosure asks it: a field grid is
/// disclosed whole or not at all, so the one question is whether a row reaches the recipient whole.
/// <see cref="WorldRecipientView"/> answers it for a live recipient.</summary>
public interface IWorldFieldDisclosure {
    /// <summary>Returns whether a named row reaches the recipient whole.</summary>
    /// <param name="row">The row's name.</param>
    /// <returns><see langword="true"/> when every cell of the row reaches the recipient.</returns>
    bool ReadsWhole(string row);
}
