using System.Globalization;
using System.Numerics;
using Puck.Commands;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.World.Client;

namespace Puck.World;

internal sealed partial class WorldViewCommandModule {
    private static readonly CommandForms WorldViewPointerForms = CommandForms.Of(verb: "world.view.pointer", "[<client-x> <client-y>|clear]");
    private static readonly CommandForms WorldViewPickForms = CommandForms.Of(verb: "world.view.pick", "[<view-or-instance>] [<x> <y>]", "[<view-or-instance>] finding <id>");
    // How long a pick holds a session that carries no call deadline before it refuses as unanswered.
    private static readonly TimeSpan UnboundedPickWait = TimeSpan.FromSeconds(value: 10);

    private CommandResult Pointer(CommandContext context, WireArgs args) {
        if (args.Count == 0) {
            return DescribePointer();
        }
        if (context.Principal != Principal.Console) {
            return CommandResult.Error(output: "[world.view.pointer: override requires the host Console principal]");
        }
        if (cursorFeed is not { } feed) {
            return CommandResult.Error(output: "[world.view.pointer: requires a GPU presentation]");
        }
        if ((args.Count == 1) && (args[0].ToString() == "clear")) {
            _ = feed.TryOverridePointer(point: null);
            return new CommandResult(Output: "[world.view.pointer: override cleared]");
        }
        if ((args.Count != 2) ||
            !float.TryParse(s: args[0].ToString(), provider: CultureInfo.InvariantCulture, result: out var x) ||
            !float.TryParse(s: args[1].ToString(), provider: CultureInfo.InvariantCulture, result: out var y)) {
            return WorldViewPointerForms.Refuse();
        }
        return (feed.TryOverridePointer(point: new Vector2(x: x, y: y))
            ? new CommandResult(Output: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[world.view.pointer: override={x},{y}]"))
            : CommandResult.Error(output: $"[world.view.pointer: ({x}, {y}) is not a finite point inside the client extent]"));
    }
    // The answer of a completed pick, one line.
    private static string Answer(string instance, SdfPickResult result) {
        var target = (result.Target as WorldPickTarget);
        // A screen surface carries its screen index in its material id, above the screen sentinel.
        var screen = ((result.Material > SdfProgramBuilder.ScreenMaterialId) ? $" screen={(result.Material - SdfProgramBuilder.ScreenMaterialId - 1)}" : string.Empty);
        var distance = ((result.Hit && (result.Ray is not null)) ? string.Create(provider: CultureInfo.InvariantCulture, handler: $" distance={result.Distance:0.###}") : string.Empty);

        return string.Create(provider: CultureInfo.InvariantCulture,
            handler: $"[world.view.pick: instance={instance} request={result.Request} pixel={result.X},{result.Y} kind={((uint)result.Kind)} source={result.Source} material={result.Material}{screen} placement={(target?.Placement ?? "none")} body={(target?.BodyIndex?.ToString(provider: CultureInfo.InvariantCulture) ?? "none")} prototype={(target?.Prototype ?? "none")}{((target?.Scatter is { } scatter) ? $" scatter={scatter}" : string.Empty)} materialName={(result.MaterialName ?? "none")}{distance}{Crossed(result: result)}]");
    }
    // The bounded volumes the pick's ray enters before its opaque hit, nearest first: the volumes composite after the
    // visibility record the pick reads, so the hit alone names what stands behind a plume or cloud.
    private static string Crossed(SdfPickResult result) {
        var crossed = result.Volumes;

        if (crossed.Length == 0) { return " volumes=none"; }

        return $" volumes=[{string.Join(separator: "; ", values: crossed.Select(selector: static volume => {
            var owner = (volume.Box.Owner as WorldPickTarget);

            return string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"volume={volume.Box.Index} kind={volume.Box.Volume.Kind.ToString().ToLowerInvariant()} placement={(owner?.Placement ?? "none")} body={(owner?.BodyIndex?.ToString(provider: CultureInfo.InvariantCulture) ?? "none")} prototype={(owner?.Prototype ?? "none")} enter={volume.Enter:0.###} exit={volume.Exit:0.###}");
        }))}]";
    }
    private CommandResult Pick(CommandContext context, WireArgs args, TextCommandSession? session) {
        if (args.Count > 3) {
            return WorldViewPickForms.Refuse(args: in args);
        }
        // A view is named by its first argument when one or three are given; with none, or just a point, the pick
        // addresses the presented world view (the first seat's rendered instance).
        var named = (args.Count is 1 or 3);
        var rest = (named ? 1 : 0);
        var presented = (viewports?.Seat(0).RenderInstance ?? WorldViewGraphs.WorldInstance);
        var instance = (named ? args[0].ToString() : "primary");
        if (instance == "primary") { instance = presented; }

        if (((args.Count == 2) && args.Is(0, "finding")) || ((args.Count == 3) && args.Is(1, "finding"))) {
            if (!(context.Registry?.IsOperator(context) == true)) {
                return CommandResult.Error("[world.view.pick: diagnostic findings require the operator]");
            }
            var findingId = args[args.Count - 1].ToString();

            if (diagnostics?.Find(findingId) is not { } finding || finding.Identity.Instance != instance) {
                return CommandResult.Error(output: $"[world.view.pick: no finding '{findingId}' in instance '{instance}']");
            }
            return new CommandResult(Output: finding.ToJson());
        }

        if ((args.Count == 1) && float.TryParse(s: args[0].ToString(), style: NumberStyles.Float, provider: CultureInfo.InvariantCulture, result: out var solo) && float.IsFinite(f: solo)) {
            return WorldViewPickForms.Refuse(args: in args);
        }

        if (graphs?.FindPicker(instance: instance) is not { } picker) {
            return CommandResult.Error(output: $"[world.view.pick: no rendered SDF view '{instance}' (the presented view is '{presented}'; world.view.panes names it)]");
        }
        if (args.Count >= 2) {
            if (!float.TryParse(s: args[rest].ToString(), provider: CultureInfo.InvariantCulture, result: out var x) ||
                !float.TryParse(s: args[rest + 1].ToString(), provider: CultureInfo.InvariantCulture, result: out var y) ||
                !float.IsFinite(f: x) || !float.IsFinite(f: y) || (x < 0) || (x >= 1) || (y < 0) || (y >= 1)) {
                return CommandResult.Error(output: $"[world.view.pick: coordinates ({args[rest]}, {args[rest + 1]}) must be finite normalized numbers in [0,1) — expected {WorldViewPickForms.Forms[0]}]");
            }
            // The answer captures its ray, so it names the volumes that ray crosses as well as the surface it hits.
            var request = picker.Request(surface: true, x: x, y: y);
            var pending = $"[world.view.pick: instance={instance} request={request} pending]";

            if (session is null) {
                return new CommandResult(Output: pending);
            }

            // The answer needs a rendered frame, not a simulation tick, so the call that asked holds until the frame
            // lands, a paused World included. The hold is bounded by the call's deadline, or by a fixed one in a
            // session that has none (a piped script), so a view that never renders cannot stall later commands.
            var bounded = (session.AnswerDeadline is null);
            SdfPickResult? answer = null;

            if (bounded) {
                session.AnswerDeadline = new TextAnswerDeadline(budget: UnboundedPickWait, clock: TimeProvider.System);
            }
            session.HoldWhile(
                hold: () => {
                    // The picker keeps this request's answer apart from the hover's result until it is taken here.
                    answer ??= picker.TakeAnswer(request: request);

                    return ((answer is null) && (picker.RequestIdentity == request) && picker.Awaiting);
                },
                released: deadlinePassed => {
                    answer ??= picker.TakeAnswer(request: request);
                    if (answer is { } landed) {
                        return new CommandResult(Output: Answer(instance: instance, result: landed));
                    }
                    if (picker.RequestIdentity == request) { picker.Clear(); }

                    return CommandResult.Error(output: $"[world.view.pick: instance={instance} request={request} unanswered{(deadlinePassed ? $" before this call's answer was due; {(picker.Attached ? "the view rendered no frame in time" : "the view is not rendering")}" : "; the request was superseded or the view changed")}]");
                });
            if (bounded) {
                session.AnswerDeadline = null;
            }

            return new CommandResult(Output: pending);
        }
        if (picker.Result is not { } result) {
            return new CommandResult(Output: $"[world.view.pick: instance={instance} pending]");
        }

        return new CommandResult(Output: Answer(instance: instance, result: result));
    }
}
