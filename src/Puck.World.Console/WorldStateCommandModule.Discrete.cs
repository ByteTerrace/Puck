using System.Globalization;
using System.Text.Json;
using Puck.Commands;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

public sealed partial class WorldStateCommandModule {
    private static readonly CommandForms WorldTopologyForms = CommandForms.Of(verb: "world.topology", "<topology> [<cell>]");
    private static readonly CommandForms WorldObserveForms = CommandForms.Of(verb: "world.observe", "<principal>");
    private static readonly CommandForms WorldMatchForms = CommandForms.Of(verb: "world.match", "<pattern> <row> [<attribute>]", "<pattern> <board-row> <origin-cell> <direction|any>");
    private static readonly CommandForms WorldStateTransformForms = CommandForms.Of(verb: "world.state.transform", "<transform-json>");
    private static readonly CommandForms WorldStateActForms = CommandForms.Of(verb: "world.state.act", "<phase-row> <sequence> <transform-json>");
    private IEnumerable<CommandDefinition> DiscreteCommands() {
        yield return CommandDefinition.Verb(
            audience: CommandAudience.Anyone,
            name: "world.state.observe",
            bindability: CommandBindability.Unbindable,
            description: "Reads the literal state observations admitted for the authenticated caller. Hidden cells and identities are omitted.",
            valueKind: CommandValueKind.Digital,
            routing: CommandRouting.Immediate,
            handler: context => {
                var result = default(CommandResult);

                void Complete(QueryAnswer answer) => result = new(Output: answer.Text) { IsError = answer.Refused };
                if (!authority.TryResolveLink(context: context, error: out var error, link: out var link, verb: "world.state.observe")) {
                    return error;
                }
                link.Query(
                    new WorldQuery.StateObservations(),
                    context.Principal,
                    Complete
                );
                return result;
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            name: "world.state.transform",
            bindability: CommandBindability.Unbindable,
            description: $"Applies one atomic state transform: {WorldStateTransformForms.Spelling}. Checks edit authority over every touched row.",
            forms: WorldStateTransformForms,
            routing: CommandRouting.Simulation,
            handler: (context, args) => SubmitTransform(
                context,
                args,
                guarded: false
            )
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            name: "world.state.act",
            bindability: CommandBindability.Unbindable,
            description: $"Submits a phase-guarded state operation: {WorldStateActForms.Spelling}. Refuses stale, ineligible, ready or expired actions.",
            forms: WorldStateActForms,
            routing: CommandRouting.Simulation,
            handler: (context, args) => SubmitTransform(
                context,
                args,
                guarded: true
            )
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            name: "world.topologies",
            bindability: CommandBindability.Unbindable,
            description: "Prints named physical and discrete topology declarations and compiled addressing costs.",
            routing: CommandRouting.Immediate,
            handler: (context, args) => {
                if (!authority.TryResolveServerWithoutArguments(
                    args: in args,
                    context: context,
                    error: out var error,
                    server: out var server,
                    verb: "world.topologies"
                )) {
                    return error;
                }
                var lines = new List<string>();

                var definition = server.ReadView(context).Definition;
                foreach (var topology in (definition.StateRaw?.Lattices ?? [])) {
                    var compiled = WorldTopologyCompilation.Find(
                        definition: definition,
                        name: topology.Name
                    );
                    var directionCount = (compiled?.DirectionCount ?? 0);
                    var names = ((compiled is null)
                        ? "none"
                        : string.Join(
                            separator: ",",
                            values: Enumerable.Range(
                                count: directionCount,
                                start: 0
                            ).Select(selector: compiled.DirectionName)
                        )
                    );
                    var normalized = topology.Footprint();
                    var origin = ((compiled is null)
                        ? "none"
                        : $"({((double)compiled.Origin.X):0.####},{((double)compiled.Origin.Y):0.####},{((double)compiled.Origin.Z):0.####})"
                    );

                    lines.Add(item: $"[world.topology '{topology.Name}' kind={topology.Kind} cells={(compiled?.CellCount ?? ((topology.Kind == TopologyKind.Hex)
                        ? (1 + ((3 * normalized.Radius) * (normalized.Radius + 1)))
                        : ((normalized.Width * normalized.Depth) * normalized.Layers)))} directions={directionCount} names={names} wrap={normalized.Wrap} origin={origin}]");
                }
                return new CommandResult(Output: string.Join(
                    separator: Environment.NewLine,
                    values: lines
                ));
            }
        );
        yield return CommandDefinition.WithWireArgs(
            name: "world.patterns",
            audience: CommandAudience.Operator,
            bindability: CommandBindability.Unbindable,
            description: "Echoes every compiled pattern language: kind, refined letters, machine states against the row's budget, and the attribute row a zone source reads.",
            routing: CommandRouting.Immediate,
            handler: (context, args) => {
                if (!authority.TryResolveServerWithoutArguments(
                    args: in args,
                    context: context,
                    error: out var error,
                    server: out var server,
                    verb: "world.patterns"
                )) {
                    return error;
                }
                return new CommandResult(Output: server.DescribePatterns());
            }
        );
        yield return CommandDefinition.WithWireArgs(
            name: "world.tables",
            audience: CommandAudience.Operator,
            bindability: CommandBindability.Unbindable,
            description: "Echoes every static lookup table the document references: name, value kind, and entry count.",
            routing: CommandRouting.Immediate,
            handler: (context, args) => {
                if (!authority.TryResolveServerWithoutArguments(
                    args: in args,
                    context: context,
                    error: out var error,
                    server: out var server,
                    verb: "world.tables"
                )) {
                    return error;
                }
                return new CommandResult(Output: server.DescribeTables());
            }
        );
        yield return CommandDefinition.WithWireArgs(
            name: "world.topology",
            audience: CommandAudience.Operator,
            bindability: CommandBindability.Unbindable,
            description: $"Lists a discrete topology's point-group elements, and with a cell key, that cell's image under each: {WorldTopologyForms.Spelling}.",
            forms: WorldTopologyForms,
            routing: CommandRouting.Immediate,
            handler: (context, args) => {
                if (args.Count is < 1 or > 2) {
                    return WorldTopologyForms.Refuse();
                }
                if (!authority.TryResolveServer(
                    context: context,
                    error: out var error,
                    server: out var server,
                    verb: "world.topology"
                )) {
                    return error;
                }
                return new CommandResult(Output: server.DescribeSymmetry(
                    topologyName: args[0].ToString(),
                    cellKey: ((args.Count == 2)
                    ? args[1].ToString()
                    : null)
                ));
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            name: "world.observe",
            bindability: CommandBindability.Unbindable,
            description: $"Composes the literal state observations an EXPLICITLY NAMED principal would see — the read-back side of a hidden-hand table, for inspecting another seat's disclosure without submitting as it: {WorldObserveForms.Spelling}. Same token grammar as world.grant (PrincipalTokens.TryParse). Unlike world.state.observe (which reads the CALLER's own stamped identity), this composes for the named principal directly through WorldStateDisclosure.Compose, the same trusted-authority read world.why/world.grants already use — a console/authority tool, not a wire capability check.",
            forms: WorldObserveForms,
            routing: CommandRouting.Immediate,
            handler: (context, args) => {
                if (args.Count != 1) {
                    return WorldObserveForms.Refuse();
                }
                if (!authority.TryResolveServer(
                    context: context,
                    error: out var error,
                    server: out var server,
                    verb: "world.observe"
                )) {
                    return error;
                }
                if (!PrincipalTokens.TryParse(
                    principal: out var principal,
                    token: args[0].ToString()
                )) {
                    return CommandResult.Error(output: $"[world.observe: unknown principal '{args[0]}' — {PrincipalTokens.Grammar}]");
                }
                // Only the operator composes another principal's view; anyone else observes itself alone.
                var acting = context.Principal;

                if (
                    !server.Grants.IsOperator(acting) &&
                    (acting != principal)
                ) {
                    return CommandResult.Error(output: $"[world.observe: refused — {acting.Describe()} may observe only itself, not {principal.Describe()}]");
                }
                var rows = (WorldStateReadView.Of(server, principal).Recipient.Observations() ?? []).ToArray();

                return new CommandResult(Output: System.Text.Json.JsonSerializer.Serialize(
                    rows,
                    WorldJsonContext.Default.WorldObservedRowArray
                ));
            }
        );
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            name: "world.match",
            bindability: CommandBindability.Unbindable,
            description: $"Walks one word through a pattern and narrates it: {WorldMatchForms.Spelling} (the first form for a keyed row or zone, the second for a board).",
            forms: WorldMatchForms,
            routing: CommandRouting.Immediate,
            handler: (context, args) => {
                if (args.Count is < 2 or > 4) {
                    return WorldMatchForms.Refuse(args: in args);
                }
                if (!authority.TryResolveReadView(
                    context: context,
                    error: out var viewError,
                    verb: "world.match",
                    view: out var view
                )) {
                    return viewError;
                }
                var pattern = args[0].ToString();
                var row = args[1].ToString();

                if (!view.IsOperator) {
                    return new CommandResult(Output: WorldRuleHost.DescribeDisclosedMatch(
                        view: view, patternName: pattern, rowName: row,
                        attribute: args.Count == 3 ? args[2].ToString() : null,
                        key: args.Count == 4 ? args[2].ToString() : null,
                        direction: args.Count == 4 ? args[3].ToString() : null));
                }
                if (!authority.TryResolveServer(
                    context: context,
                    error: out var error,
                    server: out var server,
                    verb: "world.match"
                )) {
                    return error;
                }

                return new CommandResult(Output: ((args.Count == 4)
                    ? server.DescribeMatch(
                        patternName: pattern,
                        rowName: row,
                        attribute: null,
                        key: args[2].ToString(),
                        direction: args[3].ToString()
                    )
                    : server.DescribeMatch(
                        patternName: pattern,
                        rowName: row,
                        attribute: ((args.Count == 3)
                        ? args[2].ToString()
                        : null),
                        key: null,
                        direction: null
                    )));
            }
        );
    }
    private CommandResult SubmitTransform(CommandContext context, WireArgs args, bool guarded) {
        var forms = (guarded
            ? WorldStateActForms
            : WorldStateTransformForms
        );
        var verb = forms.Verb;
        var prefix = (guarded
            ? 3
            : 1
        );

        if (args.Count < prefix) {
            return forms.Refuse();
        }
        PhaseGuard? guard = null;

        if (guarded) {
            if (!long.TryParse(
                args[1].ToString(),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var sequence
            )) {
                return CommandResult.Error(output: "phase sequence must be a nonnegative integer");
            }
            guard = new(
                args[0].ToString(),
                sequence
            );
        }
        try {
            var json = WorldCommandArguments.RawAfter(
                args: in args,
                context: context,
                tokens: prefix
            );
            var operation = JsonSerializer.Deserialize(
                json: json,
                jsonTypeInfo: WorldJsonContext.Default.StateTransform
            );

            if (operation is null) {
                return CommandResult.Error(output: "state transform must be an object");
            }
            if (!authority.TryResolveLink(context: context, error: out var error, link: out var link, verb: verb)) {
                return error;
            }
            return link.Submit(
                new WorldMutation.TransformState(
                    context.Principal,
                    operation,
                    guard
                ),
                echoes,
                verb
            );
        } catch (Exception exception) when (exception is JsonException or NotSupportedException) {
            // A payload without its $type discriminator is the serializer's NotSupportedException, not a JsonException.
            return CommandResult.Error(output: $"invalid state transform: {exception.Message}");
        }
    }
    private static string DescribeDiscrete(WorldStateRow row) {
        if (row.Phase is { } phase) {
            return $" phase sequence={phase.Sequence}";
        }
        var domain = row.EffectiveDomain switch {
            StateDomain.Slot => "domain=slot",
            StateDomain.Keys => "domain=keys",
            StateDomain.KeysOf keysOf => $"domain=keysOf row={keysOf.Row} ordered={keysOf.Ordered}",
            StateDomain.CellsOf cellsOf => $"domain=cellsOf topology={cellsOf.Topology} empty={cellsOf.Empty}",
            StateDomain.Ring ring => $"domain=ring capacity={ring.Capacity} empty={ring.Empty} cursor={row.HistoryCursor} held={Math.Min(
            val1: row.HistoryCursor,
            val2: ring.Capacity
        )}",
            StateDomain.Tally tally => $"domain=tally capacity={tally.Capacity}",
            StateDomain.Window window => ((window.Ticks > 0L)
                ? $"domain=window capacity={window.Capacity} monoid={window.Monoid} ticks={window.Ticks} empty={window.Empty}"
                : $"domain=window capacity={window.Capacity} monoid={window.Monoid} empty={window.Empty}"),
            var other => throw new InvalidOperationException(message: $"unknown state domain '{other.GetType().Name}'"),
        };

        return ((row.ValuesFrom is { } valuesFrom)
            ? $" {domain} valuesFrom={valuesFrom}"
            : $" {domain}"
        );
    }
}
