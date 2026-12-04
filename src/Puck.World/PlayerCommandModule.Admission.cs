using Puck.Commands;
using Puck.Maths;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

internal sealed partial class PlayerCommandModule {
    private static readonly CommandForms PlayerJoinForms = CommandForms.Of(verb: "player.join", "[n]", "<profile> [n]");
    private static readonly CommandForms PlayerLeaveForms = CommandForms.Of(verb: "player.leave", LeaveForm);
    private static readonly CommandForms PlayerIdentityForms = CommandForms.Of(verb: "player.identity", IdentityForm);
    // A device gesture moves the pressing device. A bound press carries the seat's own device; typed text names the
    // host's keyboard, which only the console may move, so a seat's typed line is refused rather than moving it.
    private static bool MovesAnotherSeatsDevice(CommandContext context) =>
        ((context.Origin == CommandOrigin.Text) && (context.Principal.Kind != PrincipalKind.Console));
    private static CommandResult RefuseOthersDevice(string verb) =>
        CommandResult.Error(output: $"[{verb}: a seat moves its own device by pressing it; typed text names the host's keyboard, which only the console moves]");
    private CommandResult ClaimHandler(CommandContext context) {
        if (MovesAnotherSeatsDevice(context: context)) { return RefuseOthersDevice(verb: ClaimCommand); }

        // The target slot rides the binding's Axis1D value as a 1-based player number (the clean scalar constant a
        // CommandBinding carries — CommandValue.Axis(float)); a typed invocation with no value is a no-op. This
        // decodes an authored integer constant, not a continuous stick axis, so it keeps float->MathF.Round rather
        // than routing through the fixed-point quantization doors: MathF.Round's default mode is ties-to-even
        // (banker's rounding), stated here so the decode's mapping is explicit rather than inherited silently.
        var player = ((int)MathF.Round(x: context.Value.AsAxis1D));

        if (
            (player < 1) ||
            (player > PlayerRoster.MaxSlots)
        ) {
            return CommandResult.None;
        }

        var targetSlot = PlayerRoster.SlotFromDisplay(number: player);

        // context.Principal is the ingress-stamped identity for the PRESSING device's own lane — a handler
        // reads this, it never constructs one (CommandContext.Principal's own rule). AssignDevice decides whether
        // this identity (an already-bound device relocating) or self-provisioning (an unbound device's bootstrap)
        // governs the target — see its own remarks.
        return DescribeAssign(
            caller: context.Principal,
            verb: ClaimCommand,
            outcome: m_roster.AssignDevice(
                device: context.DeviceId,
                targetSlot: targetSlot,
                actingPrincipal: context.Principal
            ),
            slot: targetSlot
        );
    }
    private CommandResult ConfirmHandler(CommandContext context) {
        // A slot under an exclusive TryClaimSlot hold (the editor, a replay device, a test harness) never seats or
        // confirms through the ordinary human gesture path: the slot-addressed ConfirmInputSlot below carries no
        // device identity at all, so it cannot consult the device-keyed m_programmaticDevices exclusion the way
        // PlayerRoster.Confirm(InputDeviceId) does — making that guard dead on exactly this pushed/lane-addressed
        // path. PlayerRoster.IsClaimed is the slot-scoped equivalent, and it is what must gate here.
        if (
            (context.Origin == CommandOrigin.Binding) &&
            context.AssignedSlot &&
            m_roster.IsClaimed(slot: context.Slot)
        ) {
            return CommandResult.None;
        }

        // Physical/snapshot input is lane-addressed. A text invocation deliberately retains the documented local
        // keyboard-device behavior (player.assign may have moved it since boot).
        if (
            (context.Origin == CommandOrigin.Binding) &&
            context.AssignedSlot &&
            m_roster.IsJoined(slot: context.Slot) &&
            !m_roster.IsPending(slot: context.Slot)
        ) {
            return DescribeConfirm(
                outcome: ConfirmOutcome.Seated,
                slot: context.Slot,
                device: null,
                actingPrincipal: context.Principal
            );
        }

        // context.Principal names the real submitter either way: for the physical/lane-addressed branch it
        // resolves through PrincipalOf(context.Slot) — the pressing lane's own identity, correct self-service; for
        // the text/device-keyed branch it is Console, the operator confirming context.DeviceId on its behalf.
        var actingPrincipal = context.Principal;

        var (outcome, slot) = ((context.Origin == CommandOrigin.Binding)
            ? ConfirmInputSlot(
                slot: context.Slot,
                actingPrincipal: actingPrincipal,
                device: context.DeviceId
            )
            : m_roster.Confirm(
                device: context.DeviceId,
                actingPrincipal: actingPrincipal
            )
        );

        return DescribeConfirm(
            outcome: outcome,
            slot: slot,
            device: context.DeviceId,
            actingPrincipal: actingPrincipal
        );
    }
    private (ConfirmOutcome Outcome, int Slot) ConfirmInputSlot(int slot, Principal actingPrincipal, InputDeviceId device) {
        if (!m_roster.IsJoined(slot: slot)) {
            return (m_roster.JoinPending(
                actingPrincipal: actingPrincipal,
                origin: ParticipantOrigin.Device,
                slot: slot
            ) switch {
                JoinResult.Ok => (Outcome: ConfirmOutcome.Joined, Slot: slot),
                JoinResult.Denied => (Outcome: ConfirmOutcome.Denied, Slot: slot),
                _ => (Outcome: ConfirmOutcome.Ignored, Slot: -1),
            });
        }

        return m_roster.Confirm(
            actingPrincipal: actingPrincipal,
            device: device,
            slot: slot
        );
    }
    private CommandResult CycleHandler(CommandContext context) {
        if (MovesAnotherSeatsDevice(context: context)) { return RefuseOthersDevice(verb: CycleCommand); }
        // context.Principal is the ingress-stamped identity for THIS lane (the pressing device's own
        // current/source seat, if any) — consumed here, never reconstructed. CycleDevice/AssignDevice decide
        // internally whether it or self-provisioning governs the target, since only they know whether the device
        // was already bound (see AssignDevice's own remarks).
        var (outcome, slot) = m_roster.CycleDevice(
            device: context.DeviceId,
            actingPrincipal: context.Principal
        );

        return DescribeAssign(
            caller: context.Principal,
            outcome: outcome,
            slot: slot,
            verb: "player.cycle"
        );
    }
    // Format a device-reassignment outcome, echoing the roster on a change. Each Ignored-shaped outcome gets its OWN
    // accurate reason (see AssignOutcome's own remarks) rather than one hardcoded "roster is full" text that used to
    // print even when the real cause was an exclusively-claimed device or target slot.
    private CommandResult DescribeAssign(string verb, AssignOutcome outcome, int slot, Principal caller) => PlayerAssignmentCommand.Describe(
        caller: caller,
        outcome: outcome,
        roster: m_roster,
        slot: slot,
        verb: verb
    );
    private CommandResult DescribeConfirm(ConfirmOutcome outcome, int slot, InputDeviceId? device, Principal actingPrincipal) {

        return (outcome switch {
            ConfirmOutcome.Confirmed => new CommandResult(Output: $"[player.confirm: player {PlayerRoster.DisplayNumber(slot: slot)} confirmed] {m_roster.Describe(caller: actingPrincipal)}"),
            ConfirmOutcome.Joined => new CommandResult(Output: $"[player.confirm: player {PlayerRoster.DisplayNumber(slot: slot)} joined pending] {m_roster.Describe(caller: actingPrincipal)}"),
            ConfirmOutcome.Seated when (device is { } source) => new CommandResult(Output: $"[player.confirm: {m_roster.DeviceToken(device: source)} seated with player {PlayerRoster.DisplayNumber(slot: slot)}]"),
            ConfirmOutcome.Seated => new CommandResult(Output: $"[player.confirm: player {PlayerRoster.DisplayNumber(slot: slot)} seated]"),
            ConfirmOutcome.AlreadyActive => new CommandResult(Output: $"[player.confirm: player {PlayerRoster.DisplayNumber(slot: slot)} is already active]"),
            ConfirmOutcome.Denied => CommandResult.Error(output: $"[player.confirm: {actingPrincipal.Describe()} cannot confirm player {PlayerRoster.DisplayNumber(slot: slot)} — see world.why]"),
            _ => CommandResult.Error(output: $"[player.confirm: the roster is full ({m_roster.LocalSeats} declared local seat(s), population.localSeats)]"),
        });
    }
    // The device-driven roster gestures — confirm/cycle/claim — routed by the pressing device's id. Confirm (South /
    // Enter) promotes the pending player owning the device; cycle (Start) rotates that device to the next slot;
    // claim (F1..F4) moves the keyboard onto the slot carried as the binding's Axis1D value. Bound in Program; over
    // stdin they act on the keyboard (the default device id).
    private IEnumerable<CommandDefinition> GestureVerbs() {
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "player.profile.step",
            description: "Steps through profiles for a pending seat when the bound signed axis crosses seatDefaults.pickerThreshold. Negative steps back.",
            valueKind: CommandValueKind.Axis1D,
            routing: CommandRouting.Simulation,
            handler: context => {
                m_roster.PickProfile(context.Slot, FixedQ4816.FromDouble(context.Value.AsAxis1D), context.Principal);
                return CommandResult.None;
            }
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: ConfirmCommand,
            description: "Confirms the pending player owning the pressing device, promoting it to active on its candidate profile (South / Enter). A first press from an unmapped device joins it; a second confirms. Over stdin it acts on the keyboard.",
            valueKind: CommandValueKind.Digital,
            handler: ConfirmHandler
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Local,
            bindability: CommandBindability.Bindable,
            name: CycleCommand,
            description: "Rotates the pressing device to the next player slot, wrapping 1→2→3→4→1. Onto an empty slot it creates a pending player; onto an occupied one it joins that team. Over stdin it cycles the keyboard.",
            valueKind: CommandValueKind.Digital,
            handler: CycleHandler
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Local,
            bindability: CommandBindability.Bindable,
            name: ClaimCommand,
            description: "Moves the keyboard onto the player slot carried as the binding's value (F1..F4). Onto an empty slot it creates a pending player; onto an occupied one it joins that team; onto its own slot a no-op.",
            valueKind: CommandValueKind.Axis1D,
            handler: ClaimHandler
        );
    }
    private CommandResult JoinHandler(CommandContext context, WireArgs args) {
        if (!TryStripInstanceToken(
            args: in args,
            context: context,
            error: out var tokenError,
            target: out var instanceTarget,
            verb: "player.join"
        )) {
            return tokenError!.Value;
        }

        // The instance-targeted form keeps the instance seat table's OWN exact grammar/semantics — a required
        // 1-based local seat (never a population entry, never auto-picked) and an optional trailing identity name —
        // rather than the boot form's either-order profile-then-slot convenience, which seat.enter never had.
        if (instanceTarget.Instance is { } instance) {
            if (instanceTarget.EffectiveCount is (< 1 or > 2)) {
                return CommandResult.Error(output: $"[player.join: instance-targeted form expects <slot> [identity], before instance:<name> — slot is 1..{WorldBodiesLimits.LocalSeatCount}]");
            }

            if (
                !args.TryInt(
                index: 0,
                value: out var instanceSlot
            ) ||
                (instanceSlot < 1) ||
                (instanceSlot > WorldBodiesLimits.LocalSeatCount)
            ) {
                return CommandResult.Error(output: $"[player.join: instance-targeted <slot> must be an integer 1..{WorldBodiesLimits.LocalSeatCount}]");
            }

            var instanceIdentity = ((instanceTarget.EffectiveCount == 2)
                ? args[1].ToString()
                : null
            );
            var joinReply = instance.Server.ApplySession(request: new SessionRequest.Join(
                Principal: context.Principal,
                Slot: WorldPopulation.EntityFromDisplay(number: instanceSlot),
                IdentityName: instanceIdentity            ));

            return (joinReply.Accepted
                ? new CommandResult(Output: $"[player.join: '{instance.Name}' seat {instanceSlot} entered{((instanceIdentity is null)
                    ? " pending"
                    : $" as {instanceIdentity}")}]")
                : CommandResult.Error(output: $"[player.join: '{instance.Name}' seat {instanceSlot} refused ({joinReply.Reason})]")
            );
        }

        if (instanceTarget.EffectiveCount > 2) {
            return PlayerJoinForms.Refuse(args: in args, got: args[2].ToString());
        }

        // Split the (up to two) tokens into an optional slot (an int in 2..4) and an optional profile name (either
        // order): a token that parses as a slot is the slot, otherwise it is a profile name.
        var slotIndex = -1;
        string? profileName = null;

        for (var tokenIndex = 0; (tokenIndex < instanceTarget.EffectiveCount); tokenIndex++) {
            if (
                args.TryInt(
                index: tokenIndex,
                value: out var n
            ) &&
                (n >= 2) &&
                (n <= PlayerRoster.MaxSlots)
            ) {
                if (slotIndex >= 0) {
                    return PlayerJoinForms.Refuse(args: in args, got: args[tokenIndex].ToString());
                }

                slotIndex = PlayerRoster.SlotFromDisplay(number: n);
            } else if (profileName is null) {
                profileName = args[tokenIndex].ToString();
            } else {
                return PlayerJoinForms.Refuse(args: in args, got: args[tokenIndex].ToString());
            }
        }

        // A named profile joins directly ACTIVE (one-shot); no profile joins PENDING (a candidate is chosen, then
        // confirm). The profile must exist and not already be in use by another active player.
        var actingPrincipal = context.Principal;

        if (profileName is not null) {
            m_roster.PublishProfiles(m_server.CaptureRosterProfiles());
            if (m_roster.FindProfile(name: profileName) is not { } profile) {
                return CommandResult.Error(output: $"[player.join: no identity named '{profileName}' — see identity.list]");
            }

            if (m_roster.ActiveSlotUsing(profile: profile) >= 0) {
                return CommandResult.Error(output: $"[player.join: profile '{profile.Name}' is already in use — see world.players]");
            }

            var (result, slot) = ((slotIndex >= 0)
                ? (m_roster.JoinActive(
                    actingPrincipal: actingPrincipal,
                    origin: ParticipantOrigin.Script,
                    profile: profile,
                    slot: slotIndex
                ), slotIndex)
                : m_roster.JoinActiveNextFree(
                    actingPrincipal: _ => actingPrincipal,
                    origin: ParticipantOrigin.Script,
                    profile: profile
                )
            );

            return ReportJoin(
                actingPrincipal: actingPrincipal,
                active: true,
                result: result,
                slot: slot
            );
        }

        var (pendingResult, pendingSlot) = ((slotIndex >= 0)
            ? (m_roster.JoinPending(
                actingPrincipal: actingPrincipal,
                origin: ParticipantOrigin.Script,
                slot: slotIndex
            ), slotIndex)
            : m_roster.JoinPendingNextFree(
                actingPrincipal: _ => actingPrincipal,
                origin: ParticipantOrigin.Script
            )
        );

        return ReportJoin(
            actingPrincipal: actingPrincipal,
            active: false,
            result: pendingResult,
            slot: pendingSlot
        );
    }
    private CommandResult LeaveHandler(CommandContext context, WireArgs args) {
        if (!TryStripInstanceToken(
            args: in args,
            context: context,
            error: out var tokenError,
            target: out var instanceTarget,
            verb: "player.leave"
        )) {
            return tokenError!.Value;
        }

        if (instanceTarget.Instance is { } instance) {
            if (instanceTarget.EffectiveCount != 1) {
                return CommandResult.Error(output: $"[player.leave: instance-targeted form expects <slot>, before instance:<name> — slot is 1..{WorldBodiesLimits.LocalSeatCount}]");
            }

            if (
                !args.TryInt(
                index: 0,
                value: out var instanceSlot
            ) ||
                (instanceSlot < 1) ||
                (instanceSlot > WorldBodiesLimits.LocalSeatCount)
            ) {
                return CommandResult.Error(output: $"[player.leave: instance-targeted <slot> must be an integer 1..{WorldBodiesLimits.LocalSeatCount}]");
            }

            if (m_instances.TryFindFollowedRosterSlot(
                instanceName: instance.Name,
                instanceSlot: WorldPopulation.EntityFromDisplay(number: instanceSlot),
                rosterSlot: out var rosterSlot
            )) {
                if (!m_roster.Leave(
                    slot: rosterSlot,
                    actingPrincipal: context.Principal
                )) {
                    return CommandResult.Error(output: $"[player.leave: '{instance.Name}' seat {instanceSlot} is followed by player {PlayerRoster.DisplayNumber(slot: rosterSlot)}, which cannot leave or the actor was denied]");
                }

                return new CommandResult(Output: $"[player.leave: player {PlayerRoster.DisplayNumber(slot: rosterSlot)} left '{instance.Name}' seat {instanceSlot}] {m_roster.Describe(caller: context.Principal)}");
            }

            var leaveReply = instance.Server.ApplySession(request: new SessionRequest.Leave(
                Principal: context.Principal,
                Slot: WorldPopulation.EntityFromDisplay(number: instanceSlot)
            ));

            if (!leaveReply.Accepted) {
                return CommandResult.Error(output: $"[player.leave: '{instance.Name}' seat {instanceSlot} refused ({leaveReply.Reason})]");
            }

            var reaped = m_instances.ReapIfEmpty(name: instance.Name);

            return new CommandResult(Output: $"[player.leave: '{instance.Name}' seat {instanceSlot} left{(reaped
                ? $" — '{instance.Name}' reaped (0 active entries)"
                : string.Empty)}]");
        }

        if (instanceTarget.EffectiveCount != 1) {
            return PlayerLeaveForms.Refuse();
        }

        if (!WorldArgs.TryParseIndex(
            args: in args,
            at: 0,
            fallback: null,
            max: PlayerRoster.MaxSlots,
            min: 2,
            value: out var n
        )) {
            return CommandResult.Error(output: $"[player.leave: <n> must be an integer 2..{PlayerRoster.MaxSlots}]");
        }

        return (m_roster.Leave(
            slot: PlayerRoster.SlotFromDisplay(number: n),
            actingPrincipal: context.Principal
        )
            ? new CommandResult(Output: $"[player.leave: player {n} left] {m_roster.Describe(caller: context.Principal)}")
            : CommandResult.Error(output: $"[player.leave: player {n} is not joined, or the actor was denied — see wire.errors/world.why]")
        );
    }
    private CommandResult ProfileHandler(CommandContext context, WireArgs args) {
        if (args.Count is not (1 or 2)) {
            return PlayerIdentityForms.Refuse();
        }

        if (!WorldArgs.TryParseIndex(
            args: in args,
            at: 1,
            fallback: 1,
            max: PlayerRoster.MaxSlots,
            min: 1,
            value: out var index
        )) {
            return CommandResult.Error(output: $"[player.identity: player index must be an integer 1..{PlayerRoster.MaxSlots}]");
        }

        var profileName = args[0].ToString();

        m_roster.PublishProfiles(m_server.CaptureRosterProfiles());
        if (m_roster.FindProfile(name: profileName) is not { } profile) {
            return CommandResult.Error(output: $"[player.identity: no identity named '{profileName}' — see identity.list]");
        }

        return (m_roster.SetProfile(
            slot: PlayerRoster.SlotFromDisplay(number: index),
            profile: profile,
            actingPrincipal: context.Principal
        ) switch {
            SetProfileOutcome.NotJoined => CommandResult.Error(output: $"[player.identity: player {index} is not joined — see world.players]"),
            SetProfileOutcome.InUse => CommandResult.Error(output: $"[player.identity: identity '{profile.Name}' is already in use — see world.players]"),
            SetProfileOutcome.Denied => CommandResult.Error(output: $"[player.identity: {context.Principal.Describe()} cannot set player {index}'s identity — see world.why]"),
            _ => new CommandResult(Output: $"[player.identity: player {index} is now {profile.Name}] {m_roster.Describe(caller: context.Principal)}"),
        });
    }
    // Format a join result — a STRUCTURED denial/full/occupied/ok outcome (never a bare -1 collapsing "no room" and
    // "the actor was refused" into the same "roster is full" line the QUIBBLE named). slot is the specific slot for
    // an explicit-target request, or the attempted/resolved slot for a next-free one (-1 only for Full, where no
    // slot was ever found to name).
    private CommandResult ReportJoin(JoinResult result, int slot, bool active, Principal actingPrincipal) {
        return (result switch {
            JoinResult.Ok => new CommandResult(Output: $"[player.join: player {PlayerRoster.DisplayNumber(slot: slot)} {(active
            ? "joined active"
            : "joined pending")}] {m_roster.Describe(caller: actingPrincipal)}"),
            JoinResult.Occupied => CommandResult.Error(output: $"[player.join: player {PlayerRoster.DisplayNumber(slot: slot)} is already joined]"),
            JoinResult.Full => CommandResult.Error(output: $"[player.join: the roster is full ({m_roster.LocalSeats} declared local seat(s), population.localSeats)]"),
            _ => CommandResult.Error(output: $"[player.join: {actingPrincipal.Describe()} cannot join slot {PlayerRoster.DisplayNumber(slot: slot)} — see world.why]"),
        });
    }
}
