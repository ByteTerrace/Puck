
namespace Puck.World;

/// <summary>The document-anchored entrance to <see cref="TopologyCompilation"/>: a topology a placement's
/// <c>board</c> facet names is placed in that placement's resolved frame, its position and its yaw.</summary>
public static class WorldTopologyCompilation {
    private static readonly Puck.Abstractions.CodeDerivedTable<LatticeTopology, AnchoredCompile> Cache = new();

    private sealed class AnchoredCompile {
        public CompiledPlacementFrame Frame;
        public System.Numerics.Vector3 Origin;
        public CompiledTopology? Compiled;
    }

    /// <summary>Returns the placement carrying a named board. Offsets on that board use its frame.</summary>
    public static WorldPlacement? FindAnchor(WorldDefinition definition, string topologyName) =>
        WorldPlacementIndex.Of(placements: definition.Placements).BoardOf(topology: topologyName);

    /// <summary>Finds and compiles a discrete topology by name, anchored: a topology a placement's <c>board</c> facet
    /// names (<see cref="WorldPlacementBoard.Topology"/>) is placed in that placement's own
    /// <see cref="WorldDefinitionRows.ResolvedFrame"/>: its authored <c>origin</c> is a point of that frame, its own
    /// axes turn with the frame's yaw (<see cref="CompiledTopology.Heading"/>) and its lengths take the frame's scale,
    /// so a board, its cells and every position resolved against it turn and scale with the placement that carries it
    /// and match the glass it is drawn on. An unanchored topology (no placement's <c>board</c> facet names it) resolves exactly as
    /// authored, identical to <see cref="TopologyCompilation.Find(IReadOnlyList{LatticeTopology}?, string)"/>. The resolved frame keys the cached grid, so a move of the board or any parent moves its cells.</summary>
    /// <param name="definition">The document — resolves the anchor, if any.</param>
    /// <param name="name">The topology name.</param>
    /// <returns>The compiled topology, or null if absent or malformed.</returns>
    public static CompiledTopology? Find(WorldDefinition definition, string name) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        var topologies = definition.StateRaw?.Lattices;

        for (var index = 0; (index < (topologies?.Count ?? 0)); index++) {
            var topology = topologies![index];

            if (
                (topology is null) ||
                (topology.Name != name) ||
                !TopologyCompilation.Validates(topology: topology)
            ) {
                continue;
            }

            var anchor = FindAnchor(
                definition: definition,
                topologyName: name
            );

            if (anchor is null) {
                return TopologyCompilation.Find(
                    lattices: topologies,
                    name: name
                );
            }

            var cache = Cache.GetValue(
                topology,
                static _ => new AnchoredCompile()
            );

            lock (cache) {
                var frame = WorldDefinitionRows.ResolvedFrame(definition, anchor);
                var origin = topology.Origin.Value;
                if (cache.Compiled is null || cache.Frame != frame || cache.Origin != origin) {
                    cache.Origin = origin;
                    cache.Frame = frame;
                    cache.Compiled = TopologyCompilation.Compile(
                        topology: topology,
                        anchorPosition: frame.FixedPosition,
                        anchorYawRadians: frame.FixedYawRadians,
                        anchorScale: frame.FixedScale
                    );
                }

                return cache.Compiled;
            }
        }

        return null;
    }
    /// <summary>Finds a named physical topology, if any. Discrete boards never allocate a fluid field.</summary>
    /// <param name="state">The state section.</param>
    /// <param name="name">The region identity.</param>
    /// <returns>The named physical topology or null.</returns>
    public static WorldFieldTopology? FindPhysical(IStateSection? state, string name) {
        var topologies = state?.Lattices;

        for (var index = 0; (index < (topologies?.Count ?? 0)); index++) {
            if ((topologies![index] is WorldFieldTopology field) && (field.Name == name)) {
                return field;
            }
        }
        return null;
    }
}
