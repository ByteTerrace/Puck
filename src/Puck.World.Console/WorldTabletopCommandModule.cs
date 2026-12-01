using System.Globalization;
using System.Text;
using Puck.Commands;
using Puck.Maths;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// The tabletop primitive's read-back — <c>world.tabletop</c> echoes every placement carrying a
/// <see cref="WorldPlacementBoard"/> facet: its anchored frame, its <c>occupancy</c> row's live cells, and any
/// author-named <c>turn</c>/<c>verdict</c>/<c>move</c>/<c>plan</c> convenience rows the game bound alongside it.
/// </summary>
/// <remarks>Read-only. A board's rows are authored/mutated through the same ordinary state doors (<c>world.row.set
/// state</c>, rule effects) every other row uses — this module only names which rows belong to which tabletop.</remarks>
public sealed class WorldTabletopCommandModule(IWorldConsoleAuthority authority) : ICommandModule {
    private static readonly CommandForms WorldTabletopForms = CommandForms.Of(verb: "world.tabletop", "[placementId]");
    private static void AppendCells(StringBuilder text, WorldStateRow? row, string label) {
        _ = text.Append(value: ' ').Append(value: label).Append(value: '=');
        if (row is null) {
            _ = text.Append(value: "(unbound)");
            return;
        }
        var cells = row.Cells;

        if (
            (cells is null) ||
            (cells.Count == 0)
        ) {
            _ = text.Append(value: "(empty)");
            return;
        }
        _ = text.Append(value: '{');
        for (var index = 0; (index < cells.Count); index++) {
            var cell = cells[index];

            if (index > 0) {
                _ = text.Append(value: ',');
            }
            _ = text.Append(value: cell.Key.Value).Append(value: ':').Append(value: StateSpelling.Value(value: cell.Value));
        }
        _ = text.Append(value: '}');
    }
    // The chairs a board authors and who holds each, as `chairs={side:body|free,…}` in the board's own side numbering.
    private static void AppendChairs(StringBuilder text, WorldTabletopEngage? engage, WorldEngagement engagement, string placementId) {
        if (engage?.Seats is not { Count: > 0 } seats) {
            return;
        }

        var occupants = new List<(int Side, int Body)>();

        engagement.Occupants(into: occupants, placementId: placementId);

        _ = text.Append(value: " chairs={");

        for (var index = 0; (index < seats.Count); index++) {
            if (!WorldTabletopFrame.TrySideOfYaw(side: out var side, yawDegrees: seats[index].YawDegrees)) {
                continue;
            }

            if (index > 0) {
                _ = text.Append(value: ',');
            }

            _ = text.Append(value: side).Append(value: ':');

            var held = false;

            foreach (var occupant in occupants) {
                if (occupant.Side == side) {
                    _ = text.Append(value: "body").Append(value: occupant.Body);
                    held = true;

                    break;
                }
            }

            if (!held) {
                _ = text.Append(value: "free");
            }
        }

        _ = text.Append(value: '}');
    }
    private static string Describe(WorldStateReadView view, string? filter, WorldEngagement engagement) {
        var definition = view.Definition;
        var echo = CommandEcho.Open(verb: "world.tabletop");
        var matched = 0;

        foreach (var placement in definition.Placements) {
            if (placement.Board is not { } board) {
                continue;
            }

            if (
                (filter is { } only) &&
                !string.Equals(
                a: placement.Id,
                b: only,
                comparisonType: StringComparison.Ordinal
            )
            ) {
                continue;
            }

            matched++;

            var topology = WorldTopologyCompilation.Find(
                definition: definition,
                name: board.Topology
            );
            var occupancy = WorldDefinitionRows.FindStateRow(
                definition.State,
                board.Occupancy
            );

            var text = new StringBuilder(value: "tabletop '").Append(value: placement.Id).Append(value: '\'')
                .Append(value: " topology=").Append(value: board.Topology);

            if (topology is null) {
                _ = text.Append(value: " frame=(unresolved)");
            } else {
                _ = text.Append(value: " origin=(").Append(value: DescribeFixed(value: topology.Origin.X)).Append(value: ',')
                    .Append(value: DescribeFixed(value: topology.Origin.Y)).Append(value: ',')
                    .Append(value: DescribeFixed(value: topology.Origin.Z)).Append(value: ')')
                    .Append(value: " heading=").Append(value: double.RadiansToDegrees(radians: ((double)topology.Heading.Argument)).ToString(format: "0.##", provider: System.Globalization.CultureInfo.InvariantCulture))
                    .Append(value: " cellSize=").Append(value: DescribeFixed(value: topology.CellSize));
                if (topology.Kind == TopologyKind.Hex) {
                    _ = text.Append(value: " radius=").Append(value: topology.Radius);
                } else if (topology.Kind is TopologyKind.Graph or TopologyKind.Tiling) {
                    _ = text.Append(value: " cells=").Append(value: topology.CellCount);
                } else {
                    _ = text.Append(value: " width=").Append(value: topology.Width).Append(value: " depth=").Append(value: topology.Depth);
                }
            }

            AppendCells(
                label: "occupancy",
                row: occupancy,
                text: text
            );
            AppendChairs(
                engage: board.Engage,
                engagement: engagement,
                placementId: placement.Id,
                text: text
            );

            if (board.Turn is { } turnName) {
                AppendCells(
                    text: text,
                    row: WorldDefinitionRows.FindStateRow(
                        definition.State,
                        turnName
                    ),
                    label: "turn"
                );
            }

            if (board.Verdict is { } verdictName) {
                AppendCells(
                    text: text,
                    row: WorldDefinitionRows.FindStateRow(
                        definition.State,
                        verdictName
                    ),
                    label: "verdict"
                );
            }

            if (board.Move is { } moveName) {
                AppendCells(
                    text: text,
                    row: WorldDefinitionRows.FindStateRow(
                        definition.State,
                        moveName
                    ),
                    label: "move"
                );
            }

            if (board.Plan is { } planName) {
                AppendCells(
                    text: text,
                    row: WorldDefinitionRows.FindStateRow(
                        definition.State,
                        planName
                    ),
                    label: "plan"
                );
            }

            _ = echo.Text(text: text.ToString()).Segment();
        }

        if (matched == 0) {
            _ = echo.Text(text: ((filter is { } missing)
                ? $"no tabletop '{missing}'"
                : "(no tabletops)"));
        }

        _ = echo.Field(
            key: "tick",
            value: view.CompletedTick
        );

        return echo.Close();
    }
    private static string DescribeFixed(FixedQ4816 value) => ((double)value).ToString(
        format: "0.#####",
        provider: CultureInfo.InvariantCulture
    );

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.WithWireArgs(
            audience: CommandAudience.Anyone,
            bindability: CommandBindability.Unbindable,
            description: $"Echoes every placement carrying a board facet — its anchored frame (origin, cellSize, width, depth), its occupancy row's live cells, and any bound turn/verdict/move/plan rows, as the caller's own disclosure shows them: {WorldTabletopForms.Spelling}. With a placement id, echoes only that tabletop.",
            forms: WorldTabletopForms,
            handler: (context, args) => {
                if (args.Count > 1) {
                    return WorldTabletopForms.Refuse();
                }

                if (!authority.TryResolveReadView(
                    context: context,
                    error: out var error,
                    verb: "world.tabletop",
                    view: out var view
                )) {
                    return error;
                }

                if (!authority.TryResolveServer(context: context, error: out var serverError, server: out var server, verb: "world.tabletop")) {
                    return serverError;
                }

                return new CommandResult(Output: Describe(
                    engagement: server.Engagement,
                    filter: ((args.Count == 1)
                        ? args[0].ToString()
                        : null),
                    view: view
                ));
            },
            name: "world.tabletop"
        );
    }
}
