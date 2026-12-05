using System.Numerics;

namespace Puck.SdfVm;

/// <summary>The keyed words of the irradiance volume's occluded-light masks (<see cref="SdfMeshProbeLightMasks"/>): the
/// header, then each level's table and reverse map, laid out for one volume layout and one set of tables. Immutable; a
/// commit keys the device's masks again only when its tables are another instance, and an equal rebuild keeps the
/// instance (<see cref="Reuse"/>).</summary>
public sealed class SdfMeshProbeLightTables {
    private readonly int[][] m_tables;
    private readonly int[] m_counts;

    private SdfMeshProbeLightTables(uint[] words, int slots, int totalWords, int[][] tables, int[] counts) {
        Words = words;
        Slots = slots;
        TotalWords = totalWords;
        m_tables = tables;
        m_counts = counts;
    }

    /// <summary>Gets the keyed words: the header and every level's table and reverse map, uploaded whole at a keying.</summary>
    public uint[] Words { get; }
    /// <summary>Gets the volume's slots the masks cover.</summary>
    public int Slots { get; }
    /// <summary>Gets the words the mask buffer holds under these tables: the header, the keyed region, then every slot's
    /// mask at <see cref="SdfMeshProbeLightMasks.MostMaskWords"/> words.</summary>
    public int TotalWords { get; }

    /// <summary>Lays out the keyed words for a volume whose level <c>l</c> holds <c>counts[l]</c> slots after the finer
    /// levels', keying each level to its sorted table of light indices.</summary>
    /// <param name="counts">The slots of each level, finest first, <see cref="SdfMeshIrradianceProbe.Levels"/> of
    /// them.</param>
    /// <param name="tables">Each level's light indices, ascending and distinct, at most
    /// <see cref="SdfMeshProbeLightMasks.MostLights"/> of them.</param>
    /// <returns>The tables.</returns>
    /// <exception cref="ArgumentException">A table holds more than <see cref="SdfMeshProbeLightMasks.MostLights"/> lights.</exception>
    public static SdfMeshProbeLightTables Of(ReadOnlySpan<int> counts, ReadOnlySpan<List<int>> tables) {
        var keyed = 0;
        var slots = 0;

        for (var level = 0; (level < SdfMeshIrradianceProbe.Levels); level++) {
            var table = tables[level];

            if (table.Count > SdfMeshProbeLightMasks.MostLights) { throw new ArgumentException(message: "A level's table holds at most MostLights lights.", paramName: nameof(tables)); }
            keyed += (table.Count + ((table.Count == 0) ? 0 : (table[^1] + 1)));
            slots += counts[level];
        }

        // The masks stand past a keyed region of a power-of-two capacity, so a keying that stays within it moves none of them.
        var maskBase = checked(SdfMeshProbeLightMasks.HeaderWords + (int)BitOperations.RoundUpToPowerOf2(value: (uint)Math.Max(val1: keyed, val2: 1)));
        var words = new uint[SdfMeshProbeLightMasks.HeaderWords + keyed];
        var kept = new int[SdfMeshIrradianceProbe.Levels][];
        var cursor = SdfMeshProbeLightMasks.HeaderWords;
        var slotBase = 0;

        words[SdfMeshProbeLightMasks.SlotsWord] = (uint)slots;
        for (var level = 0; (level < SdfMeshIrradianceProbe.Levels); level++) {
            var table = tables[level];
            var fields = words.AsSpan(start: (SdfMeshProbeLightMasks.LevelWord + (level * SdfMeshProbeLightMasks.LevelWords)), length: SdfMeshProbeLightMasks.LevelWords);
            var mapCount = ((table.Count == 0) ? 0 : (table[^1] + 1));

            fields[SdfMeshProbeLightMasks.SlotBaseField] = (uint)slotBase;
            fields[SdfMeshProbeLightMasks.SlotCountField] = (uint)counts[level];
            fields[SdfMeshProbeLightMasks.MaskWordsField] = (uint)SdfMeshProbeLightMasks.MaskWordsOf(count: table.Count);
            fields[SdfMeshProbeLightMasks.MaskBaseField] = (uint)checked(maskBase + (slotBase * SdfMeshProbeLightMasks.MostMaskWords));
            fields[SdfMeshProbeLightMasks.TableBaseField] = (uint)cursor;
            fields[SdfMeshProbeLightMasks.TableCountField] = (uint)table.Count;
            fields[SdfMeshProbeLightMasks.MapBaseField] = (uint)(cursor + table.Count);
            fields[SdfMeshProbeLightMasks.MapCountField] = (uint)mapCount;
            for (var rank = 0; (rank < table.Count); rank++) {
                words[cursor + rank] = (uint)table[rank];
                words[cursor + table.Count + table[rank]] = (uint)(rank + 1);
            }
            kept[level] = [.. table];
            cursor += (table.Count + mapCount);
            slotBase += counts[level];
        }
        return new SdfMeshProbeLightTables(words: words, slots: slots, totalWords: checked(maskBase + (slots * SdfMeshProbeLightMasks.MostMaskWords)), tables: kept, counts: counts.ToArray());
    }
    /// <summary>Returns <paramref name="previous"/> where it keys exactly what <paramref name="next"/> keys, else
    /// <paramref name="next"/>, so equal tables stay one instance and key the device once.</summary>
    /// <param name="previous">The tables keyed before, or <see langword="null"/> for none.</param>
    /// <param name="next">The tables just laid out.</param>
    /// <returns>The tables to key.</returns>
    public static SdfMeshProbeLightTables Reuse(SdfMeshProbeLightTables? previous, SdfMeshProbeLightTables next) =>
        (((previous is not null) && previous.Words.AsSpan().SequenceEqual(other: next.Words)) ? previous : next);
    /// <summary>Returns the levels whose masks a keying under these tables rebuilds, a bit a level, over masks keyed under
    /// <paramref name="previous"/>: each level whose table changed, and every level where the masks moved (another
    /// layout, or a keyed region of another capacity) or nothing was keyed.</summary>
    /// <param name="previous">The tables the masks were keyed under, or <see langword="null"/> for none.</param>
    /// <returns>The levels' bits.</returns>
    public int ChangedLevels(SdfMeshProbeLightTables? previous) {
        var all = ((1 << SdfMeshIrradianceProbe.Levels) - 1);

        if ((previous is null) || (previous.TotalWords != TotalWords) || !previous.m_counts.AsSpan().SequenceEqual(other: m_counts)) { return all; }

        var changed = 0;

        for (var level = 0; (level < SdfMeshIrradianceProbe.Levels); level++) {
            if (!previous.m_tables[level].AsSpan().SequenceEqual(other: m_tables[level])) { changed |= (1 << level); }
        }
        return changed;
    }
    /// <summary>Returns a level's first slot and its slot count.</summary>
    /// <param name="level">The level, finest first.</param>
    /// <returns>The level's slots.</returns>
    public (int First, int Count) SlotsOf(int level) {
        var first = 0;

        for (var finer = 0; (finer < level); finer++) { first += m_counts[finer]; }
        return (first, m_counts[level]);
    }
}
