using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World.Client;

/// <summary>
/// The lattice rows a world's shade programs read with <c>field</c>, as the renderer carries them (<see cref="SdfShadeField"/>):
/// each name a program of the world's shades table reads (<see cref="SdfShadeOps.FieldsOf"/>), resolved to its region's
/// lattice and row as a placement program's read is (a <c>region/row</c> name to that region's row, a bare <c>row</c> to
/// the first region holding it), and copied from the state mirror, which delivers the row whole because the presentation
/// manifest registers every row a shade program reads. A name no region resolves is carried by no field, and its reads
/// find zero.
/// <para><see cref="Follow"/> is called by one thread at a time. It answers the list it last published while no row moved,
/// so the renderer repacks the table only when a value did.</para>
/// </summary>
public sealed class WorldShadeFields {
    private static readonly WorldDocumentDerivedTable<uint[]> LaneKeys = new();

    /// <summary>Returns the key of each of the world's render lanes' names (<see cref="SdfShadeOps.NameKey"/>), in lane
    /// order, which a shade program's <c>lane</c> read finds its lane by (<see cref="SdfFrameContent.LaneKeys"/>); the
    /// same array for every call on one definition.</summary>
    /// <param name="definition">The world definition whose <c>render.lanes</c> name the lanes.</param>
    /// <returns>The keys; empty for a world that declares no lane.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static IReadOnlyList<uint> LaneKeysOf(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return LaneKeys.GetValue(definition: definition, derive: static definition => [
            .. (definition.Render.Lanes ?? []).Take(count: WorldRenderDefaults.MaxLanes).Select(selector: static lane => SdfShadeOps.NameKey(name: lane.Name)),
        ]);
    }

    private sealed class Entry(string name, WorldFieldLatticeDefinition lattice, StateBinding binding) {
        public readonly string Name = name;
        public readonly WorldFieldLatticeDefinition Lattice = lattice;
        public readonly StateBinding Binding = binding;
        public int Changed = int.MinValue;
        public SdfShadeField? Field;
    }

    private WorldDefinition? m_definition;
    private Entry[] m_entries = [];
    private IReadOnlyList<SdfShadeField> m_published = [];

    /// <summary>Returns the rows the definition's shade programs read, at the mirror's presented values.</summary>
    /// <param name="definition">The world definition whose shades table and field regions name the rows.</param>
    /// <param name="mirror">The client's state mirror, which holds the rows' values.</param>
    /// <returns>The fields, the same list as the last call while no row moved; empty for a world whose shade programs read
    /// none.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="mirror"/> is
    /// <see langword="null"/>.</exception>
    public IReadOnlyList<SdfShadeField> Follow(WorldDefinition definition, WorldStateMirror mirror) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: mirror);
        if (!ReferenceEquals(objA: definition, objB: m_definition)) { Shape(definition: definition); }

        var moved = false;

        foreach (var entry in m_entries) {
            var slot = mirror.SlotOf(binding: in entry.Binding, conversion: WorldStateConversion.Row);

            if (slot < 0) { continue; }
            var changed = mirror.Changed(slot: slot);

            if ((changed == entry.Changed) && (entry.Field is not null)) { continue; }
            var lattice = entry.Lattice;
            var cells = checked(lattice.Width * lattice.Layers * lattice.Depth);
            var values = mirror.RowValues(slot: slot);

            if (values.Length < cells) { continue; }
            var copied = new float[cells];

            for (var cell = 0; (cell < cells); cell++) { copied[cell] = (float)values[cell]; }
            entry.Field = new SdfShadeField(cell: lattice.CellSize, columns: lattice.Width, layers: lattice.Layers, name: entry.Name,
                origin: lattice.Origin.Value, rows: lattice.Depth, values: copied);
            entry.Changed = changed;
            moved = true;
        }
        if (moved) { m_published = [.. m_entries.Where(predicate: static entry => (entry.Field is not null)).Select(selector: static entry => entry.Field!).Take(count: SdfFrameSampled.MaxFields)]; }
        return m_published;
    }

    // Resolves every name the definition's shade programs read to its lattice and row.
    private void Shape(WorldDefinition definition) {
        var entries = new List<Entry>();
        var names = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var shade in (definition.ShadesRaw?.Values ?? [])) {
            foreach (var name in SdfShadeOps.FieldsOf(definition: shade)) {
                if (!names.Add(item: name)) { continue; }
                var (regionName, row) = SdfSpatialProgram.SplitField(field: name);
                var region = definition.FieldRegions.FirstOrDefault(predicate: region =>
                    (((regionName is null) || (region.Name == regionName)) && region.Fields.Any(predicate: field => (field.Name == row))));

                if (region is not null) { entries.Add(item: new Entry(binding: new StateBinding(Key: null, Row: row, Target: false), lattice: region.Lattice, name: name)); }
            }
        }
        m_definition = definition;
        m_entries = [.. entries];
        m_published = [];
    }
}
