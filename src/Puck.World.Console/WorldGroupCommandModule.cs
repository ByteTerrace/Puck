using Puck.Commands;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// The group and membership console surface — the group+binding substrate's dev reflection. The policy catalog
/// (<c>groups.kinds</c>) is authored through the general <c>world.row.set</c>/<c>.remove groups.kinds ...</c>;
/// <c>world.group.form</c>/<c>.join</c>/<c>.leave</c>/<c>.kick</c> work the live roster (a runtime group is added by
/// <c>form</c> and wiped by the next whole-document rebuild — see <see cref="WorldGroup"/>'s own remarks);
/// <c>world.ownership.offer</c>/<c>.accept</c>/<c>.reclaim</c> work the escrow/transfer lane over an already-declared
/// <see cref="WorldOwnership"/> row (see <see cref="WorldMutation.OfferOwnership"/>/
/// <see cref="WorldMutation.SettleOwnership"/>); <c>world.groups</c> is the read-back for all of it. Every mutating
/// verb routes <see cref="CommandRouting.Simulation"/> and settles through <see cref="WorldDeferredVerbEchoes"/> with
/// its authoritative verdict.
/// </summary>
public sealed class WorldGroupCommandModule(IWorldConsoleAuthority authority, WorldDeferredVerbEchoes echoes) : ICommandModule {
    private static readonly CommandForms WorldGroupFormForms = CommandForms.Of(verb: "world.group.form", "<id> <kindName>");
    private static readonly CommandForms WorldGroupsForms = CommandForms.Of(verb: "world.groups", "[group-id]");
    private static readonly CommandForms WorldOwnershipOfferForms = CommandForms.Of(verb: "world.ownership.offer", "<subject> <recipient> <deadlineTick>");
    private static readonly CommandForms WorldGroupJoinForms = CommandForms.Of(verb: "world.group.join", "<group-id> <principal>");
    private static readonly CommandForms WorldGroupLeaveForms = CommandForms.Of(verb: "world.group.leave", "<group-id> <principal>");
    private static readonly CommandForms WorldGroupKickForms = CommandForms.Of(verb: "world.group.kick", "<group-id> <principal>");
    private static readonly CommandForms WorldOwnershipAcceptForms = CommandForms.Of(verb: "world.ownership.accept", "<subject>");
    private static readonly CommandForms WorldOwnershipReclaimForms = CommandForms.Of(verb: "world.ownership.reclaim", "<subject>");
    // Narrower than Grantee.TokenGrammar: a group member/ownership party is never group:<id> or document:<id>
    // (a group cannot itself be a member — see this class's own remarks) or world (never a real actor).
    private const string MemberTokenGrammar = "seat1..seat4|console|addon:<name>|peer:<n>:<generation>";

    private delegate WorldMutation Build(string groupId, Principal member, Principal actor);

    // The read-back: kinds, then every live group row (id-filtered when requested), then ownership bindings. Omits a
    // group with no section at all (an OPTIONAL document that never declared `groups`).
    private static string Describe(WorldDefinition definition, string? filter) {
        var groupsSection = (definition.Groups ?? WorldGroupsSection.Empty);

        if (
            (groupsSection.Kinds.Count == 0) &&
            (groupsSection.Groups.Count == 0) &&
            (groupsSection.Ownership.Count == 0)
        ) {
            return "[world.groups: (no groups section)]";
        }

        var echo = CommandEcho.Open(verb: "world.groups");

        if (filter is null) {
            foreach (var kind in groupsSection.Kinds) {
                var roles = new System.Text.StringBuilder();

                for (var index = 0; (index < kind.Roles.Count); index++) {
                    if (index > 0) {
                        _ = roles.Append(value: ',');
                    }

                    var role = kind.Roles[index];

                    _ = roles.Append(value: role.Name).Append(value: '=').Append(value: string.Join(
                        separator: '+',
                        values: role.Capabilities
                    ));
                }

                _ = echo.Head(head: "kind")
                    .Field(
                    key: "name",
                    value: kind.Name
                )
                    .Field(
                    key: "roles",
                    value: $"[{roles}]"
                )
                    .Field(
                    key: "lifetime",
                    value: kind.Lifetime.ToString()
                )
                    .Field(
                    key: "eviction",
                    value: kind.EvictionPolicy.ToString()
                )
                    .Field(
                    key: "cap",
                    value: kind.Capacity
                );

                _ = echo.Segment();
            }
        }

        foreach (var group in groupsSection.Groups) {
            if (
                (filter is { } only) &&
                !string.Equals(
                a: group.Id,
                b: only,
                comparisonType: System.StringComparison.Ordinal
            )
            ) {
                continue;
            }

            _ = echo.Head(head: "group")
                .Field(
                key: "id",
                value: group.Id
            )
                .Field(
                key: "kind",
                value: group.KindName
            )
                .Field(
                key: "members",
                value: $"[{string.Join(
                    separator: ',',
                    values: DescribeMembers(members: group.Members)
                )}]"
            )
                .Segment();
        }

        if (filter is null) {
            foreach (var ownership in groupsSection.Ownership) {
                // Escrow prints ITS OWN shape (offerer/recipient/deadline) rather than a bare principal — the
                // read-back rule: an item's current owner INCLUDING escrow, never collapsed to "in transit".
                var owner = ownership.Owner.Kind switch {
                    OwnershipOwnerKind.Group => $"group:{ownership.Owner.GroupId}",
                    OwnershipOwnerKind.Escrow when (ownership.Owner.Escrow is { } escrow) =>
                        $"escrow(offerer={escrow.Offerer.Describe()},recipient={escrow.Recipient.Describe()},deadline={escrow.DeadlineTick})",
                    _ => (ownership.Owner.Principal?.Describe() ?? "?"),
                };

                _ = echo.Head(head: "ownership")
                    .Field(
                    key: "subject",
                    value: $"{ownership.Subject.Kind}:{ownership.Subject.Id}"
                )
                    .Field(
                    key: "owner",
                    value: owner
                )
                    .Segment();
            }
        }

        return echo.Close();
    }
    private static IEnumerable<string> DescribeMembers(IReadOnlyList<WorldGroupMember> members) {
        foreach (var member in members) {
            yield return ((member.Role is { } role)
                ? $"{member.Ref.Describe()}@{role}#{member.JoinOrdinal}"
                : $"{member.Ref.Describe()}#{member.JoinOrdinal}"
            );
        }
    }

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.group.form",
            description: $"Forms a new, empty RUNTIME group of a declared kind: {WorldGroupFormForms.Spelling}. Rejected loudly if <id> is already taken or <kindName> names no declared kind. Never written back to the server's base document, so a whole-document rebuild (world.reset/.load/.reload) discards it — the runtime half of the party-vs-roster split. Buffers and applies at the tick boundary under Mutate/section:groups.",
            forms: WorldGroupFormForms,
            handler: (context, args) => {
                if (args.Count != 2) {
                    return WorldGroupFormForms.Refuse();
                }

                if (!authority.TryResolveLink(context: context, error: out var error, link: out var link, verb: "world.group.form")) {
                    return error;
                }

                return link.Submit(
                    echoes: echoes,
                    mutation: new WorldMutation.FormGroup(
                        Principal: context.Principal,
                        Id: args[0].ToString(),
                        KindName: args[1].ToString()
                    ),
                    verb: "world.group.form"
                );
            },
            routing: CommandRouting.Simulation
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.group.join",
            description: $"Admits <principal> into the group named <group-id>: {WorldGroupJoinForms.Spelling}. Same principal token grammar as world.grant (seat1..seat4|console|addon:<name>|peer:<n>:<generation> — never group:<id>, FLAT ONLY refuses a group member that is itself a group, and never world/document, neither of which is a real actor). Rejected loudly if the group does not exist, the principal already belongs, or admitting it would exceed the kind's declared capacity. Buffers and applies at the tick boundary under Mutate/section:groups.",
            forms: WorldGroupJoinForms,
            handler: (context, args) => Handle(
                context: context,
                args: args,
                forms: WorldGroupJoinForms,
                build: static (groupId, member, actor) => new WorldMutation.JoinGroup(
                    GroupId: groupId,
                    Member: member,
                    Principal: actor
                )
            ),
            routing: CommandRouting.Simulation
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.group.leave",
            description: $"Removes <principal> from the group named <group-id> — voluntary self-departure, never the kind's evictionPolicy (that governs world.group.kick alone): {WorldGroupLeaveForms.Spelling}. Dissolves the whole group afterward if that empties it and the kind's lifetime is ephemeral. Rejected loudly if the group does not exist or the principal does not belong. Buffers and applies at the tick boundary under Mutate/section:groups.",
            forms: WorldGroupLeaveForms,
            handler: (context, args) => Handle(
                context: context,
                args: args,
                forms: WorldGroupLeaveForms,
                build: static (groupId, member, actor) => new WorldMutation.LeaveGroup(
                    GroupId: groupId,
                    Member: member,
                    Principal: actor
                )
            ),
            routing: CommandRouting.Simulation
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.group.kick",
            description: $"Removes <principal> from the group named <group-id> under the kind's OWN evictionPolicy: {WorldGroupKickForms.Spelling}. 'remove' drops only the kicked member's row (then dissolves the group under the same ephemeral-lifetime rule world.group.leave applies); 'disband' drops the WHOLE group row immediately — the kind decides the consequence of a kick, never who may issue one (the same Mutate/section:groups hold every group mutation checks). Rejected loudly if the group does not exist or the principal does not belong. Buffers and applies at the tick boundary.",
            forms: WorldGroupKickForms,
            handler: (context, args) => Handle(
                context: context,
                args: args,
                forms: WorldGroupKickForms,
                build: static (groupId, member, actor) => new WorldMutation.KickMember(
                    GroupId: groupId,
                    Member: member,
                    Principal: actor
                )
            ),
            routing: CommandRouting.Simulation
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.groups",
            description: $"Echoes the group+membership binding substrate (Immediate; the stdin barrier makes it read the settled table after any pending group mutation): {WorldGroupsForms.Spelling}. With a group id, echoes only that group's row. Lists declared kinds (name, roles, lifetime, evictionPolicy, capacity), every live group row (id, kind, typed members), and every ownership binding — including an escrowed row's offerer/recipient/deadline.",
            forms: WorldGroupsForms,
            handler: (context, args) => {
                if (args.Count > 1) {
                    return WorldGroupsForms.Refuse();
                }

                if (!authority.TryResolveServer(
                    context: context,
                    error: out var error,
                    server: out var server,
                    verb: "world.groups"
                )) {
                    return error;
                }

                var filter = ((args.Count == 1)
                    ? args[0].ToString()
                    : null
                );

                return new CommandResult(Output: Describe(
                    definition: server.ReadView(context).Definition,
                    filter: filter
                ));
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.ownership.offer",
            description: $"Places a Principal-owned subject into ESCROW, naming the intended recipient and a tick deadline: {WorldOwnershipOfferForms.Spelling}. <subject> is group:<id> (the only declared subject kind today); <recipient> is a principal token (seat1..seat4|console|addon:<name>|peer:<n>:<generation>). Rejected loudly unless the acting principal IS the subject's current owner, <recipient> differs from the acting principal, and <deadlineTick> lies strictly after the tick this applies at. While escrowed, the subject is owned by NEITHER party — see world.groups' ownership line. Buffers and applies at the tick boundary under Mutate/section:groups.",
            forms: WorldOwnershipOfferForms,
            handler: (context, args) => {
                if (args.Count != 3) {
                    return WorldOwnershipOfferForms.Refuse();
                }

                if (!OwnershipSubject.TryParse(
                    token: args[0],
                    subject: out var subject
                )) {
                    return CommandResult.Error(output: $"[world.ownership.offer: unknown subject '{args[0].ToString()}' — group:<id>]");
                }

                if (!PrincipalTokens.TryParse(
                    token: args[1],
                    principal: out var recipient
                )) {
                    return CommandResult.Error(output: $"[world.ownership.offer: unknown principal '{args[1].ToString()}' — {MemberTokenGrammar}]");
                }

                if (!args.TryInt(
                    index: 2,
                    value: out var deadline
                )) {
                    return CommandResult.Error(output: $"[world.ownership.offer: '{args[2].ToString()}' is not an integer tick]");
                }

                if (!authority.TryResolveLink(context: context, error: out var error, link: out var link, verb: "world.ownership.offer")) {
                    return error;
                }

                return link.Submit(
                    echoes: echoes,
                    mutation: new WorldMutation.OfferOwnership(
                        Principal: context.Principal,
                        Subject: subject,
                        Recipient: recipient,
                        DeadlineTick: deadline
                    ),
                    verb: "world.ownership.offer"
                );
            },
            routing: CommandRouting.Simulation
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.ownership.accept",
            description: $"Accepts a subject currently held in ESCROW: {WorldOwnershipAcceptForms.Spelling}. Rejected loudly unless the subject is in escrow and the acting principal is that escrow's own named recipient. Buffers and applies at the tick boundary under Mutate/section:groups.",
            forms: WorldOwnershipAcceptForms,
            handler: (context, args) => Settle(
                args: args,
                context: context,
                reclaim: false,
                forms: WorldOwnershipAcceptForms
            ),
            routing: CommandRouting.Simulation
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            name: "world.ownership.reclaim",
            description: $"Reclaims a subject currently held in ESCROW back to its offerer: {WorldOwnershipReclaimForms.Spelling}. Rejected loudly unless the subject is in escrow, the acting principal is that escrow's own named offerer, and the tick this applies at has reached the escrow's deadline. The engine ALSO fires this automatically (as the world's own program) the tick a deadline passes with no accept — this verb is the operator's own remedy, on the identical gate, never a way to jump the queue. Buffers and applies at the tick boundary under Mutate/section:groups.",
            forms: WorldOwnershipReclaimForms,
            handler: (context, args) => Settle(
                args: args,
                context: context,
                reclaim: true,
                forms: WorldOwnershipReclaimForms
            ),
            routing: CommandRouting.Simulation
        );

        // Local function: accept/reclaim take the identical <subject> shape and differ only in Reclaim.
        CommandResult Settle(CommandContext context, in WireArgs args, CommandForms forms, bool reclaim) {
            var verb = forms.Verb;

            if (args.Count != 1) {
                return forms.Refuse();
            }

            if (!OwnershipSubject.TryParse(
                token: args[0],
                subject: out var subject
            )) {
                return CommandResult.Error(output: $"[{verb}: unknown subject '{args[0].ToString()}' — group:<id>]");
            }

            if (!authority.TryResolveLink(context: context, error: out var error, link: out var link, verb: verb)) {
                return error;
            }

            return link.Submit(
                echoes: echoes,
                mutation: new WorldMutation.SettleOwnership(
                    Principal: context.Principal,
                    Subject: subject,
                    Reclaim: reclaim
                ),
                verb: verb
            );
        }

        // Local function: join/leave/kick above take the identical <group-id> <principal> shape and differ only in which
        // WorldMutation kind they build.
        CommandResult Handle(CommandContext context, in WireArgs args, CommandForms forms, Build build) {
            var verb = forms.Verb;

            if (args.Count != 2) {
                return forms.Refuse();
            }

            if (!PrincipalTokens.TryParse(
                token: args[1],
                principal: out var member
            )) {
                return CommandResult.Error(output: $"[{verb}: unknown principal '{args[1].ToString()}' — {MemberTokenGrammar}]");
            }

            if (!authority.TryResolveLink(context: context, error: out var error, link: out var link, verb: verb)) {
                return error;
            }

            return link.Submit(
                echoes: echoes,
                mutation: build(
                    args[0].ToString(),
                    member,
                    context.Principal
                ),
                verb: verb
            );
        }
    }
}
