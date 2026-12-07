using System.Globalization;
using System.Numerics;
using Puck.Commands;
using Puck.Maths;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>The editor's verbs. <c>world.grid</c> and <c>world.snap</c> move one value of the acting seat's
/// <see cref="WorldEditorSeats"/> state over the document's <c>editor</c> section, and each echoes the seat's whole
/// grid or snapping with no argument and after every change; they run inline and move presentation state only.
/// <c>world.place</c>, <c>world.nudge</c> and <c>world.turn</c> put down, move and turn a placement by whole grid and
/// angle steps, snapping through <see cref="Puck.World.Authoring.GridSnap"/>, and each submits one placements upsert
/// composed by the section upsert <c>world.row.set</c> composes with (<see cref="WorldRowCommandModule.TryComposeRoutedSet"/>),
/// under the issuing principal and a row-edit window guard, so the grant check, revalidation, tick-boundary apply,
/// journal and <c>world.undo</c> govern them as they govern every row edit.
/// <para>Editing follows the seat. Every verb acts on the world the acting seat is presented in, by its authority route
/// (<see cref="WorldSeatAuthorityRouter"/>): a seat that crossed into another world reads that world's document and
/// submits through that world's own link, whose admission names its verdict, and never touches the world it left. A
/// seat's selection (its current placement, its reference, the height its plane followed) belongs to the world it was
/// made in and does not cross with it. A slot with no route edits the world the console addresses, through that
/// instance's own link. Every verb here is bindable; the engine's build page binds them.</para>
/// <para>Placement edits run through one <see cref="WorldEditorEditQueue"/> per world activation, keyed by the world's
/// authority and <see cref="WorldDocumentVersion.Activation"/> and retired with the world's link.</para></summary>
/// <param name="seats">Each seat's editor state.</param>
/// <param name="authority">Resolves the world a command addresses when its slot has no route.</param>
/// <param name="echoes">Publishes each submitted edit's deferred verdict.</param>
/// <param name="stepGuard">The per-tick-window row claim every row-editing door shares.</param>
/// <param name="seatRouter">Each seat's authority route, so a seat's edits follow it into the world it is presented in;
/// <see langword="null"/> on a host whose seats never leave the console's world.</param>
public sealed partial class WorldEditorCommandModule(WorldEditorSeats seats, IWorldConsoleAuthority authority, WorldDeferredVerbEchoes echoes, WorldRowStepWindowGuard stepGuard, WorldSeatAuthorityRouter? seatRouter = null) : ICommandModule {
    /// <summary>The verb that moves a seat's grid.</summary>
    public const string GridCommand = "world.grid";
    /// <summary>The finest grid pitch <c>world.grid pitch down</c> reaches, in world units.</summary>
    public const float MinStepPitch = 0.0625f;
    /// <summary>The coarsest grid pitch <c>world.grid pitch up</c> reaches, in world units.</summary>
    public const float MaxStepPitch = 64f;
    /// <summary>The verb that moves a seat's snapping.</summary>
    public const string SnapCommand = "world.snap";
    private static readonly CommandForms WorldGridForms = CommandForms.Of(verb: GridCommand, "on|off|toggle", "next", "pitch <x> [<z>]", "pitch up|down", "plane <y>", "follow", "surface");
    private static readonly CommandForms WorldSnapForms = CommandForms.Of(verb: SnapCommand, "on|off|toggle", "angle <deg>", "surface on|off", "reference [<placement>]", "clear");

    // The world a verb edits: its name as the seat's route names it, the authority identity it answers as, its document
    // and that document's version as this host last saw them, the read of whatever it delivers next, the link an edit is
    // submitted through, the token cancelled when that link's world goes away, the mirror its documents arrive on (none
    // for the console's own world, whose live document is read directly), and the guard its console's other row-editing
    // doors claim rows in with the read of the world's current window, which only the console's own world has.
    private readonly record struct EditWorld(string Name, string Authority, WorldDefinition Definition, WorldDocumentVersion Version, Func<WorldDeliveredDocument> Delivered, IServerLink Link, CancellationToken Lifetime, WorldSessionMirror? Mirror, (WorldRowStepWindowGuard Guard, Func<WorldRowStepWindow> Window)? Guard) {
        // The document's editor section, which every world TryEditWorld returns authors (TryEditor refuses one without);
        // the construction verbs route through TryRouteWorld and never read it.
        public WorldEditorDefaults Editor => Definition.EditorRaw!;
    }

    private static string Format(float value) => value.ToString(
        format: "0.####",
        provider: CultureInfo.InvariantCulture
    );
    private static string ModeName(WorldEditorGridMode mode) => mode switch {
        WorldEditorGridMode.Follow => "follow",
        WorldEditorGridMode.Plane => "plane",
        _ => "surface",
    };
    private static WorldEditorGridMode NextMode(WorldEditorGridMode mode) => mode switch {
        WorldEditorGridMode.Surface => WorldEditorGridMode.Follow,
        WorldEditorGridMode.Follow => WorldEditorGridMode.Plane,
        _ => WorldEditorGridMode.Surface,
    };
    private static bool TryOnOff(ReadOnlySpan<char> token, out bool value) {
        value = token.SequenceEqual(other: "on");

        return (value || token.SequenceEqual(other: "off"));
    }
    private CommandResult EchoGrid(int slot, WorldEditorDefaults editor) {
        var grid = seats.GridOf(document: editor, slot: slot);

        return new CommandResult(Output: CommandEcho.Open(verb: GridCommand)
            .Field(key: "seat", value: PlayerRoster.DisplayNumber(slot: slot))
            .Field(key: "visible", value: grid.Visible)
            .Field(key: "mode", value: ModeName(mode: grid.Mode))
            .Field(key: "pitch", value: VectorText.Compact(decimals: 4, value: grid.Pitch.Value).ToString())
            .Field(key: "plane", value: Format(value: grid.PlaneY))
            .Close());
    }
    private CommandResult EchoSnap(int slot, EditWorld world) {
        var snap = seats.SnapOf(document: world.Editor, slot: slot);

        return new CommandResult(Output: CommandEcho.Open(verb: SnapCommand)
            .Field(key: "seat", value: PlayerRoster.DisplayNumber(slot: slot))
            .Field(key: "enabled", value: snap.Enabled)
            .Field(key: "angle", value: Format(value: snap.AngleStepDegrees))
            .Field(key: "surface", value: snap.Surface)
            .Field(key: "reference", value: (seats.ReferenceOf(slot: slot, world: world.Name) ?? "none"))
            .Close());
    }
    // The world a verb edits: the one the acting seat is presented in, by its authority route, so a seat that crossed
    // into another world edits that world through that world's own link and never the world it left; else, for a slot
    // with no route, the world the console addresses.
    private bool TryEditWorld(CommandContext context, string verb, out EditWorld world, out CommandResult refusal) =>
        (TryRouteWorld(context: context, refusal: out refusal, verb: verb, world: out world) &&
        TryEditor(definition: world.Definition, editor: out _, refusal: out refusal, verb: verb));
    // The world a verb acts on, by the same route, whether or not it authors an editor section.
    private bool TryRouteWorld(CommandContext context, string verb, out EditWorld world, out CommandResult refusal) {
        world = default;
        refusal = CommandResult.None;

        if (!authority.TryResolveInstance(context: context, error: out refusal, instance: out var instance, verb: verb)) {
            return false;
        }

        if (
            (seatRouter?.TryRoute(slot: context.Slot) is { } route) &&
            !string.Equals(a: route.Endpoint.Identity, b: instance.Name, comparisonType: StringComparison.Ordinal)
        ) {
            var endpoint = route.Endpoint;
            var document = endpoint.Mirror.Document;

            world = new EditWorld(
                Authority: route.Entity.Authority,
                Definition: document.Definition,
                Delivered: () => endpoint.Mirror.Document,
                Guard: null,
                Lifetime: endpoint.Retired,
                Link: endpoint.Submissions,
                Mirror: endpoint.Mirror,
                Name: endpoint.Identity,
                Version: document.Version
            );

            return true;
        }

        var server = instance.Server;

        // A server-direct editor sees one world for the instance's whole life: a replacement retires the instance, so its
        // delivered lifetime never advances.
        world = new EditWorld(
            Authority: server.AuthorityIdentity,
            Definition: server.ReadView(context).Definition,
            Delivered: () => new WorldDeliveredDocument(Definition: server.ReadView(context).Definition, Lifetime: 0, Version: server.DocumentVersion),
            Guard: (stepGuard, () => WorldRowStepWindow.Of(server: server)),
            Lifetime: instance.Retired,
            Link: instance.SubmissionLink,
            Mirror: null,
            Name: instance.Name,
            Version: server.DocumentVersion
        );

        return true;
    }
    // The world's editor section, which every editor verb needs: a world that authors none has no grid, snapping or
    // step to edit with, so the verb refuses by name.
    private static bool TryEditor(WorldDefinition definition, string verb, out WorldEditorDefaults editor, out CommandResult refusal) {
        if (definition.EditorRaw is { } authored) {
            editor = authored;
            refusal = CommandResult.None;

            return true;
        }

        editor = null!;
        refusal = CommandResult.Error(output: $"[{verb}: this world authors no editor section; import one, such as the standard's editor]");

        return false;
    }
    private CommandResult GridHandler(CommandContext context, WireArgs args) {
        if (!TryEditWorld(context: context, refusal: out var refusal, verb: GridCommand, world: out var world)) {
            return refusal;
        }

        var slot = context.Slot;

        if (args.Count == 0) {
            return EchoGrid(editor: world.Editor, slot: slot);
        }

        var grid = seats.GridOf(document: world.Editor, slot: slot);

        if ((args.Count == 1) && TryOnOff(token: args[0], value: out var visible)) {
            seats.SetGridVisible(slot: slot, visible: visible);
        } else if ((args.Count == 1) && args.Is(index: 0, value: "toggle")) {
            seats.SetGridVisible(slot: slot, visible: !grid.Visible);
        } else if ((args.Count == 1) && args.Is(index: 0, value: "next")) {
            seats.SetGridMode(mode: NextMode(mode: grid.Mode), slot: slot);
        } else if ((args.Count == 1) && args.Is(index: 0, value: "follow")) {
            seats.SetGridMode(mode: WorldEditorGridMode.Follow, slot: slot);
        } else if ((args.Count == 1) && args.Is(index: 0, value: "surface")) {
            seats.SetGridMode(mode: WorldEditorGridMode.Surface, slot: slot);
        } else if ((args.Count == 2) && args.Is(index: 0, value: "plane") && args.TryFloat(index: 1, value: out var planeY) && float.IsFinite(f: planeY)) {
            seats.SetGridMode(mode: WorldEditorGridMode.Plane, planeY: planeY, slot: slot);
        } else if ((args.Count == 2) && args.Is(index: 0, value: "pitch") && (args.Is(index: 1, value: "up") || args.Is(index: 1, value: "down"))) {
            var stepped = (grid.Pitch.Value * (args.Is(index: 1, value: "up") ? 2f : 0.5f));

            if ((VectorFunctions.MinComponent(value: stepped) < MinStepPitch) || (VectorFunctions.MaxComponent(value: stepped) > MaxStepPitch)) {
                return CommandResult.Error(output: $"[{GridCommand}: a stepped pitch stays within {Format(value: MinStepPitch)}..{Format(value: MaxStepPitch)}]");
            }

            seats.SetGridPitch(pitch: stepped, slot: slot);
        } else if ((args.Count is 2 or 3) && args.Is(index: 0, value: "pitch") && args.TryFloat(index: 1, value: out var x)) {
            var z = x;

            if ((args.Count == 3) && !args.TryFloat(index: 2, value: out z)) {
                return WorldGridForms.Refuse(args: in args);
            }

            var pitch = ((args.Count == 3)
                ? new Vector3(x: x, y: grid.Pitch.Value.Y, z: z)
                : new Vector3(value: x));

            if (!(float.IsFinite(f: pitch.X) && float.IsFinite(f: pitch.Z) && (pitch.X > 0f) && (pitch.Z > 0f))) {
                return CommandResult.Error(output: $"[{GridCommand}: a pitch is finite and positive]");
            }

            seats.SetGridPitch(pitch: pitch, slot: slot);
        } else {
            return WorldGridForms.Refuse(args: in args);
        }

        return EchoGrid(editor: world.Editor, slot: slot);
    }
    private CommandResult SnapHandler(CommandContext context, WireArgs args) {
        if (!TryEditWorld(context: context, refusal: out var refusal, verb: SnapCommand, world: out var world)) {
            return refusal;
        }

        var slot = context.Slot;
        var definition = world.Definition;

        if (args.Count == 0) {
            return EchoSnap(slot: slot, world: world);
        }

        var snap = seats.SnapOf(document: world.Editor, slot: slot);

        if ((args.Count == 1) && TryOnOff(token: args[0], value: out var enabled)) {
            seats.SetSnapEnabled(enabled: enabled, slot: slot);
        } else if ((args.Count == 1) && args.Is(index: 0, value: "toggle")) {
            seats.SetSnapEnabled(enabled: !seats.SnapOf(document: world.Editor, momentary: false, slot: slot).Enabled, slot: slot);
        } else if ((args.Count == 1) && args.Is(index: 0, value: "clear")) {
            seats.SetReference(placement: null, slot: slot, world: world.Name);
        } else if ((args.Count == 2) && args.Is(index: 0, value: "angle") && args.TryFloat(index: 1, value: out var degrees)) {
            if (!((degrees > 0f) && (degrees <= 180f))) {
                return CommandResult.Error(output: $"[{SnapCommand}: an angle step is within (0, 180] degrees]");
            }

            seats.SetAngleStep(degrees: degrees, slot: slot);
        } else if ((args.Count == 2) && args.Is(index: 0, value: "surface") && TryOnOff(token: args[1], value: out var surface)) {
            seats.SetSurfaceSnap(slot: slot, surface: surface);
        } else if ((args.Count is 1 or 2) && args.Is(index: 0, value: "reference")) {
            var id = ((args.Count == 2) ? args[1].ToString() : seats.CurrentOf(slot: slot, world: world.Name));

            if (id is null) {
                return CommandResult.Error(output: $"[{SnapCommand}: seat {PlayerRoster.DisplayNumber(slot: slot)} has no current placement; name one: reference <placement>]");
            }

            if (WorldDefinitionRows.FindPlacement(id: id, placements: definition.Placements) is null) {
                return CommandResult.Error(output: $"[{SnapCommand}: no placement '{id}' in '{world.Name}']");
            }

            seats.SetReference(placement: id, slot: slot, world: world.Name);
        } else {
            return WorldSnapForms.Refuse(args: in args);
        }

        return EchoSnap(slot: slot, world: world);
    }

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: GridCommand,
            forms: WorldGridForms,
            description: $"Moves the acting seat's editor grid, which its view draws while it builds: {WorldGridForms.Spelling}. next cycles surface, follow, plane; pitch with one value sets every axis; pitch up|down doubles or halves it; plane fixes a working plane at that height; follow makes the working plane follow the surface under the pointer; surface lays the grid on every surface. With no argument, and after every change, echoes the seat's whole grid. A value no verb has moved reads through to the document's editor section, and world.save folds seat 1's moved values back into it.",
            handler: GridHandler,
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: SnapCommand,
            forms: WorldSnapForms,
            description: $"Moves the acting seat's editor snapping: {WorldSnapForms.Spelling}. angle sets the turn step, within (0, 180]; surface on|off chooses whether placing rests on the surface it lands on; reference aligns to a placement's own lattice, drawn as the object grid (bare, the seat's current placement); clear drops the reference. With no argument, and after every change, echoes the seat's whole snapping. world.save folds seat 1's moved values back into the editor section.",
            handler: SnapHandler,
            routing: CommandRouting.Immediate
        );

        foreach (var verb in PlacementVerbs()) {
            yield return verb;
        }
        foreach (var verb in ConstructionVerbs()) {
            yield return verb;
        }
    }
}
