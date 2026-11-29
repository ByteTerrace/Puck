using Puck.Commands;
using Puck.World.Client;
using Puck.World.Protocol;

namespace Puck.World;

internal sealed partial class PlayerCommandModule {
    private static readonly CommandForms PlayerBuildForms = CommandForms.Of(verb: WorldEditorBindings.ToggleCommand, SeatForm);
    private static readonly CommandForms PlayerFrameForms = CommandForms.Of(verb: FrameCommand, SeatForm);
    private static readonly CommandForms PlayerModeForms = CommandForms.Of(verb: ModeCommand, "<family> <state> [seat]", "<family> [seat]");
    private static readonly CommandForms PlayerCameraForms = CommandForms.Of(verb: CameraCommand, SeatForm);

    private CommandResult ModeHandler(CommandContext context, WireArgs args) {
        if (args.Count is (< 1 or > 3)) {
            return PlayerModeForms.Refuse(args: in args);
        }

        var family = args[0].ToString();

        if (args.Count == 1) {
            var (readSlot, readError) = SeatCommandArgs.ResolveSlot(
                args: in args,
                at: 1,
                context: context,
                verb: ModeCommand
            );

            if (readError is { } resolveReadError) {
                return resolveReadError;
            }

            return ReadMode(
                family: family,
                slot: readSlot
            );
        }

        // The two-token fold: an integer 1..MaxSlots second token reads that seat back; anything else is a state
        // for the resolved seat. A state named like a seat index stays reachable through the three-token form.
        if (
            (args.Count == 2) &&
            WorldArgs.TryParseIndex(
            args: args,
            at: 1,
            fallback: null,
            max: PlayerRoster.MaxSlots,
            min: 1,
            value: out var readSeat
        )
        ) {
            return ReadMode(
                family: family,
                slot: PlayerRoster.SlotFromDisplay(number: readSeat)
            );
        }

        var state = args[1].ToString();

        var (slot, error) = SeatCommandArgs.ResolveSlot(
            args: in args,
            at: 2,
            context: context,
            verb: ModeCommand
        );

        if (error is { } resolveError) {
            return resolveError;
        }

        if (m_seatBindings.TryResolveMode(
            family: family,
            slot: slot
        ) is not { } modeFamily) {
            return CommandResult.Error(output: $"[{ModeCommand}: seat {PlayerRoster.DisplayNumber(slot: slot)}'s document declares no family '{family}']");
        }

        WorldSeatModeState? targetState = null;

        foreach (var candidate in modeFamily.States) {
            if (string.Equals(
                a: candidate.Name,
                b: state,
                comparisonType: StringComparison.Ordinal
            )) {
                targetState = candidate;

                break;
            }
        }

        if (targetState is null) {
            var admissible = string.Join(
                separator: ", ",
                values: modeFamily.States.Select(selector: static candidate => candidate.Name)
            );

            return CommandResult.Error(output: $"[{ModeCommand}: family '{family}' has no state '{state}' — {admissible}]");
        }

        return ApplyMode(
            context: context,
            modeFamily: modeFamily,
            slot: slot,
            targetState: targetState,
            verb: ModeCommand
        );
    }
    // Authority-owned modes submit an ordered selection (or toggle); the authority reports its actual outcome.
    // Presentation families publish locally through the same handler.
    private CommandResult ApplyMode(CommandContext context, WorldSeatModeFamily modeFamily, WorldSeatModeState targetState, int slot, string verb, bool toggle = false) {
        var family = modeFamily.Name;

        var authoritative = m_seatBindings.IsAuthoritativeMode(slot, family);
        if (authoritative && seatRouter.TryRoute(slot: slot) is { } inputRoute) {
            inputRoute.Endpoint.Submissions.SubmitCommand(command: new WorldCommand.SelectInputState(context.Principal,
                inputRoute.EntityIndex, m_roster.PrincipalOf(slot: slot), family, targetState.Name, context.Activation, Toggle: toggle));
            return CommandResult.None;
        }
        if (authoritative) {
            return CommandResult.Error(output: $"[{verb}: seat {PlayerRoster.DisplayNumber(slot: slot)} has no authority route]");
        }

        if (toggle && m_seatBindings.ModeState(slot, family) == targetState.Name) {
            targetState = modeFamily.States.First(state => state.Name == modeFamily.DefaultState);
        }
        m_seatBindings.SetContextState(
            family: family,
            slot: slot,
            state: targetState.Name
        );

        return SeatCommandArgs.Echo(
            detail: $"'{family}' = '{targetState.Name}'",
            slot: slot,
            verb: verb
        );
    }
    // The no-token Free Cam toggle a wheel sector or a pad chord fires. It resolves the seat's own camera-targeting
    // family/state from the routed document (never a hard-coded family name) and flips between that state and the
    // family's authored default. The authority derives the toggle from its current selection, never the mirror.
    private CommandResult CameraHandler(CommandContext context, WireArgs args) {
        if (args.Count > 1) {
            return PlayerCameraForms.Refuse();
        }

        var (slot, error) = SeatCommandArgs.ResolveSlot(
            args: in args,
            at: 0,
            context: context,
            verb: CameraCommand
        );

        if (error is { } resolveError) {
            return resolveError;
        }

        if (m_seatBindings.TryResolveCameraMode(slot: slot) is not { } camera) {
            return CommandResult.Error(output: $"[{CameraCommand}: seat {PlayerRoster.DisplayNumber(slot: slot)}'s document declares no possession with a camera program]");
        }

        return ApplyMode(
            context: context,
            modeFamily: camera.Family,
            slot: slot,
            targetState: camera.State,
            verb: CameraCommand,
            toggle: true
        );
    }
    private CommandResult FrameHandler(CommandContext context, WireArgs args) {
        if (args.Count > 1) {
            return PlayerFrameForms.Refuse();
        }

        var (slot, error) = SeatCommandArgs.ResolveSlot(
            args: in args,
            at: 0,
            context: context,
            verb: FrameCommand
        );

        if (error is { } resolveError) {
            return resolveError;
        }
        if (!m_anchor.ToggleFrame(slot: slot)) {
            return CommandResult.Error(output: $"[{FrameCommand}: seat {PlayerRoster.DisplayNumber(slot: slot)} has no alternate screen view]");
        }

        return SeatCommandArgs.Echo(
            detail: $"view = {m_anchor.Frame(slot).ToString().ToLowerInvariant()}",
            slot: slot,
            verb: FrameCommand
        );
    }
    // The no-token build toggle a key or button fires: the seat's editor family flips between play and build through
    // the same ApplyMode player.mode editor takes. A seat whose principal may not change the placements still builds,
    // and the echo says it is read-only, as its refused edits will.
    private CommandResult BuildHandler(CommandContext context, WireArgs args) {
        var (slot, error) = SeatCommandArgs.ResolveSlot(
            args: in args,
            at: 0,
            context: context,
            verb: WorldEditorBindings.ToggleCommand
        );

        if (error is { } resolveError) {
            return resolveError;
        }

        if (m_seatBindings.EditorMode(slot) is not { } mode ||
            m_seatBindings.TryResolveMode(slot, mode.Family) is not { } family ||
            family.States.FirstOrDefault(state => state.Name == mode.ActiveState) is not { } target) {
            return CommandResult.Error(output: $"[{WorldEditorBindings.ToggleCommand}: the routed world has no editor mode]");
        }

        var result = ApplyMode(context, family, target, slot, WorldEditorBindings.ToggleCommand, toggle: true);

        return ((m_seatBindings.IsBuilding(slot: slot) && !m_server.Grants.Allows(
            capability: WorldCapability.Mutate,
            principal: context.Principal,
            subject: GrantSubject.Section(section: WorldSection.Placements)
        ).IsAllowed)
            ? (result with { Output = $"{result.Output}\n[{WorldEditorBindings.ToggleCommand}: read-only — {context.Principal.Describe()} cannot mutate placements]" })
            : result);
    }
    private IEnumerable<CommandDefinition> ModeVerbs() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: WorldEditorBindings.ToggleCommand,
            description: $"Toggles the routed world’s authored editor mode. {PlayerBuildForms.Spelling} (seat 1..{PlayerRoster.MaxSlots}, default 1).",
            forms: PlayerBuildForms,
            handler: BuildHandler,
            routing: CommandRouting.Simulation
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: FrameCommand,
            description: $"Cycles through the engaged screen’s authored views. {PlayerFrameForms.Spelling} (seat 1..{PlayerRoster.MaxSlots}, default 1).",
            forms: PlayerFrameForms,
            handler: FrameHandler,
            routing: CommandRouting.Immediate
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: CameraCommand,
            forms: PlayerCameraForms,
            description: $"Toggles the seat’s authored possession with a camera program. {PlayerCameraForms.Spelling} (seat 1..{PlayerRoster.MaxSlots}, default 1).",
            handler: CameraHandler,
            routing: CommandRouting.Simulation
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: ModeCommand,
            forms: PlayerModeForms,
            description: $"Reads or selects a state in an authored seat mode family. {PlayerModeForms.Spelling}. A state can assign a possessed placement by seat and select a named camera program.",
            handler: ModeHandler,
            routing: CommandRouting.Simulation
        );
    }
    private CommandResult ReadMode(int slot, string family) {
        if (m_seatBindings.TryResolveMode(
            family: family,
            slot: slot
        ) is null) {
            return CommandResult.Error(output: $"[{ModeCommand}: seat {PlayerRoster.DisplayNumber(slot: slot)}'s document declares no family '{family}']");
        }

        var state = (m_seatBindings.ModeState(
            family: family,
            slot: slot
        ) ?? "(unpublished)");

        return SeatCommandArgs.Echo(
            detail: $"'{family}' = '{state}'",
            slot: slot,
            verb: ModeCommand
        );
    }
}
