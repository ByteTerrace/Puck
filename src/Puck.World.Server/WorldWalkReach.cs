using System.Globalization;
using System.Numerics;

using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Navigation;

namespace Puck.World.Server;

/// <summary>
/// Whether a world's seats can walk where it means them to go: every seat spawn, spawn point and route point (a route's
/// pose and go points) stands on solid ground, and a body walks, within its seat kit's step height and the world's
/// steepest slope, from a seat spawn to every other spawn point and every place (a placement's region), and along each
/// route from where it stands to each point or place it goes to. The proof is the engine's own navigation over the document's
/// static solids (<see cref="WorldDocumentNavigation"/>): surface domains the check lays over the ground those points
/// stand on, in bands of heights stacked over every level a point stands at, joined where a stair or ramp carries the
/// ground from one band into the next, and baked with a capsule of the seat kit's girth and height. A band is no taller
/// than the body and its step, so its ground probe, which falls from the band's top, starts under any lintel or ceiling
/// a body walks beneath. Nothing runs and nothing moves, so a document read offline (<c>puck reach</c>) and a running
/// World answer alike.
/// </summary>
/// <remarks>
/// <para>What it cannot see it says: solids that ride a body (a lift car, a moving platform) are not static ground, so a
/// level reached only by riding one reads as unreached, and ground more than <see cref="BandReach"/> above or below the
/// nearest point the check stands on (a hill, a pit) lies outside every band.</para>
/// <para>A finding is a claim about the document, never a refusal: a spawn reached by climbing or flight is a finding
/// an author reads and judges.</para>
/// </remarks>
public static class WorldWalkReach {
    /// <summary>How far above the highest point, and below the lowest, a band searches for ground, in metres.</summary>
    public const float BandReach = 3f;
    /// <summary>How far past the points it stands on the check lays ground on every side, in metres.</summary>
    public const float FootprintMargin = 3f;
    /// <summary>The finest cell the check bakes, in metres: one stair riser to a cell.</summary>
    public const float DefaultCellSize = 0.25f;
    /// <summary>The most cells the check bakes over every band together; past it the cell doubles.</summary>
    public const long MaxCells = 4L * 1024L * 1024L;
    /// <summary>How far below a spawn the check looks for the ground it would fall to, in metres.</summary>
    public const float FallReach = 64f;
    /// <summary>How far across from a seat's spawn, in metres, a point must lie for its bearing to count toward where the
    /// seat faces.</summary>
    public const float FacingNear = 1f;

    // How far ahead of a spawn's heading a body must have room to step, in metres.
    private const float FacingReach = 0.5f;
    // How far ahead of a seat's spawn something standing makes it a place the seat was set down to work, in metres.
    private const float FacingOpen = 3f;
    // Points closer in height than this stand on one level and share one band.
    private const float LevelGap = 1.5f;
    // How far two neighbouring bands overlap past the step height, so at least one tread of any stair, and a stretch of
    // any ramp, lies in both and joins them.
    private const float BandOverlap = 0.25f;
    // A band's tile edge, in cells: tiles bake in parallel and share their edge cells, which join them.
    private const int TileCells = 128;

    /// <summary>What a finding says.</summary>
    public enum FindingKind : byte {
        /// <summary>A spawn point (a seat's included) or a route point stands inside a solid: a body set down there
        /// overlaps it.</summary>
        Embedded,
        /// <summary>A spawn point (a seat's included) or a route point stands over no ground it can land on within its step
        /// height.</summary>
        Ungrounded,
        /// <summary>A seat's spawn point faces a wall so near that a body set down there cannot take a step forward.</summary>
        FacesWall,
        /// <summary>A seat's spawn point faces away from everything the check walks to: every spawn point, place and route
        /// point more than <see cref="FacingNear"/> away lies behind its heading, and nothing stands just before it.</summary>
        FacesAway,
        /// <summary>A spawn point, place or route point lies where no body walks from where it is walked from.</summary>
        Unreached,
        /// <summary>A place holds no walkable ground in any band: a volume in the air, or a floor the check cannot see.</summary>
        NoGround,
    }

    /// <summary>One claim about the document.</summary>
    /// <param name="Kind">What the finding says.</param>
    /// <param name="Subject">The spawn point's id; <c>place:</c> and the placement's id; or <c>route:</c>, the route,
    /// chapter and 1-based step, and what the step does there.</param>
    /// <param name="At">Where the subject stands, in the world.</param>
    /// <param name="Detail">The evidence: the drop to the ground, or the nearest walkable point the seat reaches and how
    /// far it lies from the subject, which names the gap.</param>
    public readonly record struct Finding(FindingKind Kind, string Subject, Vector3 At, string Detail);

    /// <summary>What the check proved.</summary>
    /// <param name="Seats">The seat spawns walked from, by id (a shared seat pose is <c>seatPose</c>).</param>
    /// <param name="Targets">The spawn points, places and route points walked to.</param>
    /// <param name="Reached">How many of them are reached.</param>
    /// <param name="Bands">The height bands baked, each its lowest and highest ground height.</param>
    /// <param name="CellSize">The cell the check baked, in metres.</param>
    /// <param name="Cells">The cells baked over every band.</param>
    /// <param name="WalkableCells">How many of them a body stands on.</param>
    /// <param name="Findings">What the check found, ordered by kind.</param>
    /// <param name="Skipped">Why the check proved nothing, or <see langword="null"/>.</param>
    /// <param name="Radius">The radius, in metres, of the seat kit's body at its authored size, which every walk keeps clear.</param>
    /// <param name="Height">The height, in metres, of that body above its foot.</param>
    public sealed record Report(
        IReadOnlyList<string> Seats,
        int Targets,
        int Reached,
        IReadOnlyList<(float Bottom, float Top)> Bands,
        float CellSize,
        long Cells,
        long WalkableCells,
        IReadOnlyList<Finding> Findings,
        string? Skipped,
        float Radius = 0f,
        float Height = 0f
    );

    // A target is walked to from `From`: an index into the check's start points, AnySeat for every seat spawn, or NoWalk
    // for a point a body is set down at and never walks to. A grounded target must stand on solid ground, clear of every
    // solid, and one with a heading (a spawn point's) must face room to walk.
    private readonly record struct Target(string Subject, Vector3 At, FixedSpatialShape? Place, int From, bool Grounded);
    private const int AnySeat = -1;
    private const int NoWalk = -2;

    /// <summary>Checks a document.</summary>
    /// <param name="definition">The composed, validated document.</param>
    /// <param name="cellSize">The finest cell to bake, in metres.</param>
    /// <returns>The report.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static Report Check(WorldDefinition definition, float cellSize = DefaultCellSize) {
        ArgumentNullException.ThrowIfNull(argument: definition);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value: cellSize);

        var kit = definition.Kits.FirstOrDefault(predicate: candidate => string.Equals(a: candidate.Name, b: definition.DefaultSeatKit, comparisonType: StringComparison.Ordinal));

        if ((definition.Population.LocalSeats == 0) || (kit is null)) {
            return Skip(reason: "the world seats no local player");
        }
        if (FixedWorldCollider.Compile(collider: kit.Collider, creations: definition.Creations) is not { Volumes.Length: > 0 } collider) {
            return Skip(reason: $"the seat kit '{kit.Name}' authors no collider");
        }

        var volumes = collider.Volumes.ToArray();
        var (radius, height) = Girth(volumes: volumes);
        var step = Math.Max(val1: 0f, val2: kit.Motion.StepHeight);
        var (seats, seatPoints, seatYaws) = Seats(definition: definition);
        var starts = new List<Vector3>(collection: seatPoints);
        var targets = Targets(definition: definition, seats: seats, starts: starts);
        var levels = Levels(points: [.. seatPoints.Select(selector: static point => point.Y), .. targets.Select(selector: static target => target.At.Y)]);
        var bands = Bands(clearance: (height + step), levels: levels, step: step);
        var (origin, width, depth, cell) = Footprint(cellSize: cellSize, bandCount: bands.Count, points: [.. seatPoints, .. targets.SelectMany(selector: static target => Corners(target: target))]);
        var domains = new List<WorldNavigationDomain>();

        for (var band = 0; (band < bands.Count); band++) {
            for (var tileZ = 0; (tileZ < depth); tileZ += (TileCells - 1)) {
                for (var tileX = 0; (tileX < width); tileX += (TileCells - 1)) {
                    domains.Add(item: new WorldNavigationDomain(
                        AgentHeight: height,
                        AgentRadius: radius,
                        ArrivalDistance: cell,
                        CellSize: cell,
                        Depth: Math.Min(val1: TileCells, val2: (depth - tileZ)),
                        Kind: WorldNavigationKind.Surface,
                        MaxExpandedNodes: 0,
                        MaxPathNodes: WorldNavigationCapacity.MaxPathNodes,
                        MaxSlopeDegrees: definition.Collision.MaxSlopeDegrees,
                        MaxStepHeight: step,
                        Name: $"reach-{band}-{tileX}-{tileZ}",
                        Origin: new Vector3(x: (origin.X + (tileX * cell)), y: bands[band].Bottom, z: (origin.Y + (tileZ * cell))),
                        ProbeDown: 0f,
                        ProbeUp: (bands[band].Top - bands[band].Bottom),
                        Width: Math.Min(val1: TileCells, val2: (width - tileX))
                    ));
                }
            }
        }

        var navigation = WorldDocumentNavigation.Compile(definition: (definition with { NavigationRaw = new WorldNavigationSection(Domains: domains) }));
        var runtime = navigation.Runtime;
        var field = navigation.Field;
        var findings = new List<Finding>();
        var fixedVolumes = (ReadOnlySpan<FixedBodyColliderVolume>)volumes;

        runtime.BeginBakes();
        // Ground first: a spawn that stands on nothing is a fault whatever the routes say. Only a seat's boot is asked
        // for room ahead: any other spawn may face what it stands at (a switch, a station, a lift's door).
        var standing = seats.Select(selector: (id, index) => (Subject: id, At: seatPoints[index], Yaw: seatYaws[index]))
            .Concat(second: targets.Where(predicate: static target => target.Grounded).Select(selector: static target => (target.Subject, target.At, Yaw: (float?)null)));

        foreach (var (subject, at, yaw) in standing) {
            if (field is null) {
                break;
            }
            if (Embedded(at: at, field: field, step: step, volumes: fixedVolumes)) {
                findings.Add(item: new Finding(At: at, Detail: string.Create(provider: CultureInfo.InvariantCulture, handler: $"a solid overlaps a body standing there, even lifted {step:0.##} m"), Kind: FindingKind.Embedded, Subject: subject));
            } else if (Ungrounded(at: at, field: field, step: step, volumes: fixedVolumes) is { } drop) {
                findings.Add(item: new Finding(At: at, Detail: drop, Kind: FindingKind.Ungrounded, Subject: subject));
            } else if ((yaw is { } heading) && FacesWall(at: at, field: field, height: height, step: step, volumes: fixedVolumes, yawDegrees: heading) is { } wall) {
                findings.Add(item: new Finding(At: at, Detail: wall, Kind: FindingKind.FacesWall, Subject: subject));
            } else if ((yaw is { } facing) && FacesAway(at: at, field: field, step: step, targets: targets, volumes: fixedVolumes, yawDegrees: facing) is { } away) {
                findings.Add(item: new Finding(At: at, Detail: away, Kind: FindingKind.FacesAway, Subject: subject));
            }
        }

        // One goal field a start point, derived when a target first walks from it: a walk edge admits a rise within the
        // step either way, so the field toward a start answers which cells walk to it and which it walks to alike.
        var startFields = new Dictionary<int, (List<NavigationGoalField> Fields, List<Vector3>? Feet)>();

        (List<NavigationGoalField> Fields, List<Vector3>? Feet) FieldsFrom(int from) {
            if (startFields.TryGetValue(key: from, value: out var known)) {
                return known;
            }

            var fields = new List<NavigationGoalField>();

            for (var start = ((from == AnySeat) ? 0 : from); (start < ((from == AnySeat) ? seatPoints.Count : (from + 1))); start++) {
                if (runtime.TryLocateNear(cell: out var startCell, domain: out var startDomain, position: FixedVector3.FromVector3(value: starts[start]), reach: 2)) {
                    fields.Add(item: runtime.GoalField(goalCell: startCell, goalDomain: startDomain));
                }
            }

            return startFields[from] = (fields, null);
        }
        List<Vector3> FeetFrom(int from) {
            var (fields, feet) = FieldsFrom(from: from);

            if (feet is null) {
                feet = ReachedFeet(fields: fields, runtime: runtime);
                startFields[from] = (fields, feet);
            }

            return feet;
        }

        var seatFields = FieldsFrom(from: AnySeat).Fields;
        var walkedTo = 0;
        var reached = 0;

        foreach (var target in targets) {
            if (target.From == NoWalk) {
                continue;
            }

            var (stands, walked) = Walk(fields: FieldsFrom(from: target.From).Fields, runtime: runtime, target: target);

            walkedTo++;
            if (walked) {
                reached++;
            } else if (!stands && (target.Place is not null)) {
                if (!findings.Any(predicate: finding => (finding.Kind == FindingKind.NoGround) && (finding.At == target.At))) {
                    findings.Add(item: new Finding(At: target.At, Detail: "no walkable ground lies in it", Kind: FindingKind.NoGround, Subject: target.Subject));
                }
            } else if (stands || !findings.Any(predicate: finding => (finding.Subject == target.Subject))) {
                var start = ((target.From == AnySeat) ? "a seat" : $"the route's point {Point(at: starts[target.From])}");

                findings.Add(item: new Finding(At: target.At, Detail: Nearest(at: target.At, reached: FeetFrom(from: target.From), stands: stands, start: start), Kind: FindingKind.Unreached, Subject: target.Subject));
            }
        }

        return new Report(
            Bands: bands,
            CellSize: cell,
            Cells: runtime.CellCount,
            Findings: [.. findings.OrderBy(keySelector: static finding => finding.Kind)],
            Height: height,
            Radius: radius,
            Reached: reached,
            Seats: seats,
            Skipped: ((seatFields.Count == 0) ? "no seat spawn stands on a walkable cell, so no seat walked anywhere" : null),
            Targets: walkedTo,
            WalkableCells: runtime.WalkableCellCount
        );
    }

    private static Report Skip(string reason) => new(Bands: [], CellSize: 0f, Cells: 0L, Findings: [], Reached: 0, Seats: [], Skipped: reason, Targets: 0, WalkableCells: 0L);

    // The seat kit's girth: the radius of the vertical cylinder round its volumes and the height of their top above its
    // foot.
    private static (float Radius, float Height) Girth(ReadOnlySpan<FixedBodyColliderVolume> volumes) {
        var bounds = FixedAabb.Empty;

        foreach (ref readonly var volume in volumes) {
            bounds = bounds.Enclose(other: FixedColliderBounds.WorldBounds(orientation: FixedQuaternion.Identity, position: FixedVector3.Zero, volume: in volume));
        }

        var radius = FixedQ4816.Max(x: FixedQ4816.Max(x: -bounds.Minimum.X, y: bounds.Maximum.X), y: FixedQ4816.Max(x: -bounds.Minimum.Z, y: bounds.Maximum.Z));

        return ((float)radius, (float)bounds.Maximum.Y);
    }
    private static (List<string> Ids, List<Vector3> Points, List<float?> Yaws) Seats(WorldDefinition definition) {
        var ids = new List<string>();
        var points = new List<Vector3>();
        var yaws = new List<float?>();

        if (definition.Population.SeatPose is { } pose) {
            ids.Add(item: "seatPose");
            points.Add(item: pose.Position);
            yaws.Add(item: null);
            return (ids, points, yaws);
        }
        foreach (var name in definition.Population.SeatSpawns.Distinct(comparer: StringComparer.Ordinal)) {
            if (WorldDefinitionRows.FindSpawnPoint(spawnPoints: definition.SpawnPoints, id: name) is { } point) {
                ids.Add(item: point.Id);
                points.Add(item: point.Position);
                yaws.Add(item: point.YawDegrees);
            }
        }

        return (ids, points, yaws);
    }
    // What the check walks to: every spawn point but the seats' own and every static place, from any seat; and each
    // route's points, a pose's standing point and a go step's point or place, from where the route stands before that
    // step: the seat that plays it, a pose's point, or a point it went to. After a step that leaves the walkable ground
    // the check can see (a crossing, a flight, a press that rides a lift, a place reached anywhere in its volume) the
    // route's next point is walked to from any seat. `starts` gains each route point a later step walks from.
    private static List<Target> Targets(WorldDefinition definition, List<string> seats, List<Vector3> starts) {
        var targets = new List<Target>();
        var places = new Dictionary<string, (FixedSpatialShape Shape, Vector3 At)>(comparer: StringComparer.Ordinal);

        foreach (var point in definition.SpawnPoints) {
            if (!seats.Contains(item: point.Id)) {
                targets.Add(item: new Target(At: point.Position, From: AnySeat, Grounded: true, Place: null, Subject: point.Id));
            }
        }
        foreach (ref readonly var place in WorldPlaces.Of(definition: definition).Rows) {
            if (place.Placement.Attach is null) {
                var bounds = place.StaticShape.Bounds;

                places[place.Placement.Id] = (place.StaticShape, new Vector3(x: (float)place.StaticShape.Center.X, y: (float)bounds.Minimum.Y, z: (float)place.StaticShape.Center.Z));
            }
        }
        // A place is somewhere to walk to when a route walks to it in the route's own world: a destination, a corridor,
        // a place a crossing walks into, or a capture. A place a press waits for (a lift's arrival) or a flight ends in
        // is reached by a carrier or the air, and every other region (a grip's reach, a trigger volume) is no
        // destination.
        var destinations = new SortedSet<string>(comparer: StringComparer.Ordinal);

        foreach (var route in definition.Routes) {
            destinations.UnionWith(other: route.Captures ?? []);
            foreach (var step in route.Chapters.SelectMany(selector: static chapter => chapter.Steps)) {
                destinations.UnionWith(other: step switch {
                    WorldRouteStep.Go { World: null } go => [.. ((go.Place is { } place) ? [place] : Array.Empty<string>()), .. (go.Corridor ?? [])],
                    WorldRouteStep.Cross { Until: { } until } => [until],
                    _ => [],
                });
            }
        }
        foreach (var name in destinations) {
            if (places.TryGetValue(key: name, value: out var place)) {
                targets.Add(item: new Target(At: place.At, From: AnySeat, Grounded: false, Place: place.Shape, Subject: $"place:{name}"));
            }
        }

        var seatCount = starts.Count;

        foreach (var route in definition.Routes) {
            var from = ((seatCount == 0) ? AnySeat : Math.Clamp(value: (route.Seat - 1), min: 0, max: (seatCount - 1)));
            // A press may hand the body to a carrier (a lift's car), whose floor is no static ground: the direct steps
            // that follow it, until the route walks or poses again, stand on what the check cannot see.
            var carried = false;

            foreach (var chapter in route.Chapters) {
                for (var index = 0; (index < chapter.Steps.Count); index++) {
                    var subject = $"route:{route.Name}/{chapter.Name}#{index + 1}";

                    switch (chapter.Steps[index]) {
                        case WorldRouteStep.PoseBody { Spawn: { } spawn }:
                            from = ((WorldDefinitionRows.FindSpawnPoint(spawnPoints: definition.SpawnPoints, id: spawn) is { } spawned) ? Start(at: spawned.Position, starts: starts) : AnySeat);
                            carried = false;
                            break;
                        case WorldRouteStep.PoseBody { Point: { } poseAt }:
                            targets.Add(item: new Target(At: poseAt.Value, From: NoWalk, Grounded: true, Place: null, Subject: $"{subject} pose"));
                            from = Start(at: poseAt.Value, starts: starts);
                            carried = false;
                            break;
                        case WorldRouteStep.Go { World: null, Point: not null, Direct: true } when carried:
                            from = AnySeat;
                            break;
                        case WorldRouteStep.Go { World: null, Point: { } goAt } go:
                            targets.Add(item: new Target(At: goAt.Value, From: (go.Direct ? NoWalk : from), Grounded: true, Place: null, Subject: $"{subject} go"));
                            from = Start(at: goAt.Value, starts: starts);
                            carried = false;
                            break;
                        case WorldRouteStep.Go { World: null, Place: { } name, Direct: false }:
                            if (!carried && places.TryGetValue(key: name, value: out var place)) {
                                targets.Add(item: new Target(At: place.At, From: from, Grounded: false, Place: place.Shape, Subject: $"{subject} go place:{name}"));
                            }
                            from = AnySeat;
                            break;
                        case WorldRouteStep.PressAction:
                            from = AnySeat;
                            carried = true;
                            break;
                        case WorldRouteStep.Go or WorldRouteStep.Cross or WorldRouteStep.Fly:
                            from = AnySeat;
                            break;
                    }
                }
            }
        }

        return targets;
    }
    private static int Start(Vector3 at, List<Vector3> starts) {
        starts.Add(item: at);

        return (starts.Count - 1);
    }
    private static IEnumerable<Vector3> Corners(Target target) {
        if (target.Place is not { } shape) {
            return [target.At];
        }

        var bounds = shape.Bounds;

        return [new Vector3(x: (float)bounds.Minimum.X, y: target.At.Y, z: (float)bounds.Minimum.Z), new Vector3(x: (float)bounds.Maximum.X, y: target.At.Y, z: (float)bounds.Maximum.Z)];
    }
    // The heights points stand at, gathered into levels: a point within LevelGap of the level below it joins that level.
    private static List<(float Low, float High)> Levels(IEnumerable<float> points) {
        var levels = new List<(float Low, float High)>();

        foreach (var height in points.Where(predicate: float.IsFinite).Order()) {
            if ((levels.Count > 0) && ((height - levels[^1].High) <= LevelGap)) {
                levels[^1] = (levels[^1].Low, height);
            } else {
                levels.Add(item: (height, height));
            }
        }

        return levels;
    }
    // The bands of ground heights: each level's heights grown by BandReach either way, the spans that meet merged (so a
    // stairwell between two floors is covered), and each span stacked with bands `clearance` tall (the body's height and
    // its step) that overlap by the step and BandOverlap.
    private static List<(float Bottom, float Top)> Bands(List<(float Low, float High)> levels, float clearance, float step) {
        var spans = new List<(float Bottom, float Top)>(capacity: levels.Count);

        foreach (var (low, high) in levels) {
            if ((spans.Count > 0) && ((low - BandReach) <= spans[^1].Top)) {
                spans[^1] = (spans[^1].Bottom, (high + BandReach));
            } else {
                spans.Add(item: ((low - BandReach), (high + BandReach)));
            }
        }

        var stride = Math.Max(val1: (clearance - step - BandOverlap), val2: (clearance / 2f));
        var bands = new List<(float Bottom, float Top)>();

        foreach (var (bottom, top) in spans) {
            for (var at = bottom; ; at += stride) {
                bands.Add(item: (at, (at + clearance)));
                if ((at + clearance) >= top) {
                    break;
                }
            }
        }

        return bands;
    }
    // The plan the bands share: the points' floor plan grown by FootprintMargin and laid on a grid of the cell, which
    // doubles until every band together holds at most MaxCells. Its origin falls on a whole number of cells, so every
    // tile of every band lies on one grid and their shared cells join.
    private static (Vector2 Origin, int Width, int Depth, float Cell) Footprint(float cellSize, int bandCount, IReadOnlyList<Vector3> points) {
        var low = new Vector2(x: points.Min(selector: static point => point.X), y: points.Min(selector: static point => point.Z)) - new Vector2(value: FootprintMargin);
        var high = new Vector2(x: points.Max(selector: static point => point.X), y: points.Max(selector: static point => point.Z)) + new Vector2(value: FootprintMargin);
        var cell = cellSize;

        while (true) {
            var origin = new Vector2(x: (MathF.Floor(x: (low.X / cell)) * cell), y: (MathF.Floor(x: (low.Y / cell)) * cell));
            var width = ((int)MathF.Ceiling(x: ((high.X - origin.X) / cell)) + 1);
            var depth = ((int)MathF.Ceiling(x: ((high.Y - origin.Y) / cell)) + 1);

            if ((((long)width) * depth * Math.Max(val1: 1, val2: bandCount)) <= MaxCells) {
                return (origin, width, depth, cell);
            }
            cell *= 2f;
        }
    }
    // Why a body set down at a spawn would not stand there: nothing within FallReach below it, or ground farther below
    // than a step and the contact skin; null when it stands. The body is lifted a step first, so a kerb it stands on is
    // ground, not a wall it starts inside.
    private static string? Ungrounded(Vector3 at, IContactField field, float step, ReadOnlySpan<FixedBodyColliderVolume> volumes) {
        var lifted = FixedVector3.FromVector3(value: (at + new Vector3(x: 0f, y: step, z: 0f)));

        if (!field.TrySupportDistance(descent: out var descent, orientation: FixedQuaternion.Identity, position: in lifted,
                reach: FixedQ4816.FromDouble(value: (step + FallReach)), up: FixedVector3.UnitY, volumes: volumes)) {
            return string.Create(provider: CultureInfo.InvariantCulture, handler: $"nothing solid lies within {FallReach:0} m below it");
        }

        var drop = ((float)descent - step);

        return ((drop > (step + 0.05f)) ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"its ground lies {drop:0.##} m below it") : null);
    }
    // Whether a body set down at a point overlaps a solid even lifted a step, which clears the ground and a kerb it
    // stands on: only a wall, a pier or a ceiling it stands inside remains.
    private static bool Embedded(Vector3 at, IContactField field, float step, ReadOnlySpan<FixedBodyColliderVolume> volumes) {
        var lifted = FixedVector3.FromVector3(value: (at + new Vector3(x: 0f, y: step, z: 0f)));

        return !FixedContactProbe.IsClear(end: in lifted, field: field, orientation: FixedQuaternion.Identity, start: in lifted, up: FixedVector3.UnitY, volumes: volumes);
    }
    // Why a body set down at a spawn faces a wall: the sweep of its body one FacingReach along its heading meets a solid
    // both lifted a step and lifted half its height, so a table or console it stands at (which the higher sweep clears)
    // is no wall; null when either is clear. Yaw 0 faces -Z and 90 faces -X.
    private static string? FacesWall(Vector3 at, IContactField field, float step, float height, ReadOnlySpan<FixedBodyColliderVolume> volumes, float yawDegrees) {
        var yaw = (yawDegrees * (MathF.PI / 180f));
        var ahead = (new Vector3(x: -MathF.Sin(x: yaw), y: 0f, z: -MathF.Cos(x: yaw)) * FacingReach);

        foreach (var lift in (ReadOnlySpan<float>)[step, (height / 2f)]) {
            var start = (at + new Vector3(x: 0f, y: lift, z: 0f));

            if (FixedContactProbe.IsClear(end: FixedVector3.FromVector3(value: (start + ahead)), field: field, orientation: FixedQuaternion.Identity, start: FixedVector3.FromVector3(value: start), up: FixedVector3.UnitY, volumes: volumes)) {
                return null;
            }
        }

        return string.Create(provider: CultureInfo.InvariantCulture, handler: $"a solid stands within {FacingReach:0.#} m ahead along its heading of {yawDegrees:0} degrees, at its feet and at its middle");
    }
    // Why a seat boots facing away from the world: every target more than FacingNear across lies behind its heading (its
    // bearing more than a right angle off) and nothing stands within FacingOpen ahead of it (so it does not stand at a
    // table, a console or a door it was set down to work); null when one lies ahead, something stands before it, or no
    // target is far enough to judge by.
    private static string? FacesAway(Vector3 at, List<Target> targets, IContactField field, float step, ReadOnlySpan<FixedBodyColliderVolume> volumes, float yawDegrees) {
        var yaw = (yawDegrees * (MathF.PI / 180f));
        var heading = new Vector2(x: -MathF.Sin(x: yaw), y: -MathF.Cos(x: yaw));
        var start = (at + new Vector3(x: 0f, y: step, z: 0f));
        var end = (start + (new Vector3(x: heading.X, y: 0f, z: heading.Y) * FacingOpen));

        if (!FixedContactProbe.IsClear(end: FixedVector3.FromVector3(value: end), field: field, orientation: FixedQuaternion.Identity, start: FixedVector3.FromVector3(value: start), up: FixedVector3.UnitY, volumes: volumes)) {
            return null;
        }

        var judged = 0;

        foreach (var target in targets) {
            var across = new Vector2(x: (target.At.X - at.X), y: (target.At.Z - at.Z));

            if (across.LengthSquared() <= (FacingNear * FacingNear)) {
                continue;
            }
            if (Vector2.Dot(value1: across, value2: heading) >= 0f) {
                return null;
            }
            judged++;
        }

        return ((judged == 0) ? null : string.Create(provider: CultureInfo.InvariantCulture, handler: $"all {judged} of the points the check walks to lie behind its heading of {yawDegrees:0} degrees, and nothing stands within {FacingOpen:0} m before it"));
    }
    // Every foot point a seat's goal field reaches, for naming the gap an unreached target lies across.
    private static List<Vector3> ReachedFeet(List<NavigationGoalField> fields, NavigationRuntime runtime) {
        var feet = new List<Vector3>();

        for (var domain = 0; (domain < runtime.Count); domain++) {
            var candidate = runtime[domain];

            for (var cell = 0; (cell < candidate.CellCount); cell++) {
                if (candidate.IsWalkable(node: cell) && fields.Any(predicate: goal => Reaches(field: goal, runtime: runtime, domain: domain, cell: cell))) {
                    feet.Add(item: candidate.Foot(node: cell).ToVector3());
                }
            }
        }

        return feet;
    }
    private static bool Reaches(NavigationGoalField field, NavigationRuntime runtime, int domain, int cell) =>
        (runtime.GoalStep(cell: cell, domain: domain, field: field, nextCell: out _, nextDomain: out _) is NavigationStatus.Active or NavigationStatus.Arrived);
    // Whether a target stands on walkable ground, and whether a seat walks to it: a spawn point's cell within two of it, or
    // any walkable cell whose foot lies inside a place.
    private static (bool Stands, bool Walked) Walk(List<NavigationGoalField> fields, NavigationRuntime runtime, Target target) {
        if (target.Place is not { } shape) {
            if (!runtime.TryLocateNear(cell: out var cell, domain: out var domain, position: FixedVector3.FromVector3(value: target.At), reach: 2)) {
                return (false, false);
            }

            return (true, fields.Any(predicate: field => Reaches(cell: cell, domain: domain, field: field, runtime: runtime)));
        }

        var stands = false;
        var bounds = shape.Bounds;

        for (var domain = 0; (domain < runtime.Count); domain++) {
            var candidate = runtime[domain];
            var cellSize = candidate.Tuning.CellSize;

            for (var z = bounds.Minimum.Z; (z <= bounds.Maximum.Z); z += cellSize) {
                for (var x = bounds.Minimum.X; (x <= bounds.Maximum.X); x += cellSize) {
                    var probe = new FixedVector3(X: x, Y: candidate.Tuning.Origin.Y, Z: z);

                    if (!candidate.TryCell(node: out var cell, position: in probe) || !shape.Contains(point: candidate.Foot(node: cell))) {
                        continue;
                    }

                    stands = true;
                    if (fields.Any(predicate: field => Reaches(cell: cell, domain: domain, field: field, runtime: runtime))) {
                        return (true, true);
                    }
                }
            }
        }

        return (stands, false);
    }
    // The nearest point a seat reaches, and how far it lies across the plan and in height from an unreached target.
    private static string Nearest(Vector3 at, List<Vector3> reached, bool stands, string start) {
        var standing = (stands ? "stands on walkable ground" : "stands on no walkable ground the check found");

        if (reached.Count == 0) {
            return $"{standing}; {start} reaches no ground";
        }

        var nearest = reached.MinBy(keySelector: point => Vector2.DistanceSquared(value1: new Vector2(x: point.X, y: point.Z), value2: new Vector2(x: at.X, y: at.Z)));
        var across = Vector2.Distance(value1: new Vector2(x: nearest.X, y: nearest.Z), value2: new Vector2(x: at.X, y: at.Z));

        return string.Create(provider: CultureInfo.InvariantCulture, handler: $"{standing}; the nearest ground {start} reaches is {Point(at: nearest)}, {across:0.##} m across and {(at.Y - nearest.Y):0.##} m up");
    }
    /// <summary>A point as a finding prints it: <c>(x, y, z)</c> in metres to the centimetre, culture-invariant.</summary>
    public static string Point(Vector3 at) => string.Create(provider: CultureInfo.InvariantCulture, handler: $"({at.X:0.##}, {at.Y:0.##}, {at.Z:0.##})");
}
