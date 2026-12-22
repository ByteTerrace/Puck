using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Compiler;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// The cycles of calls that <c>src/compiler/cycles.puck</c> finds over names in a text are the right ones. There is no second search to hold it against:
/// the compiler's own search is this one. So drawn call graphs with names of every length, calls of names that are not there and functions that call
/// themselves are judged by what a cycle is: two names lie on one exactly when each reaches the other through calls, and a name alone on one exactly when
/// it calls itself. Then the search as the compiler asks it (<see cref="Recursion"/>) takes a chain of 20,000 functions on a thread as it comes, the
/// compiler takes a module of 6,000 that each call the next, and one large graph is timed, and its numbers are held against the parts that two passes over the calls give.
/// </summary>
static unsafe class CycleLaws {
    /// <summary>Takes the sizes and the addresses of the text, the names, the calls and the room for the numbers from the table at <c>t</c>.</summary>
    const string Entered = """
        raw module Try
        import Cycles
        export fn go(t: ptr) -> i64 {
          let bytes = load(u32, t)
          let names = load(u32, t + 4)
          let calls = load(u32, t + 8)
          if names > Cycles.most_names or calls > Cycles.most_calls or bytes > 100000000 { return -1 }
          let text = view_from_pointer([u8], load(ptr, t + 16), bytes)
          let named = view_from_pointer([Cycles.Name], load(ptr, t + 24), names)
          let called = view_from_pointer([Cycles.Call], load(ptr, t + 32), calls)
          let cycle = view_from_pointer(&[u32], load(ptr, t + 40), names)
          let words = load(u32, t + 12)
          let slotted = load(u32, t + 64)
          if words > 100000000 or slotted > 100000000 { return -1 }
          let work = view_from_pointer(&[u32], load(ptr, t + 48), words)
          let slots = view_from_pointer(&[u64], load(ptr, t + 56), slotted)
          let count = Cycles.number(text = text, names = named, calls = called, cycle = cycle, work = work, slots = slots) else { return -2 }
          return i64(count)
        }
        """;

    public static void Check() => Check(1);

    public static void Check(int seed) {
        static IEnumerable<string> Under(string folder) => Directory.GetFiles(Path.Combine(Paths.Root, folder), "*.puck", SearchOption.AllDirectories).Order(StringComparer.Ordinal);
        var made = new Session().Compile([new Source("entered.puck", Entered), .. Under("src/std").Concat(Under("src/compiler")).Select(f => new Source(f, File.ReadAllText(f)))], false);
        Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics.Take(5)));
        var name = made.Modules["Try"].Pir!.Functions.First(f => f.Name.EndsWith("go", StringComparison.Ordinal)).Name;
        using var native = Native.Enter([made.Modules["Try"].Pir!, .. made.Modules.Values.Where(m => m.Name != "Try" && m.Pir is not null).Select(m => m.Pir!)], [name]);
        var random = new Random(seed);
        var (graphs, cycles) = (0, 0);
        for (var k = 0; k < 400; k++) {
            var graph = Graph.Drawn(random, random.Next(0, 60), random.Next(0, 200));
            cycles += Agree(native, name, graph, $"seed {seed}, graph {k}");
            graphs++;
        }
        // Twice the same name is refused.
        var twice = new Graph(["f", "g", "f"], []);
        Assert.True(Run(native, name, twice).Count == -2, "a name that stands twice is taken");
        // A word of work short is refused.
        Assert.True(Run(native, name, Graph.Drawn(new Random(seed), 30, 90), short_: true).Count == -2, "work a word short is taken");
        // A chain: each function calls the next and the last one the first, which is one cycle of all of them. The search that the
        // compiler asks takes it on this thread, however small its stack: nothing in it calls itself once for each function.
        var chain = Enumerable.Range(0, Chain).Select(i => $"link{i}").ToList();
        var links = new Recursion(chain, f => [chain[(int.Parse(f.AsSpan(4), System.Globalization.CultureInfo.InvariantCulture) + 1) % Chain]], _ => false);
        Assert.True(chain.All(f => links.Cycle(f) == 1 && links.Proved(f) == 1), $"a chain of {Chain} functions that closes is one cycle");
        var open = new Recursion(chain, f => f == chain[^1] ? [] : [chain[int.Parse(f.AsSpan(4), System.Globalization.CultureInfo.InvariantCulture) + 1]], _ => false);
        Assert.True(open.IsEmpty, $"a chain of {Chain} functions that does not close has no cycle");
        // And the compiler takes a module of such a chain whole: nothing on the way of a module calls itself once for each function of it.
        var text = new StringBuilder("module Chain\n");
        for (var i = 0; i < Whole - 1; i++) text.Append($"fn a{i}(x: u8) -> u8 {{ return a{i + 1}(x = x) }}\n");
        text.Append($"fn a{Whole - 1}(x: u8) -> u8 {{ return x }}\nexport fn first(x: u8) -> u8 {{ return a0(x = x) }}\n");
        var whole = new Session().Compile([new Source("chain.puck", text.ToString())], false);
        Assert.True(whole.Succeeded, $"a module of {Whole} functions that each call the next: {string.Join('\n', whole.Diagnostics.Take(3))}");
        var large = Graph.Drawn(new Random(seed), 20000, 60000);
        var (count, numbers, micros) = Run(native, name, large, 20);
        Assert.True(count >= 0, $"seed {seed}, the large graph: refused with {count}");
        Parted(large, count, numbers, $"seed {seed}, the large graph");
        Console.WriteLine($"compiler/cycles: seed {seed}; {graphs} graphs have the cycles that reaching each other gives, {cycles} in all; chains of {Chain} take no stack, nor does a module of {Whole}. {large.Names.Count} names and {large.Calls.Count} calls take {micros:0} us and have the {count} cycles that two passes over the calls give");
    }

    /// <summary>The functions of the chain: more than a thread of 1 MB holds calls of a search that calls itself for each.</summary>
    const int Chain = 20000;
    /// <summary>The functions of the chain that the compiler takes as a module: fewer, as it takes seconds, and still more than such a thread held.</summary>
    const int Whole = 6000;

    /// <summary>Names, and calls between them by name: a callee may be no name of the graph.</summary>
    sealed record Graph(List<string> Names, List<(string Caller, string Callee)> Calls) {
        public static Graph Drawn(Random random, int names, int calls) {
            var all = Enumerable.Range(0, names).Select(i => random.Next(4) switch {
                0 => $"f{i}",
                1 => $"long_name_of_function_{i}",
                2 => $"{new string('m', random.Next(1, 17))}{i}",
                _ => $"Module.f{i}'a",
            }).ToList();
            var edges = new List<(string, string)>();
            for (var c = 0; c < calls && names > 0; c++) {
                var from = all[random.Next(names)];
                var to = random.Next(12) switch { 0 => from, 1 => $"unknown{c}", _ => all[random.Next(names)] };
                edges.Add((from, to));
            }
            return new(all, edges);
        }
    }

    /// <summary>Holds the numbers that the search gives against what each name reaches, and returns how many cycles there are.</summary>
    static int Agree(Native native, string name, Graph graph, string what) {
        var (count, numbers, _) = Run(native, name, graph);
        Assert.True(count >= 0, $"{what}: refused with {count}");
        var n = graph.Names.Count;
        var place = Enumerable.Range(0, n).ToDictionary(i => graph.Names[i], StringComparer.Ordinal);
        // Which name reaches which through one call or more (Warshall, 1962).
        var reaches = new bool[n, n];
        foreach (var (caller, callee) in graph.Calls) {
            if (place.TryGetValue(callee, out var to)) reaches[place[caller], to] = true;
        }
        for (var k = 0; k < n; k++) {
            for (var i = 0; i < n; i++) {
                if (!reaches[i, k]) continue;
                for (var j = 0; j < n; j++) reaches[i, j] |= reaches[k, j];
            }
        }
        for (var i = 0; i < n; i++) {
            Assert.True(numbers[i] != 0 == reaches[i, i], $"{what}: `{graph.Names[i]}` is on cycle {numbers[i]} and {(reaches[i, i] ? "reaches" : "does not reach")} itself");
            for (var j = 0; j < i; j++) {
                var together = reaches[i, j] && reaches[j, i];
                Assert.True((numbers[i] != 0 && numbers[i] == numbers[j]) == together, $"{what}: `{graph.Names[i]}` and `{graph.Names[j]}` are on cycles {numbers[i]} and {numbers[j]} and {(together ? "reach" : "do not reach")} each other");
            }
        }
        var found = numbers.Where(x => x != 0).Distinct().Count();
        Assert.True(count == found && numbers.All(x => x <= count), $"{what}: it counts {count} cycles and numbers {found}");
        return (int)count;
    }

    /// <summary>
    /// Holds the numbers of a graph too large for <see cref="Agree"/> against its parts in which every name reaches every other, found another way than
    /// the search finds them: two passes with a list in place of calls, the second against the calls (Kosaraju, 1978; Sharir, 1981).
    /// </summary>
    static void Parted(Graph graph, long count, uint[] numbers, string what) {
        var n = graph.Names.Count;
        var place = Enumerable.Range(0, n).ToDictionary(i => graph.Names[i], StringComparer.Ordinal);
        var (to, from, own) = (new List<int>[n], new List<int>[n], new bool[n]);
        for (var i = 0; i < n; i++) (to[i], from[i]) = ([], []);
        foreach (var (caller, callee) in graph.Calls) {
            if (!place.TryGetValue(callee, out var b)) continue;
            var a = place[caller];
            to[a].Add(b);
            from[b].Add(a);
            own[a] |= a == b;
        }
        // The order in which the names are left, going along the calls.
        var (seen, left, stack) = (new bool[n], new List<int>(n), new Stack<(int At, int Next)>());
        for (var s = 0; s < n; s++) {
            if (seen[s]) continue;
            seen[s] = true;
            stack.Push((s, 0));
            while (stack.Count > 0) {
                var (at, next) = stack.Pop();
                if (next == to[at].Count) {
                    left.Add(at);
                    continue;
                }
                stack.Push((at, next + 1));
                if (!seen[to[at][next]]) {
                    seen[to[at][next]] = true;
                    stack.Push((to[at][next], 0));
                }
            }
        }
        // Against the calls, from the name left last: what is reached is one part.
        var (part, parts, size, reached) = (new int[n], 0, new List<int>(), new Stack<int>());
        Array.Fill(part, -1);
        for (var k = n - 1; k >= 0; k--) {
            if (part[left[k]] >= 0) continue;
            part[left[k]] = parts;
            reached.Push(left[k]);
            var members = 0;
            while (reached.Count > 0) {
                var at = reached.Pop();
                members++;
                foreach (var b in from[at]) {
                    if (part[b] >= 0) continue;
                    part[b] = parts;
                    reached.Push(b);
                }
            }
            size.Add(members);
            parts++;
        }
        var (numberOf, partOf) = (new Dictionary<int, uint>(), new Dictionary<uint, int>());
        for (var i = 0; i < n; i++) {
            var on = size[part[i]] > 1 || own[i];
            Assert.True(numbers[i] != 0 == on, $"{what}: `{graph.Names[i]}` is on cycle {numbers[i]} and {(on ? "lies" : "does not lie")} on one");
            if (!on) continue;
            Assert.True(!numberOf.TryGetValue(part[i], out var number) || number == numbers[i], $"{what}: `{graph.Names[i]}` is on cycle {numbers[i]}, and a name that reaches it and is reached by it is on {number}");
            Assert.True(!partOf.TryGetValue(numbers[i], out var other) || other == part[i], $"{what}: cycle {numbers[i]} holds `{graph.Names[i]}` and a name that it does not reach");
            (numberOf[part[i]], partOf[numbers[i]]) = (numbers[i], part[i]);
        }
        Assert.True(count == partOf.Count && numbers.All(x => x <= count), $"{what}: it counts {count} cycles and there are {partOf.Count}");
    }

    /// <summary>Runs the Puck code once, or <paramref name="times"/> times to give the fewest microseconds that one run of it took.</summary>
    static (long Count, uint[] Numbers, double Micros) Run(Native native, string name, Graph graph, int times = 1, bool short_ = false) {
        var text = new StringBuilder();
        var places = new Dictionary<string, (uint, uint)>(StringComparer.Ordinal);
        (uint, uint) Place(string s) {
            if (places.TryGetValue(s, out var at)) return at;
            var start = (uint)text.Length;  // The names are ASCII.
            text.Append(s).Append(' ');
            return places[s] = (start, start + (uint)Encoding.UTF8.GetByteCount(s));
        }
        var names = graph.Names.Select(Place).ToArray();
        var calls = graph.Calls.Select(c => (Place(c.Caller), Place(c.Callee))).ToArray();
        var bytes = Encoding.UTF8.GetBytes(text.ToString());
        var held = new List<nint>();
        nint Room(int size) {
            var p = (nint)NativeMemory.AllocZeroed((nuint)Math.Max(size, 8));
            held.Add(p);
            return p;
        }
        try {
            var slots = 1;
            while (slots < 2 * names.Length) slots *= 2;
            var words = 9 * names.Length + 3 * calls.Length + 1 - (short_ ? 1 : 0);
            var (t, source, named, called, numbers) = (Room(80), Room(bytes.Length), Room(names.Length * 8), Room(calls.Length * 16), Room(names.Length * 4));
            var (work, slotted) = (Room(words * 4), Room(slots * 8));
            Marshal.Copy(bytes, 0, source, bytes.Length);
            for (var i = 0; i < names.Length; i++) {
                Marshal.WriteInt32(named, i * 8, (int)names[i].Item1);
                Marshal.WriteInt32(named, i * 8 + 4, (int)names[i].Item2);
            }
            for (var i = 0; i < calls.Length; i++) {
                var ((a, b), (c, d)) = calls[i];
                Marshal.WriteInt32(called, i * 16, (int)a);
                Marshal.WriteInt32(called, i * 16 + 4, (int)b);
                Marshal.WriteInt32(called, i * 16 + 8, (int)c);
                Marshal.WriteInt32(called, i * 16 + 12, (int)d);
            }
            Marshal.WriteInt32(t, 0, bytes.Length);
            Marshal.WriteInt32(t, 4, names.Length);
            Marshal.WriteInt32(t, 8, calls.Length);
            Marshal.WriteIntPtr(t, 16, source);
            Marshal.WriteIntPtr(t, 24, named);
            Marshal.WriteIntPtr(t, 32, called);
            Marshal.WriteIntPtr(t, 40, numbers);
            Marshal.WriteInt32(t, 12, words);
            Marshal.WriteIntPtr(t, 48, work);
            Marshal.WriteIntPtr(t, 56, slotted);
            Marshal.WriteInt32(t, 64, slots);
            var (count, micros) = (0L, double.MaxValue);
            for (var i = 0; i < times; i++) {
                var clock = Stopwatch.StartNew();
                count = native.Call(name, t);
                micros = Math.Min(micros, clock.Elapsed.TotalMicroseconds);
            }
            var got = new uint[names.Length];
            for (var i = 0; i < got.Length; i++) got[i] = (uint)Marshal.ReadInt32(numbers, i * 4);
            return (count, got, micros);
        } finally {
            foreach (var p in held) NativeMemory.Free((void*)p);
        }
    }
}
