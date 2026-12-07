using System.Numerics;
using Puck.Commands;
using Puck.World.Authoring;
using Puck.World.Client;
using Puck.World.Protocol;

namespace Puck.World;

public sealed partial class WorldEditorCommandModule {
    /// <summary>The verb that echoes what a seat would put down where it aims.</summary>
    public const string AimCommand = "world.aim";
    /// <summary>The verb that sets the creation a building seat holds to place.</summary>
    public const string HoldCommand = "world.hold";
    /// <summary>The verb that moves a placement by whole grid steps.</summary>
    public const string NudgeCommand = "world.nudge";
    /// <summary>The verb that puts a placement down where a seat aims.</summary>
    public const string PlaceCommand = "world.place";
    /// <summary>The verb that removes a placement.</summary>
    public const string RemoveCommand = "world.remove";
    /// <summary>The verb that makes a placement the seat's current one.</summary>
    public const string SelectCommand = "world.select";
    /// <summary>The verb that turns a placement by whole angle steps.</summary>
    public const string TurnCommand = "world.turn";

    // The word that names the placement the acting seat aims at, where a verb takes a placement or a creation.
    private const string AimedToken = "aimed";

    /// <summary>The held verb that makes a seat snap the opposite way while it is held.</summary>
    public const string SnapInvertCommand = "world.snap.invert";
    private static readonly CommandForms WorldSnapInvertForms = CommandForms.Of(verb: SnapInvertCommand, "[on|off]");
    private static readonly CommandForms WorldAimForms = CommandForms.Of(verb: AimCommand, "[<creation>]");
    private static readonly CommandForms WorldHoldForms = CommandForms.Of(verb: HoldCommand, "[<creation>|next|prev|none|aimed]");
    private static readonly CommandForms WorldRemoveForms = CommandForms.Of(verb: RemoveCommand, "[<placement>|aimed] [hold]");
    private static readonly CommandForms WorldSelectForms = CommandForms.Of(verb: SelectCommand, "[<placement>|aimed|none]");
    private static readonly CommandForms WorldNudgeForms = CommandForms.Of(verb: NudgeCommand, "[<placement>] x|y|z <steps>");
    private static readonly CommandForms WorldPlaceForms = CommandForms.Of(verb: PlaceCommand, "[<creation>] [<id>]");
    private static readonly CommandForms WorldTurnForms = CommandForms.Of(verb: TurnCommand, "[<placement>] <steps>");

    private const string PlacementsPath = "placements";

    private static int? AxisOf(ReadOnlySpan<char> token) => token switch {
        "x" => 0,
        "y" => 1,
        "z" => 2,
        _ => null,
    };
    private SnapReference? ReferenceFor(WorldDefinition definition, string world, int slot, Vector3 pitch, string? excluding) =>
        WorldEditorPlacing.ReferenceFor(definition: definition, excluding: excluding, pitch: pitch, seats: seats, slot: slot, world: world);
    // The creations a building seat can hold, in the document's order: every creation a placement already shows, so the
    // palette is what the world is built from.
    private static List<string> Palette(WorldDefinition definition) {
        var seen = new HashSet<string>(comparer: StringComparer.Ordinal);
        var palette = new List<string>();

        foreach (var placement in definition.Placements) {
            if ((placement is not null) && seen.Add(item: placement.PrototypeId) && (WorldDefinitionRows.FindCreation(creations: definition.Creations, id: placement.PrototypeId) is not null)) {
                palette.Add(item: placement.PrototypeId);
            }
        }
        return palette;
    }
    private string EchoLanding(int slot, EditWorld world, in WorldEditorLanding landing) {
        var snap = seats.SnapOf(document: world.Editor, slot: slot);

        return string.Create(
            provider: System.Globalization.CultureInfo.InvariantCulture,
            $"[{AimCommand}: seat {PlayerRoster.DisplayNumber(slot: slot)} would place '{landing.PrototypeId}' at {landing.Position.X:0.###} {landing.Position.Y:0.###} {landing.Position.Z:0.###} yaw {landing.YawDegrees:0.###} scale {landing.Scale:0.###}, snap {(snap.Enabled ? "on" : "off")}, {((seats.HeldOf(slot: slot) is { } held) ? $"holding '{held}'" : "holding nothing")}{(seats.IsReadOnly(slot: slot) ? ", read-only" : string.Empty)}]");
    }
    private CommandResult AimHandler(CommandContext context, WireArgs args) {
        if (args.Count > 1) {
            return WorldAimForms.Refuse();
        }
        if (!TryEditWorld(context: context, refusal: out var refusal, verb: AimCommand, world: out var world)) {
            return refusal;
        }

        var slot = context.Slot;
        var definition = world.Definition;
        var current = ((seats.CurrentOf(slot: slot, world: world.Name) is { } id) ? WorldDefinitionRows.FindPlacement(id: id, placements: definition.Placements) : null);

        return (WorldEditorPlacing.TryLand(current: current, definition: definition, editor: world.Editor, landing: out var landing, named: ((args.Count == 1) ? args[0].ToString() : null), reason: out var reason, seats: seats, slot: slot, world: world.Name)
            ? new CommandResult(Output: EchoLanding(landing: in landing, slot: slot, world: world))
            : CommandResult.Error(output: $"[{AimCommand}: {reason}]"));
    }
    // A binding's press inverts the seat's snapping and its release ends that; a typed line says which.
    private CommandResult SnapInvertHandler(CommandContext context, WireArgs args) {
        bool inverted;

        if ((context.Origin == CommandOrigin.Binding) && (args.Count == 0)) {
            inverted = (context.Phase is CommandPhase.Started or CommandPhase.Active);
        } else if ((args.Count != 1) || !TryOnOff(token: args[0], value: out inverted)) {
            return WorldSnapInvertForms.Refuse();
        }

        seats.InvertSnap(inverted: inverted, slot: context.Slot);
        return ((context.Origin == CommandOrigin.Binding)
            ? CommandResult.None
            : new CommandResult(Output: $"[{SnapInvertCommand}: seat {PlayerRoster.DisplayNumber(slot: context.Slot)} snaps {(inverted ? "the opposite way" : "as set")}]"));
    }
    private CommandResult HoldHandler(CommandContext context, WireArgs args) {
        if (args.Count > 1) {
            return WorldHoldForms.Refuse();
        }
        if (!TryEditWorld(context: context, refusal: out var refusal, verb: HoldCommand, world: out var world)) {
            return refusal;
        }

        var slot = context.Slot;
        var seat = PlayerRoster.DisplayNumber(slot: slot);

        if (args.Count == 0) {
            return new CommandResult(Output: ((seats.HeldOf(slot: slot) is { } holding) ? $"[{HoldCommand}: seat {seat} holds '{holding}']" : $"[{HoldCommand}: seat {seat} holds nothing]"));
        }

        var token = args[0].ToString();

        if (token == "none") {
            seats.Hold(creation: null, slot: slot);
            return new CommandResult(Output: $"[{HoldCommand}: seat {seat} holds nothing]");
        }
        if (token == AimedToken) {
            if (WorldEditorPlacing.Aimed(definition: world.Definition, max: out _, min: out _, seats: seats, slot: slot) is not { } aimed) {
                return CommandResult.Error(output: $"[{HoldCommand}: seat {seat} aims at no placement]");
            }

            seats.Hold(creation: aimed.PrototypeId, like: aimed, slot: slot);
            return new CommandResult(Output: $"[{HoldCommand}: seat {seat} holds '{aimed.PrototypeId}' as '{aimed.Id}' stands]");
        }
        if (token is "next" or "prev") {
            var palette = Palette(definition: world.Definition);

            if (palette.Count == 0) {
                return CommandResult.Error(output: $"[{HoldCommand}: '{world.Name}' places no creation to hold]");
            }

            // Stepping from nothing takes the first, or back from nothing the last.
            var at = palette.IndexOf(item: (seats.HeldOf(slot: slot) ?? string.Empty));
            var next = ((at < 0) ? ((token == "next") ? 0 : (palette.Count - 1)) : (((at + ((token == "next") ? 1 : -1)) + palette.Count) % palette.Count));

            seats.Hold(creation: palette[next], slot: slot);
            return new CommandResult(Output: $"[{HoldCommand}: seat {seat} holds '{palette[next]}' ({next + 1} of {palette.Count})]");
        }
        if (WorldDefinitionRows.FindCreation(creations: world.Definition.Creations, id: token) is null) {
            return CommandResult.Error(output: $"[{HoldCommand}: no creation '{token}' in '{world.Name}']");
        }

        seats.Hold(creation: token, slot: slot);
        return new CommandResult(Output: $"[{HoldCommand}: seat {seat} holds '{token}']");
    }
    // The placement a nudge or turn acts on: the named one, else the seat's current one there.
    private bool TryTargetId(EditWorld world, int slot, string? named, string verb, out string id, out CommandResult refusal) {
        refusal = CommandResult.None;

        if ((named ?? seats.CurrentOf(slot: slot, world: world.Name)) is { } found) {
            id = found;

            return true;
        }

        id = string.Empty;
        refusal = CommandResult.Error(output: $"[{verb}: seat {PlayerRoster.DisplayNumber(slot: slot)} has no current placement; name one]");

        return false;
    }
    // Whether a nudge or turn may act on its base (the placement as its line holds it, against the world's newest known
    // state): parents compose through the frame resolver and its inverse; a live attachment, inhabitant, state
    // binding or surface projection owns its position and cannot be moved by a static translation edit.
    private static bool TryMovable(EditWorld world, WorldDefinition definition, string id, WorldPlacement? basis, string verb, out CommandResult refusal) {
        refusal = CommandResult.None;

        if (basis is null) {
            refusal = CommandResult.Error(output: $"[{verb}: no placement '{id}' in '{world.Name}']");

            return false;
        }

        if (
            (basis.Position.Reference is not null) ||
            (basis.Attach is not null) || (basis.Inhabit is not null) || (basis.Surface is not null)
        ) {
            refusal = CommandResult.Error(output: $"[{verb}: '{id}' is positioned through another row; move that instead]");

            return false;
        }

        return true;
    }
    // Edits one placement: its base is read, the edit composed on it against the world's newest known state, and
    // the edit admitted, as one step under its world's queue (WorldEditorEditQueue.Offer), then sent outside it.
    private CommandResult EditPlacement(CommandContext context, EditWorld world, string id, string verb, Func<WorldDefinition, WorldPlacement, WorldPlacement> change) {
        if (!TryTargetOf(refusal: out var refusal, source: out var source, target: out var target, verb: verb, world: world)) {
            return refusal;
        }

        var admission = target.Queue.Offer(
            compose: (WorldDeliveredDocument document, WorldPlacement? basis, bool queues, out CommandResult composeRefusal) => (TryMovable(basis: basis, definition: document.Definition, id: id, refusal: out composeRefusal, verb: verb, world: world)
                ? ComposeEdit(context: context, queues: queues, refusal: out composeRefusal, row: change(arg1: document.Definition, arg2: basis!), source: source, verb: verb, world: world)
                : null),
            id: id,
            source: source,
            verb: verb
        );

        return Admit(admission: admission, context: context, slot: context.Slot, target: target, world: world);
    }
    private CommandResult NudgeHandler(CommandContext context, WireArgs args) {
        if (args.Count is not (2 or 3)) {
            return WorldNudgeForms.Refuse();
        }

        var at = (args.Count - 2);

        if ((AxisOf(token: args[at]) is not { } axis) || !args.TryInt(index: (at + 1), value: out var steps) || (steps == 0)) {
            return WorldNudgeForms.Refuse();
        }

        if (!TryEditWorld(context: context, refusal: out var editRefusal, verb: NudgeCommand, world: out var world)) {
            return editRefusal;
        }

        var slot = context.Slot;

        if (!TryTargetId(id: out var id, named: ((at == 1) ? args[0].ToString() : null), refusal: out var refusal, slot: slot, verb: NudgeCommand, world: world)) {
            return refusal;
        }

        var unit = axis switch {
            0 => Vector3.UnitX,
            1 => Vector3.UnitY,
            _ => Vector3.UnitZ,
        };

        return EditPlacement(
            change: (definition, placement) => {
                var pitch = seats.GridOf(document: (definition.EditorRaw ?? world.Editor), slot: slot).Pitch.Value;
                var snap = seats.SnapOf(document: (definition.EditorRaw ?? world.Editor), slot: slot);
                var position = WorldDefinitionRows.ResolvedPosition(definition: definition, placement: placement);
                Vector3 moved;

                if (ReferenceFor(definition: definition, world: world.Name, excluding: id, pitch: pitch, slot: slot) is { } reference) {
                    var local = Vector3.Transform(rotation: Quaternion.Inverse(value: reference.Frame), value: (position - reference.Origin));

                    local += (unit * (steps * reference.Pitch[axis]));

                    if (snap.Enabled) {
                        local = GridSnap.SnapToWorldLattice(p: local, pitch: (reference.Pitch * unit));
                    }

                    moved = (reference.Origin + Vector3.Transform(rotation: reference.Frame, value: local));
                } else {
                    moved = (position + (unit * (steps * pitch[axis])));

                    if (snap.Enabled) {
                        moved = GridSnap.SnapToWorldLattice(p: moved, pitch: (pitch * unit));
                    }
                }

                return WorldPlacementFrameCompilation.WithWorldPosition(definition, placement, moved);
            },
            context: context,
            id: id,
            verb: NudgeCommand,
            world: world
        );
    }
    private CommandResult PlaceHandler(CommandContext context, WireArgs args) {
        if (args.Count > 2) {
            return WorldPlaceForms.Refuse();
        }

        if (!TryEditWorld(context: context, refusal: out var editRefusal, verb: PlaceCommand, world: out var world)) {
            return editRefusal;
        }

        if (!TryTargetOf(refusal: out var targetRefusal, source: out var source, target: out var target, verb: PlaceCommand, world: world)) {
            return targetRefusal;
        }

        var slot = context.Slot;
        var currentId = seats.CurrentOf(slot: slot, world: world.Name);
        var named = ((args.Count >= 1) ? args[0].ToString() : null);
        var namedId = ((args.Count == 2) ? args[1].ToString() : null);

        // The id, asked for or minted as the creation's name and the first number neither the document the source delivers
        // now nor any edit holds, is chosen with the edit's admission, so two places before any verdict never share one.
        var admission = target.Queue.OfferNew(
            compose: (WorldDeliveredDocument document, Func<string, WorldPlacement?> latest, Func<string, bool> taken, Func<string, string> mint, out CommandResult refusal) => {
                var definition = document.Definition;

                // What the seat's preview drew: the same landing, against the document the edit is admitted on.
                if (!WorldEditorPlacing.TryLand(current: ((currentId is not null) ? latest(arg: currentId) : null), definition: definition, editor: (definition.EditorRaw ?? world.Editor), landing: out var landing, named: named, reason: out var reason, seats: seats, slot: slot, world: world.Name)) {
                    refusal = CommandResult.Error(output: $"[{PlaceCommand}: {reason}]");

                    return null;
                }

                if ((namedId is not null) && taken(arg: namedId)) {
                    refusal = CommandResult.Error(output: $"[{PlaceCommand}: a placement '{namedId}' already exists]");

                    return null;
                }

                return ComposeEdit(
                    context: context,
                    queues: false,
                    refusal: out refusal,
                    row: new WorldPlacement(
                        Id: (namedId ?? mint(arg: landing.PrototypeId)),
                        Position: landing.Position,
                        PrototypeId: landing.PrototypeId,
                        Scale: landing.Scale,
                        Solid: landing.Solid,
                        YawDegrees: landing.YawDegrees
                    ),
                    source: source,
                    verb: PlaceCommand,
                    world: world
                );
            },
            source: source,
            verb: PlaceCommand
        );

        return Admit(admission: admission, context: context, slot: slot, target: target, world: world);
    }
    // The placement a word names for the acting seat: the one it aims at for the aimed word or none, else the id.
    private bool TryNamedOrAimed(EditWorld world, int slot, string? named, string verb, out string id, out CommandResult refusal) {
        refusal = CommandResult.None;

        if ((named is not null) && (named != AimedToken)) {
            id = named;

            return true;
        }
        if (WorldEditorPlacing.Aimed(definition: world.Definition, max: out _, min: out _, seats: seats, slot: slot) is { } aimed) {
            id = aimed.Id;

            return true;
        }

        id = string.Empty;
        refusal = CommandResult.Error(output: $"[{verb}: seat {PlayerRoster.DisplayNumber(slot: slot)} aims at no placement; name one]");

        return false;
    }
    private CommandResult SelectHandler(CommandContext context, WireArgs args) {
        if (args.Count > 1) {
            return WorldSelectForms.Refuse();
        }
        if (!TryEditWorld(context: context, refusal: out var refusal, verb: SelectCommand, world: out var world)) {
            return refusal;
        }

        var slot = context.Slot;
        var seat = PlayerRoster.DisplayNumber(slot: slot);

        if (args.Count == 0) {
            return new CommandResult(Output: ((seats.CurrentOf(slot: slot, world: world.Name) is { } current)
                ? $"[{SelectCommand}: seat {seat}'s current placement in '{world.Name}' is '{current}']"
                : $"[{SelectCommand}: seat {seat} has no current placement in '{world.Name}']"));
        }
        if (args.Is(index: 0, value: "none")) {
            seats.SetCurrent(placement: null, slot: slot, world: world.Name);

            return new CommandResult(Output: $"[{SelectCommand}: seat {seat} has no current placement in '{world.Name}']");
        }
        if (!TryNamedOrAimed(id: out var id, named: args[0].ToString(), refusal: out refusal, slot: slot, verb: SelectCommand, world: world)) {
            return refusal;
        }
        if (WorldDefinitionRows.FindPlacement(id: id, placements: world.Definition.Placements) is null) {
            return CommandResult.Error(output: $"[{SelectCommand}: no placement '{id}' in '{world.Name}']");
        }

        seats.SetCurrent(placement: id, slot: slot, world: world.Name);

        return new CommandResult(Output: $"[{SelectCommand}: seat {seat}'s current placement in '{world.Name}' is '{id}']");
    }
    private CommandResult RemoveHandler(CommandContext context, WireArgs args) {
        var holds = ((args.Count > 0) && args.Is(index: (args.Count - 1), value: "hold"));
        var named = (args.Count - (holds ? 1 : 0));

        if (named > 1) {
            return WorldRemoveForms.Refuse();
        }
        if (!TryEditWorld(context: context, refusal: out var editRefusal, verb: RemoveCommand, world: out var world)) {
            return editRefusal;
        }

        var slot = context.Slot;

        if (!TryNamedOrAimed(id: out var id, named: ((named == 1) ? args[0].ToString() : null), refusal: out var refusal, slot: slot, verb: RemoveCommand, world: world) ||
            !TryTargetOf(refusal: out refusal, source: out var source, target: out var target, verb: RemoveCommand, world: world)) {
            return refusal;
        }

        WorldPlacement? removed = null;
        var admission = target.Queue.Offer(
            compose: (WorldDeliveredDocument document, WorldPlacement? basis, bool queues, out CommandResult composeRefusal) => {
                if (basis is null) {
                    composeRefusal = CommandResult.Error(output: $"[{RemoveCommand}: no placement '{id}' in '{world.Name}']");

                    return null;
                }

                removed = basis;

                return ComposeRemoval(context: context, queues: queues, refusal: out composeRefusal, row: basis, source: source, verb: RemoveCommand, world: world);
            },
            id: id,
            source: source,
            verb: RemoveCommand
        );
        var result = Admit(admission: admission, context: context, slot: slot, target: target, world: world);

        // The seat takes up what it removed, as it stood, so placing it again moves it.
        if (holds && !result.IsError && (removed is not null)) {
            seats.Hold(creation: removed.PrototypeId, like: removed, slot: slot);
        }

        return result;
    }
    private IEnumerable<CommandDefinition> PlacementVerbs() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: RemoveCommand,
            description: $"Removes a placement: {WorldRemoveForms.Spelling}. With no placement named, or {AimedToken}, it removes the one the acting seat aims at: the placement whose material holds the first solid surface the seat's aim meets, the smallest when several do. With hold, the seat then holds the removed creation as it stood (its scale, yaw and solidity), so {PlaceCommand} puts it down again elsewhere: a move. The world refuses a removal that would leave another row without its parent. world.undo puts the placement back.",
            forms: WorldRemoveForms,
            handler: RemoveHandler,
            routing: CommandRouting.Simulation
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: SelectCommand,
            description: $"Makes a placement the acting seat's current one, which {NudgeCommand}, {TurnCommand} and world.snap reference act on when they name none: {WorldSelectForms.Spelling}. {AimedToken} takes the placement the seat aims at; none clears it. Bare, it echoes the current placement. Submits nothing.",
            forms: WorldSelectForms,
            handler: SelectHandler,
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: PlaceCommand,
            description: $"Puts a placement down where the acting seat aims: {WorldPlaceForms.Spelling}. It lands on the first solid surface the seat's pointer ray meets in the presentation's static field, or, with no pointer over the view, the ray through the middle of the view; else {WorldEditorPlacing.AheadDistance} units ahead of the camera. With snapping on, the position snaps to the grid (or the captured reference's lattice) through GridSnap, and with surface snapping on it rests on the surface under the snapped column. With no creation it places the one the seat holds ({HoldCommand}), exactly where the seat's preview stands, else another of the seat's current placement's creation; with no id it names the placement after its creation and the first free number. It copies the scale, yaw and solidity of the seat's current placement of that creation, else the first placement of it, else unit scale, no yaw and a solid of margin 0; a held creation adds the yaw it is held at. Submits one placements upsert through world.row.set's section upsert under the issuing principal; the verdict arrives deferred, and world.undo takes it back. The placement becomes the seat's current one.",
            forms: WorldPlaceForms,
            handler: PlaceHandler,
            routing: CommandRouting.Simulation
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: HoldCommand,
            description: $"Sets the creation the acting seat holds to place: {WorldHoldForms.Spelling}. While a building seat holds one, its own view previews it where {PlaceCommand} would put it, following the seat's aim, grid and snapping; no other view, and no authority, sees the preview. next and prev step through the creations the world's placements show, in document order; none holds nothing; aimed holds the creation of the placement the seat aims at, to be placed as that placement stands (its scale, yaw and solidity). Bare, it echoes what the seat holds. Presentation state: nothing is submitted.",
            forms: WorldHoldForms,
            handler: HoldHandler,
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: SnapInvertCommand,
            description: $"Makes the acting seat snap the opposite way while held: {WorldSnapInvertForms.Spelling}. Bound plainly, a press inverts the seat's snapping and the release ends it, so one modifier places freely while snapping is on and on the grid while it is off; typed, on and off say which. The seat's preview and {PlaceCommand} follow it at once. Never saved: world.save folds the seat's own snapping.",
            forms: WorldSnapInvertForms,
            handler: SnapInvertHandler,
            held: true,
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: AimCommand,
            description: $"Echoes what {PlaceCommand} would put down for the acting seat now and submits nothing: {WorldAimForms.Spelling}. Names the creation, the landing position, yaw and scale, whether snapping is on, what the seat holds and whether its principal may edit: the same landing the seat's preview draws.",
            forms: WorldAimForms,
            handler: AimHandler,
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: NudgeCommand,
            description: $"Moves a placement by whole grid steps: {WorldNudgeForms.Spelling} (the seat's current placement when none is named). A step is the seat's grid pitch on that axis, along the world axes, or along the captured reference's own axes and lattice when the seat has one; with snapping on, the moved axis lands on the lattice. A placement positioned through another row (a parent, an attachment, a board) is refused by name. Submits one placements upsert through world.row.set's section upsert under the issuing principal; world.undo takes it back. The placement becomes the seat's current one.",
            forms: WorldNudgeForms,
            handler: NudgeHandler,
            routing: CommandRouting.Simulation
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: TurnCommand,
            description: $"Turns a placement about the vertical axis by whole angle steps: {WorldTurnForms.Spelling} (the seat's current placement when none is named). A step is the seat's snapping angle; with snapping on, the yaw lands on a whole multiple of it. While the seat holds a creation ({HoldCommand}) and names no placement, it turns what the seat holds instead, which the seat's preview shows, and submits nothing. Otherwise submits one placements upsert through world.row.set's section upsert under the issuing principal; world.undo takes it back. The placement becomes the seat's current one.",
            forms: WorldTurnForms,
            handler: TurnHandler,
            routing: CommandRouting.Simulation
        );
    }
    private CommandResult TurnHandler(CommandContext context, WireArgs args) {
        if ((args.Count is not (1 or 2)) || !args.TryInt(index: (args.Count - 1), value: out var steps) || (steps == 0)) {
            return WorldTurnForms.Refuse();
        }

        if (!TryEditWorld(context: context, refusal: out var editRefusal, verb: TurnCommand, world: out var world)) {
            return editRefusal;
        }

        var slot = context.Slot;

        // A seat holding a creation turns what it holds, which its preview shows, unless it names a placement.
        if ((args.Count == 1) && (seats.HeldOf(slot: slot) is { } held)) {
            seats.TurnHold(degrees: (steps * seats.SnapOf(document: world.Editor, slot: slot).AngleStepDegrees), slot: slot);

            return new CommandResult(Output: string.Create(provider: System.Globalization.CultureInfo.InvariantCulture, $"[{TurnCommand}: seat {PlayerRoster.DisplayNumber(slot: slot)} holds '{held}' at yaw {seats.HeldYawOf(slot: slot):0.###}]"));
        }

        if (!TryTargetId(id: out var id, named: ((args.Count == 2) ? args[0].ToString() : null), refusal: out var refusal, slot: slot, verb: TurnCommand, world: world)) {
            return refusal;
        }

        return EditPlacement(
            change: (definition, placement) => {
                var snap = seats.SnapOf(document: (definition.EditorRaw ?? world.Editor), slot: slot);
                var yaw = (placement.YawDegrees + (steps * snap.AngleStepDegrees));

                if (snap.Enabled) {
                    yaw = GridSnap.SnapYawDegrees(stepDegrees: snap.AngleStepDegrees, yawDegrees: yaw);
                }

                return (placement with { YawDegrees = (yaw % 360f) });
            },
            context: context,
            id: id,
            verb: TurnCommand,
            world: world
        );
    }
}
