using Puck.Abstractions.Documents;
using Puck.Assets.Documents;
using Puck.Maths;
using System.Text.Json.Serialization;

namespace Puck.World;

/// <summary>One named spawn pose available to seats and population policies.</summary>
/// <param name="Id">The stable spawn name, unique within the definition.</param>
/// <param name="Position">The seat's spawn position: in the world, or in <paramref name="Parent"/>'s frame.</param>
/// <param name="YawDegrees">The spawn yaw about +Y, in degrees, added to <paramref name="Parent"/>'s yaw when it has
/// one.</param>
/// <param name="Parent">The placement whose composed frame the pose is authored in, or <see langword="null"/> for a
/// world-space pose. <see cref="WorldDefinition.SpawnPoints"/> hands every reader the pose resolved into the world
/// with this member cleared, so a group of rows placed under one root placement keeps its spawn points when the root
/// moves or turns.</param>
public readonly record struct WorldSpawnPoint(
    [property: DocumentName(WorldNameKind.SpawnPoint, WorldNameRole.Declares)] string Id,
    DocumentVector3 Position,
    float YawDegrees = 0f,
    [property: DocumentName(WorldNameKind.Placement, WorldNameRole.Names)]
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Parent = null
);
/// <summary>Resolves spawn points authored in a placement's frame (<see cref="WorldSpawnPoint.Parent"/>) into the
/// world, for <see cref="WorldDefinition.SpawnPoints"/>.</summary>
internal static class WorldSpawnPointFrames {
    private sealed record Held(WorldPlacementsSection? Section, IReadOnlyList<WorldSpawnPoint> Resolved);

    // Keyed by the authored list and held against the placements section it was resolved over: both are immutable,
    // so a held list stands until either is replaced. A section with state-bound frames is never held.
    private static readonly Puck.Abstractions.CodeDerivedTable<IReadOnlyList<WorldSpawnPoint>, Held> Cache = new();

    /// <summary>Returns <paramref name="points"/> with every parented point composed over its parent's frame and its
    /// parent cleared; the authored list itself when none is parented.</summary>
    /// <param name="definition">The document whose placements the parents name.</param>
    /// <param name="section">The document's placements section.</param>
    /// <param name="points">The authored spawn points.</param>
    /// <returns>The world-space spawn points. A point naming no declared placement is returned as authored, which
    /// validation refuses by name.</returns>
    public static IReadOnlyList<WorldSpawnPoint> Resolve(WorldDefinition definition, WorldPlacementsSection? section, IReadOnlyList<WorldSpawnPoint> points) {
        var parented = false;

        for (var index = 0; (index < points.Count); index++) {
            if (points[index].Parent is not null) {
                parented = true;

                break;
            }
        }
        if (!parented) {
            return points;
        }

        var holds = ((section is null) || !WorldPlacementFrameCompilation.HasLiveInputs(section: section));

        if (holds && Cache.TryGetValue(key: points, value: out var held) && ReferenceEquals(objA: held.Section, objB: section)) {
            return held.Resolved;
        }

        var resolved = new WorldSpawnPoint[points.Count];

        for (var index = 0; (index < resolved.Length); index++) {
            var point = points[index];

            if ((point.Parent is { } parentId) && (WorldDefinitionRows.FindPlacement(placements: definition.Placements, id: parentId) is { } parent)) {
                var frame = WorldDefinitionRows.ResolvedFrame(definition: definition, placement: parent);
                var local = (FixedVector3.FromVector3(value: point.Position) * frame.FixedScale);

                point = new WorldSpawnPoint(
                    Id: point.Id,
                    Position: (frame.FixedPosition + frame.FixedRotation.Rotate(vector: local)).ToVector3(),
                    YawDegrees: (point.YawDegrees + frame.YawDegrees)
                );
            }

            resolved[index] = point;
        }
        if (holds) {
            Cache.AddOrUpdate(key: points, value: new Held(Resolved: resolved, Section: section));
        }

        return resolved;
    }
}
/// <summary>The row-to-entity assignment declaration — nothing about <see cref="Sequence"/>/<see cref="Rows"/> is kit-specific,
/// so the same primitive distributes the kit table (a way of moving) and the look table (a way of looking) across the
/// population. Resolved once at construction into each entry's fixed row index (precompute; zero steady-state cost). The
/// kit assignment affects the simulation (it selects the compiled tuning/action bindings); the look assignment is
/// presentation-only (it selects the appearance row). A <see cref="Select"/> overrides the sequence for each body whose
/// own <c>state.body</c> registers map to a row, and follows them as the simulation writes them: its selectors are read
/// in order, and the first whose register holds a value one of its cases names picks the row
/// (<see cref="WorldRowSelector.Match"/>). Selectors are rows keyed by name, so a document that imports another refines
/// one of its selectors by name and adds selectors of its own beside it.</summary>
/// <param name="Sequence">The sequence that selects a row.</param>
/// <param name="Rows">An authored row-name view whose entries may be literals or Text state-cell references, or empty
/// to select from every declared row in declaration order.</param>
/// <param name="Select">The per-body selectors in the order they are read, or <see langword="null"/> for the sequence
/// alone.</param>
public sealed record WorldRowAssignment(
    WorldSequence Sequence,
    IReadOnlyList<DocumentIdentifier> Rows,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<WorldRowSelector>? Select = null
) {
    private readonly IReadOnlyList<DocumentIdentifier> m_rows = (Rows ?? []);

    /// <summary>Gets the selectors in the order they are read: <see cref="Select"/>, or none.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<WorldRowSelector> Selectors => (Select ?? []);

    /// <summary>Gets the inert assignment policy — the index sequence (row 0 of whatever it selects) over every
    /// declared row in declaration order.</summary>
    public static WorldRowAssignment Default { get; } = new(
        Sequence: WorldSequence.IndexDefault,
        Rows: []
    );
    /// <summary>Gets the authored row-name view. The absence-coalesce lives in the accessor for the same reason
    /// <see cref="WorldHudPanel.Elements"/>'s does.</summary>
    public IReadOnlyList<DocumentIdentifier> Rows {
        get => m_rows;
        init => m_rows = (value ?? []);
    }
}
/// <summary>An unnamed initial pose for the local seats.</summary>
/// <param name="Position">The world-space position.</param>
/// <param name="YawDegrees">Yaw in degrees.</param>
public readonly record struct WorldSeatSpawnPose(DocumentVector3 Position, float YawDegrees = 0f);
/// <summary>Which body a remote player (a visitor, by connection or by crossing) takes and where it arrives. It takes
/// the first free body of <see cref="Bodies"/>, then an anchor by its peer index, then the first point of the golden
/// sunflower about that anchor that no standing body is within <see cref="Spacing"/> of and that a body of the seat kit
/// stands on (clear of every solid, over walkable ground within the kit's step and snap), so any number of arrivals
/// spreads out from the anchor rather than stacking on it, and none lands in a wall or over a drop. The search is
/// bounded: when no point qualifies the admission is refused by name, never placed at the anchor.</summary>
/// <param name="Spawns">The spawn points arrivals anchor at, cycled by peer index, each arrival facing its anchor's yaw;
/// absent anchors at the seats' spawns (<c>bodies.seatSpawns</c>, or <c>bodies.seatPose</c>).</param>
/// <param name="Spacing">The least distance, in metres, between an arrival's foot and any standing body's, strictly
/// positive; absent keeps the seat kit's own width, the widest its collider stands about its foot.</param>
/// <param name="Bodies">The body indices a visitor takes, in the order it takes them, each a distinct peer body within
/// the capacity, at least <c>bodies.networkPlayers</c> of them; they are held for visitors alone, so no census stand-in,
/// inhabitant, companion or autonomous traveler takes one. A world that keys a pool by the bodies its players hold (a
/// torch or a handheld each) names them, so every visitor holds a body the pool serves. Absent, a visitor takes the
/// lowest free peer body and no body is held for visitors.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldArrivals(
    [property: DocumentName(WorldNameKind.SpawnPoint, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Spawns = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Spacing = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<int>? Bodies = null
);

/// <summary>The deterministic pose compiled from one authored spawn point.</summary>
/// <param name="Position">The fixed-point world position.</param>
/// <param name="YawRadians">The fixed-point yaw in radians.</param>
public readonly record struct FixedSpawnPoint(FixedVector3 Position, FixedQ4816 YawRadians) {
    /// <summary>Compiles one authored spawn pose to deterministic numerics.</summary>
    /// <param name="point">The authored spawn point.</param>
    /// <returns>The compiled pose.</returns>
    public static FixedSpawnPoint Compile(in WorldSpawnPoint point) => new(
        Position: FixedVector3.FromVector3(value: point.Position),
        YawRadians: FixedQ4816.FromDegrees(degrees: point.YawDegrees)
    );
}
