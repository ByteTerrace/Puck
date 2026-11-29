using Puck.World.Transpiler.Decompiler;
using Xunit;

namespace Puck.World.Transpiler.Tests;

public sealed class FiniteConstraintAuthoringTests {
    [Fact]
    public void SolveFiniteRoundTripsTheTypedTransform() {
        const string Source = """
            schema: "puck.world.definition.v1"
            documentId: "relay-puzzle"

            state {
              world {
                slot requested = 0
                slot northAllowed = 2
                slot north = -1
                slot east = -1
                slot south = -1
              }
            }

            rule "assign-relay-frequencies" {
              when requested == 1
              transform solveFinite(
                budget: 40,
                variables: [
                  { into: north, domain: 7, from: northAllowed },
                  { into: east, domain: 7 },
                  { into: south, domain: 7 }
                ],
                relations: [
                  { left: 0, right: 1, allowed: [6, 5, 3] },
                  { left: 1, right: 2, allowed: [6, 5, 3] },
                  { left: 2, right: 0, allowed: [6, 5, 3] }
                ]
              )
              requested = 0
            }
            """;

        var compiled = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: Source);
        Assert.False(condition: compiled.Diagnostics.HasErrors, userMessage: compiled.Diagnostics.FormatReport(Source));
        var document = compiled.RequireJson();
        var printed = WorldDecompiler.Decompile(root: document);
        var recompiled = WorldCompileSession.Shared.Compile(cancellationToken: TestContext.Current.CancellationToken, source: printed);
        Assert.False(condition: recompiled.Diagnostics.HasErrors, userMessage: recompiled.Diagnostics.FormatReport(printed));
        Assert.Equal(expected: document.ToJsonString(), actual: recompiled.RequireJson().ToJsonString());
    }
}
