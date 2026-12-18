using System.Globalization;
using System.Text;
using Puck.Commands;
using Puck.Maths;
using Puck.World.Protocol;
using Puck.Assets.Qr;
using Puck.World.Server;
using Puck.World.Machines;

namespace Puck.World;

/// <summary>
/// The diegetic screens' console surface — the wire verbs that insert content, detach displays, and inspect machines
/// behind the world's screens. Named <c>screen.insert</c> submits the provider's content operation;
/// <c>screen.eject</c> detaches the display through <see cref="WorldMutation.UpsertScreen"/>. Both use the ordered domain;
/// <c>screen.source &lt;index&gt; &lt;kind&gt; [args…]</c> stays genuinely presentation, calling
/// <see cref="WorldScreenBinder"/> directly (never a machine, never tape-covered).
/// <c>screen.state</c>/<c>screen.peek</c>/<c>screen.camera</c>/<c>world.machines</c> are read-only queries that make the
/// live state pipe-assertable. <c>world.screens</c> lists the declared screens and <c>world.view-refresh</c> sets the
/// views' cadence (<c>ScreenCommandModule.Listing.cs</c>); this module is core, so every boot shape answers both. The
/// world speaks the engine-neutral machine vocabulary.
/// </summary>
/// <summary>One diegetic screen's live state for the <c>screen.state</c> verb — whether a machine is assigned, the engine
/// that hosts it, the current source handle (nonzero = bound this frame), the stepped-frame count, and the boot fault (a
/// declared machine whose content file was missing, a webcam that would not open, a captured window not found), if any:
/// the machine host's half beside the screen binder's (<see cref="WorldScreenBinder.TryPresentedState"/>).</summary>
/// <param name="Assigned">Whether a machine is booted on the screen.</param>
/// <param name="Engine">The screen-machine engine id hosting the machine (meaningful only when <paramref name="Assigned"/>).</param>
/// <param name="Handle">The current source image-view handle (0 = unbound, dark glass).</param>
/// <param name="FramesStepped">How many frames the machine has stepped since it booted.</param>
/// <param name="PendingSteps">Accepted queued-machine steps not yet completed; zero for synchronous machines.</param>
/// <param name="MaximumPendingSteps">The queued machine's finite pending-segment capacity; zero for synchronous
/// machines.</param>
/// <param name="BackpressureEvents">How many queued submissions waited for capacity since the current content was
/// loaded; zero for synchronous machines.</param>
/// <param name="Fault">A slot's live fault (a missing content file, no camera device, a window not found), or <see langword="null"/>.</param>
/// <param name="Cartridge">The cartridge document the machine's content was compiled from, or <see langword="null"/>
/// for content booted as read.</param>
/// <param name="Content">The content path the machine mounted, or <see langword="null"/> when it runs with no cartridge
/// or no machine is assigned.</param>
public readonly record struct WorldScreenState(bool Assigned, string? Engine, nint Handle, long FramesStepped,
    long PendingSteps, int MaximumPendingSteps, long BackpressureEvents, string? Fault, WorldMachineCartridge? Cartridge = null,
    string? Content = null);
internal sealed partial class ScreenCommandModule(WorldScreenBinder binder, WorldServer server, IServerLink link, WorldDeferredVerbEchoes echoes, WorldMachineCatalog machines, WorldBootInputs boot) : ICommandModule {
    private const string CameraSourceForm = "<index> camera [color|infrared] [seat N]";
    private const string IndexForm = "<index>";
    private const string PeekForm = "<index> <addr>";
    private const string SourceForm = "<index> <kind> [args…]";
    private const string ViewRefreshForm = "[1..8]";
    private readonly WorldScreenBinder m_binder = binder;
    private readonly WorldEngagement m_engagement = server.Engagement;
    private readonly WorldServer m_server = server;

    // A screen's state: the machine host's half (the boot authority's machines, read in the control phase) beside the
    // binder's (the bound image and the source's fault).
    private WorldScreenState? StateOf(int index) {
        if (!m_binder.TryPresentedState(fault: out var fault, handle: out var handle, index: index)) {
            return null;
        }

        return ((m_server.Machines.State(index: index) is { Assigned: true } machine)
            ? new WorldScreenState(
                Assigned: true,
                BackpressureEvents: machine.BackpressureEvents,
                Cartridge: machine.Cartridge,
                Content: machine.Content,
                Engine: machine.Engine,
                Fault: machine.Fault,
                FramesStepped: machine.FramesStepped,
                Handle: handle,
                MaximumPendingSteps: machine.MaximumPendingSteps,
                PendingSteps: machine.PendingSteps
            )
            : new WorldScreenState(
                Assigned: false,
                BackpressureEvents: 0,
                Engine: null,
                Fault: fault,
                FramesStepped: 0,
                Handle: handle,
                MaximumPendingSteps: 0,
                PendingSteps: 0
            ));
    }
    private readonly IServerLink m_link = link;
    private static readonly CommandForms ScreenEjectForms = CommandForms.Of(verb: "screen.eject", IndexForm);
    private static readonly CommandForms ScreenInsertForms = CommandForms.Of(verb: "screen.insert", "<index> <contentPath>");
    private static readonly CommandForms ScreenPeekForms = CommandForms.Of(verb: "screen.peek", PeekForm);
    private static readonly CommandForms ScreenSourceForms = CommandForms.Of(verb: "screen.source", CameraSourceForm, SourceForm);
    private static readonly CommandForms ScreenStateForms = CommandForms.Of(verb: "screen.state", IndexForm);

    // The Control check over a screen subject, under whichever identity this dispatch's ingress door stamped.
    private bool AllowsControl(Principal principal, int index) =>
        m_server.Grants.Allows(
            principal: principal,
            capability: WorldCapability.Control,
            subject: GrantSubject.Screen(index: index)
        );
    private CommandResult CameraHandler(CommandContext context, WireArgs args) {
        if (CommandResult.RequireNoArguments(
            args: args,
            verb: "screen.camera"
        ) is { } refusal) {
            return refusal;
        }

        return ((m_binder.DescribeCamera() is { } description)
            ? new CommandResult(Output: $"[screen.camera: {description}]")
            : CommandResult.Error(output: "[screen.camera: no camera feed (bind a camera screen first)]")
        );
    }
    private IEnumerable<CommandDefinition> Commands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "screen.insert",
            description: $"Inserts content into the named machine displayed by a screen: {ScreenInsertForms.Spelling}. Uses the current generation and provider content.insert operation, requiring Control over the screen and machine; the content path must name a file directly in one of the machine's contentFolders, and anything else is refused by name. The machine retains its authored configuration. A screen showing no declared machine mounts nothing and refuses the insert by name.",
            forms: ScreenInsertForms,
            handler: InsertHandler
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "screen.source",
            forms: ScreenSourceForms,
            description: "Binds a declared screen's live PRESENTATION source, absorbing the five former per-kind verbs into one: " + ScreenSourceForms.Spelling + " — <kind> is camera | capture | desktop | probe | qr | view | row, each carrying its own former arg grammar unchanged: camera [color|infrared] [seat N] (a camera is an input device seated like a pad — <seat> (1-based, default 1) names which seat's camera device to show, never hardware directly; one shared feed per (seat, sensor); concurrent color and infrared are used only when the seat's device proves both streams live; default color); probe <probeId> (a declared probe whose kind writes a texture output); capture <windowTitle...> (a case-insensitive substring match, may contain spaces); desktop [monitorIndex] (0-based, default 0 = primary); qr [payload] [ecLevel] [quietZoneModules] (payload a single token; ecLevel one of L|M|Q|H, default M; quietZoneModules default 4 — NO payload echoes the current authoring instead of changing it); view <cameraName> (the jumbotron recursion — one offscreen camera render, budgeted round-robin); row (drops the live bind and shows the source the screen's row authors again, re-binding a row's own camera view; an error when the screen already shows its row's source). Changes the presentation binding. A named machine keeps its identity and continues running when the screen changes source. Errors on an undeclared screen, an unresolved kind, or the kind's own refusal; an unassigned seat or an incompatible sensor is NOT a refusal — the bind succeeds and the fault surfaces through screen.state/screen.camera instead.",
            handler: SourceHandler,
            ackOnly: true
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "screen.eject",
            description: "Ejects a screen's live source, live: " + ScreenEjectForms.Spelling + ". A named machine display removes only the screen source through a WorldMutation.UpsertScreen submission and keeps its producer alive, while a presentation source ejects directly through the binder.",
            forms: ScreenEjectForms,
            handler: EjectHandler
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.machines",
            description: "Echoes the registered screen-machine engines and cartridge forge compilers: world.machines. A query (always echoes).",
            handler: MachinesHandler
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "screen.links",
            description: "Echoes every live cable link: screen.links — each link's name, member screens, and live (transfers=…) or dormant (with the reason) state. A query (always echoes, even under wire.ack quiet).",
            handler: LinksHandler
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "screen.camera",
            description: "Echoes every known camera device: screen.camera — one section per device, its roster token (camera<N>, world.devices' own vocabulary), name, sensors, live tier (gpu | cpu | opening | unopened), and the seat it is currently assigned to (or 'unassigned'); a device with a live sensor feed additionally reports that sensor's negotiated extent, native transport subtype/rate, each device-supported control's current value/mode and range (with auto capability), the currently-resolved seat's authored value, and the authored vendor-extension rows read back raw. Controls are per DEVICE: whichever seat resolves to a device supplies its desired control state (the first controls-bearing camera row for that seat wins; an UpsertScreen mutation moves it live). A query (always echoes, even under wire.ack quiet). Errors when no camera device has ever been enumerated.",
            handler: CameraHandler
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "screen.state",
            description: "Echoes a screen's live machine state: " + ScreenStateForms.Spelling + " — assigned/empty, the hosting engine id, bound/unbound (a nonzero source handle this frame), the stepped-frame count, the engaged players, and for content compiled from a cartridge document cartridge <path> hash <source hash> rom <rom hash>. A query (always echoes, even under wire.ack quiet) — the pipe-assertable machine state.",
            forms: ScreenStateForms,
            handler: StateHandler
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "screen.peek",
            description: "Reads one memory byte from a screen's machine: " + ScreenPeekForms.Spelling + " — <addr> a 0x-prefixed hex machine address (or variable symbol for compiled cartridges). A read only, never a write into machine state, so a piped proof can assert a game's stored bytes. A query (always echoes). Errors when the screen carries no machine, or its machine has no memory-peek capability.",
            forms: ScreenPeekForms,
            handler: PeekHandler
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.screens",
            description: "Lists every declared diegetic screen, then every creation face showing a source, one segment each — index, source kind (none, a producer's id such as testPattern, qr, camera or capture, view, probe:<id>, machine:<instance>:<output>, session:<destination> or text:<n>-line), bound/unbound (a nonzero live provider handle this frame), its engage policy (engageable|fixed), material:<id> for a screen whose row names a screen material, for a camera on its GPU tier, a capture on its GPU route or a probe output, order:fence (the render device waits on the producer's shared fence) or order:cpu-wait (reason) (a device that cannot share the fence waits on the CPU), for a session screen the frame door's last verdict on the residency it shares (door=covered|refused@frame:<n>, with (reason) when it refused before judging a frame: no proof, no lead proof or no residency; proof= and, for a scene shared with other sessions, lead= as stream:<id>,gen:<n>,timeline:<n>,ticks:<first>..<end|open>,content-from:<tick>,shares:authority|content|none; then frame= for the frame captured this frame and packed= for the one its tables hold, each stream:<id>,gen:<n>,ticks:<first>..<last> with ,lag when refused only for content read before the proof's range, or none, unstamped or unjudged, and ,covered or ,refused; door=own for a session drawing a residency of its own, door=unjudged before its first verdict), for a session screen that does not show its destination why:(<reason>) with its authority's refusal (the screen then shows its session's fallback colour, or its own world's mirror for a routed face whose own world admits it), and last the mapping the screen publishes, in the line world.view.panes prints for a pane (mapping producer:source$<producer>$<digest> surface … or instance:<view> surface …, the source extent, crop, layout, fit, a warp and the destination), or mapping none (reason): no image source, a live presentation source no row names, an extent not known yet, or not published by a boot that presents nothing. No argument; the pipe-assertable state proving the test-pattern screen is bound and the unbound screen shades as dark glass. Every boot shape answers it, headless and offscreen included. A query — its listing always echoes, even under wire.ack quiet.",
            handler: ScreensHandler
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.nesting",
            description: "Lists every level of nested worlds the presentation shows: world.nesting — the nesting depth (the boot world's views.nestingDepth), then each world a seat is presented in (routed$<digest> depth 0 world <authority>, the digest 16 hex characters of the authority identity's SHA-256) and each session view at every depth by name (session$<screen>, then one $<screen> more a level), with its depth, its destination, the residency it renders through (endpoint:<authority>, the one every seat and fully disclosed window presenting that world shares, or own), and what each of its world's screens shows: <index>:<instance> naming a session view one level deeper, a shared source instance (source$<producer>$<digest>), a fallback colour's source instance past the depth (source$color$<digest>), or none. A host that draws nothing lists a world on another authority that a seat is routed to as routed$<digest> depth 0 world <authority> unread fonts <n> machines <n>, the fonts and machines its delivered document carries, then text-fault and why when it does not hold one of those fonts. No argument. A query — its listing always echoes, even under wire.ack quiet.",
            handler: NestingHandler
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.view-refresh",
            description: "Sets the diegetic views' deterministic offscreen refresh cadence: " + WorldViewRefreshForms.Spelling + ". 1 renders every produced frame; 4 (the default) renders every fourth frame and preserves the previous images between refreshes. No argument echoes the current divisor and how many camera views are registered in the offscreen pool (a removed View screen releases its camera's render, dropping that count). Every boot shape answers it.",
            forms: WorldViewRefreshForms,
            handler: ViewRefreshHandler
        );
    }
    // The declared screens row at the engine screen-surface index, or null when undeclared.
    private WorldScreen? DeclaredScreen(CommandContext context, int index) {
        var screens = m_server.ReadView(context).Definition.Screens;

        for (var position = 0; (position < screens.Count); position++) {
            if (screens[position].Index == index) {
                return screens[position];
            }
        }

        return null;
    }
    private static CommandResult Denied(Principal principal, string verb, int index) =>
        CommandResult.Error(output: $"[{verb}: {principal.Describe()} lacks Control over screen {index} — grant it (world.grant {principal.Describe()} control screen:{index})]");
    private CommandResult EjectHandler(CommandContext context, WireArgs args) {
        if (args.Count != 1) {
            return ScreenEjectForms.Refuse();
        }

        if (!args.TryInt(
            index: 0,
            value: out var index
        )) {
            return CommandResult.Error(output: $"[screen.eject: index '{args[0].ToString()}' must be an integer]");
        }

        var principal = context.Principal;

        if (!AllowsControl(
            index: index,
            principal: principal
        )) {
            return Denied(
                index: index,
                principal: principal,
                verb: "screen.eject"
            );
        }

        if (
            (DeclaredScreen(context, index: index) is { } existing) &&
            (existing.Source is WorldScreenSource.Machine)
        ) {
            return m_link.Submit(
                echoes: echoes,
                mutation: new WorldMutation.UpsertScreen(
                    Principal: principal,
                    Screen: existing with { Source = new WorldScreenSource.None() }
                ),
                verb: "screen.eject"
            );
        }

        var (ok, message) = m_binder.TryEject(index: index);

        return (ok
            ? new CommandResult(Output: $"[screen.eject: {message}]")
            : CommandResult.Error(output: $"[screen.eject: {message}]")
        );
    }
    private CommandResult InsertHandler(CommandContext context, WireArgs args) {
        if (args.Count != 2) {
            return ScreenInsertForms.Refuse();
        }

        if (!args.TryInt(
            index: 0,
            value: out var index
        )) {
            return CommandResult.Error(output: $"[screen.insert: index '{args[0].ToString()}' must be an integer]");
        }

        var principal = context.Principal;

        if (!AllowsControl(
            index: index,
            principal: principal
        )) {
            return Denied(
                index: index,
                principal: principal,
                verb: "screen.insert"
            );
        }

        // A screen owns no machine: content mounts only into the declared machine a screen shows, from a file in its
        // contentFolders.
        return ((DeclaredScreen(context, index: index)?.Source is WorldScreenSource.Machine named)
            ? WorldMachineCommandModule.InsertContent(
                m_link,
                m_server.Machines,
                principal,
                named.Instance,
                args[1].ToString(),
                verb: "screen.insert"
            )
            : CommandResult.Error(output: $"[screen.insert: screen {index} shows no declared machine; content mounts only into a machines row's device, from a file in its contentFolders]"));
    }
    private CommandResult LinksHandler(CommandContext context, WireArgs args) {
        if (CommandResult.RequireNoArguments(
            args: args,
            verb: "screen.links"
        ) is { } refusal) {
            return refusal;
        }

        return new CommandResult(Output: $"[screen.links: {m_server.Machines.DescribeLinks()}]");
    }
    private CommandResult MachinesHandler(CommandContext context, WireArgs args) {
        if (CommandResult.RequireNoArguments(
            args: args,
            verb: "world.machines"
        ) is { } refusal) {
            return refusal;
        }

        var engines = machines.Engines.Values.ToArray();
        var compilers = machines.ContentProviders;
        var sb = new StringBuilder();

        _ = sb.Append(value: "[world.machines: ");

        if (engines.Length == 0) {
            _ = sb.Append(value: "none registered");
        } else {
            for (var i = 0; (i < engines.Length); i++) {
                if (i > 0) {
                    _ = sb.Append(value: ", ");
                }

                var eng = engines[i];

                _ = sb.Append(value: eng.Id);

                if (compilers.ContainsKey(key: eng.Id)) {
                    _ = sb.Append(value: " (forge)");
                }
            }
        }

        _ = sb.Append(value: ']');

        return new CommandResult(Output: sb.ToString());
    }
    private CommandResult PeekHandler(CommandContext context, WireArgs args) {
        if (args.Count != 2) {
            return ScreenPeekForms.Refuse();
        }

        if (!args.TryInt(
            index: 0,
            value: out var index
        )) {
            return CommandResult.Error(output: $"[screen.peek: index '{args[0].ToString()}' must be an integer]");
        }

        ushort address;

        if (TryParseHex(
            token: args[1],
            value: out var parsedAddr
        )) {
            address = parsedAddr;
        } else if (m_server.Machines.TryResolveSymbol(
            index: index,
            symbol: args[1].ToString(),
            address: out var symAddr
        )) {
            address = unchecked((ushort)symAddr);
        } else {
            return CommandResult.Error(output: $"[screen.peek: addr '{args[1].ToString()}' must be a 0x-prefixed hex address or recognized symbol]");
        }

        var (ok, message) = m_server.Machines.TryPeekMessage(
            address: address,
            index: index,
            value: out var value
        );

        if (!ok) {
            return CommandResult.Error(output: $"[screen.peek: {message}]");
        }

        return new CommandResult(Output: string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"[screen.peek: {index} 0x{address:X4}=0x{value:X2}]"
        ));
    }
    private CommandResult SourceCamera(int index, in WireArgs args) {
        if (args.Count > 5) {
            return CommandResult.Error(output: "[screen.source: camera expects [color|infrared] [seat N]]");
        }

        // The optional sensor token: color (the default) or infrared — the sensor-camera stream a Windows Hello
        // capable device exposes as its own capture device, streaming BESIDE the color feed rather than replacing it.
        var sensor = WorldCameraSensor.Color;
        var seat = 1;
        var token = 2;

        if (
            (token < args.Count) &&
            !args.Is(
            index: token,
            value: "seat"
        )
        ) {
            var sensorToken = args[token].ToString();

            if (string.Equals(
                a: sensorToken,
                b: "infrared",
                comparisonType: StringComparison.OrdinalIgnoreCase
            )) {
                sensor = WorldCameraSensor.Infrared;
            } else if (!string.Equals(
                a: sensorToken,
                b: "color",
                comparisonType: StringComparison.OrdinalIgnoreCase
            )) {
                return ScreenSourceForms.Refuse(args: in args, got: sensorToken);
            }

            token++;
        }

        if (token < args.Count) {
            if (!args.Is(
                index: token,
                value: "seat"
            )) {
                return ScreenSourceForms.Refuse(args: in args, got: args[token].ToString());
            }

            token++;

            if (
                (token >= args.Count) ||
                !args.TryInt(
                index: token,
                value: out seat
            )
            ) {
                return CommandResult.Error(output: "[screen.source: seat expects an integer]");
            }

            token++;
        }

        if (token != args.Count) {
            return CommandResult.Error(output: "[screen.source: camera expects [color|infrared] [seat N]]");
        }

        if (boot.LiveCapture.CameraRefusal is { } refusal) { return CommandResult.Error(output: $"[screen.source: {refusal}]"); }
        var (ok, message) = m_binder.TryCamera(
            index: index,
            seat: seat,
            sensor: sensor
        );

        return (ok
            ? Success(
                args: in args,
                message: $"[screen.source: {message}]"
            )
            : CommandResult.Error(output: $"[screen.source: {message}]")
        );
    }
    private CommandResult SourceCapture(int index, in WireArgs args) {
        if (args.Count < 3) {
            return CommandResult.Error(output: "[screen.source: capture expects <windowTitle...>]");
        }

        // The window title is every token after <index> <kind> joined with spaces — a title may contain spaces.
        var titleBuilder = new StringBuilder();

        for (var token = 2; (token < args.Count); token++) {
            if (token > 2) {
                _ = titleBuilder.Append(value: ' ');
            }

            _ = titleBuilder.Append(value: args[token].ToString());
        }

        if (boot.LiveCapture.DesktopRefusal is { } refusal) { return CommandResult.Error(output: $"[screen.source: {refusal}]"); }
        var (ok, message) = m_binder.TryCapture(
            index: index,
            windowTitle: titleBuilder.ToString()
        );

        return (ok
            ? Success(
                args: in args,
                message: $"[screen.source: {message}]"
            )
            : CommandResult.Error(output: $"[screen.source: {message}]")
        );
    }
    private CommandResult SourceDesktop(int index, in WireArgs args) {
        if (args.Count is < 2 or > 3) {
            return CommandResult.Error(output: "[screen.source: desktop expects [monitorIndex]]");
        }

        var monitorIndex = 0;

        if (
            (args.Count == 3) &&
            !args.TryInt(
            index: 2,
            value: out monitorIndex
        )
        ) {
            return CommandResult.Error(output: $"[screen.source: monitorIndex '{args[2].ToString()}' must be an integer]");
        }

        if (boot.LiveCapture.DesktopRefusal is { } refusal) { return CommandResult.Error(output: $"[screen.source: {refusal}]"); }
        var (ok, message) = m_binder.TryDesktop(
            index: index,
            monitorIndex: monitorIndex
        );

        return (ok
            ? Success(
                args: in args,
                message: $"[screen.source: {message}]"
            )
            : CommandResult.Error(output: $"[screen.source: {message}]")
        );
    }
    // screen.source <index> <kind> [args…] — the single dispatcher absorbing the five former per-kind verbs
    // (camera/capture/desktop/qr/view). The Control check and index parse run ONCE here, up front, shared by every
    // kind (each former verb ran the identical pair); every kind-specific method below picks up parsing at token 2
    // (index and kind occupy 0 and 1) — the exact same grammar and refusal cases each former verb had, just shifted
    // one position by the inserted <kind> token.
    private CommandResult SourceHandler(CommandContext context, WireArgs args) {
        if (args.Count < 2) {
            return ScreenSourceForms.Refuse(args: in args);
        }

        if (!args.TryInt(
            index: 0,
            value: out var index
        )) {
            return CommandResult.Error(output: $"[screen.source: index '{args[0].ToString()}' must be an integer]");
        }

        var principal = context.Principal;

        if (!AllowsControl(
            index: index,
            principal: principal
        )) {
            return Denied(
                index: index,
                principal: principal,
                verb: "screen.source"
            );
        }

        if (args.Is(
            index: 1,
            value: "camera"
        )) {
            return SourceCamera(
                args: in args,
                index: index
            );
        }
        if (args.Is(
            index: 1,
            value: "capture"
        )) {
            return SourceCapture(
                args: in args,
                index: index
            );
        }
        if (args.Is(
            index: 1,
            value: "probe"
        )) {
            return SourceProbe(
                args: in args,
                index: index
            );
        }
        if (args.Is(
            index: 1,
            value: "desktop"
        )) {
            return SourceDesktop(
                args: in args,
                index: index
            );
        }
        if (args.Is(
            index: 1,
            value: "qr"
        )) {
            return SourceQr(
                args: in args,
                index: index
            );
        }
        if (args.Is(
            index: 1,
            value: "view"
        )) {
            return SourceView(
                args: in args,
                index: index
            );
        }

        if (args.Is(
            index: 1,
            value: "row"
        )) {
            return SourceRow(
                args: in args,
                index: index
            );
        }

        return CommandResult.Error(output: $"[screen.source: '{args[1].ToString()}' must be camera, capture, desktop, probe, qr, view, or row]");
    }
    private CommandResult SourceRow(int index, in WireArgs args) {
        if (args.Count != 2) {
            return CommandResult.Error(output: "[screen.source: row takes no arguments]");
        }

        var (ok, message) = m_binder.TryShowRow(index: index);

        return (ok
            ? Success(
                args: in args,
                message: $"[screen.source: {message}]"
            )
            : CommandResult.Error(output: $"[screen.source: {message}]")
        );
    }
    private CommandResult SourceProbe(int index, in WireArgs args) {
        if (args.Count != 3) {
            return CommandResult.Error(output: "[screen.source: probe expects <probeId>]");
        }

        var (ok, message) = m_binder.TryProbe(
            index: index,
            id: args[2].ToString()
        );

        return (ok
            ? Success(
                args: in args,
                message: $"[screen.source: {message}]"
            )
            : CommandResult.Error(output: $"[screen.source: {message}]")
        );
    }
    private CommandResult SourceQr(int index, in WireArgs args) {
        if (args.Count is < 2 or > 5) {
            return CommandResult.Error(output: "[screen.source: qr expects [payload] [ecLevel] [quietZoneModules]]");
        }

        // No payload: echo the current authoring without changing it (the screen.select read-back
        // pattern — the decision surface this verb creates is readable through the same verb that set it).
        if (args.Count == 2) {
            return (m_binder.TryReadQr(
                authoring: out var authoring,
                index: index
            )
                ? new CommandResult(Output: $"[screen.source: {index} qr v{authoring.Version} {QrErrorCorrection.Letter(level: authoring.Level)} mask{authoring.Mask} quietZone={authoring.QuietZoneModules} {authoring.Width}x{authoring.Height} '{authoring.Payload}']")
                : CommandResult.Error(output: $"[screen.source: screen {index} has no QR source]")
            );
        }

        var quietZoneModules = default(int?);

        if (args.Count == 5) {
            if (!args.TryInt(
                index: 4,
                value: out var quietZone
            )) {
                return CommandResult.Error(output: $"[screen.source: quietZoneModules '{args[4].ToString()}' must be an integer]");
            }

            quietZoneModules = quietZone;
        }

        var (ok, message) = m_binder.TryQr(
            index: index,
            payload: args[2].ToString(),
            ecLevel: ((args.Count >= 4)
            ? args[3].ToString()
            : null),
            quietZoneModules: quietZoneModules
        );

        return (ok
            ? Success(
                args: in args,
                message: $"[screen.source: {message}]"
            )
            : CommandResult.Error(output: $"[screen.source: {message}]")
        );
    }
    private CommandResult SourceView(int index, in WireArgs args) {
        if (args.Count != 3) {
            return CommandResult.Error(output: "[screen.source: view expects <cameraName>]");
        }

        var (ok, message) = m_binder.TryView(
            index: index,
            cameraName: args[2].ToString()
        );

        return (ok
            ? Success(
                args: in args,
                message: $"[screen.source: {message}]"
            )
            : CommandResult.Error(output: $"[screen.source: {message}]")
        );
    }
    private CommandResult StateHandler(CommandContext context, WireArgs args) {
        if (args.Count != 1) {
            return ScreenStateForms.Refuse();
        }

        if (!args.TryInt(
            index: 0,
            value: out var index
        )) {
            return CommandResult.Error(output: $"[screen.state: index '{args[0].ToString()}' must be an integer]");
        }

        if (StateOf(index: index) is not { } state) {
            return CommandResult.Error(output: $"[screen.state: no screen {index} declared]");
        }

        var engagedText = (DescribeEngaged(players: m_engagement.PlayersOn(screenIndex: index)) ?? "none");
        var pointer = m_engagement.PointerOn(screenIndex: index);
        var gunText = (pointer.OnScreen
            ? $"({FixedQ4816.FromRawBits(value: pointer.X)}, {FixedQ4816.FromRawBits(value: pointer.Y)})"
            : "off"
        );
        // A route naming ports reads one pad per port, in seat order (`controls:<pad>;controls-2:<pad>`).
        var padText = ((m_engagement.SeatPorts(screenIndex: index) is { Count: > 0 } ports)
            ? string.Join(
                separator: ";",
                values: ports.Select(selector: port => $"{port}:{DescribePad(pad: m_engagement.PadOn(port: port, screenIndex: index))}")
            )
            : DescribePad(pad: m_engagement.PadOn(screenIndex: index))
        );
        var builder = new StringBuilder();

        _ = builder.Append(
            provider: CultureInfo.InvariantCulture,
            handler: $"[screen.state: {index} "
        );

        if (state.Assigned) {
            _ = builder.Append(
                provider: CultureInfo.InvariantCulture,
                handler: $"assigned {(state.Engine ?? "?")} {((state.Handle != 0)
                ? "bound"
                : "unbound")} frames={state.FramesStepped} pending={state.PendingSteps}/{state.MaximumPendingSteps} backpressure={state.BackpressureEvents} engaged={engagedText} gun={gunText} pad={padText}"
            );
            if (state.Content is null) {
                _ = builder.Append(value: $" {WorldMachineCommandModule.NoCartridge}");
            }
        } else {
            _ = builder.Append(
                provider: CultureInfo.InvariantCulture,
                handler: $"empty {((state.Handle != 0)
                ? "bound"
                : "unbound")} engaged={engagedText} gun={gunText} pad={padText}"
            );
        }

        if (state.Cartridge is { } cartridge) {
            _ = builder.Append(
                provider: CultureInfo.InvariantCulture,
                handler: $" cartridge {cartridge.Path} hash {cartridge.SourceHash} rom {cartridge.RomHash}"
            );
        }

        // The magazine selector and cable link, when present — one query answers the whole arc.
        if (m_server.Machines.TryMagazine(
            index: index,
            magazine: out var magazine,
            selected: out var selected
        )) {
            _ = builder.Append(
                provider: CultureInfo.InvariantCulture,
                handler: $" entry={selected}/{magazine.Entries.Count}"
            );
        }

        if (m_server.Machines.LinkOf(index: index) is { } link) {
            _ = builder.Append(
                provider: CultureInfo.InvariantCulture,
                handler: $" link={link}"
            );
        }

        if (state.Fault is { } fault) {
            _ = builder.Append(
                provider: CultureInfo.InvariantCulture,
                handler: $" fault={fault}"
            );
        }

        return new CommandResult(Output: builder.Append(value: ']').ToString());
    }
    // A side-effecting verb's success echo, gated on the ack mode: a quiet flood drops it (CommandResult.None).
    private static CommandResult Success(in WireArgs args, string message) {
        return (args.Echo
            ? new CommandResult(Output: message)
            : CommandResult.None
        );
    }
    // Parse a 0x-prefixed (or bare) hex address into a 16-bit value.
    private static bool TryParseHex(ReadOnlySpan<char> token, out ushort value) {
        var span = (token.StartsWith(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            value: "0x"
        )
            ? token[2..]
            : token
        );

        return ushort.TryParse(
            s: span,
            style: NumberStyles.HexNumber,
            provider: CultureInfo.InvariantCulture,
            result: out value
        );
    }

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        foreach (var command in Commands()) {
            yield return ((command.Name is "screen.state" or "screen.peek" or "screen.links" or "world.machines" or "world.screens" or "world.nesting" or "world.view-refresh")
                ? command
                : command with { Routing = CommandRouting.Simulation }
            );
        }
    }
}
