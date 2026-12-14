using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Navigation;

namespace Puck.World;

/// <summary>A route goal that is a place: every walkable cell whose foot point stands inside the place's region volume.</summary>
/// <param name="Shape">The region's compiled volume.</param>
public sealed record WorldNavigationPlaceGoal(FixedSpatialShape Shape) : INavigationRouteGoal {
    /// <inheritdoc/>
    public FixedAabb Bounds => Shape.Bounds;
    /// <inheritdoc/>
    public bool Accepts(int domain, int cell, in FixedVector3 foot) => Shape.Contains(point: foot);
}
/// <summary>The places one world document declares: every placement carrying a region facet, in placement order, each
/// with the volume it occupies when it is attached to nothing. A function of the immutable definition, so the
/// authority's occupancy sensing and a client that only holds the delivered document name the same places from it.</summary>
public sealed class WorldPlaces {
    /// <summary>One place: a placement and its region facet.</summary>
    /// <param name="Placement">The placement carrying the region.</param>
    /// <param name="Region">The region facet.</param>
    /// <param name="StaticShape">The region's volume in the placement's resolved frame; meaningless for a placement
    /// attached to a body, whose volume follows its carrier.</param>
    public readonly record struct Row(WorldPlacement Placement, WorldPlacementRegion Region, FixedSpatialShape StaticShape);

    private static readonly WorldDocumentDerivedTable<WorldPlaces> PerDefinition = new();
    [ThreadStatic] private static List<(double Volume, int Ordinal, string Id)>? SortScratch;

    private readonly Row[] m_rows;

    private WorldPlaces(Row[] rows) {
        m_rows = rows;
    }

    /// <summary>Gets the places of a document that declares none.</summary>
    public static WorldPlaces None { get; } = new(rows: []);
    /// <summary>Gets the places, in placement order: a place's index here is its region ordinal.</summary>
    public ReadOnlySpan<Row> Rows => m_rows;

    /// <summary>Compiles a definition's places.</summary>
    /// <param name="definition">The definition.</param>
    /// <returns>The places. A dealt template is none: its region facet is what its dealt children carry.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldPlaces Of(WorldDefinition definition) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        return PerDefinition.GetValue(definition: definition, derive: static compiled => Compile(definition: compiled));
    }

    internal static void CarryAcrossState(WorldDefinition source, WorldDefinition target) => _ = PerDefinition.Carry(source: source, target: target);

    internal static void CarryAcrossHolding(WorldDefinition source, WorldDefinition target, ReadOnlySpan<(int Row, WorldResponseHolding Holding)> holdings) {
        if (!PerDefinition.Holds(definition: source)) {
            return;
        }

        var placements = source.Placements;

        foreach (var (row, _) in holdings) {
            if (placements[row].Region is not null) {
                return;
            }
        }
        _ = PerDefinition.Carry(source: source, target: target);
    }

    private static WorldPlaces Compile(WorldDefinition definition) {
        var rows = new List<Row>();
        var placements = definition.Placements;

        for (var index = 0; (index < placements.Count); index++) {
            var placement = placements[index];

            if ((placement is null) || (placement.Region is not { } region) || (placement.Deal is not null)) {
                continue;
            }

            var attached = (placement.Attach is not null);
            var frame = (attached
                ? default
                : WorldDefinitionRows.ResolvedFrame(definition: definition, placement: placement));

            rows.Add(item: new Row(
                Placement: placement,
                Region: region,
                StaticShape: region.ShapeAt(origin: frame.FixedPosition, yawRadians: frame.FixedYawRadians, scale: (attached ? FixedQ4816.One : WorldPlacementRegion.GroupScale(frame: frame, placement: placement)))
            ));
        }

        return ((rows.Count == 0) ? None : new WorldPlaces(rows: [.. rows]));
    }
    /// <summary>Lists the places a predicate holds, innermost first: the smallest volume, so a room inside a wing lists
    /// before the wing, ties in placement order.</summary>
    /// <param name="holds">The predicate, given each place and its region ordinal.</param>
    /// <returns>The carrying placements' ids.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="holds"/> is <see langword="null"/>.</exception>
    public string[] Holding(Func<Row, int, bool> holds) {
        ArgumentNullException.ThrowIfNull(argument: holds);

        return Holding(state: holds, holds: static (row, ordinal, predicate) => predicate(arg1: row, arg2: ordinal));
    }

    /// <summary>Lists the places a stateful predicate holds without allocating a closure per call.</summary>
    /// <typeparam name="TState">The caller state forwarded to <paramref name="holds"/>.</typeparam>
    /// <param name="state">The state forwarded to <paramref name="holds"/>.</param>
    /// <param name="holds">The predicate, given each place, its region ordinal, and <paramref name="state"/>.</param>
    /// <returns>The carrying placements' ids, innermost first.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="holds"/> is <see langword="null"/>.</exception>
    public string[] Holding<TState>(TState state, Func<Row, int, TState, bool> holds) {
        ArgumentNullException.ThrowIfNull(argument: holds);

        var hasFirst = false;
        var firstVolume = 0.0;
        var firstOrdinal = 0;
        var firstId = string.Empty;
        List<(double Volume, int Ordinal, string Id)>? many = null;

        for (var ordinal = 0; (ordinal < m_rows.Length); ordinal++) {
            if (!holds(arg1: m_rows[ordinal], arg2: ordinal, arg3: state)) {
                continue;
            }

            var volume = m_rows[ordinal].Region.Volume;
            var id = ((string)m_rows[ordinal].Placement.Id);

            if (!hasFirst) {
                firstVolume = volume;
                firstOrdinal = ordinal;
                firstId = id;
                hasFirst = true;
            } else {
                if (many is null) {
                    many = (SortScratch ?? new List<(double, int, string)>());
                    SortScratch = null;
                    many.Clear();
                    many.Add(item: (firstVolume, firstOrdinal, firstId));
                }
                many.Add(item: (volume, ordinal, id));
            }
        }
        if (!hasFirst) {
            return [];
        }
        if (many is null) {
            return [firstId];
        }

        try {
            many.Sort(comparison: static (left, right) => ((left.Volume != right.Volume) ? left.Volume.CompareTo(value: right.Volume) : left.Ordinal.CompareTo(value: right.Ordinal)));

            var result = new string[many.Count];

            for (var index = 0; (index < many.Count); index++) {
                result[index] = many[index].Id;
            }
            return result;
        } finally {
            many.Clear();
            SortScratch = many;
        }
    }

    /// <summary>Collects the ordinals of places in <see cref="Rows"/> that a stateful predicate holds into
    /// <paramref name="ordinals"/>, innermost first, without allocating per call.</summary>
    /// <typeparam name="TState">The caller state forwarded to <paramref name="holds"/>.</typeparam>
    /// <param name="state">The state forwarded to <paramref name="holds"/>.</param>
    /// <param name="holds">The predicate, given each place, its region ordinal, and <paramref name="state"/>.</param>
    /// <param name="ordinals">Cleared and populated with matching place ordinals, innermost first.</param>
    /// <exception cref="ArgumentNullException"><paramref name="holds"/> or <paramref name="ordinals"/> is
    /// <see langword="null"/>.</exception>
    public void CollectHolding<TState>(TState state, Func<Row, int, TState, bool> holds, List<int> ordinals) {
        ArgumentNullException.ThrowIfNull(argument: holds);
        ArgumentNullException.ThrowIfNull(argument: ordinals);

        ordinals.Clear();
        var hasFirst = false;
        var firstVolume = 0.0;
        var firstOrdinal = 0;
        List<(double Volume, int Ordinal, string Id)>? many = null;

        for (var ordinal = 0; (ordinal < m_rows.Length); ordinal++) {
            if (!holds(arg1: m_rows[ordinal], arg2: ordinal, arg3: state)) {
                continue;
            }

            var volume = m_rows[ordinal].Region.Volume;

            if (!hasFirst) {
                firstVolume = volume;
                firstOrdinal = ordinal;
                hasFirst = true;
            } else {
                if (many is null) {
                    many = (SortScratch ?? new List<(double, int, string)>());
                    SortScratch = null;
                    many.Clear();
                    many.Add(item: (firstVolume, firstOrdinal, string.Empty));
                }
                many.Add(item: (volume, ordinal, string.Empty));
            }
        }
        if (!hasFirst) {
            return;
        }
        if (many is null) {
            ordinals.Add(item: firstOrdinal);
            return;
        }

        try {
            many.Sort(comparison: static (left, right) => ((left.Volume != right.Volume) ? left.Volume.CompareTo(value: right.Volume) : left.Ordinal.CompareTo(value: right.Ordinal)));
            for (var index = 0; (index < many.Count); index++) {
                ordinals.Add(item: many[index].Ordinal);
            }
        } finally {
            many.Clear();
            SortScratch = many;
        }
    }
}
