using System.Numerics;
using Puck.Commands;
using Puck.Maths;
using Puck.World.Client;
using Puck.World.Protocol;

namespace Puck.World;

// The construction tool's verbs: a seat holds a module (a creation with a plug socket), turns it, and attaches it where it
// aims, or cuts into and fills a diggable creation there. Each verb that edits sends what the seat chose (a socket, a
// cell, a plug and a turn; or a cell and a brush) and never a pose: the authority derives the pose, judges the edit and
// journals it as every mutation, so world.undo and world.redo take it back and forward. The choosing verbs and build.aim
// move and read seat-local state only (WorldEditorSeats).
public sealed partial class WorldEditorCommandModule {
    private static readonly CommandForms BuildModuleForms = CommandForms.Of(verb: WorldBuildVerbs.Module, "", "next|prev", "<creation>");
    private static readonly CommandForms BuildTurnForms = CommandForms.Of(verb: WorldBuildVerbs.Turn, "<steps>");
    private static readonly CommandForms BuildBrushForms = CommandForms.Of(verb: WorldBuildVerbs.Brush, "", "next|prev", "<brush>");
    private static readonly CommandForms BuildPlaceForms = CommandForms.Of(verb: WorldBuildVerbs.Place, "", "at <x> <y> <z>");
    private static readonly CommandForms BuildCutForms = CommandForms.Of(verb: WorldBuildVerbs.Cut, "[<brush>]", "[<brush>] at <x> <y> <z>");
    private static readonly CommandForms BuildFillForms = CommandForms.Of(verb: WorldBuildVerbs.Fill, "[<brush>]", "[<brush>] at <x> <y> <z>");
    private static readonly CommandForms BuildAimForms = CommandForms.Of(verb: WorldBuildVerbs.Aim, "", "at <x> <y> <z>");

    // How many arguments stand before a trailing `at <x> <y> <z>` clause, or all of them when there is none.
    private static int HeadBeforeAt(in WireArgs args) => (((args.Count >= 4) && args.Is(index: (args.Count - 4), value: "at"))
        ? (args.Count - 4)
        : args.Count);
    // Where a seat aims in the world it acts on: the point a trailing `at <x> <y> <z>` names, seen along the ray from the
    // seat's view to it (no direction where the seat presents no view, as a headless seat does), so a script reaches the
    // same edit without a view; otherwise the surface its view's aim meets, through the editor's aim and surface probes.
    private bool TryAim(int slot, WorldDefinition definition, string verb, in WireArgs args, out Vector3 point, out Vector3 direction, out CommandResult refusal) {
        point = default;
        direction = default;
        refusal = CommandResult.None;

        var ray = seats.AimProbe?.Invoke(arg: slot);
        var head = HeadBeforeAt(args: in args);

        if (head < args.Count) {
            if (!args.TryFloat(index: (head + 1), value: out var x) || !args.TryFloat(index: (head + 2), value: out var y) || !args.TryFloat(index: (head + 3), value: out var z)) {
                refusal = CommandResult.Error(output: $"[{verb}: at takes three numbers, the point's x, y and z]");

                return false;
            }

            point = new Vector3(x: x, y: y, z: z);
            direction = ((ray is { } eye) && (Vector3.DistanceSquared(value1: eye.Origin, value2: point) > 0f))
                ? Vector3.Normalize(value: (point - eye.Origin))
                : Vector3.Zero;

            return true;
        }
        if (ray is not { } aim) {
            refusal = CommandResult.Error(output: $"[{verb}: seat {PlayerRoster.DisplayNumber(slot: slot)} presents no view to aim from; name the point with at <x> <y> <z>]");

            return false;
        }
        if (seats.SurfaceProbe?.Invoke(arg1: slot, arg2: aim, arg3: WorldRenderFarDistance.Resolve(defaults: definition.Render)) is not { } surface) {
            refusal = CommandResult.Error(output: $"[{verb}: seat {PlayerRoster.DisplayNumber(slot: slot)} aims at no surface]");

            return false;
        }

        point = surface.Point;
        direction = aim.Direction;

        return true;
    }
    // The newest document the world a seat acts on has delivered, refusing a world that has delivered none.
    private bool TryBuildWorld(CommandContext context, string verb, out EditWorld world, out WorldDefinition definition, out CommandResult refusal) {
        definition = null!;

        if (!TryRouteWorld(context: context, refusal: out refusal, verb: verb, world: out world)) {
            return false;
        }
        if (!world.Version.IsDelivered) {
            refusal = CommandResult.Error(output: $"[{verb}: '{world.Name}' has delivered no document yet]");

            return false;
        }

        definition = world.Delivered().Definition;
        return true;
    }
    // What a `next|prev|<name>` argument chooses among names, from the one held: the name a step round the list lands
    // on, or the name given when the list holds it; no argument keeps what is held. Refuses a name the list lacks.
    private static bool TryChoose(in WireArgs args, IReadOnlyList<string> names, string? held, string verb, string kind, out string? chosen, out CommandResult refusal) {
        chosen = held;
        refusal = CommandResult.None;

        if (args.Count == 0) {
            return true;
        }
        if (names.Count == 0) {
            refusal = CommandResult.Error(output: $"[{verb}: this world authors no {kind} to choose]");

            return false;
        }
        if (args.Is(index: 0, value: "next") || args.Is(index: 0, value: "prev")) {
            var at = 0;

            while ((at < names.Count) && !string.Equals(a: names[at], b: held, comparisonType: StringComparison.Ordinal)) { at++; }

            chosen = names[((at % names.Count) + (args.Is(index: 0, value: "next") ? 1 : -1)).FloorModulo(modulus: names.Count)];

            return true;
        }

        var named = args[0].ToString();

        if (!names.Contains(value: named, comparer: StringComparer.Ordinal)) {
            refusal = CommandResult.Error(output: $"[{verb}: this world authors no {kind} '{named}']");

            return false;
        }

        chosen = named;
        return true;
    }
    private CommandResult EchoModule(int slot, WorldDefinition definition) => new(Output: CommandEcho.Open(verb: WorldBuildVerbs.Module)
        .Field(key: "seat", value: PlayerRoster.DisplayNumber(slot: slot))
        .Field(key: "module", value: (seats.HeldModuleOf(definition: definition, slot: slot)?.Id.Value ?? "none"))
        .Field(key: "turn", value: seats.HeldTurnOf(slot: slot))
        .Field(key: "modules", value: string.Join(separator: ",", values: ModuleNames(definition: definition)))
        .Close());
    private static string[] ModuleNames(WorldDefinition definition) => [.. WorldBuildTargets.Modules(definition: definition).Select(selector: static creation => creation.Id.Value)];
    private CommandResult BuildModuleHandler(CommandContext context, WireArgs args) {
        if (args.Count > 1) {
            return BuildModuleForms.Refuse(args: in args);
        }
        if (!TryBuildWorld(context: context, definition: out var definition, refusal: out var refusal, verb: WorldBuildVerbs.Module, world: out _)) {
            return refusal;
        }

        var slot = context.Slot;

        if (!TryChoose(args: in args, chosen: out var chosen, held: seats.HeldModuleOf(definition: definition, slot: slot)?.Id.Value, kind: "module", names: ModuleNames(definition: definition), refusal: out refusal, verb: WorldBuildVerbs.Module)) {
            return refusal;
        }
        if (chosen is not null) {
            seats.HoldModule(module: chosen, slot: slot);
        }
        return EchoModule(definition: definition, slot: slot);
    }
    private CommandResult BuildTurnHandler(CommandContext context, WireArgs args) {
        if ((args.Count != 1) || !args.TryInt(index: 0, value: out var steps)) {
            return BuildTurnForms.Refuse(args: in args);
        }
        if (!TryBuildWorld(context: context, definition: out var definition, refusal: out var refusal, verb: WorldBuildVerbs.Turn, world: out _)) {
            return refusal;
        }
        seats.TurnHeld(slot: context.Slot, steps: steps);
        return EchoModule(definition: definition, slot: context.Slot);
    }
    private CommandResult BuildBrushHandler(CommandContext context, WireArgs args) {
        if (args.Count > 1) {
            return BuildBrushForms.Refuse(args: in args);
        }
        if (!TryBuildWorld(context: context, definition: out var definition, refusal: out var refusal, verb: WorldBuildVerbs.Brush, world: out _)) {
            return refusal;
        }

        var slot = context.Slot;
        // Every brush a diggable creation of the world names, in document order, once.
        var names = definition.Creations.SelectMany(selector: static creation => (creation?.Dig?.Brushes ?? [])).Select(selector: static brush => brush.Name).Distinct(comparer: StringComparer.Ordinal).ToArray();

        if (!TryChoose(args: in args, chosen: out var chosen, held: (seats.BrushOf(slot: slot) ?? names.FirstOrDefault()), kind: "brush", names: names, refusal: out refusal, verb: WorldBuildVerbs.Brush)) {
            return refusal;
        }
        if (args.Count != 0) {
            seats.SetBrush(brush: chosen, slot: slot);
        }
        return new CommandResult(Output: CommandEcho.Open(verb: WorldBuildVerbs.Brush)
            .Field(key: "seat", value: PlayerRoster.DisplayNumber(slot: slot))
            .Field(key: "brush", value: (chosen ?? "none"))
            .Field(key: "brushes", value: string.Join(separator: ",", values: names))
            .Close());
    }
    private CommandResult BuildAimHandler(CommandContext context, WireArgs args) {
        if (HeadBeforeAt(args: in args) != 0) {
            return BuildAimForms.Refuse(args: in args);
        }
        if (!TryBuildWorld(context: context, definition: out var definition, refusal: out var refusal, verb: WorldBuildVerbs.Aim, world: out var world)) {
            return refusal;
        }

        var slot = context.Slot;

        if (!TryAim(args: in args, definition: definition, direction: out var direction, point: out var point, refusal: out refusal, slot: slot, verb: WorldBuildVerbs.Aim)) {
            return refusal;
        }

        var echo = CommandEcho.Open(verb: WorldBuildVerbs.Aim)
            .Field(key: "seat", value: PlayerRoster.DisplayNumber(slot: slot))
            .Field(key: "world", value: world.Name)
            .Field(key: "surface", value: VectorText.Compact(decimals: 3, value: point).ToString());

        if (
            (seats.HeldModuleOf(definition: definition, slot: slot) is { } module) &&
            WorldBuildTargets.TryTarget(definition: definition, module: module, point: point, target: out var target, turn: seats.HeldTurnOf(slot: slot))
        ) {
            echo = echo.Field(key: "module", value: module.Id.Value)
                .Field(key: "parent", value: target.Parent.Id)
                .Field(key: "socket", value: target.Socket.Name)
                .Field(key: "cell", value: target.Cell.ToString())
                .Field(key: "plug", value: target.Plug.Name)
                .Field(key: "turn", value: target.Turn)
                .Field(key: "at", value: VectorText.Compact(decimals: 3, value: target.Point).ToString());
        } else {
            echo = echo.Field(key: "module", value: "none in reach");
        }
        if (WorldBuildTargets.TryStroke(brush: seats.BrushOf(slot: slot), definition: definition, direction: direction, point: point, target: out var stroke)) {
            echo = echo.Field(key: "dig", value: stroke.Creation.Id.Value)
                .Field(key: "brush", value: stroke.Creation.Dig!.Brushes[stroke.Brush].Name)
                .Field(key: "stroke", value: stroke.Cell.ToString())
                .Field(key: "centre", value: VectorText.Compact(decimals: 3, value: stroke.Point).ToString());
        } else {
            echo = echo.Field(key: "dig", value: "none aimed at");
        }
        return new CommandResult(Output: echo.Close());
    }
    private CommandResult BuildPlaceHandler(CommandContext context, WireArgs args) {
        if (HeadBeforeAt(args: in args) != 0) {
            return BuildPlaceForms.Refuse(args: in args);
        }
        if (!TryBuildWorld(context: context, definition: out var definition, refusal: out var refusal, verb: WorldBuildVerbs.Place, world: out var world)) {
            return refusal;
        }

        var slot = context.Slot;

        if (seats.HeldModuleOf(definition: definition, slot: slot) is not { } module) {
            return CommandResult.Error(output: $"[{WorldBuildVerbs.Place}: no creation in '{world.Name}' has a plug socket to hold]");
        }
        if (!TryAim(args: in args, definition: definition, direction: out _, point: out var point, refusal: out refusal, slot: slot, verb: WorldBuildVerbs.Place)) {
            return refusal;
        }
        if (!WorldBuildTargets.TryTarget(definition: definition, module: module, point: point, target: out var target, turn: seats.HeldTurnOf(slot: slot))) {
            return CommandResult.Error(output: $"[{WorldBuildVerbs.Place}: no free socket within reach of where seat {PlayerRoster.DisplayNumber(slot: slot)} aims takes '{module.Id.Value}']");
        }

        var id = module.Id.Value;
        // A module stands as solid as the creation's first placement in the document does, the template world.place
        // copies, else as the stock solid of margin 0.
        var template = definition.Placements.FirstOrDefault(predicate: placement => string.Equals(a: placement?.PrototypeId, b: id, comparisonType: StringComparison.Ordinal));
        var row = new WorldPlacement(
            Id: WorldDefinitionRows.FirstFreeId(prefix: id, taken: candidate => (WorldDefinitionRows.FindPlacement(id: candidate, placements: definition.Placements) is not null)),
            PrototypeId: id,
            Position: Vector3.Zero,
            YawDegrees: 0f,
            Scale: 1f,
            Solid: (template?.Solid ?? new WorldSolid(Margin: 0f)),
            Parent: target.Parent.Id,
            Mount: new WorldPlacementMount(
                Socket: target.Socket.Name,
                Plug: target.Plug.Name,
                Cell: ((target.Socket.Cells is null) ? null : [target.Cell.X, target.Cell.Y, target.Cell.Z]),
                Turn: target.Turn
            )
        );

        return world.Link.Submit(
            echoes: echoes,
            expectedActivation: world.Version.Activation,
            mutation: new WorldMutation.Attach(Placement: row, Principal: context.Principal),
            observe: null,
            verb: WorldBuildVerbs.Place
        );
    }
    private CommandResult BuildStrokeHandler(CommandContext context, WireArgs args, bool fill) {
        var verb = (fill ? WorldBuildVerbs.Fill : WorldBuildVerbs.Cut);
        var head = HeadBeforeAt(args: in args);

        if (head > 1) {
            return (fill ? BuildFillForms : BuildCutForms).Refuse(args: in args);
        }
        if (!TryBuildWorld(context: context, definition: out var definition, refusal: out var refusal, verb: verb, world: out var world)) {
            return refusal;
        }

        var slot = context.Slot;

        if (!TryAim(args: in args, definition: definition, direction: out var direction, point: out var point, refusal: out refusal, slot: slot, verb: verb)) {
            return refusal;
        }
        if (!WorldBuildTargets.TryStroke(brush: ((head == 1) ? args[0].ToString() : seats.BrushOf(slot: slot)), definition: definition, direction: direction, point: point, target: out var target)) {
            return CommandResult.Error(output: $"[{verb}: seat {PlayerRoster.DisplayNumber(slot: slot)} aims at no diggable creation]");
        }

        return world.Link.Submit(
            echoes: echoes,
            expectedActivation: world.Version.Activation,
            mutation: new WorldMutation.Stroke(
                Creation: target.Creation.Id.Value,
                Edit: new WorldStroke(Brush: target.Brush, Cell: [target.Cell.X, target.Cell.Y, target.Cell.Z], Fill: fill),
                Principal: context.Principal
            ),
            observe: null,
            verb: verb
        );
    }
    private IEnumerable<CommandDefinition> ConstructionVerbs() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: WorldBuildVerbs.Module,
            forms: BuildModuleForms,
            description: $"Chooses the module the acting seat's construction tool holds: {BuildModuleForms.Spelling}. A module is a creation one of whose sockets has a kind (a plug); with none chosen the seat holds the world's first. next and prev step through the world's modules in document order. Echoes the held module, its turn and the world's modules. Seat-local; nothing reaches the simulation.",
            handler: BuildModuleHandler,
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: WorldBuildVerbs.Turn,
            forms: BuildTurnForms,
            description: $"Turns the module the acting seat holds by whole steps of the socket it mounts on: {BuildTurnForms.Spelling}. The turn is read round each socket's own turns. Seat-local.",
            handler: BuildTurnHandler,
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: WorldBuildVerbs.Brush,
            forms: BuildBrushForms,
            description: $"Chooses the brush the acting seat cuts and fills with, by name across every dig the world authors: {BuildBrushForms.Spelling}. A creation whose dig names no such brush takes its first. Seat-local.",
            handler: BuildBrushHandler,
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: WorldBuildVerbs.Aim,
            forms: BuildAimForms,
            description: $"Echoes where the acting seat's next construction edit would land: {BuildAimForms.Spelling}. It names the surface the seat aims at (or the point after at, which every construction verb takes in place of the view's aim, so a script or a seat with no view reaches the same edit); the parent, socket, cell, plug and turn its held module would mount by, and the mounting point; and the diggable creation, brush, quantum cell and centre a stroke would take. The seat's view marks the same point while its page binds build.place, build.cut or build.fill. Seat-local.",
            handler: BuildAimHandler,
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: WorldBuildVerbs.Place,
            forms: BuildPlaceForms,
            description: $"Attaches the module the acting seat holds where it aims, or at the point after at: {BuildPlaceForms.Spelling}. It takes the nearest free mounting point, within one lattice step, of a socket that accepts the module's plug, at the seat's turn. Submits one Attach under the issuing principal naming the parent, socket, cell, plug and turn and no pose; the authority derives the pose, refuses a taken id, a mount the sockets refuse and, where the socket asks, a module that would meet a body, and journals it, so world.undo takes it back. The new placement is named after its creation and the first free number, and is as solid as the creation's first placement.",
            handler: BuildPlaceHandler,
            routing: CommandRouting.Simulation
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: WorldBuildVerbs.Cut,
            forms: BuildCutForms,
            description: $"Cuts a stroke into the diggable creation the acting seat aims at, or at the point after at: {BuildCutForms.Spelling}. Its brush (the one named, else the seat's, else the creation's first) is centred its depth along the aim past the surface, rounded to the creation's quantum and held within its dig's bounds. Submits one Stroke under the issuing principal naming the cell and brush; the authority appends the brush as a subtraction after the creation's authored shapes and journals it, so world.undo fills it back.",
            handler: (context, args) => BuildStrokeHandler(args: args, context: context, fill: false),
            routing: CommandRouting.Simulation
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: WorldBuildVerbs.Fill,
            forms: BuildFillForms,
            description: $"{BuildFillForms.Spelling}: fills a stroke into the diggable creation the acting seat aims at, as build.cut cuts one: the brush appended as a union in the dig's material. Where the dig asks, the authority refuses a fill that would close material onto a body.",
            handler: (context, args) => BuildStrokeHandler(args: args, context: context, fill: true),
            routing: CommandRouting.Simulation
        );
    }
}
