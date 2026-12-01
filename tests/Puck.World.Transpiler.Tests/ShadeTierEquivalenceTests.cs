using System.Globalization;
using System.Text.Json;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>Holds the shade interpreter and a specialized kernel to one program: every output of every phase, executed
/// symbolically the way <c>sdfShadeInterpret</c> walks the admitted words (registers, output masks, constants read from
/// the slice) and the way <c>SdfShadeHlsl.Arms</c> emits the straight-line values, names the same expression. A program
/// whose two tiers disagree shows a visible shift when its specialization replaces the interpreter.</summary>
public sealed class ShadeTierEquivalenceTests {
    [Fact]
    public void TheTreeLabsProgramsComputeTheSameOutputsInBothTiers() {
        var path = RepositoryPaths.Resolve(relativePath: "worlds/debug/labs/tree.puck");
        var compilation = WorldCompileSession.Shared.Compile(source: File.ReadAllText(path: path), sourcePath: path, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(condition: compilation.Success, userMessage: compilation.Diagnostics.FormatReport());
        var programs = compilation.Json!["shades"]!.AsObject()
            .Select(selector: static row => SdfShadeProgram.Compile(definition: row.Value!.Deserialize(jsonTypeInfo: CreationJsonContext.Document.SdfShadeDefinition)!))
            .DistinctBy(keySelector: static program => program.Identity).ToArray();

        Assert.NotEmpty(collection: programs);
        foreach (var program in programs) {
            for (var phase = 0; (phase < SdfShadeProgram.PhaseCount); phase++) {
                var symbols = new Symbols();
                var interpreted = Interpret(program: program, phase: phase, symbols: symbols);
                var straight = Straight(program: program, phase: phase, symbols: symbols);

                Assert.Equal(expected: straight.Keys.Order(), actual: interpreted.Keys.Order());
                foreach (var (output, value) in straight) {
                    Assert.True(condition: (interpreted[output] == value), userMessage: $"{program.Name} ({program.Identity[..12]}) phase {phase} output {output}: the interpreter computes {symbols.Describe(id: interpreted[output])}, the specialized arm {symbols.Describe(id: value)}");
                }
                Assert.Equal(expected: (straight.Count != 0), actual: (program.Phases[phase].Count != 0));
            }
        }
    }

    // Hash-consed symbolic values: one id an operation over its typed operands.
    private sealed class Symbols {
        private readonly Dictionary<string, int> m_ids = new(comparer: StringComparer.Ordinal);
        private readonly List<string> m_keys = [];

        public int Of(string key) {
            if (!m_ids.TryGetValue(key: key, value: out var id)) {
                m_ids.Add(key: key, value: (id = m_keys.Count));
                m_keys.Add(item: key);
            }
            return id;
        }
        public string Describe(int id, int depth = 0) => ((depth > 6) ? "..." : System.Text.RegularExpressions.Regex.Replace(input: m_keys[id], pattern: "#([0-9]+)", evaluator: m => $"({Describe(id: int.Parse(s: m.Groups[1].Value, provider: CultureInfo.InvariantCulture), depth: (depth + 1))})"));
    }

    private static string Key(SdfShadeProgram program, SdfShadeOp op, SdfShadeType result, uint immediate, IEnumerable<(int Id, SdfShadeType Type)> operands) {
        var data = op switch {
            SdfShadeOp.Constant => string.Join(separator: ',', values: Enumerable.Range(start: 0, count: SdfShadeOps.Width(type: result)).Select(selector: lane => program.ReadWord(relativeWord: ((immediate * 4) + ((uint)lane))))),
            _ => immediate.ToString(provider: CultureInfo.InvariantCulture),
        };

        return $"{op}:{result}:{data}[{string.Join(separator: ',', values: operands.Select(selector: static o => $"#{o.Id}:{o.Type}"))}]";
    }

    // The interpreter: sixteen registers, each instruction three vectors (op, result register, type and output mask,
    // immediate; four operand registers; four operand types), outputs written at the instruction that defines them.
    private static Dictionary<uint, int> Interpret(SdfShadeProgram program, int phase, Symbols symbols) {
        var registers = Enumerable.Repeat(element: symbols.Of(key: "zero"), count: SdfShadeProgram.MaxRegisters).ToArray();
        var outputs = new Dictionary<uint, int>();
        var start = program.ReadWord(relativeWord: ((uint)(phase * 4)));
        var count = Math.Min(val1: program.ReadWord(relativeWord: ((uint)((phase * 4) + 1))), val2: SdfShadeProgram.MaxOps);

        for (var i = 0u; (i < count); i++) {
            var at = ((start + (i * 3u)) * 4u);
            var (op, result, mask, immediate) = ((SdfShadeOp)program.ReadWord(relativeWord: at), (program.ReadWord(relativeWord: (at + 1u)) & (SdfShadeProgram.MaxRegisters - 1u)), program.ReadWord(relativeWord: (at + 2u)), program.ReadWord(relativeWord: (at + 3u)));
            var arity = SdfShadeOps.Get(op: op).Arity;
            var operands = Enumerable.Range(start: 0, count: arity).Select(selector: a => (registers[program.ReadWord(relativeWord: ((at + 4u) + ((uint)a))) & (SdfShadeProgram.MaxRegisters - 1u)], (SdfShadeType)program.ReadWord(relativeWord: ((at + 8u) + ((uint)a))))).ToArray();
            // A register holds a scalar in its first lane and zero in the rest: a component of a scalar is the scalar at
            // lane 0 and zero past it.
            var value = ((op == SdfShadeOp.Component) && (SdfShadeOps.Width(type: operands[0].Item2) == 1))
                ? ((immediate == 0u) ? operands[0].Item1 : symbols.Of(key: "zero"))
                : symbols.Of(key: Key(program: program, op: op, result: (SdfShadeType)(mask & 0xFFu), immediate: immediate, operands: operands));

            registers[result] = value;
            for (var bit = 0; (bit < 24); bit++) {
                if (((mask >> 8) & (1u << bit)) != 0u) { outputs[(uint)bit] = value; }
            }
        }
        return outputs;
    }
    // The straight-line arm: each canonical value once, then the phase's outputs.
    private static Dictionary<uint, int> Straight(SdfShadeProgram program, int phase, Symbols symbols) {
        var values = new Dictionary<int, int>();
        var types = new Dictionary<int, SdfShadeType>();

        foreach (var value in program.Straight.Phases[phase]) {
            // The arm passes each operand as the local its producer declared, where the interpreter decodes the register
            // by the operand's type: a scalar local where a vector is read would splat, a register would read zeros.
            foreach (var operand in value.Operands) {
                Assert.True(condition: (types[operand.Index] == operand.Type), userMessage: $"{program.Name} phase {phase}: {value.Op} reads a {types[operand.Index]} value as {operand.Type}");
            }
            types[value.Result.Index] = value.Result.Type;
            // SdfShadeHlsl.AppendValue emits a component of a scalar as the scalar itself, whatever its lane.
            values[value.Result.Index] = ((value.Op == SdfShadeOp.Component) && (SdfShadeOps.Width(type: value.Operands[0].Type) == 1))
                ? values[value.Operands[0].Index]
                : symbols.Of(key: Key(program: program, op: value.Op, result: value.Result.Type, immediate: value.Immediate,
                    operands: value.Operands.Select(selector: operand => (values[operand.Index], operand.Type)).ToArray()));
        }
        return program.Straight.Outputs.Where(predicate: output => ((int)output.Phase == phase))
            .ToDictionary(keySelector: output => SdfShadeProgram.OutputIndex(name: output.Name, phase: output.Phase), elementSelector: output => values[output.Value.Index]);
    }
}
