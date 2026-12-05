using System.Globalization;
using System.Numerics;
using Puck.Commands;
using Puck.SdfVm;
using Puck.World.Protocol;

namespace Puck.World;

// Core registered: an audit is available with the view off and without a renderer.
internal sealed class WorldDebugViewCommandModule(WorldDiagnostics diagnostics, IServerLink link,
    WorldRenderProbe? renderProbe = null, WorldRenderSettings? settings = null) : ICommandModule {
    // The accepted mode forms, once: the verb's description and the unknown-mode refusal both print it.
    private static readonly string ModeForm = $"[{string.Join('|', DebugViewModes.Names)}|next|toggle <mode>]";

    private const string ReportForm = "report [colliders|contacts|coincident [<tolerance-mm>]|all] [--json]";

    private static readonly string ViewForm = $"{ModeForm} [focus|pins-only]";
    // The proximity view's options (DebugViewOptions): the tolerance in millimetres, whether bodies take part and the ring
    // spacing in metres.
    private const string ProximityForm = "proximity [<tolerance-mm>] [bodies] [band <m>]";
    private static readonly CommandForms WorldDebugViewForms = CommandForms.Of(verb: "world.debug-view", ReportForm, ViewForm, ProximityForm);

    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(audience: CommandAudience.Anyone, name: "world.debug-view", bindability: CommandBindability.Bindable,
            description: $"{WorldDebugViewForms.Spelling} — colliders and contacts preserve the scene; default is exterior marks and pins. A mode selects what the shared screen draws, so any seat or binding may select one; report and goto read the authority's diagnostics and are operator forms, and a seat's colliders or contacts selection answers the mode alone, without the report's summary. report [colliders|contacts|all] [--json] evaluates on demand, even off or headless; incomplete inputs are unknown. report coincident [<tolerance-mm>] scans the drawn static meshes (a windowed or offscreen World, its bakes settled) for two placements' surfaces lying on one another facing the same way within the tolerance (default 2 mm), which fight wherever both are seen: one finding per pair of draws, naming both placements, the area they share and a witness point on it; all leaves it out. goto <finding-id> moves only the operator camera. world.view.pick <view-or-instance> finding <id> reads a retained causal record even while off; primary resolves to the first seat's rendered instance. Run report first to populate findings. Findings name snapshot, tick, revision, provenance, expected relation, measurements, budget, coverage and lifetime. proximity dims the scene and rings every visible surface with its distance to the nearest other object's field (another placement, body or creation), evaluated at every render pixel: a ring every band (default 5 cm) fading out past eight bands, a white line where they touch, so contacts, near misses and intersections read as rings wrapping across walls, piers and props; a surface another object's solid lies inside of (the ray marched on into the surface's own object) glows magenta to yellow by how deep, and an overlap under the tolerance (default 3 mm) stays a contact; bodies and the seat's own character take part only with bodies.", forms: WorldDebugViewForms,
            handler: (context, args) => Execute(args: args, context: context), routing: CommandRouting.Immediate);
    }

    private CommandResult Execute(CommandContext context, WireArgs args) {
        // The diagnostics count and locate authority colliders and contacts, which a recipient's view cannot
        // reconstruct; a mode only selects the shared screen's presentation, the operator's own.
        if ((args.Count > 0) && (args.Is(index: 0, value: "report") || args.Is(index: 0, value: "goto")) && !(context.Registry?.IsOperator(context) == true)) {
            return CommandResult.Error(output: $"[world.debug-view: {args[0]} is an operator form; {context.Principal.Describe()} selects a mode only]");
        }
        if ((args.Count > 0) && args.Is(index: 0, value: "report")) {
            var view = ((diagnostics.Mode is "colliders" or "contacts") ? diagnostics.Mode : "all");
            var json = false;

            for (var i = 1; (i < args.Count); i++) {
                if (args.Is(index: i, value: "--json")) {
                    json = true;
                } else if (args[i].ToString() is "colliders" or "contacts" or "all" or WorldDiagnostics.CoincidentView) {
                    view = args[i].ToString();
                } else if ((view == WorldDiagnostics.CoincidentView) && float.TryParse(s: args[i].ToString(), style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var millimetres) &&
                    float.IsFinite(f: millimetres) && (millimetres >= 0f)) {
                    diagnostics.CoincidentTolerance = (millimetres / 1000f);
                } else {
                    return WorldDebugViewForms.Refuse(args: in args, got: args[i].ToString());
                }
            }
            return Report(context: context, json: json, view: view);
        }
        if ((args.Count == 2) && args.Is(index: 0, value: "goto")) {
            if (diagnostics.Find(id: args[1].ToString()) is not { } finding) {
                return CommandResult.Error(output: "[world.debug-view: unknown finding; run report first]");
            }
            if (finding.Severity == "unknown") { return CommandResult.Error(output: "[world.debug-view: finding has no spatial witness]"); }
            var normal = ((finding.Normal.LengthSquared() > 0.1f) ? Vector3.Normalize(value: finding.Normal) : Vector3.UnitZ);
            var pose = WorldOperatorCamera.FromLookAt(eye: ((finding.Witness + (normal * 3)) + Vector3.UnitY),
                target: finding.Witness, fieldOfViewRadians: WorldOperatorCamera.DefaultFieldOfViewRadians);

            return link.SubmitSynchronous(
                onAccepted: () => new CommandResult(Output: $"[world.debug-view: camera requested for finding={finding.Id}; body unchanged]"),
                payload: new WorldSubmissionPayload.Composition(Value: new WorldComposition.SetOperatorCamera(Pose: pose)),
                principal: context.Principal,
                verb: "world.debug-view"
            );
        }
        if (args.Count == 0) { return new CommandResult(Output: $"[world.debug-view: {diagnostics.Mode} {diagnostics.Presentation}]"); }
        var name = args[0].ToString();
        var index = 1;

        if (name == "next") {
            _ = DebugViewModes.TryParse(diagnostics.Mode, out var previous);
            name = DebugViewModes.Name(mode: ((previous + 1) % DebugViewModes.Count));
        } else if (name == "toggle") {
            if (args.Count < 2) { return CommandResult.Error(output: "[world.debug-view: toggle takes a mode: world.debug-view toggle <mode>]"); }
            name = ((diagnostics.Mode == args[1].ToString()) ? "off" : args[1].ToString());
            index = 2;
        }
        if (!DebugViewModes.TryParse(mode: out var mode, name: name)) { return WorldDebugViewForms.Refuse(args: in args, got: name); }
        var presentation = "default";
        var options = DebugViewOptions.Default;

        while (index < args.Count) {
            var option = args[index++].ToString();

            if ((option is "focus" or "pins-only") && (presentation == "default")) { presentation = option; } else if ((mode == DebugViewModes.Proximity) && (option == "bodies")) {
                options = options with { Bodies = true };
            } else if ((mode == DebugViewModes.Proximity) && (option == "band") && (index < args.Count) &&
                float.TryParse(s: args[index].ToString(), style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var band) && float.IsFinite(f: band) && (band > 0f)) {
                options = options with { Band = band };
                index++;
            } else if ((mode == DebugViewModes.Proximity) && float.TryParse(s: option, style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var millimetres) &&
                float.IsFinite(f: millimetres) && (millimetres >= 0f)) {
                options = options with { Tolerance = (millimetres / 1000f) };
            } else { return WorldDebugViewForms.Refuse(args: in args, got: option); }
        }
        if (index != args.Count) { return CommandResult.Error(output: "[world.debug-view: unexpected arguments]"); }
        diagnostics.Mode = DebugViewModes.Name(mode: mode);
        diagnostics.Presentation = presentation;
        if (renderProbe?.Residency is { } residency) {
            residency.DebugMode = mode;
            residency.DebugOptions = options;
        }
        if (settings is not null) { settings.RateTints = DebugViewModes.ShowsRates(mode: mode); }
        if ((diagnostics.Mode is "colliders" or "contacts") && (context.Registry?.IsOperator(context) == true)) {
            return Report(context, diagnostics.Mode, false);
        }
        return new CommandResult(Output: ((mode == DebugViewModes.Proximity)
            ? $"[world.debug-view: proximity tolerance={(options.Tolerance * 1000f).ToString(format: "0.###", provider: CultureInfo.InvariantCulture)}mm bodies={(options.Bodies ? "on" : "off")} band={options.Band.ToString(format: "0.####", provider: CultureInfo.InvariantCulture)}m]"
            : $"[world.debug-view: {diagnostics.Mode}]"));
    }
    private CommandResult Report(CommandContext context, string view, bool json) {
        var session = context.TextSession;
        var due = (session?.AnswerDeadline ?? new TextAnswerDeadline(TimeProvider.System, WorldDiagnostics.ReportBudget));
        var names = ((view == "all") ? new[] { "colliders", "contacts" } : [view]);
        var tasks = names.Select(selector: name => diagnostics.BeginReport(deadline: due, view: name)).ToArray();

        CommandResult Answer() {
            var reports = names.Select(selector: (name, index) => diagnostics.CompleteReport(name, tasks[index])).ToArray();

            return new CommandResult(Output: (json
                ? ((reports.Length == 1) ? reports[0].ToJson() : (("[" + string.Join(separator: ",", values: reports.Select(selector: r => r.ToJson()))) + "]"))
                : string.Join(separator: Environment.NewLine, values: reports.Select(selector: Text))));
        }
        if (tasks.All(predicate: static task => task.IsCompleted)) { return Answer(); }
        if (session is null) { return new CommandResult(Output: $"[world.debug-view: report {view} pending; ask again]"); }
        var previous = session.AnswerDeadline;

        session.AnswerDeadline = due;
        session.HoldWhile(
            hold: () => tasks.Any(predicate: static task => !task.IsCompleted),
            released: deadlinePassed => (deadlinePassed
                ? CommandResult.Error(output: $"[world.debug-view: report {view} cut off at TextAnswerDeadline; analysis unfinished; ask again]")
                : Answer()),
            publishResult: true);
        session.AnswerDeadline = previous;
        // Stdin sees pending followed by the final report; settling control sessions get only the final answer.
        return new CommandResult(Output: $"[world.debug-view: report {view} pending]");
    }
    private static string Text(WorldDiagnosticReport report) => (($"[{report.Summary()}]" + Environment.NewLine) +
        string.Join(separator: Environment.NewLine, values: report.Findings.Select(selector: f =>
            $"#{f.Id} {f.Severity} {f.Check} subject={f.Identity.Subject} source={f.Source} separation={f.Observed}m budget={f.Budget.Total}m witness={f.Witness} activeTicks={f.ActiveTicks} resolved={f.Resolved}{((f.Details is { Count: > 0 } details) ? (" " + string.Join(separator: " ", values: details.Select(selector: static d => $"{d.Key}={d.Value}"))) : string.Empty)}; {f.Expected}")));
}
