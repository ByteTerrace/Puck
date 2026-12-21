// reach <dir>: lists `every` blocks and functions with at most 40 input bits; `uses` scans callers in src/ and worlds/.
// `run` / `small` runs exhaustive native `every` checks up to 32 / 16 bits; `spoken` reports `every` coverage of exports.
using System.Numerics; using Puck.Compiler; using Puck.Formats; using Puck.Pir;
var dir = args[0]; var files = Directory.GetFiles(dir, "*.puck").Order().Select(f => new Source(Path.GetFileName(f), File.ReadAllText(f).Replace("\r\n", "\n")) ).ToList();
var c = new Session().Compile(files, true);
foreach (var d in c.Diagnostics.Take(5)) Console.WriteLine(d);
double Bits(Ty t) => t switch { Ty.Record r => r.Members.Sum(m => Bits(m.Type)), Ty.Maybe m => Bits(m.Of) + 1, Ty.View => double.PositiveInfinity, Ty.Ref => double.PositiveInfinity, Ty.Enum e => Math.Log2(Math.Max(1, e.Values.Count)),
    _ when t.Pir is { } p => p.Kind == Kind.Ptr || p.IsFloat ? double.PositiveInfinity : p.Kind == Kind.Bool ? p.Lanes : p.Lanes * BigInteger.Log(t.Domain.High - t.Domain.Low + 1, 2), _ => double.PositiveInfinity };
foreach (var m in c.Modules.Values.OrderBy(m => m.Name)) {
    if (m.Examples is null) continue;
    foreach (var f in m.Examples.Functions.Where(f => f.Name.EndsWith(FunctionSymbol.Every))) Console.WriteLine($"every {m.Name} {f.Name} {f.Parameters.SkipLast(1).Sum(p => Bits(p.Type)):0.#} ({string.Join(", ", f.Parameters.SkipLast(1).Select(p => $"{p.Name}: {p.Type}"))})");
    foreach (var f in m.Symbol!.Functions.Where(f => f.Parameters.Sum(p => Bits(p.Type)) <= 40)) Console.WriteLine($"fn {m.Name} {f.Name} {f.Parameters.Sum(p => Bits(p.Type)):0.#} ({string.Join(", ", f.Parameters.Select(p => $"{p.Name}: {p.Type}"))}) -> {f.Result}");
}
if (args.Length > 1 && args[1] == "uses") {
    var dirs = new[] { "src", "worlds" }.SelectMany(d => Directory.GetFiles(d, "*.puck", SearchOption.AllDirectories)).Order().ToList();
    var used = new SortedDictionary<string, SortedSet<string>>();
    foreach (var f in dirs.GroupBy(f => Path.GetDirectoryName(f)!)) {
        Compiled k; try { k = new Session().Compile([.. (f.Key.Contains("std") ? [] : files), .. f.Select(p => new Source(p, File.ReadAllText(p).Replace("\r\n", "\n")))], false); } catch (Exception e) { Console.WriteLine($"{f.Key}: {e.Message}"); continue; }
        foreach (var m in k.Modules.Values.Where(m => m.Symbol is not null)) foreach (var g in m.Symbol!.Functions.Concat(new[] { m.Symbol.Tick, m.Symbol.Begin }.OfType<FunctionSymbol>())) {
            foreach (var (to, _) in g.Calls) if (to.Chosen is not null) (used.TryGetValue($"{m.Name}.{to.Name}", out var a) ? a : used[$"{m.Name}.{to.Name}"] = []).Add($"{m.Name}.{g.Name}");
            foreach (var (to, _) in g.OutsideCalls) if (to.Library is "Bits" or "Wholes" or "Zorder") (used.TryGetValue($"{to.Library}.{to.Symbol}", out var a) ? a : used[$"{to.Library}.{to.Symbol}"] = []).Add($"{m.Name}.{g.Name}");
        }
    }
    foreach (var (n, by) in used) Console.WriteLine($"{n}: {string.Join(", ", by.Take(6))}{(by.Count > 6 ? $" and {by.Count - 6} more" : "")}");
}
if (args.Length > 1 && args[1] is "run" or "small") {
    var tries = new List<(string, double)>();
    foreach (var m in c.Modules.Values.Where(m => m.Examples is not null)) {
        var pir = Lowering.Lower(m.Examples!);
        foreach (var f in m.Examples!.Functions.Where(f => f.Name.EndsWith(FunctionSymbol.Every))) {
            var ps = f.Parameters.SkipLast(1).ToList(); if (ps.Sum(p => Bits(p.Type)) > (args[1] == "small" ? 16.01 : 32.01) || ps.Any(p => p.Type.Pir is null or { IsVector: true })) continue;
            var code = Bodies.Linked(pir, [f.Name], n => c.Modules.TryGetValue(n, out var p) ? p.Pir : null);
            using var native = Puck.Laws.Native.Load(code, [f.Name]);
            long wrong = 0, count = 0; var watch = System.Diagnostics.Stopwatch.StartNew(); string first = "";
            var (l0, n0) = ((long)ps[0].Type.Domain.Low, (long)(ps[0].Type.Domain.High - ps[0].Type.Domain.Low + 1)); var (l1, n1) = ps.Count > 1 ? ((long)ps[1].Type.Domain.Low, (long)(ps[1].Type.Domain.High - ps[1].Type.Domain.Low + 1)) : (0, 1);
            const int Pieces = 256; var entry = native.Entry(f.Name);
            Parallel.For(0, Pieces, piece => { unsafe {
                var report = stackalloc byte[4096]; long bad = 0, done = 0;
                for (var i = n0 * piece / Pieces; i < n0 * (piece + 1) / Pieces; i++) for (long j = 0; j < n1; j++) {
                    var r = ps.Count > 1 ? (int)((delegate* unmanaged<long, long, nint, long>)entry)(l0 + i, l1 + j, (nint)report) : (int)((delegate* unmanaged<long, nint, long>)entry)(l0 + i, (nint)report);
                    done++; if (r != 0 && bad++ == 0) lock (tries) if (first == "") first = $"({l0 + i}, {l1 + j}) line {r}";
                }
                Interlocked.Add(ref wrong, bad); Interlocked.Add(ref count, done); } });
            if (args[1] == "run" || wrong > 0) Console.WriteLine($"{m.Name}.{f.Name}: {count} inputs, {wrong} wrong {first}, {watch.Elapsed.TotalSeconds:0.0} s");
        }
    }
}
if (args.Length > 1 && args[1] == "spoken") {
    var names = new SortedDictionary<string, (bool S, bool W)>();
    foreach (var m in c.Modules.Values.OrderBy(m => m.Name)) {
        var said = m.Examples?.Functions.Where(f => f.Name.EndsWith(FunctionSymbol.Every)).ToList() ?? [];
        foreach (var f in m.Symbol!.Functions.Where(f => f.Exported && f.Parameters.Count > 0 && f.Result != Ty.None && !double.IsInfinity(f.Parameters.Sum(p => Bits(p.Type))) && !f.Name.Contains("float"))) {
            var by = said.Where(e => e.Calls.Any(k => k.Callee.Name == f.Name) || e.OutsideCalls.Any(k => k.Callee.Library == m.Name && k.Callee.Symbol == f.Name)).ToList();
            // A sentence speaks of every input if it hands its own names on as they are, with ranges no narrower.
            var enough = by.Any(e => e.Parameters.SkipLast(1).Count() >= f.Parameters.Count && f.Parameters.All(p => e.Parameters.SkipLast(1).Any(q => Bits(q.Type) == Bits(p.Type))));
            var key = $"{m.Name}.{f.Name.Split('\'')[0]}"; var had = names.GetValueOrDefault(key); names[key] = (had.S || by.Count > 0, had.W || enough);
        }
    }
    Console.WriteLine($"{names.Count} exported functions of values; {names.Values.Count(v => v.S)} named by a sentence, {names.Values.Count(v => v.W)} of them with ranges as wide as the function's");
    Console.WriteLine("none: " + string.Join(", ", names.Where(n => !n.Value.S).Select(n => n.Key))); Console.WriteLine("narrower: " + string.Join(", ", names.Where(n => n.Value is { S: true, W: false }).Select(n => n.Key))); Console.WriteLine("wide: " + string.Join(", ", names.Where(n => n.Value.W).Select(n => n.Key)));
}
