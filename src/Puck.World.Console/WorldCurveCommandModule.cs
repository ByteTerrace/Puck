using Puck.Commands;
using Puck.World.Protocol;
using Puck.World.Server;

namespace Puck.World;

/// <summary>
/// The <c>curves</c> section's read-back: <c>world.curves</c> reports every declared row's authored shape, its
/// compiled segment count and total arc length (the SAME <c>Puck.Maths.CurvatureSpline.Compile</c> derivation the
/// camera path op and the sim curve-follow target both read), and how many document members currently reference it.
/// The <see cref="WorldSection.Curves"/> rows themselves are authored through
/// <c>world.row.set</c>/<c>world.row.remove curves</c>.
/// </summary>
public sealed class WorldCurveCommandModule(IWorldConsoleAuthority authority) : ICommandModule {
    // The two census buckets a WorldDefinitionRows.EnumerateCurveReferences entry's Section groups into — KEEP IN
    // SYNC with the Section values that helper yields.
    private readonly record struct ReferenceCounts(int Cameras, int Follows) {
        public ReferenceCounts Increment(string section) => section switch {
            "cameras" => (this with { Cameras = (Cameras + 1) }),
            "follows" => (this with { Follows = (Follows + 1) }),
            _ => this,
        };
    }

    private static Dictionary<string, ReferenceCounts> CountReferencesByRow(WorldDefinition definition) => WorldReferenceCensus.CountByRow(
        references: WorldDefinitionRows.EnumerateCurveReferences(definition: definition),
        increment: static (ReferenceCounts counts, string section) => counts.Increment(section: section)
    );
    private static string DescribeCurves(WorldDefinition definition) {
        var curves = definition.Curves;

        if (curves.Count == 0) {
            return "[world.curves: none declared]";
        }

        var referenceCounts = CountReferencesByRow(definition: definition);
        var echo = CommandEcho.Open(verb: "world.curves");

        for (var index = 0; (index < curves.Count); index++) {
            if (index > 0) {
                echo = echo.Segment();
            }

            if (curves[index] is not { } row) {
                continue;
            }

            // A validated row always compiles (ValidateCurves runs this same derivation at the door), so no catch
            // masks a refusal here.
            var compiled = row.Compiled;
            var refs = (referenceCounts.TryGetValue(
                key: row.Name,
                value: out var found
            )
                ? found
                : default
            );

            echo = echo
                .Head(head: row.Name)
                .Field(
                key: "closed",
                value: row.Closed
            )
                .Field(
                key: ((row.Points is null) ? "knots" : "points"),
                value: row.AuthoredCount
            );

            if (row.Points is { } points) {
                echo = echo
                    .Field(
                    key: "alpha",
                    value: (row.Alpha ?? WorldCurves.DefaultAlpha).ToString(provider: System.Globalization.CultureInfo.InvariantCulture)
                )
                    .Field(
                    key: "at",
                    value: string.Join(separator: ";", values: points.Select(selector: static point => FormattableString.Invariant(formattable: $"{point.Value.X},{point.Value.Y},{point.Value.Z}")))
                );
            }

            echo = echo
                .Field(
                key: "segments",
                value: compiled.SegmentCount
            )
                .Field(
                key: "length",
                value: compiled.TotalLength.ToString()
            )
                .Field(
                key: "refs",
                value: $"cameras:{refs.Cameras},follows:{refs.Follows}"
            );
        }

        return echo.Close();
    }

    /// <inheritdoc/>
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return authority.CreateServerQueryCommand(
            description: "Reports the curves census (Immediate; the stdin barrier makes it read the settled state after any pending mutation): one segment per row — the authored closed flag and knot or point count (a points row also reports its alpha and its points as at=x,y,z;…), the compiled segment count and total arc length (the SAME derivation the camera path op and the sim curve-follow target read), and how many document members reference it.",
            describe: (server, view) => DescribeCurves(definition: view.Definition),
            name: "world.curves"
        );
    }
}
