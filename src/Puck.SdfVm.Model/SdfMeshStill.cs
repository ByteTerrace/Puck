namespace Puck.SdfVm;

/// <summary>The layout of a residency's still words: the upload's one answer, for every staged draw, to whether it stands
/// where the residency's preceding consumed frame placed it, which the still kernel (<c>passes/sdf-mesh-still.comp.hlsl</c>)
/// writes from the draw records and the previous tables once the upload has copied and seeded them, and every reader of a
/// draw's motion reads in place of comparing the records itself (<c>frame/sdf-reprojection.hlsli</c>). A word holds
/// <see cref="Draws"/> draws, <see cref="Bits"/> bits each, draw <c>d</c> from bit <c>(d % Draws) * Bits</c>. What depends on
/// a view (its pose overlay, the viewer a thinned draw thins from, the preceding flow a bent draw's lean reads) the readers
/// test themselves, where the bits say it bears on the draw.</summary>
public static class SdfMeshStill {
    /// <summary>The draws one word holds.</summary>
    public const int Draws = 8;
    /// <summary>The bits one draw holds.</summary>
    public const int Bits = 4;
    /// <summary>The bit of a draw no skin or displacement moves, whose pose words are the previous table's and, riding its
    /// frame slot, whose slot's row is the previous table's.</summary>
    public const uint Placed = 1u;
    /// <summary>The bit of a draw that thins with its viewer (the record's thin flag).</summary>
    public const uint Thinned = 2u;
    /// <summary>The bit of a draw that bends (the record's bend flag).</summary>
    public const uint Bends = 4u;

    /// <summary>Returns the words that hold <paramref name="draws"/> draws' bits.</summary>
    /// <param name="draws">The staged draws.</param>
    /// <returns>The words.</returns>
    public static int WordsOf(int draws) => ((draws + (Draws - 1)) / Draws);
}
