using System.Text;
using System.Text.Json.Nodes;
using Puck.World.Transpiler.Decompiler;
using Xunit;

namespace Puck.World.Transpiler.Tests;

public sealed class FiniteConstraintAuthoringTests {
    private const string AssignmentSource = """
        schema: "puck.world.definition.v1"
        documentId: "assignment-sample"

        state {
          world {
            slot open = 7
            row { name: "pick0", kind: Int, value: -1, ruleOwned: true }
            row { name: "pick1", kind: Int, value: -1, ruleOwned: true }
            row { name: "certificate", kind: Text, value: "", ruleOwned: true }
            slot work = 0
            slot cost = 0
            slot verdict = 0
          }
        }

        rule "assign" {
          transform solveFinite(
            budget: 64,
            variables: [{ into: pick0, domain: 7 }, { into: pick1, domain: 7 }],
            relations: [],
            assignment: { costs: [[0, 1, 2], [2, 1, 0]], openTargets: open, checkpoint: certificate, work: work, optimum: cost },
            refusal: verdict
          )
        }
        """;

    private const string KnapsackSource = """
        schema: "puck.world.definition.v1"
        documentId: "knapsack-sample"

        state {
          world {
            slot capacity = 5
            row { name: "pickA", kind: Int, value: -1, ruleOwned: true }
            row { name: "pickB", kind: Int, value: -1, ruleOwned: true }
            slot best = 0
            slot ties = 0
            slot variant = 0
            slot verdict = 0
          }
        }

        rule "choose" {
          transform solveFinite(
            budget: 64,
            variables: [{ into: pickA, domain: 3 }, { into: pickB, domain: 3 }],
            relations: [],
            knapsack: { weights: [[0, 2], [0, 3]], values: [[0, 4], [0, 5]], capacity: capacity, optimum: best, ties: ties, variant: variant },
            refusal: verdict
          )
        }
        """;

    [Theory]
    [InlineData(AssignmentSource)]
    [InlineData(KnapsackSource)]
    public void DecompilingAndReauthoringPreservesTheModelAndWriteOwnership(string source) {
        var first = WorldCompileSession.Shared.Compile(source: source, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(first.Diagnostics.HasErrors, first.Diagnostics.FormatReport(source));
        var json = first.RequireJson();
        var printed = WorldDecompiler.Decompile(json);
        var second = WorldCompileSession.Shared.Compile(source: printed, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(second.Diagnostics.HasErrors, second.Diagnostics.FormatReport(printed));
        Assert.True(JsonNode.DeepEquals(json, second.RequireJson()));
        _ = WorldDefinitionSerialization.Deserialize(Encoding.UTF8.GetBytes(json.ToJsonString()));
    }

    [Fact]
    public void TheCompilerRejectsCouplingBetweenSelectedTargets() {
        Reject(AssignmentSource.Replace("relations: []", "relations: [{ left: 0, right: 1, allowed: [3] }]", StringComparison.Ordinal),
            "a relation between two selected targets is not an assignment constraint");
    }

    [Fact]
    public void TheCompilerRequiresAnAuthoritativelyOwnedCertificate() {
        Reject(AssignmentSource.Replace("name: \"certificate\", kind: Text, value: \"\", ruleOwned: true", "name: \"certificate\", kind: Text, value: \"\"", StringComparison.Ordinal),
            "assignment checkpoint must use an explicit ruleOwned text slot");
    }

    private static void Reject(string source, string expected) {
        var output = WorldCompileSession.Shared.Compile(source: source, cancellationToken: TestContext.Current.CancellationToken);
        if (output.Diagnostics.HasErrors) {
            Assert.Contains(expected, output.Diagnostics.FormatReport(source), StringComparison.Ordinal);
        } else {
            var json = Encoding.UTF8.GetBytes(output.RequireJson().ToJsonString());
            var ex = Assert.Throws<InvalidDataException>(() => WorldDefinitionSerialization.Deserialize(json));
            Assert.Contains(expected, ex.ToString(), StringComparison.Ordinal);
        }
    }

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
