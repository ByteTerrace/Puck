using System.Globalization;
using System.Numerics;
using Puck.Commands;
using Puck.Maths;
using Puck.World.Client;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

internal sealed partial class PlayerCommandModule {
    private static readonly CommandForms BodyChannelsForms = CommandForms.Of(verb: "body.channels", ChannelsForm);
    private static readonly CommandForms BodyPressForms = CommandForms.Of(verb: "body.press", PressForm);
    private static readonly CommandForms BodyControlForms = CommandForms.Of(verb: "body.control", "[live|idle|producer:<name>] [body]");
    private static readonly CommandForms PlayerMoveForms = CommandForms.Of(verb: MoveCommand, "<x> <y>");
    private static readonly CommandForms PlayerMoveStrafeForms = CommandForms.Of(verb: MoveStrafeCommand, "<x> <y>");
    private static readonly CommandForms PlayerLookForms = CommandForms.Of(verb: LookCommand, "<x> <y>");
    private static readonly CommandForms PlayerLookSteerForms = CommandForms.Of(verb: LookSteerCommand, "<x> <y>");
    private static readonly CommandForms SourcePointerOriginForms = CommandForms.Of(verb: SourcePointerCommands.Origin, "<x> <y> <z>");
    private static readonly CommandForms SourcePointerDirectionForms = CommandForms.Of(verb: SourcePointerCommands.Direction, "<x> <y> <z>");
    /// <summary>The runtime command name for a logical action. Every possible logical handle is registered at boot,
    /// so destination discovery never mutates the command registry or its replay ids.</summary>
    /// <param name="ordinal">The logical action handle, independent of its current storage address.</param>
    internal static string RoutedChannelCommandName(int ordinal) => Puck.World.Client.PlayerCommandNames.RoutedChannelCommandName(ordinal: ordinal);

    // A channel-generic movement/composition verb targeting whichever player owns the binding's device. Press/
    // continuous edges hold the channel at the binding's scaled value; a release edge frees it. While the keyboard's
    // player is pending, the Turn-role channel becomes the profile picker (positive scale cycles forward, negative
    // back) and every other channel stays inert.
    private CommandDefinition ChannelVerb(int logical) {
        var commandName = RoutedChannelCommandName(ordinal: logical);

        return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: commandName,
            bindingOnly: true,
            description: "Holds the logical action in the currently routed world while its source is active.",
            routing: CommandRouting.Simulation,
            valueKind: CommandValueKind.Axis1D,
            handler: context => {
                if (context.Origin != CommandOrigin.Binding) {
                    return CommandResult.Error(output: $"[{commandName}: an internal bound-channel destination, not a typed verb — use body.press <channel-name> [value] [holdSeconds] [player] to script it]");
                }

                var slot = context.Slot;

                if (m_roster.Seat(slot: slot) is null) {
                    return CommandResult.None;
                }

                // Checked against the DISPATCHING SEAT's own CURRENTLY ROUTED table. A release always runs even if
                // the route changed since the press: it frees whatever this physical control last actually held.
                var seatTable = m_seatBindings.Channels(slot: slot);
                var declared = seatTable.TryGetAddress(address: out var ordinal, logical: logical);
                var scale = FixedQ4816.FromDouble(value: context.Value.AsAxis1D);

                // The roster owns the pending-vs-locomotion decision: while the slot is pending it consumes a Turn-role
                // press as a picker step; an active slot lets the held-channel locomotion run. TryPickerStep's own
                // contract consumes the press unconditionally while pending — every pending seat sits at the boot
                // route (pre-join), so an ordinal the boot table does not declare steers nothing (direction 0) and
                // never breaks the consume.
                var direction = (((context.Phase is CommandPhase.Started) && declared)
                    ? PickerDirection(
                        ordinal: ordinal,
                        scale: scale,
                        table: seatTable
                    )
                    : 0
                );

                if (m_roster.TryPickerStep(
                    direction: direction,
                    slot: slot
                )) {
                    return CommandResult.None;
                }

                if (m_roster.Seat(slot: slot) is { } seat) {
                    // An off-Live seat masks the human's live input: the device hold/release no-ops so the held set
                    // stays clean and nothing bursts on the return to live. Roster membership is untouched.
                    if (seat.Source != IntentSource.Live) {
                        return CommandResult.None;
                    }
                    if ((seat.Input is { } input) && !input.Observe(channel: logical, context: context, tick: seatRouter.Route(slot: slot).Endpoint.NextInputTick)) {
                        return CommandResult.None;
                    }

                    if (declared && (seatTable.Shape(ordinal: ordinal) == ChannelShape.Relative)) {
                        if (context.Phase is CommandPhase.Started or CommandPhase.Active) {
                            seat.AccumulateRelative(ordinal: ordinal, sample: context.Value.AsAxis1D);
                        }
                        return CommandResult.None;
                    }
                    // Zero is the neutral image of an analog channel even when a backend reports it as Active
                    // rather than Completed. Treat it as the same release edge so a trigger/stick cannot leave a
                    // zero-valued dictionary row behind, and so every backend gets identical held semantics.
                    if (
                        (context.Phase is CommandPhase.Started or CommandPhase.Active) &&
                        (scale != FixedQ4816.Zero)
                    ) {
                        if (declared) {
                            seat.HoldChannel(
                                controlId: context.Source,
                                ordinal: ordinal,
                                scale: scale
                            );
                        }
                    } else {
                        seat.ReleaseChannel(controlId: context.Source);
                    }
                }

                return CommandResult.None;
            }
        );
    }
    // WorldSeatBindings lowers authored names to logical handles; dispatch resolves each handle in the seat's
    // active mapping. Register the bounded logical vocabulary once, independently of reusable storage addresses.
    private IEnumerable<CommandDefinition> ChannelVerbs() {
        for (var logical = 0; (logical < WorldInputCatalog.MaximumLogicalChannels); logical++) {
            yield return ChannelVerb(logical: logical);
        }
    }
    private CommandResult ChannelsHandler(CommandContext context, WireArgs args) {
        if (args.Count > 1) {
            return BodyChannelsForms.Refuse();
        }

        if (TryRoutedSeatQuery(
            args: in args,
            caller: context.Principal,
            query: static index => new WorldQuery.PlayerChannels(Index: index),
            result: out var routed
        )) {
            return routed;
        }

        var (player, index, error) = ResolveTarget(
            args: in args,
            requiredCount: 0,
            verb: "body.channels"
        );

        if (player is null) {
            return CommandResult.Error(output: error!);
        }

        // A query verb, exactly like body.where: the channel read-back IS the answer, so it always echoes — even
        // under wire.ack quiet — and its verdict rides through as IsError so a miss reaches wire.errors. The
        // completion fires INLINE over loopback; the result formats from it, never a post-submit live read. It
        // crosses the asking principal's Observe check over the body.
        return WorldInputReadBack.Result(answer: WorldInputReadBack.Ask(
            caller: context.Principal,
            link: m_link,
            query: new WorldQuery.PlayerChannels(Index: index)
        ));
    }
    private CommandResult ControlHandler(CommandContext context, WireArgs args) {
        // Token 0 is the MODE only when it names one; otherwise the whole (0- or 1-token) tail is just the body index
        // for a read-back — the same positional shape as body.motion, so a bare `body.control 7` echoes body 7's
        // source while `body.control idle` sets body 0 with no positional guesswork.
        var source = IntentSource.Live;
        var hasMode = ((args.Count >= 1) && TryParseIntentSource(
            token: args[0],
            source: out source
        ));

        var (player, index, error) = ResolveModeTarget(
            args: in args,

            hasMode: hasMode,
            forms: BodyControlForms
        );

        if (error is { } modeError) {
            return modeError;
        }

        // A PENDING seat's source cannot be set — its inputs drive the profile picker, not gameplay, so a source set
        // now would sit dormant and take effect only on confirm. Reuse the tape verbs' pending guard (seats only;
        // population entries 4..4095 are never pending). Gates BOTH set and read — a pending seat is always Live anyway.
        if (PendingTapeError(
            index: index,
            verb: "body.control"
        ) is { } pendingError) {
            return pendingError;
        }

        if (hasMode) {
            if (!Population.SupportsSource(
                index: index,
                refusal: out var refusal,
                source: source
            )) {
                return CommandResult.Error(output: $"[body.control: {refusal}]");
            }

            if (ReplayDriveError(verb: "body.control") is { } driveError) {
                return driveError;
            }

            m_link.SubmitCommand(command: new WorldCommand.SetControl(
                Principal: context.Principal,
                EntityIndex: index,
                Source: source
            ));

            // The seat's client-side source copy gates the live device producers; write it in the same command so the
            // mask lands with no tick gap (dropping any held keys/lanes on the transition).
            if (IsSeat(index: index)) {
                m_roster.Seat(slot: index)?.SetIntentSource(source: source);
            }

            return Echoed(
                args: in args,
                handler: $"[body.control: body:{index} {SourceWord(source: source)}]"
            );
        }

        // No mode: a read-back — echo the target's current source and why its producer stands down, if it does. Always
        // surfaced (a query answer), like body.motion.
        var standDown = Population.ProducerStandDown(index: index);
        var reasons = ((standDown == BodyProducerStandDown.None)
            ? string.Empty
            : $", producer stands down: {(standDown.HasFlag(flag: BodyProducerStandDown.Held) ? "held" : string.Empty)}{((standDown == (BodyProducerStandDown.Held | BodyProducerStandDown.Possessed)) ? " and " : string.Empty)}{(standDown.HasFlag(flag: BodyProducerStandDown.Possessed) ? "possessed" : string.Empty)}");

        return new CommandResult(Output: $"[body.control: body:{index} is {SourceWord(source: player!.Source)}{reasons}]");
    }
    // The other of the two quantization doors — see MoveRouter's remarks.
    // A held presentation flag on the dispatching seat: press/active edges set it, release/cancel edges clear it.
    private CommandResult HeldFlag(CommandContext context, Action<SeatController, bool> set) {
        if (m_roster.Seat(slot: context.Slot) is { } seat) {
            set(
                arg1: seat,
                arg2: (context.Phase is CommandPhase.Started or CommandPhase.Active)
            );
        }

        return CommandResult.None;
    }
    private CommandResult LookRouter(CommandContext context, WireArgs args, SeatLookBehavior behavior, CommandForms forms) {
        if (!TryStickValue(
            args: in args,
            context: context,
            error: out var error,
            typed: out var typed,
            value: out var value,
            forms: forms
        )) {
            return error;
        }
        m_roster.RouteLook(
            slot: context.Slot,
            value: value,
            behavior: behavior,
            actingPrincipal: context.Principal
        );

        return HoldTyped(
            args: in args,
            context: context,
            forms: forms,
            held: typed,
            value: value
        );
    }
    // A typed stick pair is held the way a typed pointer ray is (PointerRouter): the seat's lane carries it on every
    // later snapshot (InputRouter.Sustain, the one host-held path) until a pair of zeros ends it, so a scripted walk or
    // orbit is one line to start and one to stop, never a line a tick. A bound stick re-dispatches every tick itself, so
    // a bound dispatch (no typed pair) answers nothing and holds nothing.
    private CommandResult HoldTyped(in WireArgs args, CommandContext context, CommandForms forms, Vector2 held, FixedVector2 value) {
        if (args.Count == 0) {
            return CommandResult.None;
        }

        var verb = forms.Verb;
        var slot = context.Slot;

        if ((value.X == FixedQ4816.Zero) && (value.Y == FixedQ4816.Zero)) {
            var released = router().EndSustain(
                command: verb,
                slot: slot
            );

            return Echoed(
                args: in args,
                handler: $"[{verb}: p{PlayerRoster.DisplayNumber(slot: slot)} {(released ? "released" : "neutral")}]"
            );
        }

        _ = router().Sustain(
            command: verb,
            slot: slot,
            value: CommandValue.Axis(value: held)
        );

        return Echoed(
            args: in args,
            handler: $"[{verb}: p{PlayerRoster.DisplayNumber(slot: slot)} ({value.X}, {value.Y}) held until {verb} 0 0]"
        );
    }
    // The quantization door (see CommandValueQuantization's own remarks) — the router seam where a physical stick
    // float first becomes command state. Everything below this call is fixed point; nothing downstream re-derives
    // a conversion.
    private CommandResult MoveRouter(CommandContext context, WireArgs args, SeatMoveBehavior behavior, CommandForms forms) {
        if (!TryStickValue(
            args: in args,
            context: context,
            error: out var error,
            typed: out var typed,
            value: out var value,
            forms: forms
        )) {
            return error;
        }
        m_roster.RouteMove(
            slot: context.Slot,
            value: value,
            behavior: behavior,
            actingPrincipal: context.Principal
        );
        if ((m_roster.Seat(slot: context.Slot)?.Input is { } input) && (seatRouter.TryRoute(slot: context.Slot) is { } route)) {
            input.ObserveMove(value, context, route.Endpoint.NextInputTick);
        }

        return HoldTyped(
            args: in args,
            context: context,
            forms: forms,
            held: typed,
            value: value
        );
    }
    // The pointer ray's quantization door: a bound Axis3D value or a typed <x> <y> <z> triple becomes fixed point
    // once, through CommandValueQuantization.QuantizeAxis3D, and an already-seated player keeps it for this tick. A
    // typed value is also sustained on the seat's lane, the path WorldPointerRayCapture holds the windowed ray on, so
    // every later tick re-dispatches it through the bound branch until a new aim replaces it or source.pointer.clear
    // ends it.
    private CommandResult PointerRouter(CommandContext context, WireArgs args, Action<SeatController, FixedVector3> set, CommandForms forms) {
        var verb = forms.Verb;

        Vector3 value;

        if (args.Count == 0) {
            value = context.Value.AsAxis3D;
        } else if (
            (args.Count == 3) &&
            args.TryFloat(
            index: 0,
            value: out var x
        ) &&
            args.TryFloat(
            index: 1,
            value: out var y
        ) &&
            args.TryFloat(
            index: 2,
            value: out var z
        )
        ) {
            value = new Vector3(
                x: x,
                y: y,
                z: z
            );
        } else {
            return forms.Refuse(args: in args);
        }
        if (!VectorFunctions.IsFinite(vector: value)) {
            return forms.Refuse(args: in args);
        }
        var quantized = CommandValueQuantization.QuantizeAxis3D(value: value);

        if (m_roster.Seat(slot: context.Slot) is not { } seat) {
            return ((args.Count == 0)
                ? CommandResult.None
                : CommandResult.Error(output: $"[{verb}: p{PlayerRoster.DisplayNumber(slot: context.Slot)} has no seat to point from]")
            );
        }

        set(
            arg1: seat,
            arg2: quantized
        );

        // A bound value re-dispatches every tick and stays quiet; a typed one is held and answers with the value the
        // seat keeps.
        if (args.Count == 0) {
            return CommandResult.None;
        }

        _ = router().Sustain(
            command: verb,
            slot: context.Slot,
            value: CommandValue.Axis(value: value)
        );

        return Echoed(
            args: in args,
            handler: $"[{verb}: p{PlayerRoster.DisplayNumber(slot: context.Slot)} ({quantized.X}, {quantized.Y}, {quantized.Z}) held]"
        );
    }
    // Ends both halves of a seat's held pointer ray: the seat drops this tick's ray, as a typed aim takes effect in its
    // own tick, and neither half rides the lane from the next snapshot on. True when the seat held either half.
    private bool ClearPointer(int slot) {
        m_roster.Seat(slot: slot)?.ClearPointer();

        var origin = router().EndSustain(
            command: SourcePointerCommands.Origin,
            slot: slot
        );
        var direction = router().EndSustain(
            command: SourcePointerCommands.Direction,
            slot: slot
        );

        return (origin || direction);
    }
    // The picker step direction while pending: only the Turn-role channel steers the picker (positive scale = next
    // candidate, negative = previous), every other channel is inert — the channel-role generalization of the old
    // fixed AxisTurnLeft/AxisTurnRight check. Reads the Turn role from the SAME table the caller resolved `ordinal`
    // against, never a different (e.g. boot) table — an ordinal is only ever meaningful against the table that
    // produced it.
    private static int PickerDirection(WorldChannelTable table, int ordinal, FixedQ4816 scale) {
        if (ordinal != table.RoleOrdinals.Turn) {
            return 0;
        }

        return Math.Sign(value: ((double)scale));
    }
    private CommandResult PressHandler(CommandContext context, WireArgs args) {
        if (args.Count is (< 1 or > 4)) {
            return BodyPressForms.Refuse();
        }

        // Layout: <channel> [value] [holdSeconds] [body].
        if (!WorldArgs.TryParseIndex(
            args: in args,
            at: 3,
            min: 0,
            max: (Population.Capacity - 1),
            fallback: 0,
            value: out var index
        )) {
            return CommandResult.Error(output: $"[body.press: body index must be an integer 0..{(Population.Capacity - 1)}]");
        }

        var value = FixedQ4816.One;

        if (args.Count >= 2) {
            if (!args.TryFloat(
                index: 1,
                value: out var authoredValue
            )) {
                return CommandResult.Error(output: "[body.press: could not parse <value> as a number]");
            }

            value = FixedQ4816.FromDouble(value: authoredValue);
        }

        float? holdSeconds = null;
        var authoredHoldSeconds = 0f;

        if (args.Count >= 3) {
            if (!args.TryFloat(
                index: 2,
                value: out authoredHoldSeconds
            )) {
                return CommandResult.Error(output: "[body.press: could not parse <holdSeconds> as a number]");
            }

            // Sent raw, unclamped — the server is the sole authority over both caps (the deciding grant's ceiling
            // and the engine backstop) and the one that labels which bound the result. NaN and non-positive values
            // are handled authoritatively server-side (PressHoldCapKind.Ignored).
            holdSeconds = authoredHoldSeconds;
        }

        return PressChannel(
            context: context,
            args: in args,
            verb: "body.press",
            index: index,
            channelName: args[0].ToString(),
            value: value,
            holdSeconds: holdSeconds,
            authoredHoldSeconds: authoredHoldSeconds,
            requiredCount: 3,
            routed: out _
        );
    }
    // The ONE press door body.press and the tether wrappers (body.attach/detach/reel) share. Resolves the
    // console-facing seat before the channel: after a transfer the destination document owns both the body's channel
    // vocabulary and the command door, so a routed seat's press travels to the destination's endpoint by channel NAME
    // and is echoed as a request (its refusal surfaces through wire.errors); a local body's press drains synchronously
    // and reads back the authoritative refusal or hold outcome. Looking either up in the boot world makes an otherwise
    // fully routed seat lose action buttons precisely at an invisible boundary.
    private CommandResult PressChannel(CommandContext context, in WireArgs args, string verb, int index, string channelName, FixedQ4816 value, float? holdSeconds, float authoredHoldSeconds, int requiredCount, out bool routed) {
        routed = false;

        WorldAuthorityRoute? routedLocation = null;
        var targetChannels = (Population.EntryBody(index: index)?.Channels ?? Channels);

        if (IsSeat(index: index)) {
            var rosterSlot = index;
            var location = seatRouter.Route(slot: rosterSlot);

            if (
                m_roster.IsJoined(slot: rosterSlot) &&
                !WorldDefinitionLoader.IsBootInstance(name: location.Endpoint.Identity)
            ) {
                routedLocation = location;
                targetChannels = m_seatBindings.Channels(slot: rosterSlot);
            }
        }

        if (!targetChannels.TryGetOrdinal(
            name: channelName,
            ordinal: out var ordinal
        )) {
            return CommandResult.Error(output: $"[{verb}: unknown channel '{channelName}' — see world.affordances]");
        }

        if (routedLocation is null) {
            // Preserve the boot body's joined/active refusal and pending-seat semantics when no handoff occurred.
            var (player, _, error) = ResolveTarget(
                args: in args,
                requiredCount: requiredCount,
                verb: verb
            );

            if (player is null) {
                return CommandResult.Error(output: error!);
            }

            if (PendingTapeError(
                index: index,
                verb: verb
            ) is { } pendingError) {
                return pendingError;
            }
        }

        var shape = targetChannels.Shape(ordinal: ordinal);

        var shapeError = shape switch {
            ChannelShape.Relative => $"[{verb}: channel {channelName} is displacement and cannot be held; submit a relative sample through player.signal and its binding]",
            ChannelShape.Binary when ((value != FixedQ4816.Zero) && (value != FixedQ4816.One)) => $"[{verb}: channel \"{channelName}\" is binary — value must be 0 or 1]",
            ChannelShape.Unipolar when ((value < FixedQ4816.Zero) || (value > FixedQ4816.One)) => $"[{verb}: channel \"{channelName}\" is unipolar — value must be in [0, 1]]",
            ChannelShape.Bipolar when ((value < -FixedQ4816.One) || (value > FixedQ4816.One)) => $"[{verb}: channel \"{channelName}\" is bipolar — value must be in [-1, 1]]",
            _ => null,
        };

        if (shapeError is not null) {
            return CommandResult.Error(output: shapeError);
        }

        routed = (routedLocation is not null);

        if (routedLocation is { } route) {
            route.Endpoint.Submissions.SubmitCommand(command: new WorldCommand.PressChannel(
                Principal: context.Principal,
                EntityIndex: route.EntityIndex,
                Channel: channelName,
                Value: value,
                HoldSeconds: holdSeconds
            ));

            // Federation submission is intentionally transport-shaped: unlike the in-process boot link, its
            // authoritative press outcome arrives through observation rather than as a synchronous population
            // side effect. Echo the request (and let wire.errors expose refusal) without fabricating which cap won.
            var routedDuration = ((holdSeconds is { } routedSeconds)
                ? $" for {routedSeconds:0.###}s"
                : " for one host step"
            );

            return Echoed(
                args: in args,
                handler: $"[{verb}: {channelName}={((double)value):0.###} body:{index} via '{route.Endpoint.Identity}' body={route.EntityIndex}{routedDuration}]"
            );
        }

        if (ReplayDriveError(verb: verb) is { } driveError) {
            return driveError;
        }

        m_link.SubmitCommand(command: new WorldCommand.PressChannel(
            Principal: context.Principal,
            EntityIndex: index,
            Channel: channelName,
            Value: value,
            HoldSeconds: holdSeconds
        ));

        // The submit drains synchronously (WorldServer.Submit), so the refusal — or the outcome — is already
        // recorded by the time control returns here. Refusal is checked FIRST and covers BOTH the timed and
        // untimed paths (they share one refusal slot): WorldServer writes it from EVERY early return a
        // PressChannel command can take, so a non-empty refusal means nothing below was ever applied and must not
        // be echoed as an affirmative quoting some earlier, unrelated attempt's numbers.
        var refusal = Population.PressRefusal(bodyIndex: index);

        if (refusal is { Length: > 0 }) {
            return new CommandResult(Output: $"[{verb}: {channelName}={((double)value):0.###} body:{index} refused → {refusal}]");
        }

        if (holdSeconds is { } seconds) {
            // Read back the TRUE effective hold and which cap (if either) decided it, rather than assuming the
            // request was honored (WorldGrant.DefaultHoldSeconds silently truncates it otherwise) or guessing the
            // binder from the effective value's magnitude — CapKind is computed server-side against the actual
            // clamp inputs, so it names the binder that structurally applied, not whichever one a coincidence of
            // numbers would suggest.
            var outcome = Population.LastPressOutcome(bodyIndex: index);

            switch (outcome.CapKind) {
                case PressHoldCapKind.Ignored:
                    return Echoed(
                        args: in args,
                        handler: $"[{verb}: {channelName}={((double)value):0.###} body:{index} — non-positive hold ignored, in-flight hold (if any) left untouched]"
                    );
                case PressHoldCapKind.GrantBudget:
                    return Echoed(
                        args: in args,
                        handler: $"[{verb}: {channelName}={((double)value):0.###} body:{index} holding {((double)outcome.EffectiveHoldSeconds):0.###}s — requested {authoredHoldSeconds:0.###}, capped by the grant's hold budget]"
                    );
                case PressHoldCapKind.EngineCeiling:
                    return Echoed(
                        args: in args,
                        handler: $"[{verb}: {channelName}={((double)value):0.###} body:{index} holding {((double)outcome.EffectiveHoldSeconds):0.###}s — requested {authoredHoldSeconds:0.###}, capped by the engine's {WorldBody.MaxActionHoldSeconds:0.###}s hold ceiling]"
                    );
                default:
                    return Echoed(
                        args: in args,
                        handler: $"[{verb}: {channelName}={((double)value):0.###} body:{index} for {seconds:0.###}s]"
                    );
            }
        }

        return Echoed(
            args: in args,
            handler: $"[{verb}: {channelName}={((double)value):0.###} body:{index} for one host step]"
        );
    }
    private static string SourceWord(IntentSource source) => (source.IsIdle
        ? "idle"
        : ((source.ProducerName is { } producer)
            ? $"producer:{producer}"
            : "live"
    ));
    // The gamepad's stick channels — routers, not polled — plus the sticks observability verb. The router bindings
    // fire every deflected frame; the handler routes the dispatch (with its device id) into the roster and returns
    // None (no stdout spam per frame).
    private IEnumerable<CommandDefinition> StickVerbs() {
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            bindingOnly: true,
            name: "player.pointer.move",
            description: "Moves the seat cursor from a held two-axis control. Positive Y moves up.",
            valueKind: CommandValueKind.Axis2D,
            handler: context => {
                m_viewInput?.DrivePointer(device: context.DeviceId, slot: context.Slot, stick: context.Value.AsAxis2D);
                return CommandResult.None;
            }
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            bindingOnly: true,
            name: "player.pointer.press",
            description: "Holds the primary pointer button at the seat cursor for drag and surface capture.",
            valueKind: CommandValueKind.Digital,
            held: true,
            handler: context => {
                m_viewInput?.DrivePointer(
                    device: context.DeviceId,
                    button: context.Phase,
                    slot: context.Slot,
                    stick: default
                );
                return CommandResult.None;
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: MoveCommand,
            forms: PlayerMoveForms,
            description: $"{PlayerMoveForms.Spelling} — The left stick's movement pair (Axis2D, +Y forward / +X strafe right), camera-framed: the seat rotates it by the camera yaw it latched when the push began, whatever frame the world declared on its channel rows (channels[].frame), so a chase camera swinging behind a turning body does not bend the push. It writes no facing: a kit whose motion faces its travel (motion.facing) turns the body toward the push, and an aim or a lock outranks that. Routed to the owning device's player each frame. A typed player.move <x> <y> goes through this same router for automation and accessibility surfaces and is held on the seat's lane, as a typed pointer ray is, until player.move 0 0 releases it, so a scripted walk is player.move 0 1, a world.wait and player.move 0 0.",
            valueKind: CommandValueKind.Axis2D,
            handler: (context, args) => MoveRouter(
                args: args,
                behavior: SeatMoveBehavior.LatchedCamera,
                context: context,
                forms: PlayerMoveForms
            )
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: MoveStrafeCommand,
            forms: PlayerMoveStrafeForms,
            description: $"{PlayerMoveStrafeForms.Spelling} — An action movement pair (Axis2D, +Y forward / +X strafe right) framed by the live camera yaw every tick, so holding forward while the look turns bends the path with it; paired with player.look.steer, which faces the body along the look, lateral input is a true strafe. Like player.move it writes no facing itself. A typed pair is held until 0 0, as player.move's is.",
            valueKind: CommandValueKind.Axis2D,
            handler: (context, args) => MoveRouter(
                args: args,
                behavior: SeatMoveBehavior.LiveCamera,
                context: context,
                forms: PlayerMoveStrafeForms
            )
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: LookCommand,
            forms: PlayerLookForms,
            description: $"{PlayerLookForms.Spelling} — A free-orbit look channel (Axis2D, +X looks right / +Y looks up) — camera only, routed to the owning device's player each frame. A typed player.look <x> <y> goes through this same router and is held until player.look 0 0 releases it.",
            valueKind: CommandValueKind.Axis2D,
            handler: (context, args) => LookRouter(
                args: args,
                behavior: SeatLookBehavior.Orbit,
                context: context,
                forms: PlayerLookForms
            )
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: LookSteerCommand,
            forms: PlayerLookSteerForms,
            description: $"{PlayerLookSteerForms.Spelling} — An action look channel (Axis2D, +X turns/looks right / +Y looks up): orbits the camera and, while deflected, writes its planar yaw into FaceX/FaceZ so horizontal look turns the upright body. A world's binding profile binds the right gamepad stick here; player.look remains available for authored free orbit. A typed pair is held until 0 0, as player.look's is.",
            valueKind: CommandValueKind.Axis2D,
            handler: (context, args) => LookRouter(
                args: args,
                behavior: SeatLookBehavior.FaceBody,
                context: context,
                forms: PlayerLookSteerForms
            )
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: FreeLookCommand,
            description: "Held modifier: a player.look.steer right stick continues orbiting the camera but stops writing body heading, while left-stick movement resolves against authoritative character heading instead of camera yaw. A world's binding profile binds it to a gamepad chord. Independent from player.orbit, which arms pointer motion.",
            valueKind: CommandValueKind.Digital,
            held: true,
            handler: context => HeldFlag(
                context: context,
                set: static (seat, held) => seat.SetFreeLook(held: held)
            )
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: OrbitCommand,
            description: "Held: while down, pointer motion orbits the seat camera (yaw/pitch at seatDefaults.seatCameraFeel's pointer sensitivities); the body is untouched. Bind it once — the router delivers the release to a held verb. Presentation-only: nothing reaches the sim.",
            valueKind: CommandValueKind.Digital,
            held: true,
            handler: context => {
                WorldDragMotion.Hold(
                    drag: m_viewInput?.Drag,
                    held: held => m_roster.Seat(slot: context.Slot)?.SetOrbit(held: held),
                    phase: context.Phase,
                    slot: context.Slot
                );

                return CommandResult.None;
            }
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: RecenterLookCommand,
            description: "Held: turns the seat camera round behind the body and KEEPS it there while down (the body turning under it drags the camera along); the seat rig's own smoothing eases each turn. Bind it once — the router delivers the release to a held verb. Presentation-only: nothing reaches the sim. Look-behind is not a verb: author the seat rig's orbit yaw as a state binding (orbit.yaw: state.look.behind) and flip that cell — see player.state.cell.toggle.",
            valueKind: CommandValueKind.Digital,
            held: true,
            handler: context => HeldFlag(
                context: context,
                set: static (seat, held) => seat.SetRecenter(held: held)
            )
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: MotionControlsCommand,
            description: "Toggles the seat's motion-input mode. A world's binding profile binds it; each press alternates on/off. While enabled, gamepad angular velocity controls camera look through seatDefaults.seatCameraFeel.gyro's full-axis projection and authored follow yields. Presentation-only today; the generic mode also admits a future orientation/tilt movement adapter.",
            valueKind: CommandValueKind.Digital,
            handler: context => {
                _ = m_roster.Seat(slot: context.Slot)?.ToggleMotionControls();

                return CommandResult.None;
            }
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: MotionAngularCommand,
            description: "The gamepad's provider-neutral angular velocity (Axis3D radians/second, +X right / +Y up / +Z back). An already-seated player consumes the full vector only while player.motion.controls is toggled on; it never joins a seat by sensor noise and never reaches deterministic simulation.",
            valueKind: CommandValueKind.Axis3D,
            handler: context => {
                if (m_roster.Seat(slot: context.Slot) is { } seat) {
                    seat.SetMotionAngularVelocity(angularVelocity: context.Value.AsAxis3D);
                }

                return CommandResult.None;
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: SourcePointerCommands.Origin,
            forms: SourcePointerOriginForms,
            description: $"{SourcePointerOriginForms.Spelling} — The seat's pointer-ray origin (Axis3D, world units), quantized once here and folded with source.pointer.direction into the seat's intent for this tick; the server maps the ray through each Simulation screen's row in fixed point for the $pointer: rule read. A typed source.pointer.origin <x> <y> <z> holds the origin on every tick until it is typed again or source.pointer.clear ends it, and echoes the quantized value.",
            valueKind: CommandValueKind.Axis3D,
            handler: (context, args) => PointerRouter(
                args: args,
                context: context,
                set: static (seat, value) => seat.SetPointerOrigin(origin: value),
                forms: SourcePointerOriginForms
            )
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: SourcePointerCommands.Direction,
            forms: SourcePointerDirectionForms,
            description: $"{SourcePointerDirectionForms.Spelling} — The seat's pointer-ray direction (Axis3D, need not be unit length), quantized once here and folded with source.pointer.origin into the seat's intent for this tick. A typed source.pointer.direction <x> <y> <z> holds the direction on every tick until it is typed again or source.pointer.clear ends it, and echoes the quantized value.",
            valueKind: CommandValueKind.Axis3D,
            handler: (context, args) => PointerRouter(
                args: args,
                context: context,
                set: static (seat, value) => seat.SetPointerDirection(direction: value),
                forms: SourcePointerDirectionForms
            )
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: SourcePointerCommands.Clear,
            description: "Ends the seat's sustained pointer ray, a typed aim or the one a windowed host casts from the OS pointer (the two share one sustained value per half: the later write is the one that rides, and a windowed host ending its ray ends that value whichever wrote it): from the tick it lands in, the seat carries no ray and neither source.pointer.origin nor source.pointer.direction is sustained on its lane, so every Simulation screen reads on 0 for it. A windowed host aims again on its next frame while the OS pointer is over the seat's view, and a device bound to either command keeps feeding it while it reports.",
            valueKind: CommandValueKind.Digital,
            handler: context => new CommandResult(Output: $"[{SourcePointerCommands.Clear}: p{PlayerRoster.DisplayNumber(slot: context.Slot)} {(ClearPointer(slot: context.Slot)
                ? "ray cleared"
                : "held no ray")}]")
        );
        yield return SourceContactVerb();
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: SteerCommand,
            description: "Held: while down, pointer motion orbits the seat camera AND the body faces where the camera looks — the seat composes the camera facing into the world's FaceX/FaceY/FaceZ channels each tick and the sim's facing snap turns the body (needs those channels and views.seatControl.yawReference World; the validator refuses a binding without them). Bind it once, like player.orbit.",
            valueKind: CommandValueKind.Digital,
            held: true,
            handler: context => {
                WorldDragMotion.Hold(
                    drag: m_viewInput?.Drag,
                    held: held => m_roster.Seat(slot: context.Slot)?.SetSteer(held: held),
                    phase: context.Phase,
                    slot: context.Slot
                );

                return CommandResult.None;
            }
        );
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Bindable,
            name: "player.sticks",
            description: "Echoes every joined player's current analog — p<N> move=(x, y) look=(x, y). Values are cleared per frame, so a non-zero read only appears while a stick is actively deflected during this same command pump (the observability check for controller plumbing).",
            valueKind: CommandValueKind.Digital,
            handler: SticksHandler
        );
    }
    private CommandResult SticksHandler(CommandContext context) {
        var segments = new List<string>(capacity: PlayerRoster.MaxSlots);

        for (var slot = 0; (slot < PlayerRoster.MaxSlots); slot++) {
            if (m_roster.Seat(slot: slot) is not { } seat) {
                continue;
            }

            // The one site that converts the seat's fixed-point analog state back to float for display — no
            // simulation consumer reads a float form; this is presentation-only.
            var move = seat.Move.Value;
            var look = seat.Look.Value;
            var moveX = ((float)move.X);
            var moveY = ((float)move.Y);
            var lookX = ((float)look.X);
            var lookY = ((float)look.Y);

            segments.Add(item: string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $"p{PlayerRoster.DisplayNumber(slot: slot)} move=({moveX:0.00}, {moveY:0.00}) look=({lookX:0.00}, {lookY:0.00})"
            ));
        }

        return new CommandResult(Output: $"[player.sticks: {string.Join(
            separator: " | ",
            values: segments
        )}]");
    }
    // Parse an intent-source token.
    private static bool TryParseIntentSource(ReadOnlySpan<char> token, out IntentSource source) {
        if (token.Equals(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            other: "live"
        )) {
            source = IntentSource.Live;

            return true;
        }

        if (token.Equals(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            other: "idle"
        )) {
            source = IntentSource.Idle;

            return true;
        }

        if (
            token.StartsWith(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            value: "producer:"
        ) &&
            (token.Length > "producer:".Length)
        ) {
            source = IntentSource.Producer(name: token["producer:".Length..].ToString());

            return true;
        }

        source = IntentSource.Live;

        return false;
    }
    // A bound dispatch carries its value on the context; a typed pair is clamped to the unit square and also returned
    // unquantized as the value a hold sustains (the handler quantizes it again at dispatch).
    private static bool TryStickValue(CommandContext context, in WireArgs args, CommandForms forms, out Vector2 typed, out FixedVector2 value, out CommandResult error) {
        typed = default;
        if (args.Count == 0) {
            value = CommandValueQuantization.QuantizeAxis(value: context.Value.AsAxis2D);
            error = default;
            return true;
        }
        if (
            (args.Count != 2) ||
            !args.TryFloat(
            index: 0,
            value: out var x
        ) ||
            !args.TryFloat(
            index: 1,
            value: out var y
        ) ||
            !float.IsFinite(f: x) ||
            !float.IsFinite(f: y)
        ) {
            value = default;
            error = forms.Refuse(args: in args);
            return false;
        }

        typed = new Vector2(
            x: Math.Clamp(
                max: 1f,
                min: -1f,
                value: x
            ),
            y: Math.Clamp(
                max: 1f,
                min: -1f,
                value: y
            )
        );
        value = CommandValueQuantization.QuantizeAxis(value: typed);
        error = default;
        return true;
    }
}
