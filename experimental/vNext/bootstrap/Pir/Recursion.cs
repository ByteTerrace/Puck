using System.Runtime.CompilerServices;

namespace Puck.Pir;

/// <summary>The cycles of calls among functions: which functions can be called again before an earlier call of theirs has returned.</summary>
/// <remarks>
/// The depth of every cycle is known (<c>spec/pir.md §3.11</c>). Its <see cref="Function.Counted"/> functions count their open calls together. Where the calls of
/// counted functions are left out, every function that still lies on a cycle has a proved <see cref="Function.Depth"/>.
/// </remarks>
public sealed class Recursion {
    readonly Dictionary<string, int> cycles = new(StringComparer.Ordinal), proved = new(StringComparer.Ordinal);

    /// <summary>
    /// The search for cycles of calls. It is written in Puck (<c>src/compiler/cycles.puck</c>) and runs as machine code that the compiler carries, so the compiler
    /// sets this when it starts, and so does any other program that verifies PIR. Given the names, the calls between them as places among the names, and for each name
    /// whether it counts its open calls, it gives each name the number of its cycle, from 1, or 0; and the same again among the names that lie on cycles, with the calls of
    /// counted names left out. Two names lie on one cycle if each reaches the other, and one alone if it calls itself (Tarjan, 1972).
    /// </summary>
    public static Func<IReadOnlyList<string>, IReadOnlyList<(int From, int To)>, IReadOnlyList<bool>, (int[] Cycle, int[] Proved)>? Search { get; set; }

    /// <param name="names">The functions to look at. Calls of others are left out.</param>
    /// <param name="calls">Returns the names of the functions that a function calls.</param>
    /// <param name="counted">Returns whether a function counts its open calls.</param>
    public Recursion(IReadOnlyCollection<string> names, Func<string, IEnumerable<string>> calls, Func<string, bool> counted) {
        var search = Search ?? throw new InvalidOperationException(
            "Nothing searches for cycles of calls here. The compiler sets `Recursion.Search` when it starts (`Puck.Compiler.Front.Serve`); a program that verifies PIR without the compiler has to set it too.");
        string[] all = [.. names.Distinct(StringComparer.Ordinal)];
        if (all.Length == 0) return;
        var places = new Dictionary<string, int>(all.Length, StringComparer.Ordinal);
        for (var i = 0; i < all.Length; i++) places.Add(all[i], i);
        // Each call once, in the order in which a function makes its calls: that order decides the numbers.
        var (between, seen) = (new List<(int From, int To)>(), new HashSet<int>());
        for (var i = 0; i < all.Length; i++) {
            seen.Clear();
            foreach (var callee in calls(all[i])) {
                if (places.TryGetValue(callee, out var to) && seen.Add(to)) between.Add((i, to));
            }
        }
        var (cycle, without) = search(all, between, [.. all.Select(counted)]);
        for (var i = 0; i < all.Length; i++) {
            if (cycle[i] != 0) cycles.Add(all[i], cycle[i]);
            if (without[i] != 0) proved.Add(all[i], without[i]);
        }
    }

    public static Recursion Of(Module m) {
        var functions = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        return new(functions.Keys, f => Callees(functions[f]), f => functions[f].Counted);
    }

    /// <summary>The functions that each function may run: those it calls, those it hands to a call, and the steps of its <c>split</c>.</summary>
    static readonly ConditionalWeakTable<Function, string[]> Run = [];
    /// <summary>
    /// The functions that <paramref name="f"/> may run. A name whose address it takes is not among them: taking an address runs nothing,
    /// so a function that gives its own address to somebody does not call itself.
    /// </summary>
    static string[] Callees(Function f) => Run.GetValue(f, static f =>
        [.. Rewrite.All(f.Body).SelectMany(i => i switch { Call c => [c.Callee, .. c.With.SelectMany(w => w.Symbols)], Split s => [s.Body], _ => Array.Empty<string>() }).Distinct()]);

    public bool IsEmpty => cycles.Count == 0;
    /// <summary>Gets the number of the cycle on which <paramref name="function"/> lies, or 0.</summary>
    public int Cycle(string function) => cycles.GetValueOrDefault(function);
    /// <summary>Gets the number of the cycle on which <paramref name="function"/> lies without the calls of counted functions, or 0.</summary>
    public int Proved(string function) => proved.GetValueOrDefault(function);
}
