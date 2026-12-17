using System.Globalization;
using System.Text;
using Puck.Commands;
using Puck.Input;
using Puck.Maths;
using Puck.Physics;
using Puck.Physics.Navigation;
using Puck.Shaders;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// The world's participant/census verb surface — SERVER-SAFE (registered in <c>AddWorldAuthoritativeCore</c>, headless
/// or windowed alike): <c>world.players</c>, <c>world.devices</c>, <c>world.device-profiles</c>,
/// <c>world.population</c>, <c>world.navigation</c>, <c>world.flock</c>, <c>world.decisions</c>, and <c>world.budget</c>. Split out of
/// <see cref="WorldCommandModule"/> (which stays presentation-only — graphics levers, the diegetic-row
/// listings), because these verbs read pure roster/population/document state and never require a GPU, window, or audio
/// device. <c>world.budget</c> accepts an optional render probe: windowed composition fills its render figures,
/// while headless composition still reports every authoritative cost and names the absent renderer.
/// </summary>
/// <param name="roster">The participants and their current device and seat bindings.</param>
/// <param name="server">The authority whose current definition and cost report are read.</param>
/// <param name="link">The existing query route to that authority.</param>
/// <param name="renderProbe">The optional live presentation inventory; absent in a headless host.</param>
/// <param name="gamepads">The optional hardware manager <c>world.devices</c> reads each gamepad's battery and
/// accessories from; absent in a headless host or off Windows.</param>
/// <param name="authority">The console's resolver of a trailing <c>instance:&lt;name&gt;</c> token; absent, the token
/// names no instance.</param>
/// <param name="stamps">The world's creation-stamp pool, whose dynamic slots <c>world.budget</c> reports as used against
/// capacity; absent, the line says so.</param>
public sealed class WorldPopulationCommandModule(PlayerRoster roster, WorldServer server, IServerLink link, WorldRenderProbe? renderProbe = null, GamepadManager? gamepads = null, IWorldConsoleAuthority? authority = null, WorldCreationInstances? stamps = null) : ICommandModule {
    private WorldPopulation Population => server.Population;

    private static readonly CommandForms WorldPopulationForms = CommandForms.Of(verb: "world.population", "[count] [idle|producer:<name>]");
    private static readonly CommandForms WorldNavigationForms = CommandForms.Of(verb: "world.navigation", "[route <from> <to> [path] [profile:<name>]] [instance:<name>]", "map <domain> [<column> <row> <columns> <rows>] [instance:<name>]");

    // The world.navigation read-back, a domain's drawing, or one checked route between two endpoints. Every form reads
    // baked domains, so an unbaked runtime bakes on the thread pool while the session holds, never on the pump: the
    // answer comes once every bake has finished, or the answer deadline refuses it and the bakes run on. A trailing
    // instance:<name> reads that running instance's navigation instead of the boot world's.
    private CommandResult Navigation(CommandContext context, WireArgs args) {
        WorldInstance? instance = null;
        var count = args.Count;

        if ((count > 0) && WorldArgs.IsInstanceToken(token: args[(count - 1)])) {
            if (authority is null) {
                return CommandResult.Error(output: $"[{WorldNavigationForms.Verb}: this host runs no instances]");
            }
            if (!authority.TryResolveInstanceToken(args: in args, context: context, count: out count, error: out var tokenError, named: out instance, verb: WorldNavigationForms.Verb)) {
                return tokenError;
            }
        }

        var target = (instance?.Server ?? server);
        var population = target.Population;
        Func<CommandResult> answer;

        if (count == 0) {
            answer = () => new CommandResult(Output: population.DescribeNavigation());
        } else if (args[0].ToString() == "map") {
            if ((count is not (2 or 6)) ||
                ((count == 6) && !(args.TryInt(index: 2, value: out _) && args.TryInt(index: 3, value: out _) && args.TryInt(index: 4, value: out _) && args.TryInt(index: 5, value: out _)))) {
                return WorldNavigationForms.Refuse();
            }

            var x0 = 0;
            var z0 = 0;
            var columns = 256;
            var rows = 256;
            var name = args[1].ToString();

            if (count == 6) {
                _ = args.TryInt(index: 2, value: out x0);
                _ = args.TryInt(index: 3, value: out z0);
                _ = args.TryInt(index: 4, value: out columns);
                _ = args.TryInt(index: 5, value: out rows);
            }
            answer = () => new CommandResult(Output: population.DescribeNavigationMap(depth: rows, name: name, width: columns, x0: x0, z0: z0));
        } else if ((count < 3) || (args[0].ToString() != "route") || !TryRouteOptions(args: args, count: count, path: out var path, profile: out var profile)) {
            return WorldNavigationForms.Refuse();
        } else {
            var from = args[1].ToString();
            var to = args[2].ToString();

            answer = () => Route(context: context, from: from, path: path, profile: profile, target: target, to: to);
        }
        if (population.NavigationBaked) {
            return answer();
        }
        population.BeginNavigationBakes();
        if (context.TextSession is not { } session) {
            return answer();
        }
        session.HoldWhile(
            hold: () => !population.NavigationBaked,
            released: deadlinePassed => (deadlinePassed
                ? CommandResult.Error(output: $"[world.navigation: {population.NavigationBakedDomainCount}/{population.NavigationDomainCount} domains baked at the answer deadline; the rest bake on, ask again]")
                : answer()),
            publishResult: true);
        return new CommandResult(Output: $"[world.navigation: baking {population.NavigationDomainCount - population.NavigationBakedDomainCount} domain(s) off the tick]");
    }
    // A route's trailing options, each at most once: `path`, and `profile:<name>`.
    private static bool TryRouteOptions(WireArgs args, int count, out bool path, out string? profile) {
        path = false;
        profile = null;
        for (var index = 3; (index < count); index++) {
            var option = args[index].ToString();

            if ((option == "path") && !path) {
                path = true;
            } else if (option.StartsWith(value: "profile:", comparisonType: StringComparison.Ordinal) && (profile is null) && (option.Length > "profile:".Length)) {
                profile = option["profile:".Length..];
            } else {
                return false;
            }
        }
        return true;
    }
    private static CommandResult Route(CommandContext context, WorldServer target, string from, string to, bool path, string? profile) {
        var population = target.Population;
        var definition = target.ReadView(context).Definition;
        var costs = NavigationCostProfile.Neutral;

        if ((profile is not null) && !population.TryNavigationProfile(name: profile, profile: out costs)) {
            return CommandResult.Error(output: $"[world.navigation route: no navigation profile named '{profile}']");
        }

        if (!TryEndpoint(token: from, definition: definition, point: out var fromPoint, population: population, within: out var fromShape, reason: out var reason) ||
            !TryEndpoint(token: to, definition: definition, point: out var toPoint, population: population, within: out var toShape, reason: out reason)) {
            return CommandResult.Error(output: $"[world.navigation route: {reason}]");
        }
        if (!population.TryRouteEndpoint(cell: out var fromCell, domain: out var fromDomain, point: fromPoint, within: fromShape)) {
            return CommandResult.Error(output: $"[world.navigation route: no domain holds a walkable cell at '{from}']");
        }
        INavigationRouteGoal goal;

        if (toShape is { } place) {
            goal = new WorldNavigationPlaceGoal(Shape: place);
        } else if (population.TryRouteEndpoint(cell: out var toCell, domain: out var toDomain, point: toPoint, within: null)) {
            goal = new NavigationCellGoal(Cell: toCell, Domain: toDomain, Position: population.NavigationFoot(node: new NavigationRouteNode(Cell: toCell, Domain: toDomain, Position: default)));
        } else {
            return CommandResult.Error(output: $"[world.navigation route: no domain holds a walkable cell at '{to}']");
        }

        var route = new List<NavigationRouteNode>();
        var walls = new List<FixedVector3>();
        var status = population.FindCheckedRoute(fromCell: fromCell, fromDomain: fromDomain, goal: goal, profile: costs, route: route, samples: out var samples, walls: walls, work: out var work);

        return new CommandResult(Output: DescribeRoute(from: from, to: to, status: status, route: route, work: work, samples: samples, walls: walls, path: path, target: target)) {
            IsError = ((route.Count == 0) || (walls.Count != 0)),
        };
    }
    // A route endpoint: a place's region (its center and volume), a spawn point, a body's position or a literal point.
    private static bool TryEndpoint(string token, WorldDefinition definition, WorldPopulation population, out FixedVector3 point, out FixedSpatialShape? within, out string reason) {
        point = default;
        within = null;
        reason = string.Empty;
        if (token.StartsWith(value: "spawn:", comparisonType: StringComparison.Ordinal)) {
            var id = token["spawn:".Length..];

            if (WorldDefinitionRows.FindSpawnPoint(spawnPoints: definition.SpawnPoints, id: id) is { } spawn) {
                point = FixedVector3.FromVector3(value: spawn.Position.Value);
                return true;
            }

            reason = $"no spawn point named '{id}'";
            return false;
        }
        if (token.StartsWith(value: "body:", comparisonType: StringComparison.Ordinal)) {
            if (int.TryParse(s: token.AsSpan(start: "body:".Length), style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out var index) && (population.EntryBody(index: index) is { } body)) {
                point = body.FixedPosition;
                return true;
            }

            reason = $"'{token}' names no active body";
            return false;
        }

        var parts = token.Split(separator: ',');

        if ((parts.Length == 3) &&
            double.TryParse(s: parts[0], style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var x) &&
            double.TryParse(s: parts[1], style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var y) &&
            double.TryParse(s: parts[2], style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var z)) {
            point = new FixedVector3(X: FixedQ4816.FromDouble(value: x), Y: FixedQ4816.FromDouble(value: y), Z: FixedQ4816.FromDouble(value: z));
            return true;
        }

        foreach (var placement in definition.Placements) {
            if ((placement?.Id == token) && (placement.Region is { } region) && (placement.Attach is null)) {
                var frame = WorldDefinitionRows.ResolvedFrame(definition: definition, placement: placement);
                var shape = region.ShapeAt(origin: frame.FixedPosition, yawRadians: frame.FixedYawRadians, scale: WorldPlacementRegion.GroupScale(frame: frame, placement: placement));

                point = shape.Center;
                within = shape;
                return true;
            }
        }

        reason = $"'{token}' is no static region placement, spawn:<id>, body:<n> or x,y,z";
        return false;
    }
    // The route's answer: its nodes, length and domains in order, the innermost place and the area type at each node in
    // order, the work, and the contact check.
    private static string DescribeRoute(WorldServer target, string from, string to, NavigationStatus status, List<NavigationRouteNode> route, NavigationRouteWork work, int samples, List<FixedVector3> walls, bool path) {
        var population = target.Population;
        var text = new StringBuilder();
        var length = 0.0;
        var domains = new List<string>();
        var passes = new List<string>();
        var areas = new List<string>();

        for (var index = 0; (index < route.Count); index++) {
            var node = route[index];
            var name = population.NavigationDomainName(index: node.Domain);

            if ((domains.Count == 0) || (domains[^1] != name)) {
                domains.Add(item: name);
            }
            if (index > 0) {
                var step = (node.Position - route[(index - 1)].Position);

                length += Math.Sqrt(d: ((((double)step.X) * ((double)step.X)) + (((double)step.Z) * ((double)step.Z))));
            }

            var places = target.Events.PlacesAt(point: population.NavigationFoot(node: node));
            var at = ((places.Count == 0) ? "none" : places[0]);

            if ((passes.Count == 0) || (passes[^1] != at)) {
                passes.Add(item: at);
            }

            var area = population.NavigationAreaName(node: node);

            if ((areas.Count == 0) || (areas[^1] != area)) {
                areas.Add(item: area);
            }
        }

        var verdict = ((walls.Count == 0) ? status.ToString().ToLowerInvariant() : "obstructed");

        _ = text.Append(provider: CultureInfo.InvariantCulture, handler: $"[world.navigation route: {from} -> {to} status={verdict} nodes={route.Count} length={length:0.00}m domains={string.Join(separator: ">", values: domains)} passes={string.Join(separator: ">", values: passes)} areas={string.Join(separator: ">", values: areas)} expanded={work.Expanded} joins={work.Joins} walls={walls.Count}/{samples}");
        if (walls.Count > 0) {
            var first = walls[0];
            var places = target.Events.PlacesAt(point: first);

            _ = text.Append(provider: CultureInfo.InvariantCulture, handler: $" firstWall={VectorText.Compact(decimals: 2, padded: true, parenthesised: true, value: first)} in {((places.Count == 0) ? "none" : places[0])}");
        }
        if (path) {
            foreach (var node in route) {
                _ = text.Append(provider: CultureInfo.InvariantCulture, handler: $"\n  {population.NavigationDomainName(index: node.Domain)}:{node.Cell} {VectorText.Compact(decimals: 2, padded: true, parenthesised: true, value: node.Position)}");
            }
        }

        return text.Append(value: ']').ToString();
    }

    // The live budget's reader and its text, reused by every world.budget.
    private readonly RenderGraphLiveBudget m_liveBudget = new();
    private readonly StringBuilder m_liveText = new();

    // A connected pad the roster has not yet seen is listed without being recorded: the read never reorders the
    // roster's tokens or renames a device it already knows.
    private string DescribeDevices() => roster.DescribeDevices(
        connectedGamepads: ConnectedGamepads(),
        gamepadStatus: DescribeGamepadStatus,
        notices: gamepads?.Notices.Select(selector: static notice => (notice.Controller, notice.Reason))
    );
    private IEnumerable<(InputDeviceId Device, string Name)> ConnectedGamepads() {
        if (gamepads is null) {
            yield break;
        }

        foreach (var device in gamepads.ConnectedDevices()) {
            gamepads.TryGetName(deviceId: device, name: out var name);

            yield return (device, name);
        }
    }
    // The sequence and its row view, then each per-body selector in the order they are read as
    // select(<name> <body register>: <value>=<row>, …).
    private static string DescribeAssignment(WorldRowAssignment assignment) =>
        $"{DescribeSequence(sequence: assignment.Sequence)}[{((assignment.Rows.Count == 0)
            ? "all"
            : string.Join(
                separator: ",",
                values: assignment.Rows
            ))}]{string.Concat(values: assignment.Selectors.Select(selector: static select =>
                $" select({select.Name}{((select.Avatar is { } avatar) ? $" avatar={avatar}" : string.Empty)} {select.BodyState}:{string.Join(separator: ",", values: select.Cases.Select(selector: static selectCase => $"{selectCase.Value}={selectCase.Row}"))}{((select.Otherwise is { } otherwise) ? $" otherwise={otherwise}" : string.Empty)}{((select.Resident is { } resident) ? $" resident={string.Join(separator: ",", values: resident)}" : string.Empty)})"))}";
    // A gamepad's battery and accessories text for world.devices, or null without a manager or a report.
    private string? DescribeGamepadStatus(InputDeviceId device) =>
        (((gamepads is not null) &&
            gamepads.TryGetPower(
                deviceId: device,
                power: out var power
            ) &&
            gamepads.TryGetAccessories(
                accessories: out var accessories,
                deviceId: device
            )
        )
            ? GamepadStatusText.Describe(
                accessories: accessories,
                power: power
            )
            : null);
    // What the render graph runtime scheduled in its latest frame, read from that schedule and each instance's work
    // ledger (RenderGraphLiveBudget), or why there is none.
    private string DescribeLiveBudget() {
        if (renderProbe?.Root?.Runtime is not { } runtime) {
            return "live renderer not built yet";
        }

        m_liveText.Clear();
        m_liveBudget.Describe(
            into: m_liveText,
            runtime: runtime
        );

        return m_liveText.ToString();
    }
    // The bytes the world's view allocates for its visibility records, and for the mesh pass's target and depth
    // attachment, and for the glass passes' pool (sums and image), tiles and arguments: storages of its sdf.world passes,
    // zero before its graph installs, and the glass's zero for a world with no glass shape.
    private (ulong Visibility, ulong MeshAttachments, ulong Glass) WorldViewBytes() {
        var visibility = 0UL;
        var mesh = 0UL;
        var glass = 0UL;

        if (renderProbe?.Root?.Runtime.NodeOf(instance: WorldViewGraphs.WorldInstance) is { } node) {
            foreach (var status in node.ResourceStatus) {
                if (IsWorldStorage(name: status.Name, part: Puck.Shaders.SdfWorldPackage.Parts.Visibility)) {
                    visibility += status.AllocationBytes;
                } else if (
                    IsWorldStorage(name: status.Name, part: Puck.Shaders.SdfWorldPackage.Parts.MeshTarget) ||
                    IsWorldStorage(name: status.Name, part: Puck.Shaders.SdfWorldPackage.Parts.MeshDepth)
                ) {
                    mesh += status.AllocationBytes;
                } else if (
                    IsWorldStorage(name: status.Name, part: Puck.Shaders.SdfWorldPackage.Parts.GlassSumsCleared) ||
                    IsWorldStorage(name: status.Name, part: Puck.Shaders.SdfWorldPackage.Parts.GlassTilesCleared) ||
                    IsWorldStorage(name: status.Name, part: Puck.Shaders.SdfWorldPackage.Parts.GlassArguments) ||
                    IsWorldStorage(name: status.Name, part: Puck.Shaders.SdfWorldPackage.Parts.GlassImage)
                ) {
                    glass += status.AllocationBytes;
                }
            }
        }

        return (visibility, mesh, glass);
    }
    // Whether a node's storage is one of the world view's sdf.world fragment storages, by its spliced name.
    private static bool IsWorldStorage(string name, string part) => string.Equals(
        a: name,
        b: Puck.Shaders.RenderGraphPackageFragment.Spliced(
            name: part,
            pass: Puck.Shaders.RenderGraphPackageCatalog.SdfWorld
        ),
        comparisonType: StringComparison.Ordinal
    );
    // What the composition's emissions cost: how many composed the whole program on the frame thread against how many
    // segments they emitted and kept, the seats (instance ordinals and material ids) the segments span, and the packed
    // stream's lanes (instruction rows, directory rows, field heap and appearance heap vectors): each lane's top, free runs
    // and room, whether the program packs at those seats, and how often a seat moved without an emission or the rooms grew.
    private static string DescribeEmissions(Puck.SdfVm.SdfCompositionFrameSource? composition) {
        if (composition is null) { return string.Empty; }
        var segments = composition.Segments;

        return $", {composition.Emissions} emission(s) ({composition.WholeEmissions} whole, {composition.StandingEmissions} standing; {composition.AppearanceBuilds} appearance build(s); {composition.AdoptionWaits} capture(s) waited for room, {composition.LayoutWaits} held for a layout and at most {composition.LongestLayoutWait} in a row), {segments.Count} segment(s) ({segments.SegmentsEmitted} emitted, {segments.SegmentsKept} kept, {segments.SegmentsDropped} dropped, {segments.SegmentsSettled} settled), seats {segments.InstanceTop} instance(s) with {segments.InstanceFreeRuns} free run(s) and {segments.MaterialTop} material(s) with {segments.MaterialFreeRuns} free run(s); stream {(composition.ProgramSeated ? "seated" : "at its own counts")}: {Lane(space: segments.Rows, unit: "row")}, {Lane(space: segments.DirectoryRows, unit: "directory row")}, {Lane(space: segments.HeapVectors, unit: "heap vector")}, {Lane(space: segments.AppearanceVectors, unit: "appearance vector")}, {segments.SeatsMoved} seat(s) moved, rooms grown {segments.RoomsGrown} time(s)";

        static string Lane(Puck.SignedDistance.SdfProgramSegments.Space space, string unit) => $"{space.Top}/{space.Room} {unit}(s) with {space.FreeRuns} free run(s)";
    }
    // What the stamp pool's reconciles visited since the world started, by kind: a body's change of form reconciles that
    // body (a bodies reconcile, its registrations and itself), and only a document delivery reconciles everything.
    private static string DescribeReconciles(WorldCreationInstances? stamps) {
        if (stamps?.ReconcileWork is not { } work) { return "reconciles unavailable: no stamp pool"; }

        return string.Create(CultureInfo.InvariantCulture,
            $"reconciles {work.Read(kind: WorldCreationWork.ReconcilesWhole)} whole and {work.Read(kind: WorldCreationWork.ReconcilesBodies)} of named bodies, visiting {work.Read(kind: WorldCreationWork.ReconciledPlacements)} placement(s), {work.Read(kind: WorldCreationWork.ReconciledBodies)} body(ies), {work.Read(kind: WorldCreationWork.ReconciledRegistrations)} registration(s) and {work.Read(kind: WorldCreationWork.ReconciledTemplates)} rigid template(s)");
    }
    private string DescribeBudget(CommandContext context) {
        if (context.Principal.Kind != PrincipalKind.Console) {
            var definition = server.ReadView(context: context).Definition;
            var instances = WorldPlacementStamper.StaticStampInstances(definition: definition, placements: definition.Placements);

            return $"[world.budget: placements {instances} static instance(s) ({definition.Placements.Count} row(s)) | state {definition.AuthoredState.Count} row(s) | creations {definition.Creations.Count}]";
        }
        var (visibilityBytes, meshAttachmentBytes, glassBytes) = WorldViewBytes();
        var render = ((renderProbe?.Residency is { } node)
            ? $"program {node.LiveProgramWords}/{node.ProgramWordCapacity} word(s) ({node.ProgramUploads.Uploads} upload(s) writing {node.ProgramUploads.Words} word(s)), {node.LiveProgramInstances} instance(s), {node.LiveProgramMaterials} material(s), {node.LiveDynamicTransforms} dynamic slot(s), {node.LiveEmitterFaces} emitter face(s), screen slots {node.ScreenSlots.Resident} resident ({node.ScreenSlots.Emitters} emitter(s), {node.ScreenSlots.Degraded} degraded), {(renderProbe.ProgramBuildsSource?.Invoke() ?? 0)} program build(s){DescribeEmissions(composition: renderProbe.Composition)}, queryStepScale {node.LiveProgramStepScale.ToString(
                format: "G6",
                provider: CultureInfo.InvariantCulture
            )}{((node.LiveProgramStepScale is > 0f and < 1f)
                ? $" (root field bound {(1f / node.LiveProgramStepScale).ToString(
                    format: "0.#",
                    provider: CultureInfo.InvariantCulture
                )}x)"
                : string.Empty)}{((node.LiveProgramStepScaleBinder is { } binder)
                ? $" bound by instance {binder.InstanceIndex} ({(binder.Shape?.ToString() ?? binder.Op.ToString())} x{binder.Factor.ToString(
                    format: "0.###",
                    provider: CultureInfo.InvariantCulture
                )} at instruction {binder.InstructionIndex}, unscoped)"
                : string.Empty)}, visibility records {visibilityBytes.ToString(provider: CultureInfo.InvariantCulture)} byte(s) at {Puck.Shaders.SdfWorldPackage.VisibilityPixelByteLength.ToString(provider: CultureInfo.InvariantCulture)} a pixel, mesh region {node.MeshRegionUsedBytes.ToString(provider: CultureInfo.InvariantCulture)} of {node.MeshRegionBytes.ToString(provider: CultureInfo.InvariantCulture)} byte(s) held (at most {node.MeshRegionLimitBytes.ToString(provider: CultureInfo.InvariantCulture)}) for {node.MeshDrawCount.ToString(provider: CultureInfo.InvariantCulture)} draw(s), mesh attachments {meshAttachmentBytes.ToString(provider: CultureInfo.InvariantCulture)} byte(s), glass {glassBytes.ToString(provider: CultureInfo.InvariantCulture)} byte(s) ({node.GlassDrawCount.ToString(provider: CultureInfo.InvariantCulture)} glass draw(s))"
            : "renderer not built yet"
        );
        var shadeMaterials = WorldRenderSettings.DeclaredShadeMaterials(definition: server.Definition, fallback: renderProbe?.Residency?.Frame?.ShadeDefault).ToArray();
        var shades = WorldRenderSettings.DeclaredShades(definition: server.Definition);
        var worstShade = shades.MaxBy(keySelector: static program => program.PixelWork(lights: Puck.SignedDistance.SdfShadeProgram.MaxLightWalk));

        // The residency's execution states, over the programs it shades or compiles; a declared program none of its
        // frames activates is neither.
        var shaderStates = (renderProbe?.Residency?.ShadeStatus ?? []);
        var interpreted = shaderStates.Count(predicate: static p => (p.State == "interpreted"));
        var specialized = shaderStates.Count(predicate: static p => (p.State == "specialized"));
        var standing = shaderStates.Count(predicate: static p => (p.State == "standing"));
        var pending = shaderStates.Count(predicate: static p => (p.State == "compiling"));
        var plain = shaderStates.Count(predicate: static p => (p.State == "plain"));

        render += $", shading programs {shades.Count}, interpreted {interpreted}, specialized {specialized}, standing {standing}, pending {pending}, plain {plain}, quarantined 0";
        if (worstShade is not null) {
            render += $", worst static cost {worstShade.PixelWork(lights: Puck.SignedDistance.SdfShadeProgram.MaxLightWalk)} ({worstShade.Name})";
            var worstDemand = shadeMaterials.MinBy(keySelector: static material => material.Program.Demand.Cosine(baseWrap: material.Wrap));

            render += string.Create(CultureInfo.InvariantCulture, $", worst shadow demand {worstDemand.Program.Demand.Cosine(baseWrap: worstDemand.Wrap):G6} ({worstDemand.Program.Name})");
            render += $", authors [{string.Join(separator: ", ", values: shadeMaterials.Select(selector: static material => material.Program.Name).Distinct(comparer: StringComparer.Ordinal))}]";
            // Each program's canonical values against the instructions its bounded registers execute, rematerialization
            // included: what the interpreter runs and what a specialized arm computes once.
            render += $", shade values/instructions [{string.Join(separator: ", ", values: shades.Select(selector: static program =>
                string.Create(CultureInfo.InvariantCulture, $"{program.Name} {program.Definition.Values?.Count ?? 0}/{program.Phases.Sum(selector: static phase => phase.Count)}")))}]";
            var emissive = shadeMaterials.Where(predicate: static material => material.Program.Outputs.Any(predicate: static output =>
                ((output.Phase == Puck.SignedDistance.SdfShadePhase.Surface) && (output.Name == "emissive"))))
                .Select(selector: static material => material.Program.Name).Distinct(comparer: StringComparer.Ordinal).ToArray();

            if (emissive.Length != 0) { render += $", probes and meter use base response for emissive programs [{string.Join(separator: ", ", values: emissive)}]"; }
        }

        if (renderProbe?.Residency is { } rendered) {
            render += $", {rendered.MeshIrradiance.DescribeBudget()}";
            // The media the volume table holds of its entries, then the idle ones (lane at zero, not there) and the live
            // ones past the table, which the frame does not draw.
            render += $", volumes {rendered.LiveVolumes}/{Puck.SdfVm.SdfWorldTables.MaxVolumes} ({rendered.IdleVolumes} idle, {rendered.DroppedVolumes} dropped)";
            render += string.Create(
                CultureInfo.InvariantCulture,
                $", segments {rendered.LiveProgramSegments} ({rendered.LiveProgramRigidSegments} rigid)"
            );
            var clamps = rendered.LiveProgramFieldScopeClamps;

            render += $", scoped clamps {clamps.Count} ({clamps.Count(predicate: static clamp => (clamp.ShapeCount > 1))} shared)";
            if (clamps.Count > 0) {
                var worst = clamps.MinBy(keySelector: static clamp => clamp.StepScale);

                render += string.Create(
                    CultureInfo.InvariantCulture,
                    $", worst scope stepScale {worst.StepScale:G6} (field bound {(1f / worst.StepScale):G6}x, instance {worst.InstanceIndex}, instructions {worst.PushInstructionIndex}..{worst.PopInstructionIndex}, {worst.ShapeCount} shape(s))"
                );
            }
        }
        var slotUse = ((stamps?.Seats is { } seats)
            ? $"dynamic slot seats: {seats.Describe()}"
            : "dynamic slot seats unavailable: no stamp pool");
        var stampPool = string.Create(CultureInfo.InvariantCulture,
            $"geometry assets shared; transforms and draws allocated from the live scene; {slotUse}; {DescribeReconciles(stamps: stamps)}; CPU query power memo {Puck.SignedDistance.Queries.SdfFieldEvaluator.PowerMemoRetainedBytes} byte(s) current-generation process-shared managed payload");
        var farDistance = WorldRenderFarDistance.Resolve(defaults: server.Definition.Render);
        // A keyed fog is judged at its thinnest key, where the most of the far plane shows through.
        var atmosphere = server.Definition.Render.Atmosphere;
        var fogDensity = (atmosphere?.Fog?.Density?.AuthoredValues().DefaultIfEmpty(defaultValue: 0f).Min() ?? 0f);
        // The atmosphere kinds the composite may evaluate at a pixel, each counted in its atmosphere detail row.
        var atmosphereKinds = (((atmosphere?.Fog is null) ? 0 : 1) + ((atmosphere?.Haze is null) ? 0 : 1) + ((atmosphere?.Medium is null) ? 0 : 1));
        var far = string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"far {farDistance:0.##} unit(s) (reach x{(farDistance / Puck.SdfVm.SdfFrame.DefaultFarDistance):0.##} the {Puck.SdfVm.SdfFrame.DefaultFarDistance:0}-unit default; fog remnant at the far plane {MathF.Exp(x: (-fogDensity * farDistance)):0.###}; atmosphere {atmosphereKinds} kind(s), each at most one composite evaluation a pixel)"
        );
        // The world's eye-centred shadow entries' texels at full resolution, whatever way any view faces.
        var shadows = WorldRenderFarDistance.ResolveShadowCoverage(defaults: server.Definition.Render).Describe(
            farDistance: farDistance,
            texels: Puck.SdfVm.SdfShadowResolutions.Texels(resolution: Puck.SdfVm.SdfShadowResolution.Full)
        );
        var lattice = ((Population.FieldRegions.Count > 0)
            ? string.Join(separator: Environment.NewLine, values: Population.FieldRegions.Select(selector: region => ($"region {region.Name}: " + region.Lattice.DescribeCost(
                activeBodyCount: Population.ActiveCount(),
                bodyCapacity: Population.Capacity
            ))))
            : "lattice none"
        );
        var gravityCompiled = Population.CompiledGravity;
        var gravityStatistics = Population.GravityStatistics;
        var gravityAreaStatistics = Population.GravityAreaStatistics;
        var gravity = $"gravity {gravityCompiled.Attractors.Length} static source(s), {gravityCompiled.Areas.Length} local area(s) / target declared, last global targets {Math.Max(
            val1: 0,
            val2: (gravityStatistics.BodyCount - gravityCompiled.Attractors.Length)
        )}, exact {gravityStatistics.ExactSourceEvaluations}, approximate {gravityStatistics.ApproximatedNodeEvaluations}, m2l {gravityStatistics.MultipoleToLocalTranslations}, area targets {gravityAreaStatistics.TargetCount}, active {gravityAreaStatistics.ActiveAreaCount}, evaluations {gravityAreaStatistics.EvaluationCount}, matches {gravityAreaStatistics.MatchCount}";
        var placementInstances = WorldPlacementStamper.StaticStampInstances(
            definition: server.Definition,
            placements: server.Definition.Placements
        );
        var dealtTemplates = 0;
        var dealtInstances = 0;

        foreach (var row in server.Definition.Placements) {
            if (row.Deal is not null) {
                dealtTemplates++;
                dealtInstances += WorldPlacementDeal.InstanceCount(
                    template: row,
                    worldSeed: (server.Definition.Generation?.WorldSeed ?? 0UL)
                );
            }
        }

        var placements = $"placements {placementInstances} static instance(s) ({server.Definition.Placements.Count} row(s), {dealtInstances} dealt offset(s) over {dealtTemplates} template(s))";
        var curves = $"curves {Population.CountCurveFollowers()} follower(s)";
        var navigationWork = Population.NavigationWork();
        var navigation = $"navigation {Population.NavigationCellCount} compiled cell(s), {Population.NavigationWorkspaceBytes} workspace byte(s), declared search {Population.NavigationDeclaredSearchWork} expansion(s), live {navigationWork.Followers} follower(s) / last {navigationWork.LastExpanded} expansion(s) / simultaneous-replan ceiling {navigationWork.WorstExpanded} expansion(s)";
        var ruleBudget = server.CostReport.WorkBudget;
        var rules = $"rules {ruleBudget.RuleRows}, interactions {ruleBudget.InteractionRows}/{WorldInteractionCapacity.MaxInteractions}, {ruleBudget.EvaluationSlots} binding(s), {ruleBudget.WorkUnitsPerTick} work unit(s) / tick priced, {server.CostReport.Pricing.Slowest.Tick} of {Puck.State.Rules.RuleTime.Milliseconds(picoseconds: server.CostReport.Pricing.BudgetPicoseconds)} on {server.CostReport.Pricing.Slowest.Device} (including {ruleBudget.FlockAffinityWorkUnitsPerTick} flock-affinity units), worst tick {ruleBudget.WorstWorkUnitsPerTick}; decision perception {ruleBudget.DecisionImagePointsPerTick} pose(s), {ruleBudget.DecisionGridBuildsPerTick} shared grid rebuild(s)/{ruleBudget.DecisionGridPointsPerTick} point(s) grouped per tick ceiling";

        rules += $" | {Population.InputCatalog.DescribeBudget(history: server.Definition.InputHistory)}";

        // One line per section, and per region, live instance and infinity root, so puck_exec's match and lines filters
        // can narrow the answer; the render section stays first.
        var sections = new[] {
            render,
            stampPool,
            far,
            shadows,
            lattice,
            DescribeNetBudget(nets: Population.Nets),
            gravity,
            placements,
            $"state {(server.Definition.State?.Count ?? 0)} row(s)",
            server.DescribeDisclosureBudget(),
            rules,
            curves,
            navigation,
            Population.DescribeFlockWork(),
            Population.DescribeRigidWork(),
            server.DescribePatternBudget(),
            server.CostReport.Presentation.Describe(),
            DescribeLiveBudget(),
            (renderProbe?.DescribeInfinityBudget() ?? "infinity unavailable: no renderer"),
        };

        return $"[world.budget: {string.Join(separator: Environment.NewLine, values: sections)}]";
    }
    // The nets' cost: the nodes and strands every awake net solves a tick, once a substep, and the cell colliders the
    // analytic provider poses for every net, awake or asleep.
    private static string DescribeNetBudget(WorldNets nets) {
        if (nets.Panels.IsEmpty) { return "nets none"; }

        var strandSolves = 0L;
        var nodeSolves = 0L;
        var cells = 0;

        foreach (var panel in nets.Panels) {
            cells += panel.Net.CellCount;
            if (panel.Net.Awake) {
                strandSolves += ((long)panel.Net.StrandCount * panel.Net.Spec.Substeps);
                nodeSolves += ((long)panel.Net.NodeCount * panel.Net.Spec.Substeps);
            }
        }
        return $"nets {nets.Panels.Length} net(s), {nets.NodeCount} node(s), {cells} cell collider(s), {nets.AwakeCount} awake integrating {nodeSolves} node(s) and solving {strandSolves} strand projection(s) / tick";
    }
    private static string DescribeDistribution(WorldDistribution distribution) {
        var region = distribution.Region switch {
            WorldDistributionRegion.Disc disc => $"disc(radius={disc.Radius:0.###},samples={(disc.SampleCount?.ToString(provider: System.Globalization.CultureInfo.InvariantCulture) ?? "requested")})",
            WorldDistributionRegion.Points points => $"points(names={string.Join(
            separator: ",",
            values: points.Names
        )},halfExtent={points.HalfExtent:0.###})",
            WorldDistributionRegion.Lattice lattice => $"lattice({lattice.CountA}x{lattice.CountB})",
            _ => "unknown",
        };

        return $"{region}+{DescribeSequence(sequence: distribution.Fill)}";
    }
    private static string DescribeFixed(FixedQ4816 value) => ((double)value).ToString(
        format: "0.#####",
        provider: CultureInfo.InvariantCulture
    );
    private string DescribeGravity(CommandContext context) {
        var view = server.ReadView(context: context);

        if (!view.Observes) { return "[world.gravity: not disclosed]"; }
        var authored = view.Definition.Gravity;

        if (!server.Grants.IsOperator(principal: context.Principal)) {
            var acceleration = authored.UniformAcceleration;

            return string.Create(CultureInfo.InvariantCulture,
                $"[world.gravity: solver {authored.Solver} uniform={VectorText.Compact(decimals: 5, parenthesised: true, value: acceleration)} G={authored.GravitationalConstant:0.#####} softening={authored.SofteningLength:0.#####} sources={authored.Attractors.Count} points={(authored.Points?.Count ?? 0)} areas={(authored.Areas?.Count ?? 0)}]");
        }
        var compiled = Population.CompiledGravity;
        var statistics = Population.GravityStatistics;
        var areaStatistics = Population.GravityAreaStatistics;
        var uniform = authored.UniformAcceleration;
        var sources = new List<string>();

        foreach (var attractor in authored.Attractors) {
            sources.Add(item: string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $"mass:{attractor.PlacementId}={attractor.Mass:0.#####}"
            ));
        }

        // Installed definitions passed the thick validator, so every explicit attractor resolves and occupies the
        // authored prefix of FixedWorldGravity.Attractors. Point presets follow that prefix in authored order.
        var compiledIndex = authored.Attractors.Count;

        foreach (var point in (authored.Points ?? [])) {
            var derivedMass = ((compiledIndex < compiled.Attractors.Length)
                ? DescribeFixed(value: compiled.Attractors[compiledIndex].Mass)
                : "uncompiled"
            );

            sources.Add(item: string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $"point:{point.PlacementId}=g{point.SurfaceGravity:0.#####}@r{point.ReferenceRadius:0.#####}->mass{derivedMass}"
            ));
            compiledIndex++;
        }

        var sourceRows = ((sources.Count == 0)
            ? "none"
            : string.Join(
                separator: ",",
                values: sources
            )
        );
        var targetCount = Math.Max(
            val1: 0,
            val2: (statistics.BodyCount - compiled.Attractors.Length)
        );
        var areaRows = new List<string>();

        for (var compiledOrder = 0; (compiledOrder < compiled.Areas.Length); compiledOrder++) {
            var area = compiled.Areas[compiledOrder];
            var authoredArea = authored.Areas![area.AuthoredIndex];
            var bounds = authoredArea.Bounds switch {
                WorldGravityAreaBounds.SphereBounds sphere => $"sphere(r={sphere.Radius:0.#####})",
                WorldGravityAreaBounds.BoxBounds box => $"box(half={VectorText.Compact(decimals: 5, parenthesised: true, value: box.HalfExtents)})",
                _ => "unknown",
            };
            var acceleration = authoredArea.Acceleration switch {
                WorldGravityAreaAcceleration.Directional directional => $"directional{VectorText.Compact(decimals: 5, parenthesised: true, value: directional.Value)}",
                WorldGravityAreaAcceleration.Radial radial => $"radial({radial.Magnitude:0.#####})",
                WorldGravityAreaAcceleration.Axial axial => $"axial({axial.Magnitude:0.#####})",
                WorldGravityAreaAcceleration.Planar planar => $"planar({planar.Magnitude:0.#####})",
                WorldGravityAreaAcceleration.PointMass point => $"point(g{point.SurfaceGravity:0.#####}@r{point.ReferenceRadius:0.#####})",
                WorldGravityAreaAcceleration.Surface surface => $"surface({surface.Magnitude:0.#####})",
                _ => "unknown",
            };
            var ride = (area.Attach?.DescribeCarrier() ?? "static");
            var bindings = string.Concat(
                ((authoredArea.Blend > 0f) ? $"/blend={authoredArea.Blend:0.#####}" : string.Empty),
                ((area.WeightRow is { } weightRow) ? $"/weight={weightRow}" : string.Empty),
                ((area.ScaleRow is { } scaleRow) ? $"/scale={scaleRow}" : string.Empty),
                ((area.VectorRows is { } vectorRows) ? $"/vector=({vectorRows.X},{vectorRows.Y},{vectorRows.Z})" : string.Empty)
            );

            areaRows.Add(item: $"#{area.AuthoredIndex}:{area.PlacementId}/priority={area.Priority}/mode={area.Mode}/{bounds}/{acceleration}{bindings}/ride={ride}/order={compiledOrder}");
        }

        var orbitRows = new List<string>();

        if (Population.Orbits is { } orbitField) {
            var orbits = orbitField.Orbits;

            for (var index = 0; (index < orbits.Length); index++) {
                var position = orbitField.Position(index: index);
                var rider = ((orbits[index].BodyIndex >= 0) ? $"body:{orbits[index].BodyIndex}" : "none");

                orbitRows.Add(item: $"{orbits[index].Name}/a={DescribeFixed(value: orbits[index].Orbit.SemiMajorAxis)}/e={DescribeFixed(value: orbits[index].Orbit.Eccentricity)}/periodTicks={orbits[index].PeriodTicks}/rider={rider}/at=({DescribeFixed(value: position.X)},{DescribeFixed(value: position.Y)},{DescribeFixed(value: position.Z)})");
            }
        }

        var orbitStatistics = (Population.Orbits?.Statistics ?? default);
        var orbitDescription = ((orbitRows.Count == 0) ? "none" : string.Join(separator: ",", values: orbitRows));
        var tides = Population.GravityTides;
        var tensor = (tides?.Tide.Entries ?? default);
        var tideDescription = (((tides is null) || (tides.SourceCount == 0))
            ? "none"
            : $"sources={tides.SourceCount} refused={tides.RefusedSourceCount} formed={tides.FormCount} tensor=({tensor.Xx:0.########},{tensor.Xy:0.########},{tensor.Xz:0.########},{tensor.Yy:0.########},{tensor.Yz:0.########},{tensor.Zz:0.########})"
        );
        var areaDescription = ((areaRows.Count == 0)
            ? "none"
            : string.Join(
                separator: ",",
                values: areaRows
            )
        );

        return string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"[world.gravity: solver {authored.Solver} uniform={VectorText.Compact(decimals: 5, parenthesised: true, value: uniform)} G={authored.GravitationalConstant:0.#####} softening={authored.SofteningLength:0.#####} | sources {sourceRows} | areas {areaDescription} | orbits {orbitDescription} evaluated={orbitStatistics.EvaluationCount} riding={orbitStatistics.RiderCount} joining={orbitStatistics.JoiningCount} | tide {tideDescription} | compiled={compiled.Attractors.Length} static source(s), {compiled.Areas.Length} area(s) last globalTargets={targetCount} nodes={statistics.TreeNodeCount} exact={statistics.ExactSourceEvaluations} approximate={statistics.ApproximatedNodeEvaluations} represented={statistics.ApproximatedSourceCount} m2m={statistics.MultipoleToMultipoleTranslations} m2l={statistics.MultipoleToLocalTranslations} l2l={statistics.LocalToLocalTranslations} local={statistics.LocalExpansionEvaluations} deferred={statistics.DeferredLocalExpansionEvaluations} areaTargets={areaStatistics.TargetCount} areaActive={areaStatistics.ActiveAreaCount} areaEvaluations={areaStatistics.EvaluationCount} areaMatches={areaStatistics.MatchCount} surfaceQueries={areaStatistics.SurfaceQueryCount}]"
        );
    }
    // The world.parked readout: every entity index currently PARKED (see WorldPopulation.Entry.Parked), its
    // remaining grace and absolute deadline tick, and — when the retained body carries one — its profile name, so a
    // script can tell WHO a parked seat is waiting for without inferring it from body.where's silence. A body
    // parked with NO deadline (a positive reconnect grace compiled at simulation rate 0 — see
    // CompiledTickDuration.IsNever) reads null from WorldPopulation.ParkedRemainingTicks and renders "never" for
    // both fields — a concrete expiry that will never arrive would be worse than saying nothing. The same null is
    // POSITIVE INFINITY on the $parked: rule channel (Server.WorldServer.ReadWorldFact's Parked arm), so the
    // console and the rules substrate say the same thing in their own vocabularies.
    private string DescribeParked() {
        var tick = server.NextInputTick;
        var rows = new List<string>();

        for (var index = 0; (index < Population.Capacity); index++) {
            if (!Population.IsParked(index: index)) {
                continue;
            }

            var window = ((Population.ParkedRemainingTicks(
                index: index,
                tick: tick
            ) is { } remaining)
                ? $"remaining={remaining} deadline={(tick + ((ulong)remaining))}"
                : "remaining=never deadline=never"
            );
            var body = Population.EntryBody(index: index);
            var profile = body?.Profile?.Name;
            var pose = (body?.DescribePose() ?? "pos=(?, ?) yaw=?°");

            rows.Add(item: ((profile is null)
                ? $"body:{index} {window} {pose}"
                : $"body:{index} {window} profile={profile} {pose}"));
        }

        return $"[world.parked: {string.Join(
            separator: " | ",
            values: rows
        )}]";
    }
    // The world.players readout: the roster's four slots plus the population line spliced in as a trailing segment.
    // roster.Describe() ends with ']', so drop it (the [..^1] slice) and re-close after the population segment.
    private string DescribePlayers(Principal caller) {
        var players = roster.Describe(caller: caller);
        var local = roster.Count;
        var simulated = Population.SimulatedCount;

        return $"{players[..^1]} | population: {local} local + {simulated} network = {(local + simulated)}/{Population.Capacity}]";
    }
    // The world.population readout: the active simulated count, the between-tapes behavior, and the total avatar load on
    // the renderer. LOOPBACK-ONLY: the population reads here are in-process; a socket transport replaces them with a
    // link query the server composes.
    private string DescribePopulation(CommandContext context) {
        var local = roster.Count;
        var simulated = Population.SimulatedCount;
        var behavior = (Population.DefaultPeerSource.IsIdle
            ? "idle"
            : ((Population.DefaultPeerSource.ProducerName is { } producer)
                ? $"producer:{producer}"
                : "live"
        ));
        // The per-kit census derives its names and counts from the definition rows, in row order.
        var counts = Population.ActiveKitCounts();
        var kits = string.Join(
            separator: " ",
            values: server.ReadView(context: context).Definition.Kits.Select(selector: (kit, row) => $"{kit.Name}={counts[row]}")
        );
        var definition = server.ReadView(context: context).Definition;
        var defaults = definition.Population;
        var kitAssignment = DescribeAssignment(assignment: server.ReadView(context: context).Definition.Assignment);
        var lookAssignment = DescribeAssignment(assignment: server.ReadView(context: context).Definition.LookAssignment);
        // Every active body is a local seat, a census stand-in, a placement's inhabitant, or another peer (a visitor or
        // a traveller). Inhabitants hold peer principals and grant rows but are no door's admission, so world.peers
        // never lists them: this line is where their count reads.
        var inhabitants = 0;

        for (var index = Population.LocalSeatCount; (index < Population.Capacity); index++) {
            if (Population.IsActive(index: index) && (Population.InhabitantPlacementId(index: index) is not null)) { inhabitants++; }
        }

        var active = Population.ActiveCount();

        return $"[world.population: {simulated} network-human stand-ins active (0..{Population.PeerCapacity}), behavior {behavior} | distribution {DescribeDistribution(distribution: definition.PopulationDistribution)} | peerVariation {DescribeVariation(variation: defaults.PeerVariation)} seatVariation {DescribeVariation(variation: defaults.SeatVariation)} peerColors {DescribeSequence(sequence: defaults.PeerColors)} | assignments kit={kitAssignment} look={lookAssignment} | {local} local, {simulated} stand-ins, {inhabitants} placement inhabitants, {(active - local - simulated - inhabitants)} other: {active}/{Population.Capacity} bodies | archetypes {kits}]";
    }
    private static string DescribeSequence(WorldSequence sequence) =>
        $"{sequence.Name}(offset={sequence.Offset},step={sequence.Step:0.########})";
    private static string DescribeVariation(WorldPopulationVariation variation) =>
        $"phase={DescribeSequence(sequence: variation.Phase)},weave={DescribeSequence(sequence: variation.Weave)},activity={DescribeSequence(sequence: variation.Activity)}";

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Operator,
            bindability: CommandBindability.Unbindable,
            name: "world.decisions",
            description: "Echoes authored choice policies and active bindings: selected option, last score, commitment, reconsideration cadence, and local random draw count.",
            handler: (context, args) => ((CommandResult.RequireNoArguments(
                args: args,
                verb: "world.decisions"
            ) is { } refusal)
            ? refusal
            : new CommandResult(Output: server.DescribeDecisions())),
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            bindability: CommandBindability.Unbindable,
            name: "world.flock",
            audience: CommandAudience.Operator,
            description: "Echoes each kit's authored local flock steering: space, perception range/cone/cadence, candidate and neighbor budgets, sight requirement, steering weights, and last-step work. Available headless; does not change behavior.",
            handler: (context, args) => ((CommandResult.RequireNoArguments(
                args: args,
                verb: "world.flock"
            ) is { } refusal)
            ? refusal
            : new CommandResult(Output: Population.DescribeFlocks())),
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            bindability: CommandBindability.Unbindable,
            name: "world.navigation",
            audience: CommandAudience.Operator,
            description: $"Echoes every authored deterministic navigation domain: surface, free-volume, or medium-constrained; compiled dimensions and clear cells (reading them bakes every domain); volume connectivity; medium binding; and hard route search/path limits. {WorldNavigationForms.Spelling}: 'route' searches one route between two endpoints across every domain, joined where two domains share a walkable cell, and checks it against the contact field the bodies collide with — a body of the default seat kit stood every 0.1 m along it, its volume from a step over its ground to its full height, must meet nothing. An endpoint is a place (a placement carrying a region, its walkable cell nearest the region's center whose ground lies inside it), spawn:<id>, body:<n> or x,y,z. The answer names the status, the route's nodes, length and domains, the places it passes (the innermost region at each node), the search's expansions and domain joins, and walls=<contacts>/<samples> with the first contact; 'path' also lists every node.",
            forms: WorldNavigationForms,
            handler: (context, args) => Navigation(context: context, args: args),
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.budget",
            description: "Prints the immediate compose-time cost sheet, one line per section (and per field region, live instance and infinity root, so the answer narrows by line): rendering (the live program's words, instances, step scale, the indirect volume's probes per level, bytes a probe, budget and lighting age, volumes, scoped clamps and segments), the creation-stamp pool's per-stamp shape ceiling and worst-case instance draw and its dynamic slots (articulated seats, rigid templates and guess rows, each used against capacity, with the free runs below it) and its reconciles (whole and of named bodies, with the placements, bodies, registrations and rigid templates they visited), far-distance, fields, gravity, placements (static instances, rows, and the offsets every dealt template reserves), state/rules, curves, bounded navigation, local flock perception work, and every views.graphs instance with its extent ceiling, rate and planned passes against the scheduler's pass-pixel budget, the live infinity plans with each root's count against its cap and named fallbacks, then the live budget: every instance the render graph runtime scheduled in its latest frame, with what it decided, its extent, frame divisor, passes and pass-pixels, and the passes, dispatches and draws its newest completed submission counted (counts, never timing). Rendering and the live budget read 'not built yet' under a headless host; authoritative costs remain available.",
            handler: (context, args) => ((CommandResult.RequireNoArguments(
                args: args,
                verb: "world.budget"
            ) is { } refusal)
            ? refusal
            : new CommandResult(Output: DescribeBudget(context: context))),
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.gravity",
            description: "Reads the authored and compiled gravity field back (Immediate): solver, uniform acceleration, shared G/softening, explicit mass sources, point/planet surface-gravity presets with their derived masses, and the last deterministic solve's work counters.",
            handler: (context, args) => ((CommandResult.RequireNoArguments(
                args: args,
                verb: "world.gravity"
            ) is { } refusal)
            ? refusal
            : new CommandResult(Output: DescribeGravity(context: context))),
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            bindability: CommandBindability.Unbindable,
            name: "world.fields",
            audience: CommandAudience.Operator,
            description: "Reads the field lattice back (Immediate): its shape and cadence, and each field's nonzero cell count and mean.",
            handler: (context, args) => new CommandResult(Output: server.DescribeFields()),
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            bindability: CommandBindability.Unbindable,
            name: "world.nets",
            audience: CommandAudience.Operator,
            description: "Reads every net back (Immediate): its node grid, whether it is awake, its deepest deflection from rest and its reach, and the bodies holding it and the body volumes leaning on it at its latest step.",
            handler: (context, args) => ((CommandResult.RequireNoArguments(args: args, verb: "world.nets") is { } refusal)
                ? refusal
                : new CommandResult(Output: server.DescribeNets())),
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Operator,
            bindability: CommandBindability.Unbindable,
            name: "world.responses",
            description: "Reads every placement carrying a response trait back (Immediate): its current prototype and which authored when-condition (if any) currently holds at its coupled lattice cell.",
            handler: (context, args) => ((CommandResult.RequireNoArguments(
                args: args,
                verb: "world.responses"
            ) is { } refusal)
            ? refusal
            : new CommandResult(Output: server.DescribeResponses())),
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.population",
            description: $"Reads how many bodies the world holds and what drives them, or sets the simulated peer count and its between-tape source: {WorldPopulationForms.Spelling} (tokens are order-independent; no argument reads).",
            forms: WorldPopulationForms,
            handler: (context, args) => {
                if (args.Count == 0) {
                    return new CommandResult(Output: DescribePopulation(context: context));
                }

                int? count = null;
                IntentSource? behavior = null;

                // Order-independent tokens: each is either a bare integer count or an intent-source token. A repeat
                // of either lane, or an unrecognized token, is rejected whole so a typo never half-applies. WireArgs has
                // no enumerator (a ref struct can't back foreach's pattern here without one) — walk it by index instead.
                for (var index = 0; (index < args.Count); index++) {
                    if (args.Is(
                        index: index,
                        value: "idle"
                    )) {
                        if (behavior is not null) {
                            return CommandResult.Error(output: $"[world.population: source given twice — idle|producer:<name>]");
                        }

                        behavior = IntentSource.Idle;

                        continue;
                    }

                    var token = args[index].ToString();

                    if (
                        token.StartsWith(
                        comparisonType: StringComparison.Ordinal,
                        value: "producer:"
                    ) &&
                        (token.Length > "producer:".Length)
                    ) {
                        if (behavior is not null) {
                            return CommandResult.Error(output: $"[world.population: source given twice — idle|producer:<name>]");
                        }

                        behavior = IntentSource.Producer(name: token["producer:".Length..]);

                        continue;
                    }

                    if (
                        !args.TryInt(
                        index: index,
                        value: out var parsed
                    ) ||
                        (parsed < 0) ||
                        (parsed > Population.PeerCapacity)
                    ) {
                        return CommandResult.Error(output: $"[world.population: unknown token '{args[index]}' — a count 0..{Population.PeerCapacity} and/or idle|producer:<name>]");
                    }

                    if (count is not null) {
                        return CommandResult.Error(output: $"[world.population: count given twice — one integer 0..{Population.PeerCapacity}]");
                    }

                    count = parsed;
                }

                // The census and peer source are session requests to the authoritative server; each completion fires
                // INLINE over loopback, so the echo below (built AFTER both Submit calls return) still reads the
                // applied state — it is just assembled from the completion payloads rather than a live read taken
                // after a discarded synchronous return. An explicit idle/producer token sets the peer-source DEFAULT and
                // sweeps ALL peers (4..4095) to it — last-writer-wins, so a per-entity body.control does not survive
                // the global flip; a count alone leaves existing peers' sources be. A census beyond the live ceiling is
                // CLAMPED, not refused — the ceiling is the free peer slots left by inhabitants,
                // humans and travelers (networkPlayers caps remote humans only), and shrinking to fit is the right behavior. The echo leads with
                // requested-vs-granted whenever the two differ, and a DENIED request is a THIRD, distinct
                // outcome from "granted the full count" and "clamped to a lower one".
                var actingPrincipal = context.Principal;
                string? notice = null;

                if (count is { } resolvedCount) {
                    link.SubmitSession(
                        request: new SessionRequest.SetPopulation(
                            Count: resolvedCount,
                            Principal: actingPrincipal
                        ),
                        completion: reply => {
                            if (!reply.Accepted) {
                                notice += $"[world.population: {actingPrincipal.Describe()} cannot set the census ({reply.Reason}) — see world.why]\n";
                            } else if (reply.AssignedIndex != resolvedCount) {
                                notice += $"[world.population: requested {resolvedCount}, GRANTED {reply.AssignedIndex} — clamped to the live ceiling ({Population.SimulatedCeiling}: the free peer slots)]\n";
                            }
                        }
                    );
                }

                if (behavior is { } resolvedBehavior) {
                    link.SubmitSession(
                        request: new SessionRequest.SetPeerSource(
                            Principal: actingPrincipal,
                            Source: resolvedBehavior
                        ),
                        completion: peerReply => {
                            if (!peerReply.Accepted) {
                                notice += $"[world.population: {actingPrincipal.Describe()} cannot set the peer source ({peerReply.Reason}) — see world.why]\n";
                            }
                        }
                    );
                }

                return new CommandResult(Output: (notice + DescribePopulation(context: context)));
            },
            routing: CommandRouting.Simulation
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.players",
            description: "Lists the roster's four slots — joined/empty, each joined slot's profile, state (active/PENDING), owned devices (or origin), and pose (p<N> name state(devices) pos=(x, z) yaw=d°) — plus the population line (local seats + simulated stand-ins). Every player is a networked player; a local pad or the keyboard is just one at zero latency.",
            valueKind: CommandValueKind.Digital,
            handler: context => new CommandResult(Output: DescribePlayers(caller: context.Principal))
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.input-holds",
            description: "Reports every active participant's authored, measured, and applied input hold plus the participant setting the equalized maximum.",
            handler: (context, args) => {
                if (CommandResult.RequireNoArguments(args: in args, verb: "world.input-holds") is { } refusal) {
                    return refusal;
                }

                var result = default(CommandResult);

                link.Query(
                    principal: context.Principal,
                    query: new WorldQuery.InputHolds(),
                    completion: answer => {
                        result = new CommandResult(Output: answer.Text) {
                            IsError = answer.Refused,
                        };
                    }
                );

                return result;
            }
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.devices",
            description: "Lists every input device seen this session by its stable token (keyboard1, keyboard2, …, mouse1, mouse2, …, gamepad1, gamepad2, …, camera1, camera2, …) in first-seen order, its name when known, and the player it currently drives (p<N> or unassigned; a slot-sharing device's marker * names the seat's resolved device of its own kind). A gamepad's entry ends with its power then its accessories when it reports them: 'battery N%' (unplugged), 'charging N%', 'not charging N%', 'charged', 'wired' (cable only, no battery), then 'headset' | 'headphones' | 'microphone'; power says nothing while unknown, and a keyboard, mouse or camera has no suffix. A controller that is plugged in but not read, or read without its rumble or motion, follows the devices with the reason. The reassignment verbs — player.assign / player.cycle / player.claim — move a device between players.",
            valueKind: CommandValueKind.Digital,
            handler: _ => new CommandResult(Output: DescribeDevices())
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.device-profiles",
            description: "Lists the preferred-profile decision recorded when each connected input device was first seen, including why a preference did not apply.",
            valueKind: CommandValueKind.Digital,
            handler: _ => new CommandResult(Output: roster.DescribeDeviceProfiles())
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.parked",
            description: "Reports every PARKED body — a disconnected seat or peer still retained in the sim/collider set (pose, durable state, occupancy) under population.reconnectGraceTicks' grace window: body:<n> remaining=<ticks> deadline=<tick> [profile=<name>] pos=(x, z) yaw=d°. Empty when nothing is parked. A parked body is the SAME thing the '$parked:<bodyRef>' reserved rule channel reads live; this is its read-back.",
            valueKind: CommandValueKind.Digital,
            handler: _ => new CommandResult(Output: DescribeParked())
        );
    }
}
