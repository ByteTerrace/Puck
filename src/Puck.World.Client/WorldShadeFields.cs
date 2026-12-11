using Puck.SdfVm;
using Puck.SignedDistance;

namespace Puck.World.Client;

/// <summary>
/// The lattice rows a world's shade programs read with <c>field</c>, as the renderer carries them (<see cref="SdfShadeField"/>):
/// each name a program of the world's shades table reads (<see cref="SdfShadeOps.FieldsOf"/>), resolved to its region's
/// lattice and row as a placement program's read is (a <c>region/row</c> name to that region's row, a bare <c>row</c> to
/// the first region holding it). Each binding holds the delivered float cells and lets the renderer follow their changes.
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

    private WorldDefinition? m_definition;
    private WorldStateMirror? m_mirror;
    private IReadOnlyDictionary<string, SdfShadeDefinition>? m_shades;
    private IReadOnlyList<WorldFieldsSection>? m_regions;
    private IReadOnlyList<SdfShadeField> m_published = [];
    private ulong m_rows;

    /// <summary>Returns the live rows the definition's shade programs read.</summary>
    /// <param name="definition">The world definition whose shades table and field regions name the rows.</param>
    /// <param name="mirror">The mirror which locates the delivered view.</param>
    /// <returns>The field bindings, reused while their definitions stand.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> or <paramref name="mirror"/> is
    /// <see langword="null"/>.</exception>
    public IReadOnlyList<SdfShadeField> Follow(WorldDefinition definition, WorldStateMirror mirror) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentNullException.ThrowIfNull(argument: mirror);
        // A delivered row the bindings hold may be replaced without the definition moving (a row the stream's field image
        // shares, WorldFieldImage), which the rows' generation says.
        var rows = mirror.FieldRowsGeneration;

        if (!ReferenceEquals(objA: definition, objB: m_definition) || !ReferenceEquals(objA: mirror, objB: m_mirror) || (rows != m_rows)) {
            var shades = definition.ShadesRaw;
            var regions = definition.FieldRegions;

            if (!ReferenceEquals(objA: shades, objB: m_shades) || !ReferenceEquals(objA: regions, objB: m_regions) ||
                !ReferenceEquals(objA: mirror, objB: m_mirror) || (rows != m_rows)) {
                m_published = Shape(mirror: mirror, regions: regions, shades: shades);
                m_shades = shades;
                m_regions = regions;
                m_mirror = mirror;
                m_rows = rows;
            }
            m_definition = definition;
        }
        return m_published;
    }

    private static IReadOnlyList<SdfShadeField> Shape(IReadOnlyDictionary<string, SdfShadeDefinition>? shades,
        IReadOnlyList<WorldFieldsSection> regions, WorldStateMirror mirror) {
        if ((shades is null) || (regions.Count == 0)) { return []; }
        var fields = new List<SdfShadeField>();
        var names = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var shade in shades.Values) {
            foreach (var name in SdfShadeOps.FieldsOf(definition: shade)) {
                if (!names.Add(item: name)) { continue; }
                var (regionName, row) = SdfSpatialProgram.SplitField(field: name);
                var region = regions.FirstOrDefault(predicate: region =>
                    (((regionName is null) || (region.Name == regionName)) && region.Fields.Any(predicate: field => (field.Name == row))));

                if ((region is null) || (mirror.FieldCells(region: region.Name, row: row) is not { } cells)) { continue; }
                var lattice = cells.Lattice;

                fields.Add(item: new SdfShadeField(cell: lattice.CellSize, columns: lattice.Width, layers: lattice.Layers,
                    name: name, origin: lattice.Origin.Value, rows: lattice.Depth, values: cells));
                if (fields.Count == SdfFrameSampled.MaxFields) { return fields; }
            }
        }
        return fields;
    }
}
