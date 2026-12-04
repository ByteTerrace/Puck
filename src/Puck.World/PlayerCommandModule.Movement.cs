using System.Globalization;
using System.Numerics;
using Puck.Commands;
using Puck.Maths;
using Puck.World.Protocol;

namespace Puck.World;

internal sealed partial class PlayerCommandModule {
    private static readonly CommandForms BodyFlyForms = CommandForms.Of(verb: "body.fly", FlyForm);
    private static readonly CommandForms BodyMotionForms = CommandForms.Of(verb: "body.motion", "[<program>] [body]");
    private static readonly CommandForms BodyPoseForms = CommandForms.Of(verb: "body.pose", PoseForm);
    private static readonly CommandForms BodyReconcileForms = CommandForms.Of(verb: "body.reconcile", ReconcileForm);
    private static readonly CommandForms BodyImpulseForms = CommandForms.Of(verb: "body.impulse", "<x> <y> <z> [body]");
    private static readonly CommandForms BodyCarryForms = CommandForms.Of(verb: "body.carry", "<carrier> <target>");
    private static readonly CommandForms BodyReleaseForms = CommandForms.Of(verb: "body.release", OptionalBodyForm);
    private static readonly CommandForms BodyStopForms = CommandForms.Of(verb: "body.stop", StopForm);
    private static readonly CommandForms BodyWhereForms = CommandForms.Of(verb: "body.where", WhereForm);
    private static readonly CommandForms BodyPlaceForms = CommandForms.Of(verb: "body.place", OptionalBodyForm);
    // The body.reconcile smoothing window: the default when [seconds] is omitted, and the clamp a supplied value is
    // held to.

    // A resolved pose's current heading decomposed to degrees — the inverse of the Euler construction WorldBody.Pose
    // applies (Ry(yaw)·Rx(pitch)·Rz(roll)), read from an orientation quaternion so body.pose's "-" hold never
    // re-derives a fact its source (a local WorldBody or a routed endpoint's mirrored pose) does not already expose.
    private static (float YawDegrees, float PitchDegrees, float RollDegrees) CurrentEulerDegrees(Quaternion orientation) {
        var (yaw, pitch, roll) = VectorFunctions.EulerOf(attitude: orientation);

        return (YawDegrees: float.RadiansToDegrees(radians: yaw), PitchDegrees: float.RadiansToDegrees(radians: pitch), RollDegrees: float.RadiansToDegrees(radians: roll));
    }
    private CommandResult FlyHandler(CommandContext context, WireArgs args) {
        if (!TryStripInstanceToken(
            args: in args,
            context: context,
            error: out var tokenError,
            target: out var instanceTarget,
            verb: "body.fly"
        )) {
            return tokenError!.Value;
        }

        if (instanceTarget.Instance is { } instance) {
            if (instanceTarget.EffectiveCount is not (7 or 8)) {
                return BodyFlyForms.Refuse();
            }

            var (instancePlayer, instanceSlot, slotError) = ResolveInstanceBody(
                args: in args,
                count: instanceTarget.EffectiveCount,
                instance: instance,
                tokenIndex: 7,
                verb: "body.fly"
            );

            if (instancePlayer is null) {
                return CommandResult.Error(output: slotError!);
            }

            if (!TryParseFlySegment(
                args: in args,
                forward: out var iForward,
                pitch: out var iPitch,
                roll: out var iRoll,
                seconds: out var iSeconds,
                strafe: out var iStrafe,
                up: out var iUp,
                yaw: out var iYaw
            )) {
                return CommandResult.Error(output: "[body.fly: could not parse the seven values as numbers]");
            }

            if (!(iSeconds > 0f)) {
                return CommandResult.Error(output: "[body.fly: <seconds> must be greater than 0]");
            }

            var instanceChannels = instancePlayer.Channels;

            instance.Server.ApplyCommand(command: new WorldCommand.EnqueueSegment(
                Principal: context.Principal,
                EntityIndex: instanceSlot,
                Intent: instanceChannels.RoleOrdinals.Intent(
                    moveAdvance: FixedQ4816.FromDouble(value: iForward),
                    moveStrafe: FixedQ4816.FromDouble(value: iStrafe),
                    turn: FixedQ4816.FromDouble(value: iYaw),
                    moveUp: FixedQ4816.FromDouble(value: iUp),
                    pitch: FixedQ4816.FromDouble(value: iPitch),
                    roll: FixedQ4816.FromDouble(value: iRoll)
                ),
                Seconds: iSeconds
            ));

            return new CommandResult(Output: $"[body.fly: '{instance.Name}' body:{instanceSlot} fwd={iForward:0.##} strafe={iStrafe:0.##} up={iUp:0.##} yaw={iYaw:0.##} pitch={iPitch:0.##} roll={iRoll:0.##} for {iSeconds:0.##}s]");
        }

        if (instanceTarget.EffectiveCount is not (7 or 8)) {
            return BodyFlyForms.Refuse();
        }

        if (!TryParseFlySegment(
            args: in args,
            forward: out var forward,
            pitch: out var pitch,
            roll: out var roll,
            seconds: out var seconds,
            strafe: out var strafe,
            up: out var up,
            yaw: out var yaw
        )) {
            return CommandResult.Error(output: "[body.fly: could not parse the seven values as numbers]");
        }

        if (!(seconds > 0f)) {
            return CommandResult.Error(output: "[body.fly: <seconds> must be greater than 0]");
        }

        if (!WorldArgs.TryParseIndex(
            args: in args,
            at: 7,
            min: 0,
            max: (Population.Capacity - 1),
            fallback: 0,
            value: out var index
        )) {
            return CommandResult.Error(output: $"[body.fly: body index must be an integer 0..{(Population.Capacity - 1)}]");
        }

        // A local seat's 0-based index IS its roster slot — no display-number conversion. Follow the
        // identical live route body.where and ordinary device intent already use; resolving through the boot
        // roster here would reject the deliberately departed boot body and make a remotely presented seat
        // inspectable but not script-drivable. The routed link owns both local-instance and federated credential
        // translation, while the destination definition supplies its own channel ordinals.
        if (IsSeat(index: index)) {
            var rosterSlot = index;
            var location = seatRouter.Route(slot: rosterSlot);

            if (
                m_roster.IsJoined(slot: rosterSlot) &&
                !WorldDefinitionLoader.IsBootInstance(name: location.Endpoint.Identity)
            ) {
                var routedChannels = m_seatBindings.Channels(slot: rosterSlot);

                location.Endpoint.Submissions.SubmitCommand(command: new WorldCommand.EnqueueSegment(
                    Principal: context.Principal,
                    EntityIndex: location.EntityIndex,
                    Intent: routedChannels.RoleOrdinals.Intent(
                        moveAdvance: FixedQ4816.FromDouble(value: forward),
                        moveStrafe: FixedQ4816.FromDouble(value: strafe),
                        turn: FixedQ4816.FromDouble(value: yaw),
                        moveUp: FixedQ4816.FromDouble(value: up),
                        pitch: FixedQ4816.FromDouble(value: pitch),
                        roll: FixedQ4816.FromDouble(value: roll)
                    ),
                    Seconds: seconds
                ));

                return Echoed(
                    args: in args,
                    handler: $"[body.fly: body:{index} via '{location.Endpoint.Identity}' body={location.EntityIndex} fwd={forward:0.##} strafe={strafe:0.##} up={up:0.##} yaw={yaw:0.##} pitch={pitch:0.##} roll={roll:0.##} for {seconds:0.##}s]"
                );
            }
        }

        var (player, resolvedIndex, error) = ResolveTarget(
            args: in args,
            requiredCount: 7,
            verb: "body.fly"
        );

        if (player is null) {
            return CommandResult.Error(output: error!);
        }

        if (PendingTapeError(
            index: resolvedIndex,
            verb: "body.fly"
        ) is { } pendingError) {
            return pendingError;
        }

        if (ReplayDriveError(verb: "body.fly") is { } driveError) {
            return driveError;
        }

        // The fly channel order (forward, strafe, up, yaw, pitch, roll) maps onto PlayerIntent (MoveAdvance, MoveStrafe,
        // Turn, MoveUp, Pitch, Roll) — the "yaw" channel is the Turn rate.
        m_link.SubmitCommand(command: new WorldCommand.EnqueueSegment(
            Principal: context.Principal,
            EntityIndex: resolvedIndex,
            Intent: player.Channels.RoleOrdinals.Intent(
                moveAdvance: FixedQ4816.FromDouble(value: forward),
                moveStrafe: FixedQ4816.FromDouble(value: strafe),
                turn: FixedQ4816.FromDouble(value: yaw),
                moveUp: FixedQ4816.FromDouble(value: up),
                pitch: FixedQ4816.FromDouble(value: pitch),
                roll: FixedQ4816.FromDouble(value: roll)
            ),
            Seconds: seconds
        ));

        return Echoed(
            args: in args,
            handler: $"[body.fly: fwd={forward:0.##} strafe={strafe:0.##} up={up:0.##} yaw={yaw:0.##} pitch={pitch:0.##} roll={roll:0.##} for {seconds:0.##}s]"
        );
    }
    private static readonly CommandForms IdentityAvatarForms = CommandForms.Of(verb: "identity.avatar", "<avatar|none> [body]");

    private CommandResult AvatarHandler(CommandContext context, WireArgs args) {
        if (args.Count is not (1 or 2)) {
            return IdentityAvatarForms.Refuse();
        }

        var (_, index, error) = ResolveTarget(args: in args, requiredCount: 1, verb: "identity.avatar");

        if (error is not null) {
            return CommandResult.Error(output: error);
        }
        if (ReplayDriveError(verb: "identity.avatar") is { } driveError) {
            return driveError;
        }

        var name = args[0].ToString();

        m_link.SubmitCommand(command: new WorldCommand.ClaimAvatar(
            Avatar: (string.Equals(a: name, b: "none", comparisonType: StringComparison.Ordinal) ? null : name),
            EntityIndex: index,
            Principal: context.Principal
        ));

        // The submit drains synchronously, so the claim the body's identity holds now is the command's outcome; a
        // refusal was narrated by the authority.
        return new CommandResult(Output: $"[identity.avatar: body:{index} claim={(Population.EntryBody(index: index)?.Profile?.Avatar ?? "none")}]");
    }
    private CommandResult MotionHandler(CommandContext context, WireArgs args) {
        var program = ((args.Count >= 1)
            ? args[0].ToString()
            : string.Empty
        );
        var hasMode = ((args.Count >= 1) && !args.TryInt(
            index: 0,
            value: out _
        ));

        var (player, index, error) = ResolveModeTarget(
            args: in args,
            hasMode: hasMode,
            forms: BodyMotionForms
        );

        if (error is { } modeError) {
            return modeError;
        }

        if (hasMode) {
            if (ReplayDriveError(verb: "body.motion") is { } driveError) {
                return driveError;
            }

            m_link.SubmitCommand(command: new WorldCommand.SetBodyMotion(
                Principal: context.Principal,
                EntityIndex: index,
                BodyMotionProgram: program
            ));

            // The submit drains synchronously (WorldServer.Submit), so the coherence door has already run by the time
            // control returns here — read back its verdict rather than assuming success, the same "deep refusal
            // reported in the read-back, not flagged IsError" shape body.designate's TargetsResult already uses
            // (the request itself was well-formed; the server-side switch was refused). Always echoes, unconditionally
            // (never gated by wire.ack quiet) — a refusal must never go silent.
            if (Population.MotionRefusal(bodyIndex: index) is { Length: > 0 } refusal) {
                return new CommandResult(Output: $"[body.motion: body:{index} refused → {refusal}]");
            }

            return new CommandResult(Output: $"[body.motion: body:{index} → {program}]");
        }

        // No program: echo the target's current selection and the planar target it runs with.
        var planarTarget = ((player!.BodyMotionPlanarTarget is { } target)
            ? string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $" planarTarget strafe={((double)target.Strafe):0.###} backward={((double)target.Backward):0.###}"
            )
            : string.Empty);

        return new CommandResult(Output: string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $"[body.motion: body:{index} is {player.BodyMotionProgram}{planarTarget} stepHeight={((double)player.StepHeight):0.###} kinematics: {player.Kinematics.Describe()}]"
        ));
    }
    private CommandResult PoseHandler(CommandContext context, WireArgs args) {
        if (!TryStripInstanceToken(
            args: in args,
            context: context,
            error: out var tokenError,
            target: out var instanceTarget,
            verb: "body.pose"
        )) {
            return tokenError!.Value;
        }

        if (instanceTarget.Instance is { } instance) {
            if (instanceTarget.EffectiveCount is not (6 or 7)) {
                return CommandResult.Error(output: "[body.pose: instance-targeted form expects 6 values — <x> <y> <z> <yawDeg> <pitchDeg> <rollDeg>, any of which may be - to hold its current value — then an optional body index, before instance:<name>]");
            }

            var (instancePlayer, instanceSlot, slotError) = ResolveInstanceBody(
                args: in args,
                count: instanceTarget.EffectiveCount,
                instance: instance,
                tokenIndex: 6,
                verb: "body.pose"
            );

            if (instancePlayer is null) {
                return CommandResult.Error(output: slotError!);
            }

            if (!TryResolvePoseSegment(
                args: in args,
                currentOrientation: instancePlayer.Orientation,
                currentPosition: instancePlayer.Position,
                error: out var parseError,
                pitchDegrees: out var ipitch,
                rollDegrees: out var iroll,
                verb: "body.pose",
                x: out var ix,
                y: out var iy,
                yawDegrees: out var iyaw,
                z: out var iz
            )) {
                return parseError!.Value;
            }

            instance.Server.ApplyCommand(command: new WorldCommand.SnapPose(
                Principal: context.Principal,
                EntityIndex: instanceSlot,
                Position: new Vector3(
                    x: ix,
                    y: iy,
                    z: iz
                ),
                YawRadians: float.DegreesToRadians(degrees: iyaw),
                PitchRadians: float.DegreesToRadians(degrees: ipitch),
                RollRadians: float.DegreesToRadians(degrees: iroll),
                Mode: SnapPoseMode.Pose
            ));

            return new CommandResult(Output: $"[body.pose: '{instance.Name}' body:{instanceSlot} {new VectorText(decimals: 2, padded: true, x: ix, y: iy, z: iz)} yaw={iyaw:0}° pitch={ipitch:0}° roll={iroll:0}°]");
        }

        // The size form — body.pose size [body] — returns the body to its authored size and leaves its place alone. It
        // follows the seat's live route, as the forms below do, so it reaches a seat's body in whichever world holds it.
        if ((args.Count is 1 or 2) && args[0].Equals(other: SizeForm, comparisonType: StringComparison.Ordinal)) {
            if (!WorldArgs.TryParseIndex(
                args: in args,
                at: 1,
                min: 0,
                max: (Population.Capacity - 1),
                fallback: 0,
                value: out var sizeIndex
            )) {
                return CommandResult.Error(output: $"[body.pose: body index must be an integer 0..{(Population.Capacity - 1)}]");
            }
            if (IsSeat(index: sizeIndex) && m_roster.IsJoined(slot: sizeIndex)) {
                var location = seatRouter.Route(slot: sizeIndex);

                if (!location.Endpoint.ClockOwnedHere || !WorldDefinitionLoader.IsBootInstance(name: location.Endpoint.Identity)) {
                    location.Endpoint.Submissions.SubmitCommand(command: new WorldCommand.SnapPose(
                        Principal: context.Principal,
                        EntityIndex: location.EntityIndex,
                        Position: default,
                        YawRadians: 0f,
                        PitchRadians: 0f,
                        RollRadians: 0f,
                        Mode: SnapPoseMode.AuthoredSize
                    ));

                    return Echoed(
                        args: in args,
                        handler: $"[body.pose: body:{sizeIndex} via '{location.Endpoint.Identity}' body={location.EntityIndex} -> its authored size]"
                    );
                }
            }

            var (sizePlayer, sizeBody, sizeError) = ResolveTarget(
                args: in args,
                requiredCount: 1,
                verb: "body.pose"
            );

            if (sizePlayer is null) {
                return CommandResult.Error(output: sizeError!);
            }
            if (ReplayDriveError(verb: "body.pose") is { } sizeDriveError) {
                return sizeDriveError;
            }

            m_link.SubmitCommand(command: new WorldCommand.SnapPose(
                Principal: context.Principal,
                EntityIndex: sizeBody,
                Position: default,
                YawRadians: 0f,
                PitchRadians: 0f,
                RollRadians: 0f,
                Mode: SnapPoseMode.AuthoredSize
            ));

            return Echoed(
                args: in args,
                handler: $"[body.pose: body:{sizeBody} -> its authored size]"
            );
        }

        // The spawn-point form — body.pose spawn:<id> [body] — is the console mirror of the rule-side pose effect's
        // spawnPoint branch (WorldServer.Step), read against the LIVE definition so a mutated spawns section is honored.
        // The home form — body.pose home [body] — is the spawn form naming the spawn point the home world's
        // bodies.seatSpawns boots that seat at.
        var homeForm = ((args.Count is 1 or 2) && args[0].Equals(other: HomeForm, comparisonType: StringComparison.Ordinal));

        if (
            (args.Count is 1 or 2) &&
            (homeForm || args[0].StartsWith(
                comparisonType: StringComparison.Ordinal,
                value: SpawnPrefix
            ))
        ) {
            if (!WorldArgs.TryParseIndex(
                args: in args,
                at: 1,
                min: 0,
                max: (Population.Capacity - 1),
                fallback: 0,
                value: out var requestedSpawnIndex
            )) {
                return CommandResult.Error(output: $"[body.pose: body index must be an integer 0..{(Population.Capacity - 1)}]");
            }

            var homeSeats = m_client.Definition.Population;
            var spawnId = (!homeForm
                ? args[0][SpawnPrefix.Length..].ToString()
                : ((homeSeats.SeatPose is null) && IsSeat(index: requestedSpawnIndex) && (requestedSpawnIndex < homeSeats.SeatSpawns.Count))
                    ? homeSeats.SeatSpawns[requestedSpawnIndex]
                    : null
            );

            if (spawnId is null) {
                return CommandResult.Error(output: $"[body.pose: body:{requestedSpawnIndex} has no home spawn point: only a seat whose world boots it at a bodies.seatSpawns point has one]");
            }

            if (IsSeat(index: requestedSpawnIndex)) {
                var location = seatRouter.Route(slot: requestedSpawnIndex);

                if (m_roster.IsJoined(slot: requestedSpawnIndex)) {
                    if (!location.Endpoint.ClockOwnedHere) {
                        var remoteDefinition = location.Endpoint.Definition;
                        var localView = m_server.ReadView(context);

                        if (
                            !ReferenceEquals(objA: remoteDefinition, objB: WorldProjection.Undisclosed) &&
                            string.Equals(a: remoteDefinition.DocumentId, b: m_client.Definition.DocumentId, comparisonType: StringComparison.Ordinal) &&
                            (WorldDefinitionRows.FindSpawnPoint(spawnPoints: remoteDefinition.SpawnPoints, id: spawnId) is null) &&
                            (WorldDefinitionRows.FindSpawnPoint(spawnPoints: localView.SpawnPoints, id: spawnId) is null)
                        ) {
                            return CommandResult.Error(output: $"[body.pose: spawnPoint '{spawnId}' is not declared by '{location.Endpoint.Identity}' — see its spawnPoints section]");
                        }

                        location.Endpoint.Submissions.SubmitCommand(command: new WorldCommand.PoseSpawn(
                            Principal: context.Principal,
                            EntityIndex: location.EntityIndex,
                            SpawnId: spawnId
                        ));

                        return Echoed(
                            args: in args,
                            handler: $"[body.pose: body:{requestedSpawnIndex} via '{location.Endpoint.Identity}' body={location.EntityIndex} -> spawn '{spawnId}']"
                        );
                    }
                    if (!WorldDefinitionLoader.IsBootInstance(name: location.Endpoint.Identity)) {
                        if (WorldDefinitionRows.FindSpawnPoint(
                            spawnPoints: location.Endpoint.Definition.SpawnPoints,
                            id: spawnId
                        ) is not { } routedPoint) {
                            // A point only the home world declares takes the body home, standing at it.
                            if (WorldDefinitionRows.FindSpawnPoint(
                                spawnPoints: m_server.ReadView(context).SpawnPoints,
                                id: spawnId
                            ) is { } homePoint) {
                                if (!m_instances.TryEnqueuePoseHome(
                                    actingPrincipal: context.Principal,
                                    arrivalPose: FixedSpawnPoint.Compile(point: in homePoint),
                                    reason: out var homeRefusal,
                                    sourceInstance: location.Endpoint.Identity,
                                    transferId: out _,
                                    traveller: location.Entity
                                )) {
                                    return CommandResult.Error(output: $"[body.pose: spawnPoint '{spawnId}' is declared only at home, and body:{requestedSpawnIndex} cannot be carried there — {homeRefusal}]");
                                }

                                return Echoed(
                                    args: in args,
                                    handler: $"[body.pose: body:{requestedSpawnIndex} leaves '{location.Endpoint.Identity}' for spawn '{spawnId}' {new VectorText(decimals: 2, padded: true, value: homePoint.Position)} yaw={homePoint.YawDegrees:0}°]"
                                );
                            }

                            return CommandResult.Error(output: $"[body.pose: spawnPoint '{spawnId}' is not declared by '{location.Endpoint.Identity}' — see its spawnPoints section]");
                        }

                        Vector3 routedSpawnPosition = routedPoint.Position;

                        location.Endpoint.Submissions.SubmitCommand(command: new WorldCommand.SnapPose(
                            Principal: context.Principal,
                            EntityIndex: location.EntityIndex,
                            Position: routedSpawnPosition,
                            YawRadians: float.DegreesToRadians(degrees: routedPoint.YawDegrees),
                            PitchRadians: 0f,
                            RollRadians: 0f,
                            Mode: SnapPoseMode.Pose
                        ));

                        return Echoed(
                            args: in args,
                            handler: $"[body.pose: body:{requestedSpawnIndex} via '{location.Endpoint.Identity}' body={location.EntityIndex} -> spawn '{spawnId}' {new VectorText(decimals: 2, padded: true, value: routedSpawnPosition)} yaw={routedPoint.YawDegrees:0}° pitch=0° roll=0°]"
                        );
                    }
                }
            }

            var (spawnPlayer, spawnIndex, spawnError) = ResolveTarget(
                args: in args,
                requiredCount: 1,
                verb: "body.pose"
            );

            if (spawnPlayer is null) {
                return CommandResult.Error(output: spawnError!);
            }

            if (WorldDefinitionRows.FindSpawnPoint(
                spawnPoints: m_server.ReadView(context).SpawnPoints,
                id: spawnId
            ) is not { } point) {
                return CommandResult.Error(output: $"[body.pose: spawnPoint '{spawnId}' is not declared — see the spawnPoints section]");
            }

            if (ReplayDriveError(verb: "body.pose") is { } spawnDriveError) {
                return spawnDriveError;
            }

            Vector3 spawnPosition = point.Position;

            m_link.SubmitCommand(command: new WorldCommand.SnapPose(
                Principal: context.Principal,
                EntityIndex: spawnIndex,
                Position: spawnPosition,
                YawRadians: float.DegreesToRadians(degrees: point.YawDegrees),
                PitchRadians: 0f,
                RollRadians: 0f,
                Mode: SnapPoseMode.Pose
            ));

            return Echoed(
                args: in args,
                handler: $"[body.pose: body:{spawnIndex} -> spawn '{spawnId}' {new VectorText(decimals: 2, padded: true, value: spawnPosition)} yaw={point.YawDegrees:0}° pitch=0° roll=0°]"
            );
        }

        if (instanceTarget.EffectiveCount is not (6 or 7)) {
            return BodyPoseForms.Refuse();
        }

        // Follow the identical live route body.where/body.fly already use before falling back to the boot
        // roster: resolving through the boot roster here would reject a deliberately departed boot body and make a
        // remotely presented seat inspectable but not teleportable. A held ("-") axis reads the routed endpoint's
        // own mirrored pose, never the local (stale) body.
        if (
            WorldArgs.TryParseIndex(
            args: in args,
            at: 6,
            min: 0,
            max: (Population.Capacity - 1),
            fallback: 0,
            value: out var routedIndex
        ) &&
            IsSeat(index: routedIndex)
        ) {
            var rosterSlot = routedIndex;
            var location = seatRouter.Route(slot: rosterSlot);

            if (
                m_roster.IsJoined(slot: rosterSlot) &&
                !WorldDefinitionLoader.IsBootInstance(name: location.Endpoint.Identity)
            ) {
                if (!location.Endpoint.TryEntityPose(
                    index: location.EntityIndex,
                    orientation: out var routedOrientation,
                    position: out var routedPosition
                )) {
                    return CommandResult.Error(output: $"[body.pose: '{location.Endpoint.Identity}' body {location.EntityIndex} is not active]");
                }

                if (!TryResolvePoseSegment(
                    args: in args,
                    currentOrientation: routedOrientation,
                    currentPosition: routedPosition,
                    error: out var routedParseError,
                    pitchDegrees: out var rpitch,
                    rollDegrees: out var rroll,
                    verb: "body.pose",
                    x: out var rx,
                    y: out var ry,
                    yawDegrees: out var ryaw,
                    z: out var rz
                )) {
                    return routedParseError!.Value;
                }

                location.Endpoint.Submissions.SubmitCommand(command: new WorldCommand.SnapPose(
                    Principal: context.Principal,
                    EntityIndex: location.EntityIndex,
                    Position: new Vector3(
                        x: rx,
                        y: ry,
                        z: rz
                    ),
                    YawRadians: float.DegreesToRadians(degrees: ryaw),
                    PitchRadians: float.DegreesToRadians(degrees: rpitch),
                    RollRadians: float.DegreesToRadians(degrees: rroll),
                    Mode: SnapPoseMode.Pose
                ));

                return Echoed(
                    args: in args,
                    handler: $"[body.pose: body:{routedIndex} via '{location.Endpoint.Identity}' body={location.EntityIndex} {new VectorText(decimals: 2, padded: true, x: rx, y: ry, z: rz)} yaw={ryaw:0}° pitch={rpitch:0}° roll={rroll:0}°]"
                );
            }
        }

        var (player, index, error) = ResolveTarget(
            args: in args,
            requiredCount: 6,
            verb: "body.pose"
        );

        if (player is null) {
            return CommandResult.Error(output: error!);
        }

        if (!TryResolvePoseSegment(
            args: in args,
            currentOrientation: player.Orientation,
            currentPosition: player.Position,
            error: out var bootParseError,
            pitchDegrees: out var pitchDegrees,
            rollDegrees: out var rollDegrees,
            verb: "body.pose",
            x: out var x,
            y: out var y,
            yawDegrees: out var yawDegrees,
            z: out var z
        )) {
            return bootParseError!.Value;
        }

        if (ReplayDriveError(verb: "body.pose") is { } driveError) {
            return driveError;
        }

        m_link.SubmitCommand(command: new WorldCommand.SnapPose(
            Principal: context.Principal,
            EntityIndex: index,
            Position: new Vector3(
                x: x,
                y: y,
                z: z
            ),
            YawRadians: float.DegreesToRadians(degrees: yawDegrees),
            PitchRadians: float.DegreesToRadians(degrees: pitchDegrees),
            RollRadians: float.DegreesToRadians(degrees: rollDegrees),
            Mode: SnapPoseMode.Pose
        ));

        return Echoed(
            args: in args,
            handler: $"[body.pose: {new VectorText(decimals: 2, padded: true, x: x, y: y, z: z)} yaw={yawDegrees:0}° pitch={pitchDegrees:0}° roll={rollDegrees:0}°]"
        );
    }
    // The drive-a-player wire verbs. Each takes a zero-copy WireArgs (parsed from the stdin line span), marks every
    // failure IsError so `wire.ack quiet` drops only successes, and gates its success-echo on args.Echo so a quiet flood
    // builds no ack string. The error strings are the wire contract. body.where is a query (not AcknowledgementOnly) — its data
    // always echoes.
    private CommandResult ReconcileHandler(CommandContext context, WireArgs args) {
        if (args.Count is not (3 or 4 or 5)) {
            return BodyReconcileForms.Refuse();
        }

        // Layout: <x> <z> <yawDegrees> [seconds] [body]. The trailing body index is the LAST token (as with every
        // drive-a-body verb); the optional [seconds] appears only in the full 5-token form. So the index sits at token 4
        // when seconds is present, token 3 otherwise — and is absent (default body 0) in the bare 3-token form.
        var hasSeconds = (args.Count == 5);

        var (player, index, error) = ResolveTarget(
            args: in args,
            requiredCount: (hasSeconds
            ? 4
            : 3),
            verb: "body.reconcile"
        );

        if (player is null) {
            return CommandResult.Error(output: error!);
        }

        if (
            !args.TryFloat(
            index: 0,
            value: out var x
        ) ||
            !args.TryFloat(
            index: 1,
            value: out var z
        ) ||
            !args.TryFloat(
            index: 2,
            value: out var degrees
        )
        ) {
            return CommandResult.Error(output: "[body.reconcile: could not parse <x> <z> <yawDegrees> as numbers]");
        }

        var seconds = 0f;

        if (
            hasSeconds &&
            !args.TryFloat(
            index: 3,
            value: out seconds
        )
        ) {
            return CommandResult.Error(output: "[body.reconcile: could not parse <seconds> as a number]");
        }

        if (!float.IsFinite(seconds) || seconds < 0f) {
            return CommandResult.Error(output: "[body.reconcile: <seconds> must be finite and non-negative]");
        }

        m_link.SubmitCommand(command: new WorldCommand.Reconcile(
            Principal: context.Principal,
            EntityIndex: index,
            X: x,
            Z: z,
            YawRadians: float.DegreesToRadians(degrees: degrees),
            Seconds: seconds
        ));

        return Echoed(
            args: in args,
            handler: $"[body.reconcile: body:{index} → ({x:0.00}, {z:0.00}) yaw={degrees:0}° over {seconds:0.##}s]"
        );
    }
    // body.impulse <x> <y> <z> [body] — applies an instantaneous world-space impulse to a rigid-kit body's linear
    // velocity. Local population only (no instance:<name> routing): a rigid body is never a joined remote seat.
    private CommandResult ImpulseHandler(CommandContext context, WireArgs args) {
        if (
            (args.Count is not (3 or 4)) ||
            !args.TryFloats(
            count: 3,
            start: 0,
            values: out var impulse
        )
        ) {
            return BodyImpulseForms.Refuse();
        }

        var (player, index, error) = ResolveTarget(
            args: in args,
            requiredCount: 3,
            verb: "body.impulse"
        );

        if (player is null) {
            return CommandResult.Error(output: error!);
        }

        if (!player.IsRigid) {
            return CommandResult.Error(output: $"[body.impulse: body:{index} carries no rigid kit facet — see world.rigid]");
        }

        if (ReplayDriveError(verb: "body.impulse") is { } driveError) {
            return driveError;
        }

        m_link.SubmitCommand(command: new WorldCommand.RigidImpulse(
            Principal: context.Principal,
            EntityIndex: index,
            Impulse: new Vector3(
                x: impulse[0],
                y: impulse[1],
                z: impulse[2]
            )
        ));

        return Echoed(
            args: in args,
            handler: $"[body.impulse: body:{index} <- {new VectorText(decimals: 3, x: impulse[0], y: impulse[1], z: impulse[2])}]"
        );
    }
    // body.carry <carrier> <target> — begins <carrier> carrying <target>. Both indices required and explicit
    // (never an optional trailing default) — there is no sensible "carry myself" default the way body.impulse's
    // single-body verbs read a bare 0.
    private CommandResult CarryHandler(CommandContext context, WireArgs args) {
        if (args.Count != 2) {
            return BodyCarryForms.Refuse();
        }

        var (carrier, carrierIndex, carrierError) = ResolveTarget(
            args: in args,
            requiredCount: 0,
            verb: "body.carry"
        );

        if (carrier is null) {
            return CommandResult.Error(output: carrierError!);
        }

        var (target, targetIndex, targetError) = ResolveTarget(
            args: in args,
            requiredCount: 1,
            verb: "body.carry"
        );

        if (target is null) {
            return CommandResult.Error(output: targetError!);
        }

        if (ReplayDriveError(verb: "body.carry") is { } driveError) {
            return driveError;
        }

        m_link.SubmitCommand(command: new WorldCommand.CarryBody(
            Principal: context.Principal,
            EntityIndex: carrierIndex,
            TargetIndex: targetIndex
        ));

        return Echoed(
            args: in args,
            handler: $"[body.carry: body:{carrierIndex} <- body:{targetIndex}]"
        );
    }
    // body.release [body] — ends the target's active carry, if any. [body] the SAME optional-trailing-index shape
    // every single-target drive verb (body.impulse included) already reads.
    private CommandResult ReleaseHandler(CommandContext context, WireArgs args) {
        var (player, index, error) = ResolveTarget(
            args: in args,
            requiredCount: 0,
            verb: "body.release"
        );

        if (player is null) {
            return CommandResult.Error(output: error!);
        }

        if (ReplayDriveError(verb: "body.release") is { } driveError) {
            return driveError;
        }

        m_link.SubmitCommand(command: new WorldCommand.ReleaseCarry(
            Principal: context.Principal,
            EntityIndex: index
        ));

        return Echoed(
            args: in args,
            handler: $"[body.release: body:{index}]"
        );
    }
    private CommandResult StopHandler(CommandContext context, WireArgs args) {
        if (!TryStripInstanceToken(
            args: in args,
            context: context,
            error: out var tokenError,
            target: out var instanceTarget,
            verb: "body.stop"
        )) {
            return tokenError!.Value;
        }

        // The instance-targeted form applies via that instance's OWN ApplyCommand, exactly as a console line typed
        // into that instance would —
        // a bare "tape cleared" echo, never the boot form's richer refusal/outcome detail (no client mirrors a
        // spawned instance's seat, so there is no held-key/toggle-latch state to reconcile here either).
        if (instanceTarget.Instance is { } instance) {
            if (instanceTarget.EffectiveCount > 1) {
                return BodyStopForms.Refuse();
            }

            var (instancePlayer, instanceSlot, slotError) = ResolveInstanceBody(
                args: in args,
                count: instanceTarget.EffectiveCount,
                instance: instance,
                tokenIndex: 0,
                verb: "body.stop"
            );

            if (instancePlayer is null) {
                return CommandResult.Error(output: slotError!);
            }

            instance.Server.ApplyCommand(command: new WorldCommand.Stop(
                Principal: context.Principal,
                EntityIndex: instanceSlot
            ));

            return new CommandResult(Output: $"[body.stop: '{instance.Name}' body:{instanceSlot} — tape cleared]");
        }

        if (instanceTarget.EffectiveCount > 1) {
            return BodyStopForms.Refuse();
        }

        if (!WorldArgs.TryParseIndex(
            args: in args,
            at: 0,
            min: 0,
            max: (Population.Capacity - 1),
            fallback: 0,
            value: out var requestedIndex
        )) {
            return CommandResult.Error(output: $"[body.stop: body index must be an integer 0..{(Population.Capacity - 1)}]");
        }

        // A local seat's 0-based index is its roster slot directly — no display-number conversion. Stop through the
        // same immutable route used by live sticks and body.fly; resolving the departed boot body first would
        // reject precisely the panic command a traveler needs during a remote-control failure.
        if (IsSeat(index: requestedIndex)) {
            var routedSlot = requestedIndex;
            var route = seatRouter.Route(slot: routedSlot);

            if (
                m_roster.IsJoined(slot: routedSlot) &&
                !WorldDefinitionLoader.IsBootInstance(name: route.Endpoint.Identity)
            ) {
                route.Endpoint.Submissions.SubmitCommand(command: new WorldCommand.Stop(
                    Principal: context.Principal,
                    EntityIndex: route.EntityIndex
                ));
                m_roster.Seat(slot: routedSlot)?.ReleaseAllHeld();
                var routedLatches = router().ClearSlotHeld(slot: routedSlot);

                return Echoed(
                    args: in args,
                    handler: $"[body.stop: body:{requestedIndex} via '{route.Endpoint.Identity}' body={route.EntityIndex} — tape and held input cleared, {routedLatches} toggle latch{((routedLatches == 1)
                    ? ""
                    : "es")} cleared]"
                );
            }
        }

        var (player, index, error) = ResolveTarget(
            args: in args,
            requiredCount: 0,
            verb: "body.stop"
        );

        if (player is null) {
            return CommandResult.Error(output: error!);
        }

        if (ReplayDriveError(verb: "body.stop") is { } driveError) {
            return driveError;
        }

        m_link.SubmitCommand(command: new WorldCommand.Stop(
            Principal: context.Principal,
            EntityIndex: index
        ));

        // The submit drains synchronously (WorldServer.Submit), so the outcome — or the refusal, if the Drive gate
        // denied it — is already recorded by the time control returns here. Refusal is checked FIRST: WorldServer
        // writes it from EVERY early return a Stop command can take, so a non-empty refusal means the counts below
        // were never applied and must not be echoed as if they were (the read-back shape body.motion's
        // MotionRefusal uses, mirrored so a refused stop can never quote another attempt's stale numbers).
        var refusal = Population.StopRefusal(bodyIndex: index);

        if (refusal is { Length: > 0 }) {
            return new CommandResult(Output: $"[body.stop: body:{index} refused → {refusal}]");
        }

        var outcome = Population.LastStopOutcome(bodyIndex: index);
        var clearedLatches = 0;

        // A seat's held device state is client-side: free it here so the stop covers both halves. Only on an actual
        // stop — a refused command changed nothing server-side, so the seat's own local image should not be
        // silently dropped. This also releases a Toggle-mode channel latched ON (see BindingEntryMode), which a
        // physical release alone never reaches.
        if (IsSeat(index: index)) {
            var slot = index;

            m_roster.Seat(slot: slot)?.ReleaseAllHeld();
            clearedLatches = router().ClearSlotHeld(slot: slot);
        }

        return Echoed(
            args: in args,
            handler: $"[body.stop: body:{index} — tape cleared, released {outcome.ReleasedHeldChannels} held channels, cleared {outcome.ClearedTimedPresses} timed presses, {clearedLatches} toggle latch{((clearedLatches == 1)
            ? ""
            : "es")} cleared]"
        );
    }

    // Parses a body.pose positional axis token: a literal "-" holds the value already read into `current`;
    // anything else must parse as a finite float, exactly like every other drive-a-player float argument.
    private const string SpawnPrefix = "spawn:";
    private const string SizeForm = "size";
    private const string HomeForm = "home";

    private static bool TryFloatOrHold(in WireArgs args, int index, float current, out float value) {
        if (args.Is(
            index: index,
            value: "-"
        )) {
            value = current;

            return true;
        }

        return args.TryFloat(
            index: index,
            value: out value
        );
    }
    // Parses and clamps body.fly's seven positional values — shared by the boot and instance-targeted branches so
    // the exact same [-1,1] clamp (every role channel IS bipolar by validator rule — WorldDefinitionValidator
    // .ValidateChannels refuses any other declared shape on a role channel) applies identically to both.
    private static bool TryParseFlySegment(in WireArgs args, out float forward, out float strafe, out float up, out float yaw, out float pitch, out float roll, out float seconds) {
        forward = strafe = up = yaw = pitch = roll = seconds = 0f;

        if (
            !args.TryFloat(
            index: 0,
            value: out forward
        ) ||
            !args.TryFloat(
            index: 1,
            value: out strafe
        ) ||
            !args.TryFloat(
            index: 2,
            value: out up
        ) ||
            !args.TryFloat(
            index: 3,
            value: out yaw
        ) ||
            !args.TryFloat(
            index: 4,
            value: out pitch
        ) ||
            !args.TryFloat(
            index: 5,
            value: out roll
        ) ||
            !args.TryFloat(
            index: 6,
            value: out seconds
        )
        ) {
            return false;
        }

        forward = Math.Clamp(
            max: 1f,
            min: -1f,
            value: forward
        );
        strafe = Math.Clamp(
            max: 1f,
            min: -1f,
            value: strafe
        );
        up = Math.Clamp(
            max: 1f,
            min: -1f,
            value: up
        );
        yaw = Math.Clamp(
            max: 1f,
            min: -1f,
            value: yaw
        );
        pitch = Math.Clamp(
            max: 1f,
            min: -1f,
            value: pitch
        );
        roll = Math.Clamp(
            max: 1f,
            min: -1f,
            value: roll
        );

        return true;
    }
    // The hold-current resolution shared by the boot, routed, and instance-targeted branches: a synchronous,
    // same-thread read of the same live pose the caller just resolved (a local body's own state, or a routed
    // endpoint's mirrored pose), so nothing can move it before the SnapPose submission a few lines later — one
    // atomic write, never a read-then-write race. Heading/pitch/roll are decomposed from the orientation with the
    // exact inverse of WorldBody's Euler construction, so a held axis reproduces the identical triple body.where
    // would report.
    private static bool TryResolvePoseSegment(in WireArgs args, Vector3 currentPosition, Quaternion currentOrientation, string verb, out float x, out float y, out float z, out float yawDegrees, out float pitchDegrees, out float rollDegrees, out CommandResult? error) {
        x = y = z = yawDegrees = pitchDegrees = rollDegrees = 0f;

        var (currentYawDegrees, currentPitchDegrees, currentRollDegrees) = CurrentEulerDegrees(orientation: currentOrientation);

        if (
            !TryFloatOrHold(
            args: in args,
            current: currentPosition.X,
            index: 0,
            value: out x
        ) ||
            !TryFloatOrHold(
            args: in args,
            current: currentPosition.Y,
            index: 1,
            value: out y
        ) ||
            !TryFloatOrHold(
            args: in args,
            current: currentPosition.Z,
            index: 2,
            value: out z
        ) ||
            !TryFloatOrHold(
            args: in args,
            current: currentYawDegrees,
            index: 3,
            value: out yawDegrees
        ) ||
            !TryFloatOrHold(
            args: in args,
            current: currentPitchDegrees,
            index: 4,
            value: out pitchDegrees
        ) ||
            !TryFloatOrHold(
            args: in args,
            current: currentRollDegrees,
            index: 5,
            value: out rollDegrees
        )
        ) {
            error = CommandResult.Error(output: $"[{verb}: could not parse the six values as numbers (each may be - to hold its current value)]");

            return false;
        }

        error = null;

        return true;
    }
    private CommandResult WhereHandler(CommandContext context, WireArgs args) {
        if (!TryStripInstanceToken(
            args: in args,
            context: context,
            error: out var tokenError,
            target: out var instanceTarget,
            verb: "body.where"
        )) {
            return tokenError!.Value;
        }

        // The instance-targeted form reads straight out of the NAMED instance's OWN tick snapshot through that
        // instance's query door, as the caller — never the boot world's — and carries no perception anchor (that is
        // client presentation state a spawned instance's seat has no client mirroring).
        if (instanceTarget.Instance is { } instance) {
            if (instanceTarget.EffectiveCount > 1) {
                return BodyWhereForms.Refuse();
            }
            if (!TryParseInstanceBody(args: in args, count: instanceTarget.EffectiveCount, error: out var indexError, index: out var instanceBody, instance: instance, tokenIndex: 0, verb: "body.where")) {
                return CommandResult.Error(output: indexError!);
            }

            var instanceAnswer = instance.Server.AnswerSubmittedQuery(
                principal: context.Principal,
                query: new WorldQuery.PlayerWhere(Index: instanceBody)
            );

            return new CommandResult(Output: WorldArgs.TagInstance(
                instance: instance.Name,
                text: instanceAnswer.Text
            )) {
                IsError = instanceAnswer.Refused,
            };
        }

        if (instanceTarget.EffectiveCount > 1) {
            return BodyWhereForms.Refuse();
        }

        if (
            WorldArgs.TryParseIndex(
            args: in args,
            at: 0,
            min: 0,
            max: (Population.Capacity - 1),
            fallback: 0,
            value: out var routedIndex
        ) &&
            IsSeat(index: routedIndex)
        ) {
            var rosterSlot = routedIndex;

            // The boot claim's Endpoint.Submissions IS the injected local link, so routing through it would answer
            // identically to the local arm below — this selector exists only for the boot path's untagged,
            // anchor-free output, never because routing itself would misbehave.
            if (
                m_roster.IsJoined(slot: rosterSlot) &&
                (seatRouter.TryRoute(slot: rosterSlot) is { } location) &&
                !WorldDefinitionLoader.IsBootInstance(name: location.Endpoint.Identity) &&
                seatRouter.TryRouteQuery(
                caller: context.Principal,
                factory: authorityIndex => new WorldQuery.PlayerWhere(Index: (authorityIndex - 1)),
                result: out var routed,
                slot: rosterSlot,
                tagInstance: true
            )
            ) {
                if (routed.IsError) {
                    return routed;
                }

                // body.where's own anchor=body:N suffix, off the route as it stands now — it may have moved on
                // since the query was submitted.
                var current = (seatRouter.TryRoute(slot: rosterSlot) ?? location);

                // An authority in another process answers a query later than this call returns, so this process
                // answers from what that authority last delivered: the body's pose as its mirror holds it.
                if (routed.Output is null) {
                    return (current.Endpoint.Mirror.TryReadBody(body: out var delivered, index: current.EntityIndex)
                        ? new CommandResult(Output: string.Create(provider: CultureInfo.InvariantCulture, handler: $"[body.where: body:{current.EntityIndex} pos={new VectorText(decimals: 2, padded: true, value: delivered.Position)} delivered=tick:{delivered.Tick} authority={current.Endpoint.Authority} [{current.Endpoint.Identity}] anchor=body:{current.EntityIndex}]"))
                        : CommandResult.Error(output: $"[body.where: seat {rosterSlot + 1}'s body:{current.EntityIndex} is at '{current.Endpoint.Authority}', which has not delivered it yet]"));
                }

                return new CommandResult(Output: $"{routed.Output[..^1]} anchor=body:{current.EntityIndex}]") { IsError = routed.IsError };
            }
        }

        var (player, index, error) = ResolveTarget(
            args: in args,
            requiredCount: 0,
            verb: "body.where"
        );

        if (player is null) {
            return CommandResult.Error(output: error!);
        }

        // A query verb (not AcknowledgementOnly): the pose read-back IS the answer, so it always echoes — even under wire.ack quiet.
        // Every pose is the server's to report; the answer prints verbatim, and its verdict rides through as IsError so a
        // miss the client-side guard did not catch still reaches wire.errors. The completion fires INLINE over loopback,
        // so the result is settled before this call returns — the console result formats from it, never a live read.
        var result = default(CommandResult);

        m_link.Query(
            principal: context.Principal,
            query: new WorldQuery.PlayerWhere(Index: index),
            completion: answer => {
                result = new CommandResult(Output: WithPerceptionAnchor(
                    text: answer.Text,
                    index: index,
                    refused: answer.Refused
                )) {
                    IsError = answer.Refused,
                };
            }
        );

        return result;
    }
    // body.place reads the authority that holds the body: a named instance's seat, a seat routed through a portal into
    // another instance, or the boot world's own population.
    private CommandResult PlaceHandler(CommandContext context, WireArgs args) {
        if (!TryStripInstanceToken(
            args: in args,
            context: context,
            error: out var tokenError,
            target: out var instanceTarget,
            verb: "body.place"
        )) {
            return tokenError!.Value;
        }

        if (instanceTarget.Instance is { } instance) {
            if (instanceTarget.EffectiveCount > 1) {
                return BodyPlaceForms.Refuse();
            }
            if (!TryParseInstanceBody(args: in args, count: instanceTarget.EffectiveCount, error: out var indexError, index: out var instanceBody, instance: instance, tokenIndex: 0, verb: "body.place")) {
                return CommandResult.Error(output: indexError!);
            }

            var instanceAnswer = instance.Server.AnswerSubmittedQuery(
                principal: context.Principal,
                query: new WorldQuery.PlayerPlace(Index: instanceBody)
            );

            return new CommandResult(Output: WorldArgs.TagInstance(instance: instance.Name, text: instanceAnswer.Text)) { IsError = instanceAnswer.Refused };
        }

        if (instanceTarget.EffectiveCount > 1) {
            return BodyPlaceForms.Refuse();
        }

        if (TryRoutedSeatQuery(
            args: in args,
            caller: context.Principal,
            query: static index => new WorldQuery.PlayerPlace(Index: index),
            result: out var routed
        )) {
            return routed;
        }

        var (player, index, error) = ResolveTarget(
            args: in args,
            requiredCount: 0,
            verb: "body.place"
        );

        if (player is null) {
            return CommandResult.Error(output: error!);
        }

        var result = default(CommandResult);

        m_link.Query(
            principal: context.Principal,
            query: new WorldQuery.PlayerPlace(Index: index),
            completion: answer => {
                result = new CommandResult(Output: answer.Text) { IsError = answer.Refused };
            }
        );

        return result;
    }
    // The perception-anchor read-back: a LOCAL seat's body.where answer carries anchor=body:<n> — the 0-based body
    // index ALL of that seat's presentation derives from (camera eye, audio listener, seat.<n>.position.* HUD
    // bindings; see Client.WorldPerceptionAnchor) — spliced inside the server's bracketed echo CLIENT-side, because
    // the anchor is client presentation state the server never holds and the wire answer must stay untouched.
    // Refusals and non-seat targets (4..4095 own no seat, hence no anchor) pass through verbatim.
    private string WithPerceptionAnchor(string text, int index, bool refused) {
        if (
            refused ||
            !IsSeat(index: index)
        ) {
            return text;
        }

        return CommandEcho.SpliceTag(
            prefix: "anchor=body:",
            text: text,
            value: m_anchor.PerceivedBody(slot: index).ToString(provider: CultureInfo.InvariantCulture)
        );
    }
}
