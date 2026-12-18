using System.Collections.Concurrent;
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using System.Text;

using Puck.Abstractions.Counting;
using Puck.Abstractions.Jobs;
using Puck.Maths;
using Puck.SdfVm;
using Puck.SignedDistance.Baking;
using Puck.SignedDistance.Queries;
using Puck.World.Client;

namespace Puck.Cli.Mesh;

/// <summary>
/// <c>puck mesh audit --world &lt;path&gt;</c>: measures every baked mesh a World stored for a world against the field it was
/// baked from (<see cref="SdfMeshAudit"/>) and reports, per bake group, how far its vertices, centroids and edge midpoints
/// lie off the surface, how far its triangles' face and shading normals stray from the field's gradient, its folds, flips,
/// slivers and open edges, and the field's surface it leaves uncovered; then its worst clusters of flagged samples, each
/// at its rest-pose position with the shapes whose own surfaces lie nearest. The bake runs on the GPU alone, so the audit
/// reads the meshes a World boot stored (<see cref="SdfMeshStore"/>), under the bake identity of the build that booted it,
/// and never writes the store. Exit codes: 0 every selected group reported; 1 loading failed, or no selected group had a
/// stored mesh; 2 a usage error.
/// </summary>
public static class MeshCommand {
    private const string Verb = "mesh audit";
    // A stored mesh of another bake identity is a bake of a group's field when this share of its sampled vertices lies
    // within HistoryReach of that field.
    private const float HistoryShare = 0.99f;
    private const float HistoryReach = 0.001f;
    private const int HistorySamples = 512;

    // The member poses a group whose operands --pose moved takes: none, since a group that reads an operand has no skin.
    private static readonly IReadOnlyDictionary<int, Puck.SignedDistance.DynamicTransform> NoPoses = new Dictionary<int, Puck.SignedDistance.DynamicTransform>();

    /// <summary>Creates the <c>mesh</c> verb and its <c>audit</c>, <c>identity</c> and <c>replay-bake</c> subverbs.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() => new(description: "Inspect the meshes the baked-mesh path stores.", name: "mesh") {
        AuditCommand(),
        MeshIdentityCommand.Create(),
        MeshReplayBakeCommand.Create(),
    };

    private static Command AuditCommand() {
        var worldArgument = new Argument<string?>(name: "world") { Arity = ArgumentArity.ZeroOrOne, Description = "The world document whose meshes to audit (or pass --world)." };
        var worldOption = new Option<string?>(name: "--world") { Description = "The world document whose meshes to audit." };
        var prototypeOption = new Option<string[]>(name: "--prototype") { AllowMultipleArgumentsPerToken = true, Description = "Audit these prototypes' groups, from bodies and static or animated placements; repeat it, or name several, to audit several in one run." };
        var groupOption = new Option<string?>(name: "--group") { Description = "Audit only the groups whose label holds this text, as a group's heading prints it: a shape's name (podBand1-left), a slot (slot 6745), a shape key (shape=3c0a91e2), which every tier of a group shares, or a geometry key (geometry=78f7d9d8), the stored mesh's, which the World's bake-begun line and world.residency groups print alike for the same group at the same tier." };
        var cacheOption = new Option<string?>(name: "--cache-dir") { Description = "The device-cache root the World booted with (its --cache-dir); the meshes are its meshes subdirectory. Absent reads the per-user store (%LOCALAPPDATA%/Puck/meshes on Windows)." };
        var buildOption = new Option<string?>(name: "--build") { Description = "The directory of the World build whose bake stored the meshes (its Puck.World.dll's directory); the store keys each mesh by that build's bake identity. Absent uses this tool's own build." };
        var identityOption = new Option<string?>(name: "--identity") { Description = "The bake identity the meshes are stored under, as a report prints it (32 hex digits), in place of --build: a build since rebuilt keeps its stored meshes under the identity it had." };
        var backendOption = new Option<string>(name: "--backend") { DefaultValueFactory = static _ => "auto", Description = "The backend the World baked on, whose bake kernels key the meshes: auto (the one this machine runs, Direct3D 12 on Windows and Vulkan elsewhere), directx or vulkan." };
        var topOption = CliOptions.Count(defaultValue: 3, description: "The clusters each group reports, worst first; 0 omits per-group clusters.", minimum: 0, name: "--top");
        var worstOption = CliOptions.Count(defaultValue: 10, description: "The clusters the closing list reports across every group, worst first.", minimum: 0, name: "--worst");
        var imagesOption = new Option<string?>(name: "--images") { Description = "A directory to write a PNG of each cluster of the closing list into: the mesh around its worst sample from three sides, shading normals beside face normals." };
        var historyOption = new Option<bool>(name: "--history") { Description = "Also audit, for each selected group, every mesh the store holds under any bake identity whose vertices lie on the group's field, oldest first: how earlier builds' bakes of the same geometry compare. Needs --group." };
        var cpuOption = new Option<bool>(name: "--cpu") { Description = "Bake each selected group offline on the CPU, the bake's own lattices answered through the field evaluator (MeshCpuBake), and audit that mesh in place of a stored one: a bake change measured with no device. Reads no store." };
        var poseOption = new Option<string?>("--pose") { Description = "Audit a skin against its posed field: slotOffset=tx,ty,tz,qx,qy,qz,qw; repeat separated by semicolons. Transforms are in the group's frame. Unnamed slots hold rest. A pose of an operand's slot (a moving cutter) plans its group again with the cut there, so the group prints that pose's geometry key and the operand's snapped pose." };
        var levelOption = CliOptions.Count(defaultValue: 0, description: "Measure this rendered level, clamped to each piece's last available level. Keeps level zero's error thresholds and coverage lattice.", minimum: 0, name: "--level");
        var fieldLevelsOption = new Option<bool>(name: "--field-levels") { Description = "With --cpu, also contour each group's field levels (cells of twice the previous, offset outward by half a cell, per member where its shapes ride several slots, to an empty level) and measure them and the collapse's levels by the error contract: both geometric directions, enclosure, material and normal runs, vanished parts, open edges, flips and missing crossings, field evaluations and each path's own processor work." };
        var aimOption = new Option<string>(name: "--field-aim") { DefaultValueFactory = static _ => "local", Description = "How --field-levels converts a level's offset to field units to aim its contour: local, by each sample's own slope, or lattice, by the lattice's median slope. The oracle measures where either landed." };

        aimOption.AcceptOnlyFromAmong("local", "lattice");
        var tierOption = CliOptions.Count(defaultValue: 0, description: $"The detail tier to plan every group at (SdfMeshTier: tier t's cell is {(1000f * SdfMeshTier.BaseCell):0.###} mm times two to the t), held to the rungs that change each group's mesh. With --cpu it bakes at that tier, zero being each group's finest; without, it selects the stored tier, and zero (the default) reads each group at the finest tier the store holds it at, as the World baked it.", minimum: 0, name: "--tier");
        var eyeOption = new Option<string?>(name: "--eye") { Description = "Plan every group at the tier one eye here demands, x,y,z in world units (the coarsest tier whose cell stays under half a display pixel at the group's box), as a residency's bake plans it; in place of --tier." };
        var viewHeightOption = CliOptions.Count(defaultValue: 1080, description: "The display lines of the view at --eye, with a 60-degree vertical field.", minimum: 1, name: "--view-height");
        var waitOption = HeavyLease.WaitOption();
        var chooseOption = CliAttachmentChoices.Option();
        var command = new Command(
            description: "Measures each baked mesh a World stored for a world against the field it was baked from: off-surface error at vertices, centroids and edge midpoints, face and shading normal error against the field gradient, smooth vertices' shading normals against the gradient at the vertex (rough), folds, flips, slivers, open edges and uncovered surface, then each group's worst defect clusters with their rest-pose positions and the shapes nearest them. Reads the store, or with --cpu bakes offline; never writes the store.",
            name: "audit"
        ) { worldArgument, worldOption, prototypeOption, groupOption, cacheOption, buildOption, identityOption, backendOption, topOption, worstOption, imagesOption, historyOption, cpuOption, poseOption, levelOption, fieldLevelsOption, aimOption, tierOption, eyeOption, viewHeightOption, waitOption, chooseOption };

        _ = command.Examples(
            "puck mesh audit worlds/debug/labs/attachments.puck --cpu --prototype attach-figure --tier 4",
            "puck mesh audit --world worlds/debug/labs/attachments.puck --cpu --tier 4 --top 0"
        );
        command.Validators.Add(item: result => {
            var hasArg = !string.IsNullOrWhiteSpace(value: result.GetValue(argument: worldArgument));
            var hasOpt = !string.IsNullOrWhiteSpace(value: result.GetValue(option: worldOption));

            if (!hasArg && !hasOpt) {
                result.AddError(errorMessage: "A world document is required: pass it positionally or with '--world <path>'.");
            } else if (hasArg && hasOpt) {
                result.AddError(errorMessage: "Pass the world document either positionally or with '--world', not both.");
            }
        });
        command.SetAction(action: parseResult => Run(request: new AuditRequest(
            Backend: parseResult.GetValue(option: backendOption)!,
            Build: parseResult.GetValue(option: buildOption),
            Cpu: parseResult.GetValue(option: cpuOption),
            Eye: parseResult.GetValue(option: eyeOption),
            Pose: parseResult.GetValue(option: poseOption),
            FieldLevels: parseResult.GetValue(option: fieldLevelsOption),
            LocalAim: (parseResult.GetValue(option: aimOption) == "local"),
            CacheRoot: parseResult.GetValue(option: cacheOption),
            Group: parseResult.GetValue(option: groupOption),
            History: parseResult.GetValue(option: historyOption),
            Identity: parseResult.GetValue(option: identityOption),
            Images: parseResult.GetValue(option: imagesOption),
            Level: parseResult.GetValue(option: levelOption),
            Prototypes: (parseResult.GetValue(option: prototypeOption) ?? []),
            Choose: (parseResult.GetValue(option: chooseOption) ?? []),
            Tier: parseResult.GetValue(option: tierOption),
            Top: parseResult.GetValue(option: topOption),
            ViewHeight: parseResult.GetValue(option: viewHeightOption),
            Wait: parseResult.GetValue(option: waitOption),
            World: (parseResult.GetValue(option: worldOption) ?? parseResult.GetValue(argument: worldArgument)!),
            Worst: parseResult.GetValue(option: worstOption)
        )));

        return command;
    }
    private static int Run(AuditRequest request) {
        var poses = new Dictionary<int, Puck.SignedDistance.DynamicTransform>();

        if (request.Pose is { } poseText) {
            try {
                foreach (var entry in poseText.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: ';')) {
                    var pair = entry.Split('=');
                    var offset = int.Parse(pair[0], CultureInfo.InvariantCulture);
                    var values = pair[1].Split(',').Select(selector: v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();

                    if ((pair.Length != 2) || (values.Length != 7) || values.Any(predicate: v => !float.IsFinite(f: v))) { throw new FormatException(); }
                    var rotation = new Quaternion(values[3], values[4], values[5], values[6]);

                    if (!(rotation.LengthSquared() > 0f)) { throw new FormatException(); }
                    poses.Add(key: offset, value: new(new(x: values[0], y: values[1], z: values[2]), Quaternion.Normalize(value: rotation), Vector4.Zero));
                }
            } catch (Exception exception) when ((exception is FormatException or IndexOutOfRangeException or ArgumentException or OverflowException)) {
                Console.Error.WriteLine(value: "mesh audit: --pose needs slotOffset=tx,ty,tz,qx,qy,qz,qw entries.");
                return 2;
            }
            if (request.History || request.FieldLevels) { Console.Error.WriteLine(value: "mesh audit: --pose measures one skin, without --history or --field-levels."); return 2; }
        }
        if (!CliWorldDocuments.TryExtension(backend: request.Backend, extension: out var extension, verb: Verb)) {
            return 2;
        }
        if (request.History && (request.Group is null)) {
            Console.Error.WriteLine(value: $"{Verb}: --history reads every stored mesh for each group, so it needs --group to name the groups.");
            return 2;
        }

        if (request.Cpu && request.History) {
            Console.Error.WriteLine(value: $"{Verb}: --history reads the stored meshes of each group, and --cpu reads no stored bake.");
            return 2;
        }

        if (request.FieldLevels && (!request.Cpu || (request.Level > 0))) {
            Console.Error.WriteLine(value: $"{Verb}: --field-levels contours each group's field again offline, so it needs --cpu, and measures every level itself, so it takes no --level.");
            return 2;
        }

        if (request.Cpu && ((request.Build is not null) || (request.Identity is not null))) {
            Console.Error.WriteLine(value: $"{Verb}: --cpu derives meshes with this tool's code and reads no stored bake; --build and --identity select stored meshes instead.");
            return 2;
        }

        Vector3? eye = null;

        if (request.Eye is { } spelled) {
            var parts = spelled.Split(separator: ',');

            if ((request.Tier > 0) || (parts.Length != 3) || !float.TryParse(s: parts[0], style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var x) || !float.TryParse(s: parts[1], style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var y) || !float.TryParse(s: parts[2], style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var z)) {
                Console.Error.WriteLine(value: $"{Verb}: --eye takes x,y,z in world units and plans each group's tier from that eye, in place of --tier.");
                return 2;
            }
            eye = new Vector3(x: x, y: y, z: z);
        }

        // A run that names no group or prototype reads every group, so it holds the heavy lease before it loads the document,
        // whose compiled form alone holds over a gigabyte. A filtered run holds it below, once its plan is read.
        using var whole = (((request.Group is null) && (request.Prototypes.Count == 0)) ? WorldAdmission.HoldHeavy(verb: Verb, waitSeconds: request.Wait) : HeavyLease.Unheld);

        if (!CliWorldDocuments.TryLoad(definition: out var definition, fullPath: out var fullPath, path: request.World, verb: Verb)) {
            return CliExit.Refused;
        }

        var buildDirectory = Path.GetFullPath(path: (request.Build ?? AppContext.BaseDirectory));
        var store = CliWorldDocuments.MeshStore(cacheRoot: request.CacheRoot);
        var meshes = store.Directory;

        var identity = default(UInt128);

        if (!request.Cpu && !TryIdentity(build: request.Build, buildDirectory: buildDirectory, extension: extension, identity: out identity, named: request.Identity, verb: Verb)) { return 2; }

        // Named prototypes are composed alone, so the rest of the world is never emitted or planned.
        // Held registers pick each body's attachments, so a look with attachment choices stands as their composition.
        if (!CliAttachmentChoices.TryRead(choose: out var choose, error: out var chooseError, values: request.Choose)) {
            Console.Error.WriteLine(value: $"{Verb}: {chooseError}.");
            return 2;
        }
        var scene = RestScene.Compose(choose: choose, definition: definition, prototypes: request.Prototypes, sourcePath: fullPath);
        var farDistance = WorldRenderFarDistance.Resolve(defaults: definition.Render);
        var tier = TierPlan(eye, scene.Transforms, request.Tier, request.ViewHeight);
        var groups = scene.Plan(farDistance: farDistance, tier: tier);
        var unstored = ResolveStored(eye: eye, farDistance: farDistance, groups: groups, identity: identity, request: request, scene: scene, store: store);
        var selected = groups.Where(predicate: group => Selected(group: group, request: request, scene: scene)).ToArray();

        // A pose of an operand's slot moves the cutter in the group's geometry: the group is planned again, keyed and baked
        // where the operand stands. A pose of any other slot poses a skin's mesh and field.
        if (poses.Count > 0) {
            var posed = scene.WithOperandPoses(groups: selected, moved: out _, poses: poses);

            if (!ReferenceEquals(objA: posed, objB: scene)) {
                scene = posed;
                tier = TierPlan(eye, scene.Transforms, request.Tier, request.ViewHeight);
                groups = scene.Plan(farDistance: farDistance, tier: tier);
                unstored = ResolveStored(eye: eye, farDistance: farDistance, groups: groups, identity: identity, request: request, scene: scene, store: store);
                selected = [.. groups.Where(predicate: group => Selected(group: group, request: request, scene: scene))];
            }
        }
        // A filtered run holds the lease here; a whole run already holds it, and this process's hold is reused.
        using var heavy = WorldAdmission.HoldHeavy(verb: Verb, waitSeconds: request.Wait);
        var options = new SdfMeshAuditOptions { Clusters = Math.Max(val1: request.Top, val2: request.Worst), Level = request.Level };
        var results = new Outcome?[groups.Count];
        var evaluations = new Dictionary<int, long>();
        var taps = new Dictionary<int, MeshCpuTaps>();
        var refinements = new ConcurrentDictionary<int, SdfRefinementMap>();
        var work = new StringBuilder();
        var window = new WorkCounterWindow();

        // A CPU bake can share one geometry between several selectors. Its closure evidence is in that geometry's frame:
        // the map of whichever selected group of the geometry contoured it, observed before any group of it lands.
        var geometrySelectors = selected.GroupBy(keySelector: static group => group.Sealed).ToDictionary(keySelector: static shared => shared.Key, elementSelector: static shared => shared.Select(selector: static group => group.Selector).ToArray());
        // An operand's pose was planned into its group's geometry, so that group's mesh is posed by no member pose.
        IReadOnlyDictionary<int, Puck.SignedDistance.DynamicTransform> MemberPoses(SdfMeshBakeGroup group) => (group.Geometry.ReadsOperands ? NoPoses : poses);
        // A posed mesh is no longer in the lattice's frame, so no map reads its cells.
        SdfRefinementMap? RefinementOf(SdfMeshBakeGroup group) {
            if ((MemberPoses(group: group).Count > 0) || !geometrySelectors.TryGetValue(key: group.Sealed, value: out var sharing)) { return null; }
            foreach (var selector in sharing) {
                if (refinements.TryGetValue(key: selector, value: out var map)) { return map; }
            }
            return null;
        }

        // Only a report that reads a group's mesh and field again keeps them past its own audit line.
        var keepMeshes = (request.History || request.FieldLevels || (request.Images is not null));
        var ordinals = new Dictionary<int, int>(capacity: selected.Length);
        var selectedSet = selected.ToHashSet();
        Dictionary<int, SdfMesh>? baked = null;

        for (var ordinal = 0; (ordinal < groups.Count); ordinal++) {
            if (selectedSet.Contains(item: groups[ordinal])) { ordinals[groups[ordinal].Selector] = ordinal; }
        }
        void AuditAt(int ordinal) {
            var group = groups[ordinal];

            results[ordinal] = (Audit(baked: baked, group: group, options: options, owner: scene.Owner(group: group), poses: MemberPoses(group: group), refinement: RefinementOf(group: group), scene: scene, store: store, identity: identity) with { Operands = Operands(group: group) }).Sealed(keep: keepMeshes);
            if ((baked is not null) && !keepMeshes) {
                lock (baked) { _ = baked.Remove(key: group.Selector); }
            }
        }

        window.Open(sources: MeshCpuBake.WorkSources);
        if (request.Cpu) {
            // Each group is audited as its mesh lands, while the bake goes on, and its mesh is let go once its line is
            // sealed, so the run holds the meshes still landing or still being read, never the whole selection's. The
            // bake's and the audit's work overlap, so one window counts both.
            // Each audit is its own pool task started as its mesh lands: no worker blocks waiting for the next landing,
            // which would hold pool threads the bake's own stages run on.
            baked = [];
            var auditing = new List<Task>();

            void Land(int selector, SdfMesh mesh) {
                var ordinal = ordinals[selector];

                lock (baked) { baked[selector] = mesh; }
                auditing.Add(item: Task.Run(action: () => AuditAt(ordinal: ordinal)));
            }
            try {
                foreach (var (selector, mesh) in MeshCpuBake.Bake(evaluations: evaluations, farDistance: farDistance, groups: selected, landed: Land, refinements: refinements, scene: scene, taps: taps, tier: tier)) {
                    Land(mesh: mesh, selector: selector);
                }
            } finally {
                Task.WaitAll(tasks: auditing);
            }
        }
        // What the bake landed no mesh for, and every group of a run that reads the store.
        _ = Parallel.For(fromInclusive: 0, toExclusive: groups.Count, body: ordinal => {
            if ((results[ordinal] is null) && ordinals.ContainsKey(key: groups[ordinal].Selector)) { AuditAt(ordinal: ordinal); }
        });
        MeshCpuBake.AppendWork(heading: (request.Cpu ? "cpu bake and audit" : "audit"), output: work, window: window);

        var stored = results.Count(predicate: static result => (result is { Stored: true }));
        var considered = results.Count(predicate: static result => (result is not null));
        var output = new StringBuilder();

        output.Append(CultureInfo.InvariantCulture, $"mesh audit: {CliPaths.ToDisplay(fullPath: fullPath)}, {considered} group(s) of {groups.Count}\n");
        WriteCoverage(output, groups, results, request.Cpu);
        // What the plan counts, and why it is not a World's count: the rest scene stands one body per creation look, where a
        // World's bake plans the bodies its scene has spawned, so their dynamic groups differ while the static, union and
        // world groups are the same program's.
        output.Append(provider: CultureInfo.InvariantCulture, handler: $"  plan: {groups.Count(predicate: static group => (!group.Dynamic && !group.IsWorld && (group.Instances == 1)))} static, {groups.Count(predicate: static group => (!group.Dynamic && !group.IsWorld && (group.Instances > 1)))} unions, {groups.Count(predicate: static group => group.Dynamic)} dynamic, {groups.Count(predicate: static group => group.IsWorld)} world; the rest scene stands {scene.Bodies.Count} bodies, one per creation look, where a World plans dynamic groups for the bodies it spawned\n");
        output.Append(value: ((unstored >= 0)
            ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"  tiers: each group at the finest tier the store holds it at, {unstored} at no tier (planned at their finest)\n")
            : string.Create(provider: CultureInfo.InvariantCulture, handler: $"  tiers: {(eye.HasValue ? "the tier the eye demands of each group" : ((request.Tier == 0) ? "each group's finest" : $"tier {request.Tier}, held to each group's rungs"))}\n")));
        if (request.Level > 0) { output.Append(provider: CultureInfo.InvariantCulture, handler: $"  rendered level {request.Level}, thresholds from level zero\n"); }
        output.Append(value: (request.Cpu
            ? "  baked offline on the CPU through the field evaluator\n"
            : string.Create(provider: CultureInfo.InvariantCulture, handler: $"  store {meshes}, bake identity {identity:x32} ({((request.Identity is null) ? $"{request.Backend}, build {buildDirectory}" : "named")})\n")));
        output.Append(value: work);
        if (!request.Cpu && (store.PackageDirectory is { } package)) { output.AppendLine(handler: $"  read-only package {package}"); }
        WriteProgramCoverage(output: output, scene: scene);

        var ordered = Enumerable.Range(start: 0, count: groups.Count)
            .Where(predicate: ordinal => (results[ordinal] is not null))
            .OrderByDescending(keySelector: ordinal => (results[ordinal]!.Report?.Score ?? -1f))
            .ThenBy(keySelector: static ordinal => ordinal)
            .ToArray();

        foreach (var ordinal in ordered) {
            Write(ordinal: ordinal, outcome: results[ordinal]!, output: output, taps: taps.GetValueOrDefault(key: groups[ordinal].Selector, defaultValue: MeshCpuTaps.None), top: request.Top, refinement: RefinementOf(group: groups[ordinal]));
            if (request.History && (results[ordinal]!.Field is { } field)) {
                History(field: field, group: groups[ordinal], options: options, output: output, store: store);
            }
        }

        WriteWorst(images: request.Images, level: request.Level, ordered: ordered, output: output, results: results, worst: request.Worst);
        WriteDefects(ordered: ordered, output: output, results: results);
        if (request.FieldLevels) {
            FieldLevels(evaluations: evaluations, groups: groups, options: new SdfMeshFieldLevelOptions { LocalAim = request.LocalAim }, output: output, results: results, scene: scene);
        }
        Console.Out.Write(value: output.ToString());

        if ((stored == 0) && request.Cpu) {
            return CliExit.Empty(verb: Verb, selection: "the selected groups", why: "the CPU bake found no surface in them");
        }
        if (stored == 0) {
            return CliExit.Empty(verb: Verb, selection: "the selected groups", why: $"the store holds no mesh of them under bake identity {identity:x32}: boot the world once with the build whose meshes to audit (Puck.World --world {CliPaths.ToDisplay(fullPath: fullPath)}{((request.CacheRoot is null) ? string.Empty : $" --cache-dir {request.CacheRoot}")}), then audit with --build naming its directory");
        }

        return 0;
    }
    // Field kind and audit status are independent. Text can be audited with an atlas, and an
    // absent entry can belong to a sampled region. Each group contributes to exactly one row.
    private static void WriteCoverage(StringBuilder output, List<SdfMeshBakeGroup> groups, Outcome?[] results, bool cpu) {
        string[] kinds = ["ordinary", "glyph", "sampled", "glyph+sampled", "all"];
        var counts = new int[kinds.Length, 4];
        var open = 0L;
        var nonManifold = 0L;
        var flipped = 0L;
        var missing = 0L;
        var deviation = 0f;

        for (var i = 0; (i < results.Length); i++) {
            if (results[i] is not { } result) { continue; }
            var geometry = groups[i].Geometry;
            var kind = (geometry.ContainsGlyph ? 1 : 0) | (geometry.ReadsSampled ? 2 : 0);
            var status = ((result.Report is not null) ? 0 : ((!cpu && !result.Stored) ? 1 : (result.Empty ? 2 : 3)));

            counts[kind, status]++;
            counts[(kinds.Length - 1), status]++;
            if (result.Report is not { } report) { continue; }
            open += report.OpenEdges;
            nonManifold += report.NonManifoldEdges;
            flipped += report.Flipped;
            missing += report.MissingCrossings;
            deviation = Math.Max(val1: deviation, val2: report.MissingExtent);
        }
        for (var row = 0; (row < kinds.Length); row++) {
            output.Append(CultureInfo.InvariantCulture, $"  coverage {kinds[row]}: {counts[row, 0]} audited, {counts[row, 1]} unstored, {counts[row, 2]} empty, {counts[row, 3]} refused\n");
        }
        output.Append(CultureInfo.InvariantCulture, $"  audited totals: {open} open edges, {nonManifold} non-manifold edges, {flipped} flipped, {missing} uncovered, missing extent {Millimetres(deviation)} mm\n");
    }
    // The rest program's segment directory as mapCore walks it: how many entries, how many a skip sphere bounds, and how
    // many the rigid plan carries; then the generic entries grouped by their instruction pattern, most common first, which
    // names the shapes of chain the plan leaves to the generic interpreter, each with the owner of its first entry.
    private static void WriteProgramCoverage(StringBuilder output, RestScene scene) {
        const int Patterns = 16;
        const int PatternOps = 12;
        var program = scene.Program;
        var entries = program.SkipSegmentCount;
        var bounded = 0;
        var generic = new Dictionary<string, (int Count, int First)>(comparer: StringComparer.Ordinal);

        // Entries that compose nothing: a run of pushes alone, and chains holding no shape, scope op or field op.
        var pushes = (Count: 0, First: -1);
        var empty = (Count: 0, First: -1);

        for (var segment = 0; (segment < entries); segment++) {
            var (first, end) = program.SegmentInstructions(segment: segment);
            var ops = Enumerable.Range(count: (end - first), start: first).Select(selector: index => program.Instructions[index].Op);

            if (ops.All(predicate: static op => (op == Puck.SignedDistance.SdfOp.PushField))) {
                pushes = ((pushes.Count + 1), ((pushes.First < 0) ? first : pushes.First));
            } else if (ops.All(predicate: static op => ((op == Puck.SignedDistance.SdfOp.ResetPoint) || (Puck.SignedDistance.SdfOpRoles.Of(op: op) is Puck.SignedDistance.SdfOpRole.Point or Puck.SignedDistance.SdfOpRole.Lattice)))) {
                empty = ((empty.Count + 1), ((empty.First < 0) ? first : empty.First));
            }
            if (program.SegmentSkipSphere(segment: segment).Mode != Puck.SignedDistance.SdfProgram.BoundModeNone) { bounded++; }
            if (program.SegmentIsRigid(segment: segment)) { continue; }

            var pattern = new StringBuilder(value: "[");

            // Consecutive repeats of one op print once with their count, and a long entry stops after PatternOps runs.
            var runs = 0;

            for (var index = first; (index < end);) {
                var op = program.Instructions[index].Op;
                var run = 1;

                while (((index + run) < end) && (program.Instructions[(index + run)].Op == op)) { run++; }
                if (runs == PatternOps) {
                    _ = pattern.Append(value: " ...");
                    break;
                }
                _ = pattern.Append(value: ((runs == 0) ? string.Empty : " ")).Append(value: op);
                if (run > 1) { _ = pattern.Append(provider: CultureInfo.InvariantCulture, handler: $"x{run}"); }
                runs++;
                index += run;
            }
            var key = pattern.Append(value: ']').ToString();

            generic[key] = (generic.TryGetValue(key: key, value: out var seen) ? ((seen.Count + 1), seen.First) : (1, first));
        }

        output.Append(provider: CultureInfo.InvariantCulture, handler: $"  program: {program.InstructionCount} instructions, {program.Instances.Count} instances, {entries} directory entries ({bounded} bounded, {program.RigidSegmentCount} rigid, {(entries - program.RigidSegmentCount)} generic)\n");
        if (pushes.Count > 0) { output.Append(provider: CultureInfo.InvariantCulture, handler: $"    {pushes.Count} entries of pushes alone, first at instruction {pushes.First}, {scene.OwnerOf(instruction: pushes.First)}\n"); }
        if (empty.Count > 0) { output.Append(provider: CultureInfo.InvariantCulture, handler: $"    {empty.Count} entries compose nothing, first at instruction {empty.First}, {scene.OwnerOf(instruction: empty.First)}\n"); }
        foreach (var (pattern, (count, first)) in generic.OrderByDescending(keySelector: static pair => pair.Value.Count).ThenBy(keySelector: static pair => pair.Key, comparer: StringComparer.Ordinal).Take(count: Patterns)) {
            output.Append(provider: CultureInfo.InvariantCulture, handler: $"    generic {count}: {pattern}, first at instruction {first}, {scene.OwnerOf(instruction: first)}\n");
        }
    }

    /// <summary>Resolves the bake identity stored meshes are read under: the one named, or the identity of the build in
    /// <paramref name="buildDirectory"/>; a refusal is written to the error stream under the verb's name.</summary>
    /// <param name="named">The identity named (32 hex digits), or <see langword="null"/> to read the build's.</param>
    /// <param name="build">The build directory named, which <paramref name="named"/> excludes.</param>
    /// <param name="buildDirectory">The build directory to read the identity of.</param>
    /// <param name="extension">The bytecode extension of the backend that baked.</param>
    /// <param name="verb">The verb a refusal names.</param>
    /// <param name="identity">The identity.</param>
    /// <returns><see langword="true"/> when the identity was resolved.</returns>
    public static bool TryIdentity(string? named, string? build, string buildDirectory, string extension, string verb, out UInt128 identity) {
        if (named is not null) {
            if ((build is null) && UInt128.TryParse(s: named, style: NumberStyles.HexNumber, provider: CultureInfo.InvariantCulture, result: out identity)) { return true; }

            Console.Error.WriteLine(value: $"{verb}: --identity takes 32 hex digits, and names the identity in place of --build.");
            identity = default;
            return false;
        }

        try {
            identity = MeshBuildIdentity.ValueOf(buildDirectory: buildDirectory, extension: extension);
            return true;
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or BadImageFormatException or InvalidOperationException)) {
            Console.Error.WriteLine(value: $"{verb}: cannot read the bake identity of the build in '{buildDirectory}' — {exception.Message}");
            identity = default;
            return false;
        }
    }

    // Selection uses emission identity, not the presence of a body or a parsed display label. A group's text is the label
    // its heading prints, keys included, so a group is selected by its shape key at whatever tier it is read, and one
    // tier's group alone by its geometry key.
    private static bool Selected(SdfMeshBakeGroup group, RestScene scene, AuditRequest request) {
        var owner = scene.Owner(group: group);
        var prototype = scene.Prototype(group: group);

        return (((request.Prototypes.Count == 0) || ((prototype is not null) && request.Prototypes.Contains(value: prototype, comparer: StringComparer.Ordinal)))
            && ((request.Group is null) || MeshAuditLines.Label(group: group, posed: false, prototype: prototype, scene: scene.Label(group: group, owner: owner)).Contains(value: request.Group, comparisonType: StringComparison.Ordinal)));
    }
    // One group's audit: its stored mesh, or with baked its offline bake, measured against its field, or why it was not.
    private static Outcome Audit(SdfMeshBakeGroup group, RestScene scene, RestBody? owner, SdfMeshStore store, UInt128 identity, SdfMeshAuditOptions options, Dictionary<int, SdfMesh>? baked, IReadOnlyDictionary<int, Puck.SignedDistance.DynamicTransform> poses, SdfRefinementMap? refinement) {
        var label = MeshAuditLines.Label(group: group, posed: (poses.Count > 0), prototype: scene.Prototype(group: group), scene: scene.Label(group: group, owner: owner));
        var toWorld = scene.ToWorld(group: group);

        if ((baked is null) && !store.Holds(identity, group.Sealed)) {
            return new Outcome(Field: null, Label: label, Mesh: null, Owner: owner, Refusal: "no stored mesh", Report: null, Stored: false, ToWorld: toWorld);
        }
        if ((poses.Count == 0) && !group.Clamped) {
            options = options with { AuthoredBounds = (group.PlannedLow, group.PlannedHigh) };
        }

        if (!SdfMeshAudit.TryEvaluator(field: out var field, projection: SdfMeshAudit.Field(group: group, program: scene.Program, poses: poses), refusal: out var why, glyphAtlas: scene.GlyphAtlas, glyphCell: group.GlyphCell)) {
            SdfMesh? stored = null;
            var held = ((baked is null) && store.TryPeek(geometry: group.Sealed, identity: identity, materials: out _, mesh: out stored, refusal: out _));
            // A group no evaluator reads (text) is still described by its stored mesh's size and cell.
            var size = ((stored is { } peeked)
                ? string.Create(provider: CultureInfo.InvariantCulture, handler: $"; stored mesh {peeked.TriangleCount} triangles, {peeked.VertexCount} vertices, cell {(1000f * VectorFunctions.MaxComponent(value: peeked.BakeCell)):0.0} mm")
                : string.Empty);

            return new Outcome(Field: null, Label: label, Mesh: null, Owner: owner, Refusal: ((held || (baked is not null)) ? $"field {why}{size}" : "no stored mesh"), Report: null, Stored: held, ToWorld: toWorld);
        }

        // A shape whose own field no evaluator reads cannot be named nearest; the group's field still holds it. A large
        // creation holds thousands of shapes, each evaluator built on its own (its cull tables and frame), so they are
        // built in parallel, each into its own slot, and kept in the shapes' order.
        var shapeFields = SdfMeshAudit.ShapeFields(group: group, program: scene.Program);
        var built = new SdfFieldEvaluator?[shapeFields.Count];

        _ = Parallel.For(fromInclusive: 0, toExclusive: shapeFields.Count, body: at => built[at] = (SdfMeshAudit.TryEvaluator(field: out var own, projection: shapeFields[at].Field, refusal: out _, glyphAtlas: scene.GlyphAtlas, glyphCell: group.GlyphCell) ? own : null));

        var shapes = new List<(string, SdfFieldEvaluator)>(capacity: shapeFields.Count);

        for (var at = 0; (at < shapeFields.Count); at++) {
            if (built[at] is { } own) { shapes.Add(item: (scene.ShapeName(group: group, instruction: shapeFields[at].Instruction), own)); }
        }

        if (baked is not null) {
            SdfMesh? own;

            lock (baked) { own = baked.GetValueOrDefault(key: group.Selector); }

            if ((own is not null) && (poses.Count > 0)) { own = SdfMeshSkin.Pose(mesh: own, poses: poses); }

            return new Outcome(Field: field, Label: label, Mesh: own, Owner: owner, Refusal: ((own is null) ? "no surface baked" : null), Report: ((own is null) ? null : SdfMeshAudit.Audit(field: field, mesh: own, options: options, refinement: refinement, shapes: shapes)), Stored: (own is not null), ToWorld: toWorld);
        }
        if (!store.TryPeek(geometry: group.Sealed, identity: identity, materials: out _, mesh: out var mesh, refusal: out var refusal)) {
            return new Outcome(Field: field, Label: label, Mesh: null, Owner: owner, Refusal: (refusal ?? "no stored mesh"), Report: null, Stored: (refusal is not null), ToWorld: toWorld);
        }
        if ((mesh is not null) && (poses.Count > 0)) { mesh = SdfMeshSkin.Pose(mesh: mesh, poses: poses); }

        return new Outcome(Field: field, Label: label, Mesh: mesh, Owner: owner, Refusal: null, Report: ((mesh is null) ? null : SdfMeshAudit.Audit(field: field, mesh: mesh, options: options, shapes: shapes)), Stored: true, ToWorld: toWorld);
    }
    // Every stored mesh of the group's material-place count whose vertices lie on its field, whatever identity stored it, oldest
    // first: the bakes of one geometry by each build that baked it.
    private static void History(SdfMeshBakeGroup group, SdfFieldEvaluator field, SdfMeshStore store, SdfMeshAuditOptions options, StringBuilder output) {
        var bakes = new List<(DateTime Written, string Name, SdfMeshAuditReport Report)>();

        foreach (var path in store.EntryPaths()) {
            if (!SdfMeshStore.TryReadFile(materials: out var materials, mesh: out var mesh, path: path) || (mesh is null) || (materials.Length != group.MaterialOrder.Length) || !LiesOn(field: field, mesh: mesh)) { continue; }
            bakes.Add(item: (File.GetCreationTimeUtc(path: path), Path.GetFileNameWithoutExtension(path: path), SdfMeshAudit.Audit(field: field, mesh: mesh, options: options, shapes: [])));
        }

        output.Append(provider: CultureInfo.InvariantCulture, handler: $"  history: {bakes.Count} stored bake(s) of this field\n");
        foreach (var (written, name, report) in bakes.OrderBy(keySelector: static bake => bake.Written).ThenBy(keySelector: static bake => bake.Name, comparer: StringComparer.Ordinal)) {
            output.Append(provider: CultureInfo.InvariantCulture, handler: $"    {written:yyyy-MM-dd HH:mm}Z {name[..8]}: {report.Triangles} triangles, score {report.Score:0.0}, face p99 {report.NormalError.P99:0.0} over {report.NormalError.Over}, shading p99 {report.ShadingError.P99:0.0} over {report.ShadingError.Over}, rough p99 {report.RoughError.P99:0.0} over {report.RoughError.Over}, loose {report.SlopeDeficit.Over}, {report.Folds} folds, {report.Flipped} flipped, off p99 {Millimetres(metres: report.CentroidError.P99)} mm, {report.MissingCrossings} uncovered\n");
        }
    }
    // Whether a mesh's vertices lie on a field: a sample of them spread over its vertex list, nearly all within reach.
    private static bool LiesOn(SdfMesh mesh, SdfFieldEvaluator field) {
        using var held = mesh.Hold();
        var positions = held.Positions.Span;

        if (positions.IsEmpty) { return false; }

        var step = Math.Max(val1: 1, val2: (positions.Length / HistorySamples));
        var near = 0;
        var count = 0;

        for (var vertex = 0; (vertex < positions.Length); vertex += step) {
            count++;
            near += ((MathF.Abs(x: SdfMeshAudit.Distance(field: field, point: positions[vertex])) <= HistoryReach) ? 1 : 0);
        }

        return (near >= (HistoryShare * count));
    }
    private static void Write(int ordinal, Outcome outcome, StringBuilder output, MeshCpuTaps taps, int top, SdfRefinementMap? refinement) {
        if (outcome.Report is not { } report) {
            output.Append(provider: CultureInfo.InvariantCulture, handler: $"group {ordinal} {outcome.Label}: {outcome.Refusal}\n");
            return;
        }

        output.Append(value: MeshAuditLines.Heading(boxCentre: outcome.BoxCentre, cell: Millimetres(metres: report.Cell), label: outcome.Label, ordinal: ordinal, report: report)).Append(value: '\n');
        output.Append(provider: CultureInfo.InvariantCulture, handler: $"  off surface (mm): vertex {Statistic(statistic: report.VertexError, scale: 1000f)} | centroid {Statistic(statistic: report.CentroidError, scale: 1000f)} | midpoint {Statistic(statistic: report.MidpointError, scale: 1000f)}\n");
        output.Append(provider: CultureInfo.InvariantCulture, handler: $"  normal (deg): face {Statistic(statistic: report.NormalError, scale: 1f)} | shading {Statistic(statistic: report.ShadingError, scale: 1f)} | rough {Statistic(statistic: report.RoughError, scale: 1f)}\n");
        output.Append(provider: CultureInfo.InvariantCulture, handler: $"  field slope deficit: {Statistic(statistic: report.SlopeDeficit, scale: 1f)}{((report.LooseShapes.Count == 0) ? string.Empty : $"; loose near {string.Join(separator: ", ", values: report.LooseShapes.Select(selector: static shape => $"{shape.Name} {shape.Count}"))}")}\n");
        output.Append(value: MeshAuditLines.TopologyLine(report: report)).Append(value: '\n');
        if (report.MissingExtent > 0f) {
            output.Append(CultureInfo.InvariantCulture, $"  uncovered surface extends {Millimetres(report.MissingExtent)} mm beyond the mesh box\n");
        }
        if (MeshAuditLines.DefectText(tallies: report.Defects) is { } defects) {
            output.Append(provider: CultureInfo.InvariantCulture, handler: $"  defects: {defects}\n");
        }
        if (refinement is not null) {
            output.Append(provider: CultureInfo.InvariantCulture, handler: $"  refinement: lattice cell {Millimetres(metres: VectorFunctions.MaxComponent(value: refinement.Cell))} mm, scan asked {refinement.Asked}, split {refinement.Factor}, {refinement.Measured} cells measured, {refinement.Refined} contoured fine, {refinement.Thin} thin\n");
            if (refinement.GapRequests > 0) {
                output.Append(CultureInfo.InvariantCulture, $"  gap regions admitted at requested spacing: {refinement.GapPlans}/{refinement.GapRequests}\n");
            }
            if (refinement.ClosingCells > 0) {
                output.Append(CultureInfo.InvariantCulture, $"  buried closing cells: {refinement.ClosingCells}\n");
            }
        }
        // A sample whose exact walk met an op without a dual took taps, which straddle a crease where the kernel's walk
        // reads one face, and those the evaluator could not place where the kernel does straddle more; the crease normals
        // near them, and the folds and flips they place, are not what a World bakes.
        if (taps.Tapped > 0L) {
            output.Append(provider: CultureInfo.InvariantCulture, handler: $"  cpu taps: {taps.Tapped} of {taps.Samples} gradient samples took four taps where the exact walk met an op it has no dual of, {taps.Widened} of them {(SdfMeshCpuField.ResolutionSpacing * 1.0e6f):0} um out where the lattice's lie as close as {(taps.Narrowest * 1.0e6f):0} um; crease normals near them are not the device's\n");
        }
        if (outcome.Operands.Length > 0) { output.Append(value: outcome.Operands).Append(value: '\n'); }
        output.Append(value: outcome.MeshLines);
        for (var rank = 0; (rank < Math.Min(val1: top, val2: report.Clusters.Count)); rank++) {
            output.Append(provider: CultureInfo.InvariantCulture, handler: $"  cluster {(rank + 1)}: {Describe(cluster: report.Clusters[rank], outcome: outcome)}\n");
        }
    }
    // The operands a group reads, each by its slot's offset from the group's, at the pose its geometry snapped it to and
    // the step it snapped to; empty for a group that reads none.
    private static string Operands(SdfMeshBakeGroup group) {
        var line = new StringBuilder();

        foreach (var (slot, pose, cell) in group.Geometry.Operands) {
            line.Append(value: ((line.Length == 0) ? "  operands:" : ";"));
            line.Append(provider: CultureInfo.InvariantCulture, handler: $" slot +{(slot - group.Slot)} at {new VectorText(decimals: 3, padded: true, value: pose.Position)} turned {new VectorText(decimals: 3, padded: true, value: new Vector3(x: pose.Orientation.X, y: pose.Orientation.Y, z: pose.Orientation.Z))}/{pose.Orientation.W:0.####}, step {Millimetres(metres: cell)} mm");
        }

        return line.ToString();
    }
    // Each audited group's collapse levels and the field levels that follow them (MeshFieldLevels), in group order, then
    // the totals the plan's clauses read.
    private static void FieldLevels(IReadOnlyList<SdfMeshBakeGroup> groups, Outcome?[] results, RestScene scene, Dictionary<int, long> evaluations, SdfMeshFieldLevelOptions options, StringBuilder output) {
        var measured = new MeshFieldLevels.Group?[groups.Count];

        _ = Parallel.For(fromInclusive: 0, toExclusive: groups.Count, body: ordinal => {
            if (results[ordinal] is not { Mesh: { } mesh, Report: { } report }) { return; }
            measured[ordinal] = MeshFieldLevels.Measure(bakeEvaluations: evaluations.GetValueOrDefault(key: groups[ordinal].Selector), group: groups[ordinal], mesh: mesh, options: options, reference: report, scene: scene);
        });

        var all = Enumerable.Range(start: 0, count: groups.Count).Where(predicate: ordinal => (measured[ordinal] is not null)).ToArray();

        output.Append(provider: CultureInfo.InvariantCulture, handler: $"field levels: {all.Length} group(s), offset {options.OffsetShare} of a level's cell aimed by {(options.LocalAim ? "each sample's slope" : "the lattice's median slope")}, near-coplanar faces flattened within {options.FlattenShare} of it, tolerance {options.ToleranceShare} of level zero's cell; each field level follows the collapse's coarsest\n");
        foreach (var ordinal in all) {
            MeshFieldLevels.Write(group: measured[ordinal]!, label: string.Create(provider: CultureInfo.InvariantCulture, handler: $"group {ordinal} {results[ordinal]!.Label}"), output: output);
        }

        var chosen = all.Select(selector: ordinal => measured[ordinal]!).ToArray();
        var collapseDeepest = chosen.Select(selector: static group => group.Collapse.Count).DefaultIfEmpty(defaultValue: 0).Max();
        var line = new StringBuilder();

        line.Append(provider: CultureInfo.InvariantCulture, handler: $"field levels total: L0 {chosen.Sum(selector: static group => ((long)group.Triangles))}");
        for (var level = 1; (level <= collapseDeepest); level++) {
            line.Append(provider: CultureInfo.InvariantCulture, handler: $" C{level} {chosen.Sum(selector: group => ((long)((group.Collapse.Count == 0) ? group.Triangles : group.Collapse[(Math.Min(val1: level, val2: group.Collapse.Count) - 1)].Triangles)))}");
        }
        output.Append(value: line.Append(value: '\n').ToString());

        var collapseFloor = chosen.Sum(selector: static group => ((long)group.Follow.Triangles));
        var unlevelled = chosen.Count(predicate: static group => (group.Collapse.Count == 0));

        output.Append(provider: CultureInfo.InvariantCulture, handler: $"field levels floor: collapse coarsest {collapseFloor} ({unlevelled} group(s) with no collapse level, which level zero stands for)\n");

        foreach (var (name, verdicts) in new (string, Func<MeshFieldLevels.Group, IReadOnlyList<MeshFieldLevels.Verdict>>)[] { ("with normals", static group => group.Shaded), ("without normals", static group => group.Unshaded) }) {
            var depth = chosen.Select(selector: group => verdicts(arg: group).Count(predicate: static verdict => verdict.Kept)).DefaultIfEmpty(defaultValue: 0).Max();
            var appended = new StringBuilder();

            for (var at = 1; (at <= depth); at++) {
                appended.Append(provider: CultureInfo.InvariantCulture, handler: $" A{at} {chosen.Sum(selector: group => ((long)MeshFieldLevels.Floor(group: group, verdicts: verdicts(arg: group).Where(predicate: static verdict => verdict.Kept).Take(count: at).ToArray()).Triangles))}");
            }

            var floor = chosen.Sum(selector: group => ((long)MeshFieldLevels.Floor(group: group, verdicts: verdicts(arg: group)).Triangles));
            var gained = chosen.Count(predicate: group => verdicts(arg: group).Any(predicate: static verdict => verdict.Kept));
            var empty = chosen.Count(predicate: group => MeshFieldLevels.ReachesEmpty(verdicts: verdicts(arg: group)));
            var share = chosen.Select(selector: group => ((double)(MeshFieldLevels.Floor(group: group, verdicts: verdicts(arg: group)).Error / group.HalfDiagonal))).Order().ToArray();
            var refusals = chosen.SelectMany(selector: group => verdicts(arg: group).Where(predicate: static verdict => (verdict.Measured && !verdict.Kept))).ToArray();
            var reasons = refusals.SelectMany(selector: static verdict => verdict.Reasons.Split(separator: ' ').Where(predicate: static word => (char.IsLetter(c: word[0]) && (word != "mm")))).GroupBy(keySelector: static word => word).OrderBy(keySelector: static named => named.Key, comparer: StringComparer.Ordinal);

            output.Append(provider: CultureInfo.InvariantCulture, handler: $"field levels {name}: kept{appended} | coarsest nonempty {floor} ({(((double)collapseFloor) / Math.Max(val1: 1L, val2: floor)):0.0}x below the collapse's); {gained} group(s) gain a field level, {empty} run to the empty level unbroken; coarsest error over half-diagonal p50 {((share.Length == 0) ? 0.0 : OrderStatistics.Quantile(ascending: share, fraction: 0.5)):0.###} p90 {((share.Length == 0) ? 0.0 : OrderStatistics.Quantile(ascending: share, fraction: 0.9)):0.###}\n");
            output.Append(provider: CultureInfo.InvariantCulture, handler: $"field levels {name} refusals: {refusals.Length} level(s); {string.Join(separator: ", ", values: reasons.Select(selector: static named => $"{named.Key} {named.Count()}"))}\n");
        }

        // What each binding clause rejects: the floor were it left out, a diagnosis rather than a judgement (a level with
        // refused witnesses has no bound, and one with surface outside it no enclosure).
        var waivers = new StringBuilder();

        foreach (var (normals, waived) in new (bool, string[])[] { (false, ["refused"]), (false, ["outside"]), (false, ["refused", "outside"]), (true, ["refused", "outside"]), (true, ["refused", "outside", "dominated"]) }) {
            var floor = chosen.Sum(selector: group => ((long)MeshFieldLevels.Floor(group: group, verdicts: MeshFieldLevels.Judge(group: group, normals: normals, waived: waived)).Triangles));

            waivers.Append(provider: CultureInfo.InvariantCulture, handler: $"{((waivers.Length == 0) ? string.Empty : "; ")}{(normals ? "with" : "without")} normals less {string.Join(separator: "+", values: waived)} {floor} ({(((double)collapseFloor) / Math.Max(val1: 1L, val2: floor)):0.0}x)");
        }
        output.Append(provider: CultureInfo.InvariantCulture, handler: $"field levels waived: {waivers}\n");

        var rows = chosen.SelectMany(selector: static group => group.Field).ToArray();
        var binds = rows.Where(predicate: static row => (row.Error is not null)).Select(selector: static row => MeshFieldLevels.Binds(error: row.Error!)).GroupBy(keySelector: static name => name).OrderBy(keySelector: static named => named.Key, comparer: StringComparer.Ordinal);

        output.Append(provider: CultureInfo.InvariantCulture, handler: $"field levels binding: {string.Join(separator: ", ", values: binds.Select(selector: static named => $"{named.Key} {named.Count()}"))}; vanished {rows.Sum(selector: static row => row.Vanished)} component(s), {rows.Sum(selector: static row => ((long)(row.Whole - row.Triangles)))} triangle(s)\n");

        var bakeEvaluations = chosen.Sum(selector: static group => group.BakeEvaluations);
        var contour = chosen.Sum(selector: static group => group.ContourEvaluations);
        var oracle = chosen.Sum(selector: static group => group.OracleEvaluations);
        var contourCycles = chosen.Aggregate(seed: 0UL, func: static (sum, group) => (sum + group.ContourCycles));
        var oracleCycles = chosen.Aggregate(seed: 0UL, func: static (sum, group) => (sum + group.OracleCycles));
        var collapseCycles = chosen.Aggregate(seed: 0UL, func: static (sum, group) => (sum + group.CollapseCycles));

        output.Append(provider: CultureInfo.InvariantCulture, handler: $"field levels cost: bake evaluations {bakeEvaluations}, contour evaluations {contour} ({(((double)contour) / Math.Max(val1: 1L, val2: bakeEvaluations)):0.00}x the bake's), oracle evaluations {oracle} (the audit's, not the bake's); {ThreadCycles.Unit} contour {contourCycles} ({(((double)contourCycles) / Math.Max(val1: 1UL, val2: collapseCycles)):0.00}x the collapse's {collapseCycles}), oracle {oracleCycles}\n");
    }
    // The worst clusters across every group, each with its image when a directory is named.
    private static void WriteWorst(Outcome?[] results, int[] ordered, int worst, string? images, int level, StringBuilder output) {
        var clusters = ordered
            .Where(predicate: ordinal => (results[ordinal]!.Report is not null))
            .SelectMany(selector: ordinal => results[ordinal]!.Report!.Clusters.Select(selector: cluster => (Ordinal: ordinal, Cluster: cluster)))
            .OrderByDescending(keySelector: static entry => entry.Cluster.Score)
            .ThenBy(keySelector: static entry => entry.Ordinal)
            .Take(count: worst)
            .ToArray();

        output.Append(provider: CultureInfo.InvariantCulture, handler: $"worst {clusters.Length} cluster(s):\n");
        for (var rank = 0; (rank < clusters.Length); rank++) {
            var (ordinal, cluster) = clusters[rank];
            var outcome = results[ordinal]!;

            output.Append(provider: CultureInfo.InvariantCulture, handler: $"  {(rank + 1),2}. group {ordinal} {outcome.Label}: {Describe(cluster: cluster, outcome: outcome)}\n");
            if ((images is not null) && (outcome is { Mesh: { } mesh, Field: { } field, Report: { } report })) {
                var path = Path.Combine(path1: Path.GetFullPath(path: images), path2: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{(rank + 1):00}-group{ordinal}.png"));

                _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: path)!);
                // The window spans eight cells either way of the worst sample, so a few cells of the defect and the surface
                // beside it are seen.
                MeshAuditImage.Write(axis: cluster.Axis, center: cluster.Worst, halfWidth: Math.Clamp(value: (8f * report.Cell), min: 0.02f, max: 0.08f), mesh: SdfMeshAudit.Surface(level: level, mesh: mesh), path: path, toward: SdfMeshAudit.Gradient(field: field, point: cluster.Worst, step: 0.004f));
                output.Append(provider: CultureInfo.InvariantCulture, handler: $"      image {CliPaths.ToDisplay(fullPath: path)}\n");
            }
        }
    }
    // Every failing group with its defect classes and where the refinement stood at each, then the classes' totals: for
    // each failing shape, which defect it shows and whether its cells were ever flagged for finer samples.
    private static void WriteDefects(int[] ordered, Outcome?[] results, StringBuilder output) {
        var failing = ordered
            .Where(predicate: ordinal => ((results[ordinal]!.Report is { } report) && report.Defects.Any(predicate: static tally => (tally.Count > 0))))
            .ToArray();

        output.Append(provider: CultureInfo.InvariantCulture, handler: $"defects by group: {failing.Length} group(s) with a defect (cells: not-scanned, scanned-nothing-flagged, unflagged, ring, measured; no-map when the mesh was stored; thin cells beside):\n");
        foreach (var ordinal in failing) {
            output.Append(provider: CultureInfo.InvariantCulture, handler: $"  group {ordinal} {results[ordinal]!.Label}: {MeshAuditLines.DefectText(tallies: results[ordinal]!.Report!.Defects)}\n");
        }

        var totals = Enum.GetValues<SdfMeshDefectClass>()
            .Select(selector: defect => new SdfMeshDefectTally(
                Class: defect,
                Count: failing.Sum(selector: ordinal => results[ordinal]!.Report!.Defects[((int)defect)].Count),
                NotScanned: failing.Sum(selector: ordinal => results[ordinal]!.Report!.Defects[((int)defect)].NotScanned),
                LatticeUnrefined: failing.Sum(selector: ordinal => results[ordinal]!.Report!.Defects[((int)defect)].LatticeUnrefined),
                Measured: failing.Sum(selector: ordinal => results[ordinal]!.Report!.Defects[((int)defect)].Measured),
                Ring: failing.Sum(selector: ordinal => results[ordinal]!.Report!.Defects[((int)defect)].Ring),
                Unflagged: failing.Sum(selector: ordinal => results[ordinal]!.Report!.Defects[((int)defect)].Unflagged),
                Unknown: failing.Sum(selector: ordinal => results[ordinal]!.Report!.Defects[((int)defect)].Unknown)
            ) { Thin = failing.Sum(selector: ordinal => results[ordinal]!.Report!.Defects[((int)defect)].Thin) })
            .ToArray();

        output.Append(provider: CultureInfo.InvariantCulture, handler: $"defects total: {(MeshAuditLines.DefectText(tallies: totals) ?? "none")}\n");
    }
    private static string Describe(SdfMeshAuditCluster cluster, Outcome outcome) {
        var world = outcome.ToWorld(arg: cluster.Center);
        var builder = new StringBuilder();

        builder.Append(provider: CultureInfo.InvariantCulture, handler: $"score {cluster.Score:0.0} at {new VectorText(decimals: 3, padded: true, value: world)}");
        if (outcome.Owner is { } owner) {
            builder.Append(provider: CultureInfo.InvariantCulture, handler: $" (creation {new VectorText(decimals: 3, padded: true, value: owner.ToCreation(world: world))})");
        }
        builder.Append(provider: CultureInfo.InvariantCulture, handler: $" extent {Millimetres(metres: cluster.Extent.X)}x{Millimetres(metres: cluster.Extent.Y)}x{Millimetres(metres: cluster.Extent.Z)} mm, {cluster.Samples} samples ({cluster.Off} off, {cluster.Turned} turned, {cluster.Shaded} shaded, {cluster.Rough} rough, {cluster.Folded} folded, {cluster.Missing} uncovered), worst {Millimetres(metres: cluster.WorstError)} mm / {cluster.WorstNormal:0} deg at {new VectorText(decimals: 3, padded: true, value: outcome.ToWorld(arg: cluster.Worst))}");
        if (cluster.WorstFacing != Vector3.Zero) {
            builder.Append(provider: CultureInfo.InvariantCulture, handler: $" facing {new VectorText(decimals: 2, padded: true, value: cluster.WorstFacing)} against gradient {new VectorText(decimals: 2, padded: true, value: cluster.WorstGradient)}");
        }
        if (cluster.Shapes.Count > 0) {
            builder.Append(value: "; nearest ");
            builder.AppendJoin(separator: ", ", values: cluster.Shapes.Select(selector: static shape => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{shape.Name} {Millimetres(metres: shape.Distance)} mm")));
        }

        return builder.ToString();
    }
    private static string Statistic(SdfMeshAuditStatistic statistic, float scale) =>
        string.Create(provider: CultureInfo.InvariantCulture, handler: $"p50 {(statistic.P50 * scale):0.00} p99 {(statistic.P99 * scale):0.00} max {(statistic.Max * scale):0.00} over {statistic.Over}/{statistic.Count}");

    // A length in metres as millimetres, to a tenth by default.
    internal static string Millimetres(float metres, string format = "0.0") => (metres * 1000f).ToString(format: format, provider: CultureInfo.InvariantCulture);

    // The rest scene stands every look. A World may have baked a rigid template before any copy of it
    // stood, at the unit scale WorldRigidAssets.PackTemplates uses for that case. Search the active
    // scale's ladder first. A key in --group can also select the other scale explicitly.
    private static int ResolveStored(List<SdfMeshBakeGroup> groups, RestScene scene, float farDistance,
        SdfMeshStore store, UInt128 identity, AuditRequest request, Vector3? eye) {
        if (request.Cpu) { return -1; }
        var automatic = ((request.Tier == 0) && (eye is null));
        var missing = (automatic ? StoredTiers(groups, scene, scene.Transforms, farDistance, store, identity) : -1);

        if ((missing == 0) && (request.Group is null)) { return 0; }

        List<int> ordinals = [];
        List<SdfMeshBakeGroup> candidates = [];
        Puck.SignedDistance.DynamicTransform[]? dormant = null;

        for (var i = 0; (i < groups.Count); i++) {
            var group = groups[i];

            if ((group.ScaleSteps == 0) || !scene.IsRigidTemplate(group: group)) { continue; }
            if (store.Holds(identity, group.Sealed) && ((request.Group is null) || Selected(group: group, request: request, scene: scene))) { continue; }
            dormant ??= [.. scene.Transforms];
            dormant[group.Slot] = dormant[group.Slot] with { Scale = 1f };
            ordinals.Add(item: i);
            candidates.Add(item: group);
        }
        if (dormant is null) { return missing; }

        // Refresh changes only the candidate groups. Keep the original body and copy transforms for
        // labels and world positions, and the selected group's own field, material numbering and bounds.
        _ = SdfMeshBakeGroup.Refresh(candidates, scene.Program, dormant, farDistance,
            static _ => true, static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector),
            scene.Program.Sampled, TierPlan(eye, dormant, request.Tier, request.ViewHeight));
        if (automatic) { _ = StoredTiers(farDistance: farDistance, groups: candidates, identity: identity, scene: scene, store: store, transforms: dormant); }
        for (var i = 0; (i < candidates.Count); i++) {
            var candidate = candidates[i];

            if (!store.Holds(identity, candidate.Sealed)) { continue; }
            var at = ordinals[i];

            if (store.Holds(identity, groups[at].Sealed)) {
                if (!Selected(group: candidate, request: request, scene: scene)) { continue; }
            } else if (automatic) { missing--; }
            groups[at] = candidate;
        }
        return missing;
    }
    // Plans each group of a finest-tier plan again, in place, at the finest tier the store holds a mesh of it at under the
    // identity, rung by rung from the finest, and returns how many it holds at none; those are planned at their finest
    // again. Only the tier moves, so each group keeps its place in the plan.
    private static int StoredTiers(List<SdfMeshBakeGroup> groups, RestScene scene,
        IReadOnlyList<Puck.SignedDistance.DynamicTransform> transforms, float farDistance, SdfMeshStore store, UInt128 identity) {
        var held = new HashSet<SdfMeshBakeGroup>(comparer: ReferenceEqualityComparer.Instance);

        static SdfMeshBakeGroup Create(int selector, bool dynamic) => new(dynamic: dynamic, selector: selector);

        for (var rung = 0; (rung <= SdfMeshTier.Last); rung++) {
            foreach (var group in groups) {
                if (store.Holds(geometry: group.Sealed, identity: identity)) { _ = held.Add(item: group); }
            }
            if (held.Count == groups.Count) { return 0; }

            var next = (rung + 1);

            // Every remaining group may start above the next rung. Skip ahead to the first rung one
            // can actually take, without treating an empty step as the end of every ladder.
            var nextTier = (SdfMeshTier.Last + 1);

            foreach (var group in groups) {
                if (!held.Contains(item: group) && (group.Tier < group.CoarsestTier)) {
                    nextTier = Math.Min(val1: nextTier, val2: Math.Max(val1: next, val2: (group.Tier + 1)));
                }
            }
            if (nextTier > SdfMeshTier.Last) { break; }
            rung = (nextTier - 1);
            _ = SdfMeshBakeGroup.Refresh(create: Create, farDistance: farDistance, groups: groups, program: scene.Program,
                sampled: scene.Program.Sampled, stale: group => (!held.Contains(item: group) && (nextTier > group.Tier) && (nextTier <= group.CoarsestTier)),
                tier: _ => nextTier, transforms: transforms);
        }

        _ = SdfMeshBakeGroup.Refresh(create: Create, farDistance: farDistance, groups: groups, program: scene.Program, sampled: scene.Program.Sampled, stale: group => !held.Contains(item: group), transforms: transforms);
        return (groups.Count - held.Count);
    }
    // The tier each group is planned at: one rung for every group, or the rung one eye demands at each group's box, as a
    // residency's bake plans it (SdfMeshPathBake) with a 60-degree view of the given height; the plan holds either to the
    // rungs that change the group's mesh.
    private static Func<SdfMeshBakeGroup, int> TierPlan(Vector3? eye, IReadOnlyList<Puck.SignedDistance.DynamicTransform> transforms, int tier, int viewHeight) {
        if (eye is not { } at) { return _ => tier; }

        var demand = new SdfMeshDemand();

        demand.Place(eye: at, height: ((uint)viewHeight), tanHalfFieldOfView: MathF.Tan(x: (MathF.PI / 6f)));
        return group => SdfMeshTier.Of(pixel: demand.PixelAt(group: group, transforms: transforms));
    }

    // What the verb was asked: the world, which groups, which store and identity, which tier, and what to report.
    private sealed record AuditRequest(string World, IReadOnlyList<string> Prototypes, IReadOnlyList<string> Choose, string? Group, string? CacheRoot, string? Build, string? Identity, string Backend, int Top, int Worst, string? Images, bool History, bool Cpu, int Level, bool FieldLevels, bool LocalAim, string? Pose, int Tier, string? Eye, int ViewHeight, int Wait);
    // A group's audit: its report, or why there is none, with its label, the map from its frame to world space, and the
    // mesh and fields it was measured with.
    private sealed record Outcome(string Label, string? Refusal, SdfMeshAuditReport? Report, bool Stored, Func<Vector3, Vector3> ToWorld, RestBody? Owner, SdfMesh? Mesh, SdfFieldEvaluator? Field) {
        // The mesh's centre in world space and the lines its levels and skin print: read off the mesh once, so the mesh and
        // its field can be released after the audit when no later report reads them (Sealed).
        public string? BoxCentre { get; init; }
        public bool Empty { get; init; }

        public string MeshLines { get; init; } = string.Empty;

        // The outcome with its mesh's text taken, and its mesh and field dropped unless keep says a later report reads them.
        public Outcome Sealed(bool keep) {
            var lines = new StringBuilder();

            if (Mesh is { } mesh) {
                var bakeCell = mesh.BakeCell;
                var influences = SdfMeshSkin.Audit(mesh: mesh);

                lines.Append(provider: CultureInfo.InvariantCulture, handler: $"  contour grid (mm): {Millimetres(bakeCell.X)} × {Millimetres(bakeCell.Y)} × {Millimetres(bakeCell.Z)}\n");
                lines.Append(value: MeshAuditLines.LevelsLine(mesh: mesh)).Append(value: '\n');
                lines.Append(CultureInfo.InvariantCulture, $"  skin: {influences.Root} root vertices, {influences.Member} rigid member vertices, {influences.Blended} blend-zone vertices, {influences.SplitPlaces} places with split tuples\n");
            }

            return this with {
                BoxCentre = ((Mesh is { } box) ? new VectorText(decimals: 3, padded: true, value: ToWorld(arg: ((box.PositionLow + box.PositionHigh) * 0.5f))).ToString() : null),
                Empty = ((Field is not null) && (Mesh is null) && (!Stored || (Refusal is null))),
                Field = (keep ? Field : null),
                Mesh = (keep ? Mesh : null),
                MeshLines = lines.ToString(),
            };
        }

        // The operands the group reads, each slot offset and its snapped pose in the group's frame; empty for none.
        public string Operands { get; init; } = string.Empty;
    }
}
