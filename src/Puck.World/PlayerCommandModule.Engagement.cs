using Puck.Commands;
using Puck.World.Protocol;

namespace Puck.World;

internal sealed partial class PlayerCommandModule {
    private static readonly CommandForms BodyDisengageForms = CommandForms.Of(verb: "body.disengage", DisengageForm);
    private static readonly CommandForms BodyEngageForms = CommandForms.Of(verb: "body.engage", EngageForm);
    // A seat that stands in another instance composes or dissolves its control set there, through the same live route
    // body.fly and body.where follow: the boot roster no longer holds its body, and the set it changes is the one the
    // authority it stands in keeps. Returns null for a body this process's boot instance still holds.
    private CommandResult? RouteControl(CommandContext context, in WireArgs args, int index, GrantSubject? target, bool capture, string verb) {
        if (!IsSeat(index: index) || !m_roster.IsJoined(slot: index)) {
            return null;
        }

        var location = seatRouter.Route(slot: index);

        if (WorldDefinitionLoader.IsBootInstance(name: location.Endpoint.Identity)) {
            return null;
        }

        var targetPrincipal = Principal.Seat(slot: location.EntityIndex);

        location.Endpoint.Submissions.SubmitCommand(command: ((target is { } subject)
            ? new WorldCommand.ComposeControl(
                EntityIndex: location.EntityIndex,
                Exclusive: capture,
                Principal: context.Principal,
                Target: subject,
                TargetPrincipal: targetPrincipal
            )
            : new WorldCommand.DissolveControl(
                EntityIndex: location.EntityIndex,
                Principal: context.Principal,
                TargetPrincipal: targetPrincipal
            )));
        m_roster.Seat(slot: index)?.ReleaseAllHeld();

        return ((target is { } routed)
            ? Echoed(
                args: in args,
                handler: $"[{verb}: body:{index} via '{location.Endpoint.Identity}' body={location.EntityIndex} routed to {routed.Describe()}{(capture ? " (capture)" : " (mirrored)")}; that authority decides]"
            )
            : Echoed(
                args: in args,
                handler: $"[{verb}: body:{index} via '{location.Endpoint.Identity}' body={location.EntityIndex} asked to disengage; that authority decides]"
            ));
    }
    private CommandResult DisengageHandler(CommandContext context, WireArgs args) {
        if (args.Count > 1) {
            return BodyDisengageForms.Refuse();
        }
        if (RouteControl(
            args: in args,
            capture: false,
            context: context,
            index: (((args.Count == 1) && args.TryInt(index: 0, value: out var routedIndex)) ? routedIndex : 0),
            target: null,
            verb: "body.disengage"
        ) is { } routedDissolve) {
            return routedDissolve;
        }

        var (player, index, error) = ResolveTarget(
            args: in args,
            requiredCount: 0,
            verb: "body.disengage"
        );

        if (player is null) {
            return CommandResult.Error(output: error!);
        }

        var actingPrincipal = context.Principal;
        var targetPrincipal = TargetPrincipalFor(index: index);
        // A READ-ONLY peek of the decision Server.WorldEngagement.Dissolve will make — the console echo's source of
        // truth (see WorldEngagement.PeekDissolve's own remarks for why this is safe over loopback). The command
        // below is submitted UNCONDITIONALLY regardless of the peek, so the SERVER's own check is what actually
        // decides (a denied-dissolve attack case must be refused there, never merely by this client choosing not to
        // submit).
        var outcome = m_server.Engagement.PeekDissolve(
            actingPrincipal: actingPrincipal,
            entityIndex: index,
            targetPrincipal: targetPrincipal
        );

        if (ReplayDriveError(verb: "body.disengage") is { } driveError) {
            return driveError;
        }

        m_link.SubmitCommand(command: new WorldCommand.DissolveControl(
            EntityIndex: index,
            Principal: actingPrincipal,
            TargetPrincipal: targetPrincipal
        ));

        if (outcome == ControlOutcome.Denied) {
            return CommandResult.Error(output: $"[body.disengage: {actingPrincipal.Describe()} lacks control over an application body:{index} holds — see world.why]");
        }

        // A dissolve drops body:{index}'s held device state. This is client-side held state only — a
        // BindingEntryMode.Toggle latch (InputRouter) survives a dissolve on purpose, since rerouting input is not a
        // stop.
        if (
            (outcome == ControlOutcome.Dissolved) &&
            IsSeat(index: index)
        ) {
            m_roster.Seat(slot: index)?.ReleaseAllHeld();
        }

        return ((outcome == ControlOutcome.Dissolved)
            ? Echoed(
                args: in args,
                handler: $"[body.disengage: body:{index} disengaged]"
            )
            : Echoed(
                args: in args,
                handler: $"[body.disengage: body:{index} was not engaged]"
            )
        );
    }
    private CommandResult EngageHandler(CommandContext context, WireArgs args) {
        if (args.Count is (< 1 or > 3)) {
            return BodyEngageForms.Refuse();
        }

        // capture:on|off, when present, is ALWAYS the LAST token — this keeps the target and the (optional) body
        // index at their historical fixed positions (0 and 1) so nothing about the classic screen-engage shape moves.
        var capture = true;
        var tokenCount = args.Count;

        if (
            (tokenCount >= 2) &&
            LooksLikeCaptureToken(token: args[(tokenCount - 1)])
        ) {
            if (!TryParseCapture(
                token: args[(tokenCount - 1)],
                capture: out capture
            )) {
                return CommandResult.Error(output: $"[body.engage: '{args[(tokenCount - 1)].ToString()}' must be capture:on or capture:off]");
            }

            tokenCount--;
        }

        if (!TryParseEngageTarget(
            token: args[0],
            target: out var target
        )) {
            return CommandResult.Error(output: $"[body.engage: target '{args[0].ToString()}' must be a screen index, screen:<name>, body:<n> or placement:<id>]");
        }

        // An application stands on a screen by its index, so a named screen resolves to the screen carrying the name.
        if ((target.Kind == GrantSubjectKind.Screen) && (target.Id is { } screenName)) {
            if (FindScreen(context, name: screenName) is not { } named) {
                return CommandResult.Error(output: $"[body.engage: no screen is named '{screenName}' — see world.screens]");
            }
            target = GrantSubject.Screen(index: named.Index);
        }

        // A seat standing in another instance composes onto its target there, whatever the target is: the authority
        // that holds the body applies its own reach and chair policy to the command.
        if (RouteControl(
            args: in args,
            capture: capture,
            context: context,
            index: (((tokenCount >= 2) && args.TryInt(index: 1, value: out var routedIndex)) ? routedIndex : 0),
            target: target,
            verb: "body.engage"
        ) is { } routedCompose) {
            return routedCompose;
        }

        // The driving body is the optional 0-based body index at token 1, default body 0 (seat 1's body), read and
        // resolved exactly as body.disengage and every other body.* verb read theirs (ResolveTarget). A stripped
        // capture: token is left out by passing the positional count, so the (target, capture) shape is the
        // absent-token default, never a malformed index.
        var (player, index, targetError) = ResolveTarget(
            args: in args,
            count: tokenCount,
            requiredCount: 1,
            verb: "body.engage"
        );

        if (player is null) {
            return CommandResult.Error(output: targetError!);
        }

        // Authority check happens before any mutation, including the auto-insert boot below: it checks the acting
        // principal (the submitter), not the target player's own principal — every seat is pre-seeded Control/all,
        // so checking the target would pass unconditionally. This is a client-side precheck against the server's
        // grant table; the mutation itself re-checks the identical pair atomically in ComposeControl's apply.
        var actingPrincipal = context.Principal;

        if (m_server.Engagement.CheckEngage(
            actingPrincipal: actingPrincipal,
            target: target
        ) is { IsAllowed: false } engageVerdict) {
            return CommandResult.Error(output: $"[body.engage: {engageVerdict.DescribeRefusal(
                actor: actingPrincipal,
                dropped: "see world.why",
                subject: target.Describe(),
                verb: "control"
            )}]");
        }

        if (target.Kind == GrantSubjectKind.Screen) {
            var screenIndex = target.Value;

            if (FindScreen(context, screenIndex: screenIndex) is not { } screen) {
                return CommandResult.Error(output: $"[body.engage: no screen {screenIndex} — see world.screens]");
            }

            // Engaging requires the screen to permit engagement, carry a machine to receive input, and — when the
            // route sets a radius — the avatar be within that planar distance of the screen's origin. The radius
            // check here reads the server body's pose in-process (loopback only); a socket transport checks the
            // radius server-side in the engage command instead.
            if (!screen.Route.Engageable) {
                return CommandResult.Error(output: $"[body.engage: screen {screenIndex} is not engageable]");
            }

            // route.autoInsert: engaging an empty engageable screen first boots its selected magazine entry (the "walk
            // over, press the button, the screen lights" gesture is one act, not an insert then an engage).
            // The boot itself is a WorldScreenOp.Select submission
            // through the ordered domain — Server.WorldMachineHost applies it SYNCHRONOUSLY, so the HasMachine check
            // two lines below observes its effect immediately, exactly like the pre-inversion direct binder call did.
            if (
                screen.Route.AutoInsert &&
                !m_server.Machines.HasMachine(index: screenIndex) &&
                m_server.Machines.TryMagazine(
                index: screenIndex,
                magazine: out _,
                selected: out var selected
            )
            ) {
                m_link.SubmitScreenOp(
                    op: new WorldScreenOp.Select(
                        Entry: selected,
                        Index: screenIndex
                    ),
                    principal: actingPrincipal
                );
            }

            if (!Server.WorldTick.ShowsEngageTarget(hasMachine: m_server.Machines.HasMachine(index: screenIndex), screen: screen)) {
                return CommandResult.Error(output: $"[body.engage: screen {screenIndex} has no machine to control and shows no producer — screen.insert a cart first]");
            }

            // The reach (the engage radius from where the screen's device is this tick, and a carried device's holder) is
            // the authority's own policy, which the engage command checks again.
            if (!m_server.CheckEngagePolicy(entityIndex: index, reason: out var reachReason, target: target)) {
                return CommandResult.Error(output: $"[body.engage: {reachReason} (body.pose closer)]");
            }
        } else if (Population.EntryBody(index: target.Value) is null) {
            return CommandResult.Error(output: $"[body.engage: no body {target.Value} — see world.population]");
        }

        // The precheck above already confirmed actingPrincipal holds Control over target on this same thread, so
        // this submission is guaranteed to land; the command re-checks the identical pair atomically server-side in
        // Server.WorldEngagement.Engage. body:{index}'s device state (held keys/lanes) is dropped client-side in the
        // same breath as the submission.
        var targetPrincipal = TargetPrincipalFor(index: index);

        if (ReplayDriveError(verb: "body.engage") is { } driveError) {
            return driveError;
        }

        m_link.SubmitCommand(command: new WorldCommand.ComposeControl(
            EntityIndex: index,
            Exclusive: capture,
            Principal: actingPrincipal,
            Target: target,
            TargetPrincipal: targetPrincipal
        ));

        // Only the CLIENT-side held-device image is dropped here — deliberately NOT InputRouter.ClearSlotHeld (the
        // input-layer BindingEntryMode.Toggle latch): engaging reroutes where a seat's held channels are DELIVERED
        // (this body vs. a possessed one), it does not stop the seat, so a toggled-on sprint should still read
        // toggled-on once the route lands. body.stop is the one seam that clears the latch (see its own remarks).
        if (
            capture &&
            IsSeat(index: index)
        ) {
            m_roster.Seat(slot: index)?.ReleaseAllHeld();
        }

        return Echoed(
            args: in args,
            handler: $"[body.engage: body:{index} routed to {target.Describe()} ({(capture
            ? "capture"
            : "mirror")})]"
        );
    }
    // The declared screen with the given engine index, or null when no screen declares it.
    private WorldScreen? FindScreen(CommandContext context, int screenIndex) =>
        WorldScreen.Find(screens: m_server.ReadView(context).Definition.Screens, index: screenIndex);
    private WorldScreen? FindScreen(CommandContext context, string name) {
        foreach (var screen in m_server.ReadView(context).Definition.Screens) {
            if (string.Equals(a: screen.Name, b: name, comparisonType: StringComparison.Ordinal)) {
                return screen;
            }
        }

        return null;
    }
    // Whether a trailing token spells the capture:on|off shape at all — used to decide whether the LAST token is a
    // capture argument (and so must be stripped before the body-index position is read) or genuinely the body
    // index itself.
    private static bool LooksLikeCaptureToken(ReadOnlySpan<char> token) =>
        token.StartsWith(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            value: "capture:"
        );
    // The identity an engagement route is recorded under for a 0-based body index — the seat's own claimed
    // identity (PlayerRoster.PrincipalOf, falling back to Principal.Seat) for 0..3, or the population's current
    // peer identity for 4..4095. Passed explicitly because only the client's roster knows about a claim override;
    // Server.WorldEngagement resolves a body's own principal by index arithmetic alone and has no roster to ask.
    private Principal TargetPrincipalFor(int index) {
        return (IsSeat(index: index)
            ? m_roster.PrincipalOf(slot: index)
            : m_server.Population.PeerPrincipal(index: index)
        );
    }
    // Parses a confirmed capture: token's on|off value. Returns false (capture defaulted true) for anything else,
    // so the caller can report the exact malformed token rather than a generic parse failure.
    private static bool TryParseCapture(ReadOnlySpan<char> token, out bool capture) {
        var value = token[8..];

        if (value.Equals(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            other: "on"
        )) {
            capture = true;

            return true;
        }

        if (value.Equals(
            comparisonType: StringComparison.OrdinalIgnoreCase,
            other: "off"
        )) {
            capture = false;

            return true;
        }

        capture = true;

        return false;
    }
    // Parses body.engage's target token: a bare non-negative integer names a screen; "screen:<n>", "screen:<name>" and
    // "body:<n>" name either explicitly, and "placement:<id>" a tabletop — the same grammar
    // world.grant's subject token already uses, so an operator who knows one already knows the other. Any other
    // GrantSubject shape (all/section/profile/composition) is not a legitimate engage target and is rejected.
    private static bool TryParseEngageTarget(ReadOnlySpan<char> token, out GrantSubject target) {
        if (
            GrantSubject.TryParse(
            subject: out target,
            token: token
        ) &&
            (target.Kind is GrantSubjectKind.Screen or GrantSubjectKind.Body or GrantSubjectKind.Placement)
        ) {
            return true;
        }

        if (
            CommandArgs.TryParseInt(
            text: token,
            value: out var screenIndex
        ) &&
            (screenIndex >= 0)
        ) {
            target = GrantSubject.Screen(index: screenIndex);

            return true;
        }

        target = default;

        return false;
    }
}
