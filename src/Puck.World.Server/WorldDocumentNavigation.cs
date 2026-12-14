using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Navigation;
using Puck.World.Client;

namespace Puck.World.Server;

/// <summary>
/// Path planning over one world document and nothing else: its navigation domains, baked against the static geometry
/// its solid rows compile to, with the wall behind each portal opened as the bodies' own contact field opens it. It
/// holds no body, no authority state and no lattice, so a process that was only delivered a document plans the same
/// paths from it as the authority that runs it. Solids that ride a body are not in it, and a medium domain, whose
/// cells follow a lattice's live values, admits no cell.
/// </summary>
/// <remarks>Every member runs on the thread that owns the instance; a bake runs on the job pool it was compiled with
/// (<see cref="NavigationRuntime.BeginBakes"/>), or where it is asked for when it was given none.</remarks>
public sealed class WorldDocumentNavigation : IWorldSeatNavigation {
    private readonly WorldColliderSet? m_colliders;
    private readonly List<NavigationRouteNode> m_cornerNodes = [];
    private readonly IContactField? m_field;
    private readonly IContactField? m_geometry;
    private readonly List<NavigationRouteNode> m_routeNodes = [];
    private readonly NavigationRuntime m_runtime;
    // The scratch every contact sweep a plan asks borrows from: the instance's own, held by the one thread that owns it.
    private readonly ScratchContext m_scratch = new();

    private WorldDocumentNavigation(WorldDefinition definition, WorldColliderSet? colliders, IContactField? geometry, IContactField? field, NavigationRuntime runtime) {
        Definition = definition;
        m_colliders = colliders;
        m_geometry = geometry;
        m_field = field;
        m_runtime = runtime;
    }

    /// <summary>Gets the document the navigation was compiled from.</summary>
    public WorldDefinition Definition { get; }
    /// <inheritdoc/>
    public (int Baked, int Declared) Domains => (m_runtime.BakedDomainCount, m_runtime.Count);
    /// <inheritdoc/>
    public bool Ready => m_runtime.IsBaked;
    /// <summary>Gets the navigation runtime over the document's domains, baked on first need.</summary>
    internal NavigationRuntime Runtime => m_runtime;
    /// <summary>Gets the static geometry the domains are proved against, with the wall behind each portal opened, or
    /// <see langword="null"/> when the document's solids compile to no field.</summary>
    internal IContactField? Field => m_field;

    /// <summary>Compiles a document's navigation.</summary>
    /// <param name="definition">The document.</param>
    /// <param name="previous">The navigation compiled from an earlier revision of the document, whose colliders and
    /// bakes are taken for every row and domain that stands as it was, or <see langword="null"/> to compile all.</param>
    /// <param name="jobs">The job pool the domains bake on ahead of their reads (<see cref="Prepare"/>), or
    /// <see langword="null"/> for none, which bakes them where they are asked for.</param>
    /// <returns>The navigation, its domains unbaked unless <paramref name="previous"/> carried their bakes.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="definition"/> is <see langword="null"/>.</exception>
    public static WorldDocumentNavigation Compile(WorldDefinition definition, WorldDocumentNavigation? previous = null, Puck.Abstractions.Jobs.IBackgroundJobs? jobs = null) {
        ArgumentNullException.ThrowIfNull(argument: definition);

        WorldColliderSet? colliders = null;
        IContactField? geometry = null;
        var areas = WorldNavigationAreas.Compile(definition: definition);

        if (!WorldContactSelection.RequiresField(collision: definition.Collision)) {
            if (WorldColliderSet.TryGetSharedStaticField(definition: definition, field: out var cached)) {
                geometry = cached;
            } else {
                colliders = WorldColliderSet.BuildStatic(definition: definition, previous: previous?.m_colliders, previousDefinition: previous?.Definition);
                geometry = colliders.StaticField;
            }
        } else if (WorldSolidField.TryBuild(built: out var solids, definition: definition, reason: out _)) {
            geometry = solids!.StaticField;
        }

        var domains = WorldPopulation.CompileNavigationDomains(areas: areas, definition: definition);
        var runtime = (((previous is not null) &&
            (geometry is not null) &&
            ReferenceEquals(objA: geometry, objB: previous.m_geometry) &&
            previous.m_runtime.Areas.Equals(other: areas.Set) &&
            SameDomains(runtime: previous.m_runtime, domains: domains))
                ? previous.m_runtime
                : new NavigationRuntime(
                    capacity: new NavigationCapacity(
                        GoalFieldBytes: WorldNavigationCapacity.MaxGoalFieldBytes,
                        MaxMediumSegmentSubdivisions: WorldNavigationCapacity.MaxMediumSegmentSubdivisions
                    ),
                    areas: areas.Set,
                    domains: domains,
                    fields: null,
                    geometry: geometry,
                    jobs: jobs,
                    previous: previous?.m_runtime
                ));

        return new WorldDocumentNavigation(
            colliders: colliders,
            definition: definition,
            field: ((geometry is null) ? null : WorldPortalHoleContactField.Wrap(definition: definition, inner: geometry)),
            geometry: geometry,
            runtime: runtime
        );
    }

    private static bool SameDomains(NavigationRuntime runtime, IReadOnlyList<NavigationDomainInput> domains) {
        if (runtime.Count != domains.Count) {
            return false;
        }
        for (var index = 0; (index < domains.Count); index++) {
            if (runtime[index].Tuning != domains[index]) {
                return false;
            }
        }
        return true;
    }
    /// <inheritdoc/>
    public WorldSeatPlan Plan(in WorldSeatWalker walker, in WorldSeatGoal goal, FixedQ4816 margin, List<FixedVector3> corners, List<FixedVector3> route) {
        ArgumentNullException.ThrowIfNull(argument: corners);
        ArgumentNullException.ThrowIfNull(argument: route);
        corners.Clear();
        route.Clear();
        m_cornerNodes.Clear();
        m_routeNodes.Clear();

        INavigationRouteGoal destination;

        if (goal.Place is { } place) {
            destination = new WorldNavigationPlaceGoal(Shape: place);
        } else if (TryLocate(cell: out var goalCell, domain: out var goalDomain, fromPoint: false, point: goal.Point, walker: in walker)) {
            destination = new NavigationCellGoal(Cell: goalCell, Domain: goalDomain, Position: m_runtime[goalDomain].Foot(node: goalCell));
        } else {
            return new WorldSeatPlan(Refusal: "no navigation domain holds a walkable cell at the goal", StartsOnCell: false);
        }
        if (!TryLocate(cell: out var cell, domain: out var domain, fromPoint: true, point: walker.Position, walker: in walker)) {
            return new WorldSeatPlan(Refusal: "no walkable cell lies within reach of the body", StartsOnCell: false);
        }

        var status = m_runtime.FindRoute(
            fromCell: cell,
            fromDomain: domain,
            goal: destination,
            maxExpanded: checked((int)Math.Min(val1: m_runtime.CellCount, val2: int.MaxValue)),
            maxNodes: (WorldNavigationCapacity.MaxPathNodes * WorldNavigationCapacity.MaxDomains),
            route: m_routeNodes,
            work: out _
        );

        m_runtime.Straighten(corners: m_cornerNodes, margin: margin, route: m_routeNodes, scratch: m_scratch);
        if ((status is not (NavigationStatus.Active or NavigationStatus.Arrived)) || (m_cornerNodes.Count == 0)) {
            return new WorldSeatPlan(Refusal: status.ToString().ToLowerInvariant(), StartsOnCell: false);
        }

        foreach (var node in m_cornerNodes) {
            corners.Add(item: m_runtime[node.Domain].Foot(node: node.Cell));
        }
        foreach (var node in m_routeNodes) {
            route.Add(item: m_runtime[node.Domain].Foot(node: node.Cell));
        }

        // The route starts at the cell under the body, or the nearest one it reaches. A body that can walk straight
        // from where it stands to the next corner, keeping the margin, steers there at once; one that cannot (standing
        // nearer a wall than a cell's center may, as a body just out of a door does) steps onto that cell first.
        var startsOnCell = true;

        if ((corners.Count > 1) && (m_cornerNodes[1].Domain == m_cornerNodes[0].Domain) &&
            m_runtime[m_cornerNodes[0].Domain].IsStraightClear(from: walker.Position, margin: margin, scratch: m_scratch, to: corners[1])) {
            corners.RemoveAt(index: 0);
            startsOnCell = false;
        }
        if (goal.Place is null) {
            corners.Add(item: goal.Point);
        }

        return new WorldSeatPlan(Refusal: null, StartsOnCell: startsOnCell);
    }
    /// <inheritdoc/>
    public void Prepare() => m_runtime.BeginBakes();
    /// <inheritdoc/>
    /// <remarks>The start and the probe each take the walkable cell they stand on or the nearest within two cells
    /// (<see cref="NavigationRuntime.TryLocateNear"/>), with no body's sweep: what is measured is the ground's reach,
    /// not one body's.</remarks>
    public WorldSeatReach Reach(in FixedVector3 from, INavigationRouteGoal goal, in FixedVector3 goalProbe, FixedQ4816 limit) {
        ArgumentNullException.ThrowIfNull(argument: goal);
        if (!m_runtime.IsBaked
            || !m_runtime.TryLocateNear(cell: out var cell, domain: out var domain, position: in from, reach: 2, scratch: m_scratch, connects: static (_, _) => true)
            || !m_runtime.TryLocateNear(cell: out _, domain: out _, position: in goalProbe, reach: 2, scratch: m_scratch, connects: static (_, _) => true)) {
            return new WorldSeatReach(Kind: WorldSeatReachKind.Uncovered, Metres: 0f);
        }

        var status = m_runtime.MeasureRoute(
            cost: out var millimetres,
            fromCell: cell,
            fromDomain: domain,
            goal: goal,
            maxCost: (long)Math.Ceiling(a: (((double)limit) * 1000d)),
            work: out _
        );

        return ((status is NavigationStatus.Active or NavigationStatus.Arrived)
            ? new WorldSeatReach(Kind: WorldSeatReachKind.Within, Metres: (float)(millimetres / 1000d))
            : new WorldSeatReach(Kind: WorldSeatReachKind.Beyond, Metres: 0f));
    }

    // Finds a cell joined to a point by a clear sweep of the walker's volume, raised a step so a tread it climbs passes
    // under it: from the point to the cell for the body's own foot, from the cell to the point for a goal.
    private bool TryLocate(in WorldSeatWalker walker, FixedVector3 point, bool fromPoint, out int domain, out int cell) {
        var (field, orientation, step, authored, scratch) = (m_field, walker.Orientation, walker.StepHeight, walker.Volumes, m_scratch);

        return m_runtime.TryLocateNear(cell: out cell, domain: out domain, position: in point, reach: 2, scratch: scratch, connects: (candidate, node) => {
            if ((field is null) || (candidate.Tuning.Kind != NavigationKind.Surface)) {
                return true;
            }

            var foot = candidate.Foot(node: node);
            var stepHeight = FixedQ4816.Min(x: step, y: candidate.Tuning.MaxStepHeight);

            if (FixedQ4816.Abs(value: (point.Y - foot.Y)) > stepHeight) {
                return false;
            }

            var height = (FixedQ4816.Max(x: foot.Y, y: point.Y) + stepHeight);
            var start = (fromPoint ? point : foot) with { Y = height };
            var end = (fromPoint ? foot : point) with { Y = height };
            Span<FixedBodyColliderVolume> volumes = stackalloc FixedBodyColliderVolume[authored.Length];

            WorldPopulation.LiftRouteVolumes(destination: volumes, lift: stepHeight, source: authored.Span);
            return FixedContactProbe.IsClear(field: field, start: start, end: end, orientation: orientation, scratch: scratch, up: FixedVector3.UnitY, volumes: volumes);
        });
    }
}
