using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// `puckc both &lt;path&gt; marks`: compares for which statement each step stands. Text has no marks, so the checker in Puck gives them beside it, in the order of the steps.
/// </summary>
static partial class Both {
    /// <summary><paramref name="pir"/> with the marks that <paramref name="at"/> has for its instructions in their order.</summary>
    internal static Module Marked(Module pir, int[] at) {
        if (at.Length != pir.Functions.Sum(f => Rewrite.All(f.Body).Count())) throw new InvalidDataException($"`{pir.Name}` has {at.Length} marks for another number of steps.");
        var next = 0;
        Region On(Region r) => r with { Body = r.Body.Select(i => {
            var mark = new Mark(at[next++]);
            return Rewrite.Map(i, v => v, v => v, On) with { Mark = mark };
        }).ToArray() };
        return pir with { Functions = pir.Functions.Select(f => f with { Body = On(f.Body) }).ToArray() };
    }

    /// <summary>
    /// Whether no source says the function <paramref name="name"/> as it is. For one that puts a state back C# names the module and Puck the `state`, and for the copy of a call that a
    /// `workload` prices C# names the block and Puck the call.
    /// </summary>
    static bool IsMade(string name) => name.EndsWith(Function.Made + "again", StringComparison.Ordinal) || name.Contains(FunctionSymbol.Copy, StringComparison.Ordinal);

    /// <summary>What <paramref name="puck"/> says of the statements of its steps other than <paramref name="theirs"/>, which has the same code, and how many steps there are. C# marks no steps that it adds behind a fragment's code.</summary>
    static (int Steps, string[] Other) Unlike(Source source, Function theirs, Function puck) {
        Instr[] his = [.. Rewrite.All(theirs.Body)], own = [.. Rewrite.All(puck.Body)];
        string At(int at) => source.Position(at) is var p ? $"{p.Line}:{p.Column}" : "";
        return (his.Length, [.. his.Zip(own).Where(p => p.First.Mark.At != p.Second.Mark.At && p.First.Mark.At != 0)
            .Select(p => $"{p.First.GetType().Name} {string.Join(", ", p.First.Defines.Select(v => $"%{v.Name}"))}: C# {At(p.First.Mark.At)}, Puck {At(p.Second.Mark.At)}")]);
    }
}
