namespace Puck.Pir;

/// <summary>The cycles of calls among functions: which functions can be called again before an earlier call of theirs has returned.</summary>
/// <remarks>
/// The depth of every cycle is known (<c>spec/pir.md §3.11</c>). Its <see cref="Function.Counted"/> functions count their open calls together. Where the calls of
/// counted functions are left out, every function that still lies on a cycle has a proved <see cref="Function.Depth"/>.
/// </remarks>
public sealed class Recursion {
    readonly Dictionary<string, int> cycles, proved = new(StringComparer.Ordinal);

    /// <param name="names">The functions to look at. Calls of others are left out.</param>
    /// <param name="calls">Returns the names of the functions that a function calls.</param>
    /// <param name="counted">Returns whether a function counts its open calls.</param>
    public Recursion(IReadOnlyCollection<string> names, Func<string, IEnumerable<string>> calls, Func<string, bool> counted) {
        cycles = Cycles(names, calls);
        if (cycles.Count > 0) {
            proved = Cycles(cycles.Keys, f => calls(f).Where(g => cycles.ContainsKey(g) && !counted(g)));
        }
    }

    public static Recursion Of(Module m) {
        var functions = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        return new(functions.Keys, f => Verifier.Callees(functions[f]), f => functions[f].Counted);
    }

    public bool IsEmpty => cycles.Count == 0;
    /// <summary>Gets the number of the cycle on which <paramref name="function"/> lies, or 0.</summary>
    public int Cycle(string function) => cycles.GetValueOrDefault(function);
    /// <summary>Gets the number of the cycle on which <paramref name="function"/> lies without the calls of counted functions, or 0.</summary>
    public int Proved(string function) => proved.GetValueOrDefault(function);

    /// <summary>Numbers the cycles from 1, and gives each name that lies on one the number of its cycle. Two names lie on one cycle if each reaches the other (Tarjan, 1972).</summary>
    public static Dictionary<string, int> Cycles(IReadOnlyCollection<string> names, Func<string, IEnumerable<string>> next) {
        var (number, order, lowest) = (new Dictionary<string, int>(StringComparer.Ordinal), new Dictionary<string, int>(StringComparer.Ordinal), new Dictionary<string, int>(StringComparer.Ordinal));
        var (open, pending, known, count) = (new Stack<string>(), new HashSet<string>(StringComparer.Ordinal), names.ToHashSet(StringComparer.Ordinal), 0);
        foreach (var name in names) {
            if (!order.ContainsKey(name)) Visit(name);
        }
        return number;

        void Visit(string name) {
            order[name] = lowest[name] = order.Count;
            open.Push(name);
            pending.Add(name);
            var itself = false;
            foreach (var other in next(name).Where(known.Contains)) {
                itself |= other == name;
                if (!order.ContainsKey(other)) {
                    Visit(other);
                    lowest[name] = Math.Min(lowest[name], lowest[other]);
                } else if (pending.Contains(other)) {
                    lowest[name] = Math.Min(lowest[name], order[other]);
                }
            }
            if (lowest[name] != order[name]) return;
            var cycle = itself || open.Peek() != name ? ++count : 0;
            string member;
            do {
                member = open.Pop();
                pending.Remove(member);
                if (cycle > 0) number.Add(member, cycle);
            } while (member != name);
        }
    }
}
