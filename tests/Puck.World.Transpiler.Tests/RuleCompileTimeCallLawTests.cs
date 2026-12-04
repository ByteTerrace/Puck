using Puck.Transpiler.Diagnostics;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>A builtin only the document language has (<c>scalars</c>, <c>length</c>, <c>map</c>) and a
/// <c>reduce(list, initial, step)</c> are evaluated at compile time in a rule, so one whose arguments read state is
/// refused by name rather than compiled as a read of a channel or row that does not exist.</summary>
public sealed class RuleCompileTimeCallLawTests {
    private const string Rows = "state {\n  world {\n    slot a = 0\n    slot b = 0\n    table hand { x = 1 }\n  }\n}\n";

    private static readonly Dictionary<string, Refusal> Refusals = new(comparer: StringComparer.Ordinal) {
        ["a document builtin over a value the rule reads"] = new(
            Body: $"{Rows}rule \"r\" {{\n  when a < 10\n  a = length(scalars(b))\n}}\n",
            Code: PuckDiagnosticCodes.OperandParse,
            Needle: "a = length(scalars(b))"
        ) { Alone = true, Mentions = "evaluated at compile time" },
        ["a reduce over a row"] = new(
            Body: $"{Rows}rule \"r\" {{\n  when a < 10\n  a = reduce(hand, 0, (sum, v) => sum + v)\n}}\n",
            Code: PuckDiagnosticCodes.OperandParse,
            Needle: "a = reduce(hand"
        ) { Alone = true, Mentions = "reduce(sum, row)" },
        ["a reduce whose state-reading accumulator its step reads twice"] = new(
            Body: $"{Rows}rule \"r\" {{\n  when a < 10\n  a = reduce([1, 2], b, (acc, v) => acc * acc + v)\n}}\n",
            Code: PuckDiagnosticCodes.OperandParse,
            Needle: "a = reduce([1, 2], b"
        ) { Alone = true, Mentions = "local part" },
    };

    public static TheoryData<string> RefusalNames() => new(values: Refusals.Keys);

    [MemberData(nameof(RefusalNames))]
    [Theory]
    public void ACompileTimeCallOverRuntimeValuesIsRefusedByName(string name) => WorldSources.AssertRefused(label: name, refusal: Refusals[name]);
}
