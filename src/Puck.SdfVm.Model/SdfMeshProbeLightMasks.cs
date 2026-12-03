using Puck.Maths;

namespace Puck.SdfVm;

/// <summary>The layout of the irradiance volume's occluded-light masks (<c>sdfMeshIrradianceLights</c>), generated into the
/// kernels by <see cref="SdfIsaHlsl"/>. Each level of the volume keys its probes' traced lights to a compact table: the
/// sorted indices, in the frame's lights table, of every light a probe of the level's window can trace. A slot's mask has
/// bit <c>r</c> set when its probe traced the table's light <c>r</c> and found it occluded, so a light the probe did not
/// trace, or the table does not hold, reads visible. A reader turns a light index into its rank through the level's
/// reverse map, and a probe lookup ORs its corners' masks and walks the set bits.
/// <para>The buffer holds, in words: a header of <see cref="HeaderWords"/>, the slots it covers in
/// <see cref="SlotsWord"/> and each level's <see cref="LevelWords"/> from <see cref="LevelWord"/>; then each level's table
/// and reverse map (the keyed words, uploaded whole when a table changes); then each level's masks, a level's slots in
/// slot order, <see cref="MaskWordsOf"/> its table's count words a slot. A buffer whose slots word is zero keys nothing,
/// and every light reads visible.</para>
/// <para>Invariant: a mask is read only under the map it was written with. A table change (a window's move, a light added,
/// removed or moved, a relayout) uploads the keyed words and rebuilds every mask from the device table's list plane
/// (<see cref="SdfMeshIrradianceProbe.ListPlaneWord"/>) in one submission, before any later reader runs.</para></summary>
public static class SdfMeshProbeLightMasks {
    /// <summary>The header word holding the slots the masks cover: the volume's slots under the layout they were keyed
    /// for, zero when nothing is keyed.</summary>
    public const int SlotsWord = 0;
    /// <summary>The first header word of the levels' fields, <see cref="LevelWords"/> a level, finest first.</summary>
    public const int LevelWord = 4;
    /// <summary>The header words of one level.</summary>
    public const int LevelWords = 8;
    /// <summary>A level's field holding its first slot in the volume.</summary>
    public const int SlotBaseField = 0;
    /// <summary>A level's field holding its slot count.</summary>
    public const int SlotCountField = 1;
    /// <summary>A level's field holding the mask words of each of its slots (<see cref="MaskWordsOf"/>), zero for an empty
    /// table.</summary>
    public const int MaskWordsField = 2;
    /// <summary>A level's field holding the word its first slot's mask begins at.</summary>
    public const int MaskBaseField = 3;
    /// <summary>A level's field holding the word its table begins at: the table's light indices ascending, rank order.</summary>
    public const int TableBaseField = 4;
    /// <summary>A level's field holding its table's count.</summary>
    public const int TableCountField = 5;
    /// <summary>A level's field holding the word its reverse map begins at: a word a light index, the light's rank plus
    /// one, zero for a light the table does not hold.</summary>
    public const int MapBaseField = 6;
    /// <summary>A level's field holding its reverse map's length: one more than the greatest index its table holds, zero
    /// for an empty table. A light index at or past it is not held.</summary>
    public const int MapCountField = 7;
    /// <summary>The header's words.</summary>
    public const int HeaderWords = (LevelWord + (SdfMeshIrradianceProbe.Levels * LevelWords));
    /// <summary>The bits of one mask unit: a mask grows in 128-bit units, so a table's width follows its count.</summary>
    public const int UnitBits = 128;

    /// <summary>Returns the words one slot's mask takes for a table of <paramref name="count"/> lights: the count rounded
    /// up to whole 128-bit units.</summary>
    /// <param name="count">The table's count, not negative.</param>
    /// <returns>The words, zero for an empty table.</returns>
    public static int MaskWordsOf(int count) => (count.CeilingDivide(divisor: UnitBits) * (UnitBits / 32));
}
