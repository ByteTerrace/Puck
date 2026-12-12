using System.Globalization;
using System.Numerics;
using System.Text;
using Puck.Commands;
using Puck.Hosting;
using Puck.Maths;
using Puck.World.Client;
using Puck.World.Protocol;

namespace Puck.World;

/// <summary>
/// The window-composition verb surface — the LIVE session override <c>view.override</c> (composition authority that
/// changes what every seat sees), the presentation-only shape isolation <c>view.isolate</c>, plus the pipe-assertable <c>world.view.state</c>, <c>world.view.pointer</c> and
/// <c>world.view.panes</c> reads.
/// The durable views-section rows are authored through the general <see cref="WorldRowCommandModule"/> —
/// <c>world.row.set views.seatRig &lt;json&gt;</c> for the keyless row, and
/// <c>world.row.set</c>/<c>world.row.remove views.layouts ...</c> for the keyed one. Control FEEL is not a views row
/// at all: it is per-seat, authored at <c>world.row.set playerDefaults.seatLook</c>. A SEPARATE module from
/// <see cref="WorldMutationCommandModule"/> to keep every class under its analyzer ceilings. <c>view.override</c>
/// routes <see cref="CommandRouting.Simulation"/> so the stdin barrier serializes a following
/// <c>world.view.state</c> read-after-write. Seat-camera state is authoritative control composition and is exposed
/// by <see cref="WorldSeatCameraCommandModule"/> in every executable shape.
/// </summary>
/// <remarks><c>view.override</c> reaches <see cref="WorldCapability.Control"/> over
/// <see cref="GrantSubject.Composition"/>, but Console can never be denied there by any reachable sequence: the
/// <c>world.grant</c>/<c>world.revoke</c> grammar has no token for the composition subject, so the seeded row can be
/// listed by <c>world.grants</c> but never revoked — and Console additionally holds
/// <see cref="WorldCapability.Control"/> over <see cref="GrantSubject.All"/>, which the check short-circuits on. Treat
/// the composition check as real for a principal that could hold it and inert for Console until the grammar can name
/// the subject.
/// <para><c>world.view.state</c> carries no principal — it is a direct read of live presentation state.</para>
/// <para>Core-registered for command-vocabulary parity: shipped worlds commit <c>view.override</c> on wheel rings,
/// and a boot shape that does not register the verb name refuses the document at vocabulary composition.
/// <see cref="IServerLink"/> and <see cref="WorldViewComposer"/> are core, so <c>view.override</c> and
/// <c>world.view.state</c> function headless; <see cref="WorldCursorFeed"/> is presentation-only, so it is optional
/// (default <see langword="null"/>) and <c>world.view.pointer</c> refuses by name when it is absent, as
/// <c>world.view.panes</c> does without the GPU presentation's <see cref="WorldViewGraphHost"/>.</para></remarks>
internal sealed partial class WorldViewCommandModule(IServerLink link, WorldViewComposer composer, WorldClient client, WorldCompositionState composition, WorldCreationInstances stamps, WorldCursorFeed? cursorFeed = null, WorldRenderProbe? renderProbe = null, WorldViewGraphHost? graphs = null, WorldSeatMotionTrace? motionTrace = null, WorldDiagnostics? diagnostics = null, WorldSeatViewports? viewports = null, WorldPresentationProbe? presentationProbe = null) : ICommandModule {
    private static readonly CommandForms WorldViewPanesForms = CommandForms.Of(verb: "world.view.panes", "[<x> <y>]");
    private static readonly CommandForms FrameForms = CommandForms.Of(verb: "view.frame", "<placement> on|off");
    // The local presentation's document holds what its whole reader reads, so whether a placement exists and how many
    // the presentation holds answer only the host Console; any other principal is answered the same whatever the
    // document holds, since a seat must learn nothing of a placement its disclosure withholds.
    private CommandResult SetFrame(CommandContext context, WireArgs args) {
        if (args.Count != 2 || !(args.Is(1, "on") || args.Is(1, "off"))) { return FrameForms.Refuse(args: in args); }
        var id = args[0].ToString();
        var console = (context.Principal == Principal.Console);

        if (console && (WorldDefinitionRows.FindPlacement(client.Definition.Placements, id) is null)) {
            return CommandResult.Error(output: $"[view.frame: unknown placement '{id}']");
        }
        client.PresentationFrames.Set(id, args.Is(1, "on"));
        if (!console) {
            return new CommandResult(Output: $"[view.frame: {id} {args[1].ToString()}]");
        }
        var shown = client.PresentationDefinition;
        return new CommandResult(Output: $"[view.frame: {id} {args[1].ToString()} placements={shown.Placements.Count}/{client.Definition.Placements.Count} screens={shown.Screens.Count}/{client.Definition.Screens.Count}]");
    }
    private static readonly CommandForms ViewOverrideForms = CommandForms.Of(verb: "view.override", "camera|layout <name|auto|toggle|next>", "camera pose|look|orbit|turn|swing|move|fov <numbers>");
    // The plan-wide clear-to-absent tokens for a live override: 'auto' (and '-') clear it back to the composer's own
    // selection; any other token is the forced name.
    private static string? ClearOrName(string token) =>
        ((string.Equals(
            a: token,
            b: "auto",
            comparisonType: StringComparison.OrdinalIgnoreCase
        ) || string.Equals(
            a: token,
            b: "-",
            comparisonType: StringComparison.Ordinal
        ))
            ? null
            : token
        );
    // A layout cycle ('toggle' or 'next') over the authored layouts the last composition saw, refused by name when there
    // are none rather than clearing the override.
    private CommandResult Cycle(CommandContext context, string? name, string token) => ((name is null)
        ? CommandResult.Error(output: $"[view.override: layout {token} has no authored views.layouts row to select]")
        : Submit(
            composition: new WorldComposition.SetActiveLayout(Name: name),
            context: context
        ));
    private static string NamesOf(IEnumerable<string> names) => ((string.Join(separator: ", ", values: names) is { Length: > 0 } joined)
        ? joined
        : "(none)");
    // Submits an override and settles from the authority's verdict: accepted echoes the applied override, denied returns
    // an error naming why.
    private CommandResult Submit(CommandContext context, WorldComposition composition) => link.SubmitSynchronous(
        onAccepted: () => new CommandResult(Output: composition switch {
            WorldComposition.SetActiveLayout layout => $"[view.override: layout {(layout.Name ?? "auto")}]",
            WorldComposition.SelectCamera camera => $"[view.override: camera {(camera.Name ?? "auto")}]",
            WorldComposition.SetOperatorCamera free => $"[view.override: camera operator {free.Pose}]",
            _ => throw new ArgumentOutOfRangeException(paramName: nameof(composition)),
        }),
        payload: new WorldSubmissionPayload.Composition(Value: composition),
        principal: context.Principal,
        verb: "view.override"
    );
    private CommandResult DescribePointer() {
        if (cursorFeed is not { } feed) {
            return CommandResult.Error(output: "[world.view.pointer: requires a GPU presentation]");
        }

        var status = feed.Status;
        var region = status.Viewport;
        // frame=/local= exist only once a view resolved and the client→frame mapping ran — before that (no
        // position yet, or no view this frame) printing them would pass raw client pixels off under the frame
        // label, and read-backs get believed. Omitted rather than zero-filled: an absent token cannot be mistaken
        // for a measured one.
        var mapped = ((status.Reason is "no-position" or "no-view")
            ? string.Empty
            : string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $" frame={status.Frame.X:0.#},{status.Frame.Y:0.#} local={status.Local.X:0.###},{status.Local.Y:0.###}"
            )
        );

        return new CommandResult(Output: string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"[world.view.pointer: player={PlayerRoster.DisplayNumber(slot: status.Slot)} position={status.Position.X:0.#},{status.Position.Y:0.#}{mapped} viewport={region.X:0.##},{region.Y:0.##},{region.Width:0.##},{region.Height:0.##} visible={status.Visible.ToString().ToLowerInvariant()} reason={status.Reason} buttons={status.Buttons} hover={((status.Hover.Length > 0)
            ? status.Hover
            : "none")} syscount={status.SystemReleaseCount}]"
        ));
    }
    // A walk's step as the echo prints it: the source by kind and name, and the pixel the hit maps to, or off-source.
    private static string DescribeStep(RenderGraphHitStep step) => string.Create(
        provider: CultureInfo.InvariantCulture,
        handler: $"{((step.Mapping.Source.Kind == SourceHandleKind.Producer) ? "producer" : "instance")}:{step.Mapping.Source.Name} {(step.Hit.IsOnSource ? $"pixel {step.Hit.PixelX},{step.Hit.PixelY}" : "off-source")}"
    );
    // A published pane's position in drawing order, found by reference; -1 when it is no longer published.
    private static int IndexOf(IReadOnlyList<SourceMapping> panes, SourceMapping pane) {
        for (var index = 0; (index < panes.Count); index++) {
            if (ReferenceEquals(
                objA: panes[index],
                objB: pane
            )) {
                return index;
            }
        }

        return -1;
    }
    // Lists the panes the render graph's root last published, in drawing order, and, given a display point, what the
    // presentation picker and the hit walk through the live instance set answer there, then the pane the pointer hovers.
    private CommandResult DescribePanes(WireArgs args) {
        if (graphs is not { } host) {
            return CommandResult.Error(output: "[world.view.panes: requires a GPU presentation — a headless boot publishes no panes]");
        }
        if (args.Count is not (0 or 2)) {
            return WorldViewPanesForms.Refuse();
        }

        var builder = new StringBuilder(value: "[world.view.panes: ");

        _ = builder.Append(
            provider: CultureInfo.InvariantCulture,
            handler: $"display {host.DisplayWidth}x{host.DisplayHeight} panes={host.Panes.Count}"
        );

        // The lone whole-display view is no pane but is the view a bare world.view.pick addresses, so it is named here.
        if (host.DisplayView is { } display) {
            _ = builder.Append(
                provider: CultureInfo.InvariantCulture,
                handler: $" | view {display.Describe()}"
            );
        }

        for (var index = 0; (index < host.Panes.Count); index++) {
            _ = builder.Append(
                provider: CultureInfo.InvariantCulture,
                handler: $" | pane{index} {host.Panes[index].Describe()}"
            );
        }

        if (args.Count == 2) {
            if (
                !float.TryParse(
                    provider: CultureInfo.InvariantCulture,
                    result: out var x,
                    s: args[0].ToString(),
                    style: NumberStyles.Float
                ) ||
                !float.TryParse(
                    provider: CultureInfo.InvariantCulture,
                    result: out var y,
                    s: args[1].ToString(),
                    style: NumberStyles.Float
                ) ||
                !float.IsFinite(f: x) ||
                !float.IsFinite(f: y)
            ) {
                return WorldViewPanesForms.Refuse();
            }

            var picked = (host.Picker.TryPick(
                pick: out var pick,
                point: new Vector2(
                    x: x,
                    y: y
                )
            )
                ? string.Create(
                    provider: CultureInfo.InvariantCulture,
                    handler: $"{((pick.Source.Kind == SourceHandleKind.Producer) ? "producer" : "instance")}:{pick.Source.Name} pixel {pick.Hit.PixelX},{pick.Hit.PixelY}"
                )
                : "none");
            var walk = host.Walk(point: FixedVector2.FromVector2(value: new Vector2(
                x: x,
                y: y
            )));
            var ended = ((walk is null)
                ? "no-runtime"
                : string.Create(
                    provider: CultureInfo.InvariantCulture,
                    handler: $"{walk.End} steps={walk.Steps.Count}{((walk.Instance >= 0) ? $" in {host.InstanceName(index: walk.Instance)}" : string.Empty)}{((walk.Steps.Count > 0) ? $" last {DescribeStep(step: walk.Steps[^1])}" : string.Empty)}{((walk.Surface is { } surface) ? $" surface {VectorText.Compact(decimals: 2, value: surface.ToVector3())}" : string.Empty)}"
                ));

            _ = builder.Append(
                provider: CultureInfo.InvariantCulture,
                handler: $" | at {x:0.###},{y:0.###} pick={picked} walk={ended}"
            );
        }

        // The pane the pointer hovers, as the cursor feed last asked the picker; the overlay outlines it.
        var hovered = ((host.HoveredPane is { } pane)
            ? string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $"pane{IndexOf(panes: host.Panes, pane: pane)} {((host.HoveredPick.Source.Kind == SourceHandleKind.Producer) ? "producer" : "instance")}:{host.HoveredPick.Source.Name} pixel {host.HoveredPick.Hit.PixelX},{host.HoveredPick.Hit.PixelY}"
            )
            : "none");

        _ = builder.Append(value: " | hovered=").Append(value: hovered);

        return new CommandResult(Output: builder.Append(value: ']').ToString());
    }
    private string DescribeState() {
        var builder = new StringBuilder(value: "[world.view.state: ");

        _ = builder.Append(
            provider: CultureInfo.InvariantCulture,
            handler: $"active={composer.ActiveLayoutName} selection={composer.SelectionReason} transition={composer.TransitionProgress.ToString(
                format: "0.###",
                provider: CultureInfo.InvariantCulture
            )} slots={composer.Slots.Count}"
        );

        for (var index = 0; (index < composer.Slots.Count); index++) {
            var slot = composer.Slots[index];
            var occupant = ((slot.Instance is { } instance)
                ? (((renderProbe?.Root?.Runtime is { } runtime) && (runtime.Instances.IndexOf(name: instance) < 0))
                    ? $"instance:{instance}:missing"
                    : $"instance:{instance}")
                : ((slot.Camera is { } camera)
                    ? $"cam:{camera}"
                    : $"seat{slot.SeatOrder}"
            ));

            _ = builder.Append(
                provider: CultureInfo.InvariantCulture,
                handler: $" slot{index}={slot.Region.X.ToString(
                    format: "0.##",
                    provider: CultureInfo.InvariantCulture
                )},{slot.Region.Y.ToString(
                    format: "0.##",
                    provider: CultureInfo.InvariantCulture
                )},{slot.Region.Width.ToString(
                    format: "0.##",
                    provider: CultureInfo.InvariantCulture
                )},{slot.Region.Height.ToString(
                    format: "0.##",
                    provider: CultureInfo.InvariantCulture
                )}:{occupant}"
            );
        }

        if (composition.OperatorCamera is { } free) {
            _ = builder.Append(value: $" camera=operator {free}");
        } else if (composition.SelectedCamera is { } selected) {
            _ = builder.Append(value: $" camera={selected}");
        }

        return builder.Append(value: ']').ToString();
    }

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "view.override",
            description: $"LIVE composition override, keyed by which slot kind it forces: {ViewOverrideForms.Spelling}. 'layout' forces the active window layout for every seat; 'camera' resolves every camera-bearing slot to one camera for every seat (the twin of a layout slot's own camera). 'auto' (or '-') clears the override back to the composer's own selection; 'layout toggle' and 'layout next' cycle the authored layouts. A BOUND dispatch (a wheel sector or chord row, which carries no tokens) selects the LAYOUT override by its constant Axis1D value: -1 toggles, -2 selects the next, n selects the nth authored views.layouts row (document order, 1-based), and any other value clears to auto. Echoes what it submitted ([view.override: layout <name|auto>] or [view.override: camera <name|auto>]) and refuses by name, submitting nothing, a layout or camera the live document does not author, an ordinal past its layouts, and a cycle with no authored layout. Gated Control over composition; a denial prints loudly on stderr and changes nothing. THE OPERATOR CAMERA aims the view independent of any seat's look sensitivity: view.override camera pose <x> <y> <z> <yaw> <pitch> [<fov>] sets an absolute eye and heading; look <x> <y> <z> <tx> <ty> <tz> [<fov>] sets an eye facing a world point; orbit <tx> <ty> <tz> <distance> <yaw> <pitch> [<fov>] places the eye <distance> m behind a point along that heading; turn <dYaw> <dPitch> turns in place, swing <dYaw> <dPitch> [<dDistance>] circles the pivot (the point <distance> m ahead of the eye, the look-at target for look and orbit), move <dRight> <dUp> <dForward> shifts along the camera's own axes, and fov <degrees> sets the lens, all by delta against the pose already set (refused when none is). Angles are degrees (yaw 0 faces -Z and positive turns left, so yaw 180 faces +Z; pitch positive looks up, limited to 89), distances metres, fov 1..170 (default 60). The pose replaces every slot's view, seat slots included, whatever the layout; 'camera <name>' or 'camera auto' restores the layout's own views. Every form echoes [view.override: camera operator eye=(..) yaw= pitch= fov= distance= forward=(..) pivot=(..)], the absolute pose it set, and world.view.state echoes it back as camera=operator <pose>. Session presentation only, never the document, and it works headless.",
            forms: ViewOverrideForms,
            routing: CommandRouting.Simulation,
            valueKind: CommandValueKind.Axis1D,
            handler: (context, args) => {
                if (
                    (context.Origin == CommandOrigin.Binding) &&
                    (args.Count == 0)
                ) {
                    var ordinal = ((int)MathF.Round(x: context.Value.AsAxis1D));

                    return (ordinal switch {
                        -1 => Cycle(context: context, name: composer.NextAuthoredLayoutName(), token: "toggle"),
                        -2 => Cycle(context: context, name: composer.NextAuthoredLayoutName(), token: "next"),
                        >= 1 => ((composer.AuthoredLayoutName(ordinal: ordinal) is { } layoutName)
                            ? Submit(context: context, composition: new WorldComposition.SetActiveLayout(Name: layoutName))
                            : CommandResult.Error(output: $"[view.override: no authored layout at ordinal {ordinal}]")),
                        _ => Submit(context: context, composition: new WorldComposition.SetActiveLayout(Name: null)),
                    });
                }
                if ((args.Count == 1) && string.Equals(a: args[0].ToString(), b: "toggle", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                    return Cycle(
                        context: context,
                        name: composer.NextAuthoredLayoutName(),
                        token: "toggle"
                    );
                }
                if (
                    (args.Count > 2) &&
                    string.Equals(a: args[0].ToString(), b: "camera", comparisonType: StringComparison.OrdinalIgnoreCase)
                ) {
                    return OperatorCamera(
                        args: args,
                        context: context
                    );
                }
                if (args.Count != 2) {
                    return ViewOverrideForms.Refuse(args: in args);
                }

                var target = args[0].ToString();
                var token = args[1].ToString();

                if (string.Equals(a: target, b: "layout", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                    if (string.Equals(a: token, b: "toggle", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                        return Cycle(context: context, name: composer.NextAuthoredLayoutName(), token: "toggle");
                    }
                    if (string.Equals(a: token, b: "next", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                        return Cycle(context: context, name: composer.NextAuthoredLayoutName(), token: "next");
                    }

                    var layouts = client.Definition.Views.Layouts;

                    return (((ClearOrName(token: token) is { } layout) && !layouts.Any(predicate: candidate => string.Equals(a: candidate.Name, b: layout, comparisonType: StringComparison.Ordinal)))
                        ? CommandResult.Error(output: $"[view.override: no views.layouts row named '{layout}' — layouts: {NamesOf(names: layouts.Select(selector: static candidate => candidate.Name))}]")
                        : Submit(context: context, composition: new WorldComposition.SetActiveLayout(Name: ClearOrName(token: token))));
                }
                if (string.Equals(a: target, b: "camera", comparisonType: StringComparison.OrdinalIgnoreCase)) {
                    var cameras = client.Definition.Cameras;

                    return (((ClearOrName(token: token) is { } camera) && !cameras.Any(predicate: candidate => string.Equals(a: candidate.Name, b: camera, comparisonType: StringComparison.Ordinal)))
                        ? CommandResult.Error(output: $"[view.override: no camera named '{camera}' — cameras: {NamesOf(names: cameras.Select(selector: static candidate => candidate.Name))}]")
                        : Submit(context: context, composition: new WorldComposition.SelectCamera(Name: ClearOrName(token: token))));
                }

                return CommandResult.Error(output: $"[view.override: unknown target '{target}' — camera|layout]");
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "view.frame", description: $"Show or hide a placement subtree in the local presentation. {FrameForms.Spelling}.",
            forms: FrameForms, handler: (context, args) => SetFrame(context: context, args: args), routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone, bindability: CommandBindability.Bindable,
            name: "view.isolate",
            description: $"LIVE shape isolation, for inspecting part of a creation alone: {ViewIsolateForms.Spelling}. Naming shapes keeps the named shapes of that prototype and every shape parented beneath them, transitively, wherever the prototype renders in the boot world (its body stamps and its animated, attached and static placements), and hides every other shape of it from rendering: a hidden shape emits nothing into the frame's program, so it bakes into no mesh and casts no shadow, and the paints and volumes parented to it, the prototype's mesh and its text go with it. A hidden shape's transform still packs, so a hidden parent still poses and animates the shapes beneath it (swings, effectors, gait). A name ending in * keeps every shape whose name starts with what precedes it (thigh-*). view.isolate toggle <prototype> <shape-name>... turns isolation off when that exact selection is already live and sets it otherwise, so one bound key flips between the named shapes alone and the whole creation. view.isolate off restores every shape; view.isolate alone echoes the live isolation. Echoes [view.isolate: <prototype> kept=<n> hidden=<n> names=<names>] or [view.isolate: off]; refuses by name, changing nothing, a prototype the live document does not author and a name that matches none of its shapes. One isolation at a time, replacing the last. Session presentation only: no document field, no simulation effect, nothing a replay hashes; it rebuilds the program, and the changed groups bake (or load) their own meshes. Headless it records the isolation and echoes it, with nothing to draw.",
            forms: ViewIsolateForms,
            handler: (context, args) => Isolate(args: args),
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Host,
            bindability: CommandBindability.Unbindable,
            name: "world.view.trace",
            description: $"Observes final composed presentation inputs over a finite inclusive tick interval: {WorldViewTraceForms.Spelling}. begin <firstTick> <lastTick> arms absolute ticks; begin now <seconds> arms from the tick the world is at for a duration, the form for a recording in free-running play. The document (puck.presentation.trace.v1, from --json or write <path>, which publishes it atomically) reports exact tick coverage, duplicates and ordering, clock/interpolation bits, public camera/program/transform signatures, render extent and lighting policy, and per observed tick the seconds since arming and the composed camera of the seat (player <n>, default 1): eye, forward, up, target, vertical field of view in radians, first or third view, source seat/framing/override and the framing or named camera. mark [<label>] flags the next observed tick as a key. status reads whether it is armed, the ticks observed and the frames offered against the window. A tick is observed by the first frame presenting it, so a frame slower than the tick leaves that tick missing. Timing excludes ticks before measureFirstTick. It compares presentation inputs, never pixels or private motion continuations; a headless World captures no frames. The observer is absent outside an armed interval; capture.start arms it over its recording and writes <video>.camera.json.",
            forms: WorldViewTraceForms,
            handler: (_, args) => Trace(args: args),
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.view.motion",
            description: $"Echoes how evenly a seat's presentation moves from frame to frame: {WorldViewMotionForms.Spelling}. [frames] reads the last frames (default 120, at most 240) the presenter framed the traced seat in: the frame interval, how far the presented body and the camera's eye moved each frame (mean, spread, stalls under a fifth of the mean and jumps over twice it) and the range of the interpolation fraction its world presented by, naming the worlds that presented it. Hold a movement key while it records: an even walk reads a small spread with no stalls or jumps, and judder the frame rate does not show reads as stalls and jumps. world.view.motion seat <n> traces seat n (1-based) and forgets what was held; world.view.motion reset forgets it. Presentation only; a headless world frames no seat and holds none. A query (always echoes).",
            forms: WorldViewMotionForms,
            handler: (_, args) => Motion(args: args),
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.view.state",
            description: "Echoes the live window composition: world.view.state — the active layout name, selection reason (override|authored|builtin), transition progress, and each slot's rect + occupant (seat<order> | cam:<name> | instance:<name>, appended :missing when an instance slot names a views.graphs row the render graph does not run). A query (always echoes) — the pipe-assertable composition read.",
            handler: (context, args) => ((CommandResult.RequireNoArguments(
                args: args,
                verb: "world.view.state"
            ) is { } refusal)
            ? refusal
            : new CommandResult(Output: DescribeState())),
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.view.pointer",
            description: $"Echoes the drawn cursor's last composed frame: {WorldViewPointerForms.Spelling} — optional finite coordinates inside the client extent override only the presentation cursor (host Console only); clear restores the real pointer feed. With no arguments it echoes the seat the pointer rides (1-based; the keyboard's seat, the one WorldPointerSink resolves the mouse onto), the cursor position in CLIENT pixels (position=), the same position mapped into the fixed FRAME extent the overlay draws in (frame= — the two diverge when the OS window is resized; WorldCursorFeed.Decide owns the mapping) and normalized within the seat's viewport (local=), the viewport rect, the visibility verdict (visible | no-position | no-view | outside-viewport | orbit-drag — WorldCursorFeed's one visibility rule), the held pointer buttons (buttons=, L/R/M in that order or '-' — the live store state, so an injected press is assertable before anything acts on it), the live hover target (hover=none, the hovered HUD panel, a demanded GPU placement/body identity, or the display pane), and the seat's SYSTEM-RELEASE generation (syscount= — WorldPointer.SystemReleaseCount: how many times the store has force-cleared this seat's held buttons without a genuine release event; an edge-deriving consumer compares this against the value it captured at press time to tell a synthetic release from a real one). A query (always echoes) — the pipe-assertable pointer read, the world.view.camera sibling: live per-seat presentation state nothing else can echo.",
            forms: WorldViewPointerForms,
            handler: (context, args) => Pointer(args: args, context: context),
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.view.pick",
            description: $"Requests or reads a presentation-only GPU pixel pick: {WorldViewPickForms.Spelling} — the view is the rendered instance world.view.panes names (view or pane<i> source), and defaults to the presented world view, the first seat's (what primary names), so world.view.pick <x> <y> asks what is under a pixel of the view on screen; normalized coordinates in [0,1) request one visibility pixel and hold the call until a rendered frame answers it (a paused World still renders) or the call's answer deadline passes; omitting them echoes pending or the last completed geometry kind, source ordinal, material, host placement or body, and the winning shape's transform slot. world.view.pick <view-or-instance> finding <id> resolves primary to the first seat's rendered instance (world before presentation) and returns a retained diagnostic finding even while its view is off; run world.debug-view report first to populate findings. The record carries its snapshot, provenance, predicate, measurements and budget. The asynchronous readback belongs to the captured frame's identity table and never sends simulation input.",
            forms: WorldViewPickForms,
            handler: (context, args) => Pick(context, args: args, session: context.TextSession),
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.view.panes",
            description: $"Echoes the panes the render graph's root last published, in drawing order (the world's shown views, then the views.graphs panes): {WorldViewPanesForms.Spelling} — the display extent, the lone whole-display view when one covers the display (view <instance>..., the view a bare world.view.pick addresses; it is no pane), and, per pane, its SourceMapping (the source by its instance handle, the pane's normalized rect, the source extent the instance last rendered at, the crop, layout, fit, any warp and the destination). Given a display point in display pixels from the top-left corner, it also echoes what the presentation picker answers there (pick=<kind>:<instance> pixel <x>,<y>, or none off every source) and how the hit walk through the live instance set ends (walk=<end> steps=<n>, the instance whose world it ended in, and last <kind>:<source> pixel <x>,<y>, or off-source, for its last hit: a pane, or a screen standing in a view's world, whose mapping world.screens prints, then, when the walk ends in a session's world, surface <x>,<y>,<z>: where its last ray meets the destination's static placements, in the destination's space, so a pick through a portal names the point it lands on). It ends with the pane the pointer hovers, as the drawn cursor's feed last asked the same picker for the pointer's display point each frame (hovered=pane<i> <kind>:<instance> pixel <x>,<y>, which the overlay outlines in the accent hue, or none: no pointer on the window, a steering drag, a hidden cursor policy, a letterbox bar, or no published pane beneath). The pipeline pane pointer maps through the same published mapping. A query (always echoes); refused by name in a boot with no GPU presentation.",
            forms: WorldViewPanesForms,
            handler: (context, args) => DescribePanes(args: args),
            routing: CommandRouting.Immediate
        );
    }
}
