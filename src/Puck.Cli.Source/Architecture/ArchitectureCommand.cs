using System.CommandLine;
using System.Text;

namespace Puck.Cli.Architecture;

// The `puck architecture` verb: the REPORT AND EXPLAIN surface for the architecture gate.
//
// It is deliberately not the authority. The gate in build/Puck.Architecture.targets is, because it runs
// inside every project's build against the RESOLVED reference set — what the compiler is actually handed —
// and refuses the build. This verb reads the same policy ledger and every project's own declaration, and
// answers the questions a build failure cannot: what does the whole graph look like at once, which projects
// hold a backend and by what permission, and what about this analysis is configuration-dependent.
//
// Exit 0 when everything checks, 1 when a check fails or the project map drifted, 2 when it cannot run.
public static class ArchitectureCommand {
    private const string BackendsLayer = "Backends";
    private const string LayeringFenceClose = "```";
    private const string LayeringFenceOpen = "```text";
    private const string LayeringHeading = "## Layering";
    private const string ProjectMapRelativePath = "docs/project-map.md";

    /// <summary>Emits one layering row, wrapping its members under a hanging indent past 79 columns.</summary>
    private static void AppendRow(string label, string[] members, StringBuilder output, int width) {
        var line = new StringBuilder(value: label.PadRight(totalWidth: width));
        var first = true;

        foreach (var member in members) {
            if (
                !first &&
                (((line.Length + 2) + member.Length) > 79)
            ) {
                _ = output.AppendLine(value: line.ToString().TrimEnd());
                _ = line.Clear().Append(value: new string(
                    c: ' ',
                    count: width
                ));
                first = true;
            }

            _ = line.Append(value: (first
                ? member
                : $"  {member}"));
            first = false;
        }

        _ = output.AppendLine(value: line.ToString().TrimEnd());
    }
    /// <summary>
    /// Writes the generated layering block over the first <c>```text</c> fence under the Layering heading of
    /// docs/project-map.md, or under <paramref name="check"/> compares them, and returns the exit code: 0 written or
    /// matched, 1 drift, 2 no map or no block.
    /// </summary>
    private static int ProjectMap(string generated, string repositoryRoot, bool check) {
        var path = Path.Combine(
            path1: repositoryRoot,
            path2: ProjectMapRelativePath
        );

        if (!File.Exists(path: path)) {
            return CliExit.Refuse(verb: "architecture", what: ProjectMapRelativePath, why: "is missing.");
        }

        var text = File.ReadAllText(path: path).ReplaceLineEndings(replacementText: "\n");
        var heading = text.IndexOf(value: LayeringHeading, comparisonType: StringComparison.Ordinal);
        if (heading < 0 || !CliGeneratedSection.TryReplace(text: text, begin: LayeringFenceOpen + "\n", end: "\n" + LayeringFenceClose,
            render: _ => generated.ReplaceLineEndings(replacementText: "\n").TrimEnd(trimChar: '\n'), generated: out var expected, startIndex: heading)) {
            return CliExit.Refuse(verb: "architecture", what: ProjectMapRelativePath, why: $"has no text block under {LayeringHeading}.");
        }
        return CliGeneratedFile.WriteOrCheck(check: check, detail: string.Empty, relativePath: ProjectMapRelativePath, repositoryRoot: repositoryRoot,
            source: "the project declarations", text: expected, verb: "generate project-map") ? CliExit.Success : CliExit.Failed;
    }
    private static bool ConditionalReferenceIn(string file) {
        foreach (var line in File.ReadLines(path: file)) {
            if (
                line.Contains(
                comparisonType: StringComparison.Ordinal,
                value: "<ProjectReference"
            ) &&
                line.Contains(
                comparisonType: StringComparison.Ordinal,
                value: "Condition="
            )
            ) {
                return true;
            }
        }

        return false;
    }
    /// <summary>
    /// The layering block for docs/project-map.md, GENERATED from each project's own declaration.
    /// </summary>
    /// <remarks>
    /// The direction matters and is the ratified design: declarations are authoritative and the document is
    /// derived from them. A hand-written block is a second source that drifts silently, which is exactly what
    /// it had done — it was missing three projects and still carried a row for one that had been quarantined
    /// out of the repository.
    /// </remarks>
    private static string RenderLayeringBlock(ArchitectureModel model) {
        var output = new StringBuilder();
        var width = (model.Layers.Max(selector: l => l.Length) + 2);

        foreach (var layer in model.Layers) {
            var members = model.Projects.Values
                .Where(predicate: p => string.Equals(
                a: p.Layer,
                b: layer,
                comparisonType: StringComparison.OrdinalIgnoreCase
            ))
                .Select(selector: p => p.Name)
                .OrderBy(
                keySelector: n => n,
                comparer: StringComparer.Ordinal
            )
                .ToArray();

            if (members.Length == 0) {
                continue;
            }

            AppendRow(
                label: layer,
                members: members,
                output: output,
                width: width
            );
        }

        foreach (var kind in model.Kinds.Where(predicate: k => !k.Value).Select(selector: k => k.Key)) {
            var members = model.Projects.Values
                .Where(predicate: p => string.Equals(
                a: p.Kind,
                b: kind,
                comparisonType: StringComparison.OrdinalIgnoreCase
            ))
                .Select(selector: p => p.Name)
                .OrderBy(
                keySelector: n => n,
                comparer: StringComparer.Ordinal
            )
                .ToArray();

            if (members.Length == 0) {
                continue;
            }

            AppendRow(
                label: $"({kind})",
                members: members,
                output: output,
                width: width
            );
        }

        return output.ToString();
    }
    private static void ReportBackendQuarantine(ArchitectureModel model, StringBuilder output) {
        _ = output.AppendLine(value: "## Backend quarantine").AppendLine();

        var backends = model.Projects.Values
            .Where(predicate: p => string.Equals(
            a: p.Layer,
            b: BackendsLayer,
            comparisonType: StringComparison.OrdinalIgnoreCase
        ))
            .Select(selector: p => p.Name)
            .ToHashSet(comparer: StringComparer.OrdinalIgnoreCase);
        var holders = 0;

        foreach (var project in model.Projects.Values.OrderBy(
            keySelector: p => p.Name,
            comparer: StringComparer.Ordinal
        )) {
            var held = model.Closure(name: project.Name).Where(predicate: c => backends.Contains(item: c)).ToArray();

            if (held.Length == 0) {
                continue;
            }

            ++holders;

            var permission = model.BackendPermission(project: project, closure: held.Select(name => model.Projects[name]).ToArray(), direct: project.Edges);

            _ = output.AppendLine(value: $"  {project.Name,-30} {string.Join(
                separator: ", ",
                values: held
            ),-28} {permission}");
        }

        _ = output.AppendLine();
        _ = output.AppendLine(value: $"  {holders} project(s) hold a backend.");

        // The absent finding is the load-bearing half, so it is reported rather than left as a silence:
        // empty-because-the-rule-was-too-wide and empty-because-the-graph-is-clean read identically.
        var engineHolders = model.Projects.Values
            .Where(predicate: p => string.Equals(
            a: p.Layer,
            b: "Engine services",
            comparisonType: StringComparison.OrdinalIgnoreCase
        ))
            .Count(predicate: p => model.Closure(name: p.Name).Any(predicate: c => backends.Contains(item: c)));

        _ = output.AppendLine(value: $"  Engine-services projects reaching a backend: {engineHolders}.").AppendLine();
    }
    private static void ReportConfigurationSensitivity(ArchitectureModel model, StringBuilder output) {
        _ = output.AppendLine(value: "## Configuration sensitivity").AppendLine();

        // A conditional reference can differ by configuration, TFM or RID, so a single-configuration pass
        // proves less than it appears. Rather than print that caveat unconditionally, MEASURE it: a caveat
        // that is always emitted teaches a reader to skip it.
        var conditional = model.Projects.Values
            .Where(predicate: p => (File.ReadAllText(path: p.File).Contains(
            comparisonType: StringComparison.Ordinal,
            value: "<ProjectReference"
        ) && ConditionalReferenceIn(file: p.File)))
            .Select(selector: p => p.Name)
            .ToArray();

        if (conditional.Length == 0) {
            _ = output
                .AppendLine(value: "  No project declares a CONDITIONAL <ProjectReference>, so the project graph does not vary by")
                .AppendLine(value: "  configuration, target framework or runtime identifier, and this single pass covers all of them.")
                .AppendLine();

            return;
        }

        _ = output.AppendLine(value: $"  CONDITIONAL project references in: {string.Join(
            separator: ", ",
            values: conditional
        )}.");
        _ = output.AppendLine(value: "  This pass reflects ONE configuration. Those projects' graphs may differ in another.").AppendLine();
    }
    private static void ReportDeclarations(ArchitectureModel model, StringBuilder output) {
        _ = output.AppendLine(value: "## Declarations").AppendLine();

        foreach (var project in model.Projects.Values.OrderBy(
            keySelector: p => p.Name,
            comparer: StringComparer.Ordinal
        )) {
            _ = output.AppendLine(value: $"  {project.Name,-30} {project.Kind,-11} {project.Layer}");
        }

        _ = output.AppendLine();
    }
    private static void ReportLayerGraph(ArchitectureModel model, StringBuilder output) {
        _ = output.AppendLine(value: "## Layer graph").AppendLine();

        var upward = model.Projects.Values.Sum(project => model.Check(project, model.Closure(project.Name).Select(name => model.Project(name: name)).ToArray(), project.Edges, project.Assemblies).Count(failure => failure.Code == "PUCKARCH001"));

        _ = output.AppendLine(value: $"  Upward edges across the transitive closure: {upward}.").AppendLine();
    }
    private static void ReportProfiles(ArchitectureModel model, StringBuilder output) {
        _ = output.AppendLine(value: "## Lane profiles (forbidden edges)").AppendLine();

        foreach (var (name, profile) in model.Profiles.Where(predicate: entry => model.Projects.ContainsKey(key: entry.Key))) {
            var excluded = profile.Excluded(closure: model.Closure(name: name), layerOf: member => (model.Projects.TryGetValue(key: member, value: out var project) ? project.Layer : string.Empty));

            _ = output.AppendLine(value: $"  {name,-30} {((excluded.Count == 0) ? "holds" : "BROKEN")}: {((profile.Allow.Count > 0) ? $"only {string.Join(separator: ", ", values: profile.Allow)}" : $"no {string.Join(separator: ", ", values: profile.Forbid)}")}");
        }

        _ = output.AppendLine();
    }
    // Every declared check: each project's closure against the policy, and each lane profile naming only projects and
    // layer rows in scope, so a misspelt entry cannot forbid nothing silently.
    private static List<string> Failures(ArchitectureModel model) {
        var failures = model.Projects.Values.SelectMany(project => {
            var closure = model.Closure(project.Name).Select(name => model.Project(name: name)).ToArray();
            return model.Check(project, closure, project.Edges, project.Assemblies.Concat(closure.SelectMany(target => target.Assemblies))).Select(failure => $"{failure.Code}: {failure.Message}");
        }).ToList();

        foreach (var (name, profile) in model.Profiles) {
            if (!model.Projects.ContainsKey(key: name)) {
                failures.Add(item: $"profile names {name}, which is not a project in scope.");

                continue;
            }
            foreach (var entry in profile.Forbid.Concat(second: profile.Allow).Where(predicate: entry => !model.Projects.ContainsKey(key: entry) && !model.Layers.Contains(value: entry, comparer: StringComparer.OrdinalIgnoreCase))) {
                failures.Add(item: $"{name}'s profile names {entry}, which is neither a project in scope nor a layer row.");
            }
        }

        return failures;
    }
    private static int ReportFailures(List<string> failures) {
        Console.Error.WriteLine(value: $"architecture: {failures.Count} failing check(s).");

        foreach (var failure in failures) {
            Console.Error.WriteLine(value: $"  {failure}");
        }

        return CliExit.Failed;
    }
    /// <summary>The <c>puck generate project-map</c> product: the layering block of docs/project-map.md.</summary>
    public static CliGeneratedProduct Product { get; } = new(
        Create: static () => CliOptions.CheckVerb(
            checkDescription: $"Regenerate the layering block in memory and compare it with the one under {LayeringHeading} in {ProjectMapRelativePath}; write nothing, and exit 1 naming the first differing line.",
            description: $"Write the layering block of {ProjectMapRelativePath} from each project's own <PuckLayer> declaration, or check it.",
            name: "project-map",
            run: ProjectMapInCheckout
        ),
        Run: ProjectMapInCheckout
    );
    private static int ProjectMapInCheckout(bool check) => (CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repositoryRoot)
        ? ProjectMap(repositoryRoot: repositoryRoot, check: check)
        : CliExit.Refused);
    /// <summary>Writes the project map's layering block from the checkout's declarations, or compares it.</summary>
    /// <param name="repositoryRoot">The checkout.</param>
    /// <param name="check">Compare rather than write.</param>
    /// <returns>0 written or matched; 1 drift; 2 no map or no layering block.</returns>
    public static int ProjectMap(string repositoryRoot, bool check) => ProjectMap(
        check: check,
        generated: RenderLayeringBlock(model: ArchitectureModel.Load(repositoryRoot: repositoryRoot)),
        repositoryRoot: repositoryRoot
    );
    /// <summary>Runs the verb over the checkout at <paramref name="repositoryRoot"/>.</summary>
    /// <param name="repositoryRoot">The checkout: its build/Architecture.props, its projects and its project map.</param>
    /// <param name="check">Run every declared check and compare the project map's layering block.</param>
    /// <returns>0 every check passed; 1 a check failed or the block drifted; 2 the map has no block.</returns>
    public static int Run(string repositoryRoot, bool check) {
        var model = ArchitectureModel.Load(repositoryRoot: repositoryRoot);
        var failures = Failures(model: model);

        // --check is the whole of what this verb can judge: the declared checks and the project map's layering block.
        if (check) {
            var mapped = ProjectMap(
                check: true,
                generated: RenderLayeringBlock(model: model),
                repositoryRoot: repositoryRoot
            );

            if (failures.Count > 0) {
                _ = ReportFailures(failures: failures);
            }
            if (mapped == CliExit.Refused) {
                return CliExit.Refused;
            }
            if ((failures.Count > 0) || (mapped != CliExit.Success)) {
                return CliExit.Failed;
            }
            Console.Out.WriteLine(value: $"architecture: {model.Projects.Count} projects, every declared check passed and {ProjectMapRelativePath} matches. {GateNote}");

            return CliExit.Success;
        }

        var output = new StringBuilder();

        ReportDeclarations(
            model: model,
            output: output
        );
        ReportLayerGraph(
            model: model,
            output: output
        );
        ReportBackendQuarantine(
            model: model,
            output: output
        );
        ReportProfiles(
            model: model,
            output: output
        );
        ReportConfigurationSensitivity(
            model: model,
            output: output
        );

        Console.Out.Write(value: output.ToString());

        if (failures.Count > 0) {
            return ReportFailures(failures: failures);
        }

        // NOT the gate, and the line says so. The enforcement is PuckArchitectureGate, which runs in every
        // in-scope project's build against the RESOLVED reference set; this verb reads csproj declarations and
        // closes over @(ProjectReference). The difference is not cosmetic: a Puck assembly arriving by a path no
        // ProjectReference declares is exactly what PUCKARCH006 exists to catch, and is exactly what this verb
        // cannot see. A green line here must never be reported as the architecture holding.
        Console.Out.WriteLine(value: $"architecture: {model.Projects.Count} projects, every declared check passed. {GateNote}");

        return CliExit.Success;
    }

    // What a green line here does not prove, said wherever one is printed.
    private const string GateNote = "This reads declared references; the enforcement is PuckArchitectureGate, which runs in each project's build over the RESOLVED reference set and catches edges no ProjectReference declares.";

    public static Command Create() {
        var checkOption = new Option<bool>(name: "--check") {
            Description = $"Run every declared check and compare the generated layering block with the one in {ProjectMapRelativePath}; exit 1 when either fails.",
        };
        var command = new Command(
            description: "Report on the repository's project-layering policy, or check it.",
            name: "architecture"
        ) { checkOption };

        command.Detail(detail: $"""
            The build-time gate is the authority; this verb explains it. Policy lives in
            build/Architecture.props; every project declares its own <PuckKind> and <PuckLayer>.
            --check runs every declared check and fails when one fails or the layering block in
            {ProjectMapRelativePath} no longer matches the declarations (`puck generate project-map`
            writes it). Neither replaces the build's PuckArchitectureGate, which judges the RESOLVED
            reference set.

            Exit codes: 0 every check passed; 1 a check failed or the block drifted; 2 no repository
            root, or {ProjectMapRelativePath} has no layering block.
            """);

        command.SetAction(action: parseResult => (CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repositoryRoot)
            ? Run(
                check: parseResult.GetValue(option: checkOption),
                repositoryRoot: repositoryRoot
            )
            : CliExit.Refused));

        return command;
    }
}
