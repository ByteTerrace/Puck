using Puck.Commands;
using Puck.World.Client;

namespace Puck.World;

/// <summary>Seat cursor and camera drag commands. Only a binding can supply cursor movement or contact.
/// A headless seat can still hold a drag without a presented cursor.</summary>
public sealed class WorldPointerCommandModule(PlayerRoster roster, WorldSeatViewInput? viewInput = null) : ICommandModule {
    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "player.pointer.move",
            description: "Moves the seat cursor from a held two-axis control. Positive Y moves up.",
            valueKind: CommandValueKind.Axis2D,
            handler: context => {
                if (context.Origin != CommandOrigin.Binding) {
                    return CommandResult.Error(output: "[player.pointer.move: requires a bound two-axis control]");
                }
                viewInput?.DrivePointer(device: context.DeviceId, slot: context.Slot, stick: context.Value.AsAxis2D);
                return CommandResult.None;
            }
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "player.pointer.press",
            description: "Holds the primary pointer button at the seat cursor for drag and surface capture.",
            valueKind: CommandValueKind.Digital,
            held: true,
            handler: context => {
                if (context.Origin != CommandOrigin.Binding) {
                    return CommandResult.Error(output: "[player.pointer.press: requires a bound button]");
                }
                viewInput?.DrivePointer(
                    device: context.DeviceId,
                    button: context.Phase,
                    slot: context.Slot,
                    stick: default
                );
                return CommandResult.None;
            }
        );
        yield return CommandDefinition.Verb(
            routing: CommandRouting.Simulation,
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: PlayerCommandNames.OrbitCommand,
            description: "Held: while down, pointer motion orbits the seat camera (yaw/pitch at seatDefaults.seatCameraFeel's pointer sensitivities); the body is untouched. Bind it once — the router delivers the release to a held verb. Presentation-only: nothing reaches the sim.",
            valueKind: CommandValueKind.Digital,
            held: true,
            handler: context => {
                WorldDragMotion.Hold(
                    drag: viewInput?.Drag,
                    held: held => roster.Seat(slot: context.Slot)?.SetOrbit(held: held),
                    phase: context.Phase,
                    slot: context.Slot
                );

                return CommandResult.None;
            }
        );
        yield return CommandDefinition.Verb(
            routing: CommandRouting.Simulation,
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: PlayerCommandNames.SteerCommand,
            description: "Held: while down, pointer motion orbits the seat camera AND the body faces where the camera looks — the seat composes the camera facing into the world's FaceX/FaceY/FaceZ channels each tick and the sim's facing snap turns the body (needs those channels and views.seatControl.yawReference World; the validator refuses a binding without them). Bind it once, like player.orbit.",
            valueKind: CommandValueKind.Digital,
            held: true,
            handler: context => {
                WorldDragMotion.Hold(
                    drag: viewInput?.Drag,
                    held: held => roster.Seat(slot: context.Slot)?.SetSteer(held: held),
                    phase: context.Phase,
                    slot: context.Slot
                );

                return CommandResult.None;
            }
        );
    }
}
