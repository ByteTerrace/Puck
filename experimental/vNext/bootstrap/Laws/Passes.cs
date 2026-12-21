using System.Numerics;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Runs a module in the interpreter after each pass of the back end and compares results and memory with those of the module itself. From the first
/// pass on that asks for the target, the passes run for both, on any processor. Each result is verified first.
/// </summary>
/// <remarks>
/// The interpreter refuses a <see cref="Mode.Proved"/> operation whose exact result does not fit and a <c>prove</c> that does not hold, so a
/// pass that claims more than its input did is found here even where the machine code still returns the right result.
/// </remarks>
public sealed class Passes {
    readonly List<(string Name, Module Made)> stages = [];

    public Passes(Module module) {
        foreach (var tier in new[] { Tier.Low, Tier.Upper }) {
            var (functions, asking) = (module.Functions.ToArray(), new Asking(tier));
            foreach (var (pass, run) in Selector.Passes) {
                functions = [.. functions.Select(f => run(module, f, asking))];
                if (tier != Tier.Low && !asking.Asked) continue;
                var (name, made) = (tier == Tier.Low ? pass : $"{pass} for ISA {tier.Isa}", module with { Functions = functions });
                try {
                    Verifier.Verify(made with { Functions = made.Functions.Select(f => f with { Body = Placed(f.Body) }).ToArray() });
                } catch (Refusal r) {
                    throw new LawFailure($"after the pass `{name}`: {r.Message}\n{Printer.Print(made)}");
                }
                stages.Add((name, made));
            }
        }
    }

    /// <summary>The same region with every load and store at no offset: the passes fold offsets below zero into them, which the verifier refuses in PIR as it is written.</summary>
    static Region Placed(Region r) => r with { Body = r.Body.Select(i => Rewrite.Map(i, v => v, v => v, Placed) switch {
        Load x => x with { Offset = 0 },
        Store x => x with { Offset = 0 },
        var x => x,
    }).ToArray() };

    /// <summary>Returns what differs after the first pass that changes the run, or <see langword="null"/>.</summary>
    /// <param name="before">Memory that each run starts from. It is copied.</param>
    /// <param name="want">Memory after the run of the module itself.</param>
    public string? Differs(string entry, byte[] before, BigInteger[][] args, byte[] want, BigInteger? result) {
        foreach (var (name, made) in stages) {
            var memory = (byte[])before.Clone();
            BigInteger? got;
            try {
                got = new Interpreter(made, memory).Call(entry, args) is [var one, ..] ? one[0] : null;
            } catch (Refusal r) {
                return $"after the pass `{name}` a claim does not hold: {r.Message}\n{Printer.Print(made)}";
            }
            if (got != result) return $"the result is {result}, and after the pass `{name}` {got}\n{Printer.Print(made)}";
            var at = want.AsSpan().CommonPrefixLength(memory);
            if (at < want.Length) return $"byte {at} is {want[at]}, and after the pass `{name}` {memory[at]}\n{Printer.Print(made)}";
        }
        return null;
    }
}
