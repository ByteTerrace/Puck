namespace Puck.SdfVm;

/// <summary>The keyed words of the irradiance volume's occluded-light masks (<see cref="SdfMeshProbeLightMasks"/>): the
/// header, then each level's table and reverse map, laid out for one volume layout and one set of tables. Immutable; a
/// commit keys the device's masks again only when its tables are another instance, and an equal rebuild keeps the
/// instance (<see cref="Reuse"/>).</summary>
internal sealed class SdfMeshProbeLightTables {
    private SdfMeshProbeLightTables(uint[] words, int slots, int totalWords) {
        Words = words;
        Slots = slots;
        TotalWords = totalWords;
    }

    /// <summary>Gets the keyed words: the header and every level's table and reverse map, uploaded whole at a keying.</summary>
    public uint[] Words { get; }
    /// <summary>Gets the volume's slots the masks cover.</summary>
    public int Slots { get; }
    /// <summary>Gets the words the mask buffer holds under these tables: the keyed words, then every level's masks.</summary>
    public int TotalWords { get; }

    /// <summary>Lays out the keyed words for a volume whose level <c>l</c> holds <c>counts[l]</c> slots after the finer
    /// levels', keying each level to its sorted table of light indices.</summary>
    /// <param name="counts">The slots of each level, finest first, <see cref="SdfMeshIrradianceProbe.Levels"/> of
    /// them.</param>
    /// <param name="tables">Each level's light indices, ascending and distinct.</param>
    /// <returns>The tables.</returns>
    public static SdfMeshProbeLightTables Of(ReadOnlySpan<int> counts, ReadOnlySpan<List<int>> tables) {
        var keyed = SdfMeshProbeLightMasks.HeaderWords;
        var slots = 0;

        for (var level = 0; (level < SdfMeshIrradianceProbe.Levels); level++) {
            var table = tables[level];

            keyed += (table.Count + ((table.Count == 0) ? 0 : (table[^1] + 1)));
            slots += counts[level];
        }

        var words = new uint[keyed];
        var cursor = SdfMeshProbeLightMasks.HeaderWords;
        var masks = keyed;
        var slotBase = 0;

        words[SdfMeshProbeLightMasks.SlotsWord] = (uint)slots;
        for (var level = 0; (level < SdfMeshIrradianceProbe.Levels); level++) {
            var table = tables[level];
            var fields = words.AsSpan(start: (SdfMeshProbeLightMasks.LevelWord + (level * SdfMeshProbeLightMasks.LevelWords)), length: SdfMeshProbeLightMasks.LevelWords);
            var maskWords = SdfMeshProbeLightMasks.MaskWordsOf(count: table.Count);
            var mapCount = ((table.Count == 0) ? 0 : (table[^1] + 1));

            fields[SdfMeshProbeLightMasks.SlotBaseField] = (uint)slotBase;
            fields[SdfMeshProbeLightMasks.SlotCountField] = (uint)counts[level];
            fields[SdfMeshProbeLightMasks.MaskWordsField] = (uint)maskWords;
            fields[SdfMeshProbeLightMasks.MaskBaseField] = (uint)masks;
            fields[SdfMeshProbeLightMasks.TableBaseField] = (uint)cursor;
            fields[SdfMeshProbeLightMasks.TableCountField] = (uint)table.Count;
            fields[SdfMeshProbeLightMasks.MapBaseField] = (uint)(cursor + table.Count);
            fields[SdfMeshProbeLightMasks.MapCountField] = (uint)mapCount;
            for (var rank = 0; (rank < table.Count); rank++) {
                words[cursor + rank] = (uint)table[rank];
                words[cursor + table.Count + table[rank]] = (uint)(rank + 1);
            }
            cursor += (table.Count + mapCount);
            masks = checked(masks + (counts[level] * maskWords));
            slotBase += counts[level];
        }
        return new SdfMeshProbeLightTables(words: words, slots: slots, totalWords: masks);
    }
    /// <summary>Returns <paramref name="previous"/> where it keys exactly what <paramref name="next"/> keys, else
    /// <paramref name="next"/>, so equal tables stay one instance and key the device once.</summary>
    /// <param name="previous">The tables keyed before, or <see langword="null"/> for none.</param>
    /// <param name="next">The tables just laid out.</param>
    /// <returns>The tables to key.</returns>
    public static SdfMeshProbeLightTables Reuse(SdfMeshProbeLightTables? previous, SdfMeshProbeLightTables next) =>
        (((previous is not null) && previous.Words.AsSpan().SequenceEqual(other: next.Words)) ? previous : next);
}
