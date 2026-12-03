using System.Collections.Immutable;
using Xunit;

namespace Puck.Analyzers.Tests;

/// <summary>
/// Exercises <see cref="HotPathAllocationAnalyzer"/>: a project held to the rules is refused a sort comparison that
/// captures and a string a loop makes on every pass only to look up or compare, while the shapes that do not allocate on
/// every call or pass (a lambda that captures nothing, a cached spelling, a branch, a throw, an async method, a kept
/// string) pass, and a project that does not set the property is not held at all.
/// </summary>
public sealed class HotPathAllocationAnalyzerTests {
    private static readonly ImmutableDictionary<string, string> Held = ImmutableDictionary<string, string>.Empty.Add(key: HotPathAllocationAnalyzer.RuleProperty, value: "true");

    private static AnalysisResult Analyze(string source, ImmutableDictionary<string, string>? options = null) {
        var compilation = Harness.Compile(Harness.DefaultAssemblyName, new SourceFile(Name: "Subject.cs", Text: source));
        var result = Harness.Analyze(
            analyzer: new HotPathAllocationAnalyzer(),
            // A compilation that references xUnit is a test assembly, which the rules never hold.
            compilation: compilation.WithReferences(references: Harness.RuntimeReferences.Where(predicate: static reference => !(reference.Display ?? string.Empty).Contains(comparisonType: StringComparison.OrdinalIgnoreCase, value: "xunit"))),
            globalOptions: (options ?? Held)
        );

        Assert.True(condition: result.CompilesCleanly, userMessage: result.CompilerErrorText);
        return result;
    }

    private const string Sorts = """
        public sealed class Subject {
            private readonly int[] m_weights = new int[8];
            public void Order(System.Collections.Generic.List<int> list, int[] array, float[] keys, int pivot) {
                list.Sort((left, right) => m_weights[left].CompareTo(m_weights[right]));
                System.Array.Sort(array, (left, right) => (left - pivot).CompareTo(right - pivot));
                keys.AsSpan().Sort((left, right) => left.CompareTo(right * pivot));
                list.Sort(static (left, right) => right.CompareTo(left));
                list.Sort((left, right) => left.CompareTo(right));
            }
        }
        """;

    [Fact]
    public void ASortComparisonThatCapturesIsReported() {
        Assert.Equal(expected: 3, actual: Analyze(source: Sorts).WithId(id: "HOT001").Length);
    }
    [Fact]
    public void AStringMadeOnlyForALookupOrComparisonOnEveryPassIsReported() {
        var result = Analyze(source: """
            public sealed class Subject {
                public int Count(System.Collections.Generic.Dictionary<string, int> table, System.Collections.Generic.HashSet<string> seen, double[] values, System.Guid[] ids, string wanted) {
                    var found = 0;
                    for (var index = 0; index < values.Length; index++) {
                        if (table.TryGetValue($"row{index}", out var value)) { found += value; }
                        found += table[$"cell {index}"];
                        found += (seen.Contains(values[index].ToString()) ? 1 : 0);
                        found += ((ids[index].ToString() == wanted) ? 1 : 0);
                    }
                    return found;
                }
            }
            """);

        Assert.Equal(expected: 4, actual: result.WithId(id: "HOT002").Length);
    }
    [Fact]
    public void StringsThatAreCachedKeptBranchedOrColdPass() {
        var result = Analyze(source: """
            public sealed class Subject {
                public async System.Threading.Tasks.Task<int> Cold(System.Collections.Generic.Dictionary<string, int> table, int count) {
                    var found = 0;
                    for (var index = 0; index < count; index++) {
                        found += table[$"row{index}"];
                        await System.Threading.Tasks.Task.Yield();
                    }
                    return found;
                }
                public System.Collections.Generic.List<string> Kept(System.Collections.Generic.Dictionary<string, int> table, int[] values, string[] names) {
                    var kept = new System.Collections.Generic.List<string>();
                    foreach (var value in values) {
                        kept.Add($"row{value}");
                        _ = table.ContainsKey(value.ToString());
                        _ = table.ContainsKey($"{names[0]}{names[1]}");
                        if (value < 0) { _ = table.ContainsKey($"bad {value}"); }
                        if (value > 100) { throw new System.InvalidOperationException($"value {value} is too large"); }
                        _ = (value > 10) && table.ContainsKey($"big {value}");
                    }
                    return kept;
                }
            }
            """);

        Assert.Empty(collection: result.WithId(id: "HOT002"));
    }
    [Fact]
    public void AProjectThatDoesNotSetThePropertyIsNotHeld() {
        Assert.Empty(collection: Analyze(options: ImmutableDictionary<string, string>.Empty, source: Sorts).Analyzer);
    }
}
