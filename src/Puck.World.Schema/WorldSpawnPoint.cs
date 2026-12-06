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
    [property: DocumentUnit("m")] DocumentVector3 Position,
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

    /// <summary>Returns the looks a body wearing <paramref name="look"/> keeps resident beside it: every other row of each
    /// selector's <see cref="WorldRowSelector.Resident"/> set that names <paramref name="look"/>, each once, in selector
    /// and set order. The stamp pool and the offline rest scene read a body's resident forms through this alone.</summary>
    /// <param name="look">The name of the look the body wears.</param>
    /// <returns>The other looks' names, or an empty list when no selector's set names <paramref name="look"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="look"/> is <see langword="null"/>.</exception>
    public IReadOnlyList<string> ResidentBeside(string look) {
        ArgumentNullException.ThrowIfNull(argument: look);

        List<string>? beside = null;

        foreach (var selector in Selectors) {
            if ((selector.Resident is not { } set) || !set.Contains(value: look, comparer: StringComparer.Ordinal)) { continue; }
            foreach (var row in set) {
                if (string.Equals(a: row, b: look, comparisonType: StringComparison.Ordinal) || ((beside is not null) && beside.Contains(item: row))) { continue; }
                (beside ??= []).Add(item: row);
            }
        }

        return ((beside is null) ? [] : beside);
    }
}
/// <summary>An unnamed initial pose for the local seats.</summary>
/// <param name="Position">The world-space position.</param>
/// <param name="YawDegrees">Yaw in degrees.</param>
public readonly record struct WorldSeatSpawnPose([property: DocumentUnit("m")] DocumentVector3 Position, float YawDegrees = 0f);
/// <summary>Which body a remote player (a visitor, by connection or by crossing) takes and where it arrives. It takes
/// the first free body of <see cref="Bodies"/> (absent, the lowest free peer body). Each arrival then takes an anchor
/// by its arrival ordinal, the number of remote players already standing in the world (never the body it took), from
/// the authored <see cref="Spawns"/> or as
/// <see cref="WithoutSpawns"/> says, and, with nothing else authored, is placed exactly
/// there, at the anchor's height and facing its yaw: arrivals may stand inside one another, an anchor
/// in open air drops its arrival to fall until something catches it, and nothing is refused. Whether bodies then push
/// one another apart is the seat kit's own <see cref="WorldKit.BodyContact"/>. Each policy on top of that is the
/// author's to turn on: <see cref="Spread"/> searches outward from the anchor for a point clear of standing bodies,
/// <see cref="Ground"/> keeps only a point a body of the seat kit stands on, and <see cref="Fallback"/> says what
/// happens when no point qualifies. A traveller another authority hands over already placed (a portal or seam
/// crossing, or an explicit pose) is not an arrival: it lands where it crossed or was posed, and none of these options
/// applies to it. A network join, and any other handover that takes the destination's own spawn, is an arrival like
/// any other.</summary>
/// <param name="Spawns">The spawn points arrivals anchor at, cycled by arrival ordinal, each arrival facing its anchor's yaw;
/// absent, <paramref name="WithoutSpawns"/> says where an arrival anchors.</param>
/// <param name="WithoutSpawns">Where an arrival anchors when <paramref name="Spawns"/> is absent:
/// <see cref="WorldArrivalAnchors.Seats"/> (the default, and what a world with no <c>arrivals</c> block gets) at the
/// seats' spawns (<c>bodies.seatSpawns</c>, or <c>bodies.seatPose</c>), cycled by arrival ordinal, or at the world's origin
/// when it seats no one locally; <see cref="WorldArrivalAnchors.Refuse"/> refuses every remote join by name, since the
/// world admits no visitors. Authoring <see cref="WorldArrivalAnchors.Refuse"/> beside <paramref name="Spawns"/> is
/// refused.</param>
/// <param name="Spread">Spreads arrivals over the golden sunflower about the anchor (<see cref="WorldArrivalSpread"/>);
/// absent, the anchor is the only point an arrival is offered.</param>
/// <param name="Ground">Offers only a point where a body of the seat kit stands: lifted its step height it is clear of
/// every solid, and walkable ground the contact field proves lies under it no deeper than the kit settles onto (its
/// ground snap or step height, and the contact skin). The arrival is set down on that ground, so it never starts
/// inside the floor. A seat kit with no collider, or a world with no contact field, has nothing to test, and every point
/// stands. Absent (false), a point is offered at the anchor's own height whatever lies there.</param>
/// <param name="Fallback">What an arrival does when no point offered qualifies: <see cref="WorldArrivalFallback.Anchor"/>
/// (the default) is placed at its anchor anyway, <see cref="WorldArrivalFallback.Refuse"/> is refused admission.</param>
/// <param name="Bodies">The body indices a visitor takes, in the order it takes them, each a distinct peer body within
/// the capacity, at least <c>bodies.networkPlayers</c> of them; they are held for visitors alone, so no census stand-in,
/// inhabitant, companion or autonomous traveler takes one. A world that keys a pool by the bodies its players hold (a
/// torch or a handheld each) names them, so every visitor holds a body the pool serves. Absent, a visitor takes the
/// lowest free peer body and no body is held for visitors. Which body a visitor takes never moves where it
/// arrives.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldArrivals(
    [property: DocumentName(WorldNameKind.SpawnPoint, WorldNameRole.Names)]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? Spawns = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] WorldArrivalSpread? Spread = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Ground = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] WorldArrivalFallback Fallback = WorldArrivalFallback.Anchor,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] WorldArrivalAnchors WithoutSpawns = WorldArrivalAnchors.Seats,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<int>? Bodies = null
);
/// <summary>Where an arrival anchors when its <see cref="WorldArrivals"/> author no spawns.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldArrivalAnchors>))]
public enum WorldArrivalAnchors : byte {
    /// <summary>At the seats' spawns, the author's own word on where players start. The default.</summary>
    Seats = 0,

    /// <summary>Nowhere: every remote join is refused by name, since the world admits no visitors.</summary>
    Refuse = 1,
}
/// <summary>How arrivals spread out from their anchor: the anchor first, then the golden sunflower's points about it in
/// order (<c>LowDiscrepancy.GoldenSunflower</c>, scaled so neighbouring points stand at least <see cref="Spacing"/>
/// apart), taking the first that no standing body with a collider is within <see cref="Spacing"/> of.</summary>
/// <param name="Spacing">The least distance, in metres, between an arrival's foot and any standing body's, strictly
/// positive.</param>
/// <param name="Radius">The farthest from the anchor, in metres, an arrival is placed. Absent, eight spacings
/// (<see cref="FixedArrivalSpread.DefaultRadiusSpacings"/>): 144 points, room for about a hundred arrivals standing a
/// spacing apart. The disc may hold at most <see cref="FixedArrivalSpread.MaximumPoints"/> points, which keeps an
/// admission's search finite.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldArrivalSpread(
    [property: DocumentUnit("m")] float Spacing,
    [property: DocumentUnit("m")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] float? Radius = null
);
/// <summary>What an arrival does when no point its <see cref="WorldArrivals"/> offer qualifies.</summary>
[JsonConverter(typeof(StrictEnumConverter<WorldArrivalFallback>))]
public enum WorldArrivalFallback : byte {
    /// <summary>Placed at its anchor anyway, at the anchor's height. The default: the engine refuses no one.</summary>
    Anchor = 0,

    /// <summary>Refused admission by name, with the anchor and why each point failed.</summary>
    Refuse = 1,
}
/// <summary>A <see cref="WorldArrivalSpread"/> compiled to fixed point: the one place its point count is derived, read by
/// the validator and the authority alike.</summary>
/// <param name="Spacing">The least distance between an arrival's foot and a standing body's.</param>
/// <param name="Scale">The sunflower's radius scale, two thirds of <paramref name="Spacing"/>: the golden sunflower's
/// closest points stand 1.5 scales apart.</param>
/// <param name="Points">How many sunflower points lie within the spread's radius, beyond the anchor; more than
/// <see cref="MaximumPoints"/> when the radius holds too many, or the spacing is too fine for fixed point.</param>
public readonly record struct FixedArrivalSpread(FixedQ4816 Spacing, FixedQ4816 Scale, int Points) {
    /// <summary>The most sunflower points one arrival's search may test: a capacity bound that keeps admission finite
    /// whatever radius is authored.</summary>
    public const int MaximumPoints = 4096;
    /// <summary>The radius, in spacings, a spread without one searches out to.</summary>
    public const int DefaultRadiusSpacings = 8;

    /// <summary>Compiles an authored spread.</summary>
    /// <param name="spread">The authored spread.</param>
    /// <returns>The compiled spread.</returns>
    public static FixedArrivalSpread Compile(WorldArrivalSpread spread) {
        ArgumentNullException.ThrowIfNull(argument: spread);

        var spacing = FixedQ4816.FromDouble(value: spread.Spacing);
        var scale = ((spacing * FixedQ4816.FromInteger(value: 2L)) / FixedQ4816.FromInteger(value: 3L));
        var radius = ((spread.Radius is { } authored) ? FixedQ4816.FromDouble(value: authored) : (spacing * FixedQ4816.FromInteger(value: DefaultRadiusSpacings)));

        if (scale <= FixedQ4816.Zero) {
            return new FixedArrivalSpread(Points: (MaximumPoints + 1), Scale: scale, Spacing: spacing);
        }

        // Point i stands scale · √(i + ½) from the anchor, so the disc holds every i up to (radius / scale)² − ½. A ratio
        // past the ceiling's is refused before it is squared, where it could overflow.
        var ratio = (radius / scale);

        if (ratio > FixedQ4816.FromInteger(value: 65L)) {
            return new FixedArrivalSpread(Points: (MaximumPoints + 1), Scale: scale, Spacing: spacing);
        }

        var last = (((ratio * ratio) - (FixedQ4816.One / FixedQ4816.FromInteger(value: 2L))).Value >> FixedQ4816.FractionBitCount);

        return new FixedArrivalSpread(Points: (int)Math.Max(val1: 0L, val2: (last + 1L)), Scale: scale, Spacing: spacing);
    }
}
/// <summary>A world's <see cref="WorldArrivals"/> compiled to fixed point for the authority.</summary>
/// <param name="Spawns">The authored anchors, or empty when <paramref name="WithoutSpawns"/> decides.</param>
/// <param name="Spread">The compiled spread, or <see langword="null"/> when arrivals are offered only their anchor.</param>
/// <param name="Ground">Whether a point is offered only where a body of the seat kit stands.</param>
/// <param name="Fallback">What an arrival does when no point qualifies.</param>
/// <param name="WithoutSpawns">Where an arrival anchors when <paramref name="Spawns"/> is empty.</param>
public sealed record FixedWorldArrivals(FixedSpawnPoint[] Spawns, FixedArrivalSpread? Spread, bool Ground, WorldArrivalFallback Fallback, WorldArrivalAnchors WithoutSpawns) {
    /// <summary>The neutral policy: every arrival placed exactly at its anchor, the seats' spawns.</summary>
    public static FixedWorldArrivals Neutral { get; } = new(Fallback: WorldArrivalFallback.Anchor, Ground: false, Spawns: [], Spread: null, WithoutSpawns: WorldArrivalAnchors.Seats);

    /// <summary>Compiles a world's arrivals; the validator has already proved every anchor names a spawn point.</summary>
    /// <param name="arrivals">The authored arrivals, or <see langword="null"/> for the neutral policy.</param>
    /// <param name="spawnPoints">The world's spawn points.</param>
    /// <returns>The compiled arrivals.</returns>
    public static FixedWorldArrivals Compile(WorldArrivals? arrivals, IReadOnlyList<WorldSpawnPoint> spawnPoints) => ((arrivals is null)
        ? Neutral
        : new FixedWorldArrivals(
            Fallback: arrivals.Fallback,
            Ground: arrivals.Ground,
            Spawns: (arrivals.Spawns?.Select(selector: name => FixedSpawnPoint.Compile(point: WorldDefinitionRows.FindSpawnPoint(spawnPoints: spawnPoints, id: name)!.Value)).ToArray() ?? []),
            Spread: ((arrivals.Spread is { } spread) ? FixedArrivalSpread.Compile(spread: spread) : null),
            WithoutSpawns: arrivals.WithoutSpawns
        ));
}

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
