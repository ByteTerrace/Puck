using System.Text.RegularExpressions;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Compares what two builds of a program mean when no name counts: the PIR of each function, what each pass shows, and the layouts that are saved.</summary>
/// <remarks>Not proved: the words of a stop, what links and test blocks now lead to beyond that they check, and that the code generator, whose bytes nobody makes here, takes no notice of a name.</remarks>
sealed class Unnamed {
    static readonly Module Bare = new("m", Seq<PushBlock>.Empty, Seq<Function>.Empty);
    readonly Dictionary<string, (ModuleProduct Product, string Place, string[] Meanings)> modules = new(StringComparer.Ordinal);
    readonly HashSet<string> same;
    readonly Compiled build;
    readonly Dictionary<string, string> places = new(StringComparer.Ordinal), texts = new(StringComparer.Ordinal);

    /// <param name="same">The places of modules that are the same objects in both builds, whose functions are what their order in the module says.</param>
    Unnamed(Compiled build, IEnumerable<Source> sources, HashSet<string> same) {
        (this.build, this.same) = (build, same);
        foreach (var source in sources) {
            var nth = 0;
            foreach (Match m in Regex.Matches(source.Text, @"(?m)^(?:raw )?(?:module|interface) (\w+)")) {
                if (places.TryAdd(m.Groups[1].Value, $"{source.Path} {nth++}")) texts.Add(m.Groups[1].Value, source.Text[m.Index..]);
            }
        }
    }

    /// <summary>Says what is no longer the same after an edit, or null. <paramref name="moved"/> are the places of the modules between which functions moved.</summary>
    /// <param name="saves">The modules that a loaded world plays, by their names before the edit, so that a save holds their state.</param>
    public static string? Changed(Compiled before, IEnumerable<Source> was, Compiled after, IEnumerable<Source> now, IReadOnlyCollection<string> moved, IReadOnlySet<string> saves) {
        var same = new HashSet<string>(StringComparer.Ordinal);
        var (old, next) = (new Unnamed(before, was, same), new Unnamed(after, now, same));
        var by = next.places.Where(p => after.Modules.ContainsKey(p.Key)).ToDictionary(p => p.Value, p => after.Modules[p.Key], StringComparer.Ordinal);
        var pairs = before.Modules.Values.Select(m => (Place: old.places[m.Name], Old: m, New: by.GetValueOrDefault(old.places[m.Name]))).ToList();
        if (pairs.Count != after.Modules.Count || pairs.FirstOrDefault(p => p.New is null) is { Old: { } lost }) return "another set of modules";
        same.UnionWith(pairs.Where(p => ReferenceEquals(p.Old.Pir, p.New!.Pir)).Select(p => p.Place));
        var (gone, come) = (new List<(string Name, string Meaning)>(), new List<(string Name, string Meaning)>());
        foreach (var (place, a, b) in pairs) {
            if (saves.Contains(a.Name) && Saved(a.State.Root, b!.State.Root, "state") is { } key) return $"what a save of `{a.Name}` holds: `{key}` has another key and no `from`";
            if (!a.State.Defaults.AsSpan().SequenceEqual(b!.State.Defaults)) return $"what the state of `{a.Name}` begins with";
            if (same.Contains(place)) continue;
            if (!old.Passes(a).SequenceEqual(next.Passes(b))) return $"what the passes of `{a.Name}` show";
            var (x, y) = (Named(a, old.Meanings(a.Name)), Named(b, next.Meanings(b.Name)));
            if (moved.Contains(place)) {
                gone.AddRange(x);
                come.AddRange(y);
            } else if (x.Count != y.Count || x.Zip(y).Any(f => f.First.Meaning != f.Second.Meaning)) {
                return $"`{(x.Count != y.Count ? a.Name : x.Zip(y).First(f => f.First.Meaning != f.Second.Meaning).First.Name)}`";
            }
        }
        // Functions that moved stand in another order, so each needs one that means the same.
        foreach (var (name, meaning) in gone) {
            if (come.FindIndex(c => c.Meaning == meaning) is >= 0 and var at) come.RemoveAt(at); else return $"`{name}`";
        }
        return come.Count > 0 ? $"`{come[0].Name}`" : null;

        static List<(string Name, string Meaning)> Named(ModuleProduct p, string[] meanings) => [.. p.Pir!.Functions.Zip(meanings, (f, m) => ($"{p.Name}.{f.Name.Split(Function.Made)[0]}", m))];
    }

    /// <summary>What each function of a module means, in their order: a digest over its PIR, where a name stands as what it leads to.</summary>
    string[] Meanings(string name) {
        if (modules.TryGetValue(name, out var known)) return known.Meanings;
        var p = build.Modules[name];
        var m = p.Pir!;
        var meanings = new string[m.Functions.Count];
        modules.Add(name, (p, places[name], meanings));
        var at = m.Functions.Select((f, i) => (f.Name, i)).ToDictionary(f => f.Name, f => f.i, StringComparer.Ordinal);
        var recursion = Recursion.Of(m);
        var others = m.Tables.Select(t => (t.Name, Printer.Print(Bare with { Tables = new[] { t with { Name = "t" } } })))
            .Concat(m.Cells.Select((c, i) => (c, $"cell {i}"))).Concat(m.Externals.Select(e => (e.Name, Outside(e))))
            // A block calls what the function around it was given. Only that function hands the block on, so the number says which it is.
            .Concat(m.Functions.SelectMany(f => f.Takes.Select((o, k) => (o.Name, $"open{k}")))).ToDictionary(StringComparer.Ordinal);
        foreach (var f in m.Functions) One(f);
        return meanings;

        // Functions that call each other are told apart by their order.
        string One(Function f) {
            ref var known = ref meanings[at[f.Name]];
            if (known is not null) return known;
            if (recursion.Cycle(f.Name) is not 0 and var cycle) {
                var together = m.Functions.Where(g => recursion.Cycle(g.Name) == cycle).ToList();
                var all = string.Concat(together.Select(g => Told(g, s => together.FindIndex(o => o.Name == s) is >= 0 and var i ? $"cycle {i}" : Leads(s))));
                return meanings[at[f.Name]] = $"{Bodies.Hash($"{together.IndexOf(f)} {all}")}";
            }
            return meanings[at[f.Name]] = $"{Bodies.Hash(Told(f, Leads))}";
        }
        string Leads(string symbol) => at.TryGetValue(symbol, out var i) ? One(m.Functions[i]) : others[symbol];
        string Told(Function f, Func<string, string> leads) {
            // Each thing that is led to stands at the end, by the place where it is first met.
            var met = new List<string>();
            string Symbol(string s) {
                if (f.Takes.ToList().FindIndex(o => o.Name == s) is >= 0 and var open) return $"open{open}";
                if (met.IndexOf(s) is var known && known < 0) {
                    known = met.Count;
                    met.Add(s);
                }
                return $"s{known}";
            }
            var push = m.PushBlocks.FirstOrDefault(b => b.Name == f.Push);
            var told = Plain(f, push, Symbol);
            var blocks = push is null ? Seq<PushBlock>.Empty : new[] { new PushBlock("push", push.Size, push.Members.Select((x, i) => x with { Name = $"m{i}" }).ToArray()) };
            return $"{Printer.Print(Bare with { PushBlocks = blocks, Functions = new[] { told } })}{string.Concat(met.Select(s => leads(s) + "\n"))}";
        }
    }

    /// <summary>What a call out of a module leads to: a function of a module that changed by its meaning, any other by its place, and one of the system by its name.</summary>
    string Outside(External e) {
        var type = $"{e.Convention} {string.Join(",", e.Params)} {string.Join(",", e.Results)} {e.Variadic} {e.Effect} {e.Version}";
        if (!places.TryGetValue(e.Library, out var place) || e.Convention != Convention.Puck) return $"{e.Library} {e.Symbol} {type}";
        if (build.Modules.GetValueOrDefault(e.Library) is not { } callee) {
            // An interface has no code, so the order in which its text names them tells its functions.
            return $"{place} {Regex.Matches(texts[e.Library], @"\bfn (\w+)").Select(m => m.Groups[1].Value).ToList().IndexOf(e.Symbol)} {type}";
        }
        var nth = callee.Pir!.Functions.ToList().FindIndex(f => f.Name == e.Symbol);
        return same.Contains(place) ? $"{place} {nth}" : Meanings(e.Library)[nth];  // as within its module, from which it may have moved
    }

    /// <summary>A function with a number for each name of a value, and <paramref name="symbol"/> for each other name.</summary>
    static Function Plain(Function f, PushBlock? push, Func<string, string> symbol) {
        var all = Rewrite.All(f.Body).ToList();
        var words = all.OfType<Pir.Fault>().Select(x => x.At.Name).Except(all.Where(i => i is not Pir.Fault).SelectMany(i => i.Uses).Select(v => v.Name)).ToHashSet(StringComparer.Ordinal);
        var (names, count) = (new Dictionary<string, string>(StringComparer.Ordinal), 0);
        Value Define(Value v) => v with { Name = names[v.Name] = $"v{count++}" };
        Value Use(Value v) => v with { Name = names[v.Name] };
        Region Inner(Region r) => new(r.Params.Select(Define).ToArray(), r.Body.Select(One).ToArray());
        Instr One(Instr i) => i is AddressOf said && words.Contains(said.Result.Name) ? new AddressOf(Define(said.Result), "words") : Rewrite.Map(i, Use, Define, Inner) switch {
            Call c => c with { Callee = symbol(c.Callee), With = c.With.Select(w => w.Renamed(symbol)).ToArray() },
            Lookup l => l with { Table = symbol(l.Table) },
            AddressOf a => a with { Symbol = symbol(a.Symbol) },
            Pir.Split s => s with { Body = symbol(s.Body) },
            PushLoad p => p with { Block = "push", Member = $"m{push!.Members.ToList().FindIndex(m => m.Name == p.Member)}" },
            var other => other,
        };
        var body = Inner(f.Body);
        return f with {
            Name = "f", Push = push is null ? null : "push", Body = body, Takes = f.Takes.Select((o, k) => o.Renamed(_ => $"open{k}")).ToArray(),
            Holds = f.Holds.Select(h => h.Times is { } n ? h with { Times = n with { Name = body.Params[f.Params.ToList().FindIndex(p => p.Name == n.Name)].Name } } : h).ToArray(),
        };
    }

    /// <summary>What the passes of a module say beside their shaders.</summary>
    IEnumerable<string> Passes(ModuleProduct p) => !p.Pir!.Functions.Any(f => f.Stage != Stage.None) ? [] : p.Passes.Select(x => {
        var kernel = p.Pir.Functions.ToList().FindIndex(f => f.Name == $"{x.Name}{Function.Made}kernel");
        int[] stages = kernel >= 0
            ? [kernel]
            : [p.Pir.Functions.ToList().FindIndex(f => f.Name == $"{x.Name}{Function.Made}vertex"),
               p.Pir.Functions.ToList().FindIndex(f => f.Name == $"{x.Name}{Function.Made}fragment")];
        return $"{string.Join(",", x.Clear ?? [])} {x.Clear is null} {x.Depth} {x.Blend} {kernel >= 0} {x.Vertices} {x.Instances} {string.Join(",", x.Fields)} {x.Size} {string.Join(" ", stages)}";
    });

    /// <summary>The first name that a save would lose if the layout <paramref name="now"/> read it, or null: what is there has its key, or tells it as an old one.</summary>
    static string? Saved(LType was, LType now, string at) {
        if (ReferenceEquals(was, now)) return null;
        string? Kept(string key, Seq<string> old, string next, Seq<string> told) => (key == next || told.Contains(key)) && old.All(o => o == next || told.Contains(o)) ? null : $"{at}.{next}";
        return (was, now) switch {
            (StructType a, StructType b) when a.Fields.Count == b.Fields.Count && a.Facts.Equals(b.Facts) => a.Fields.Zip(b.Fields).Select(f => Kept(f.First.Key, f.First.Was, f.Second.Key, f.Second.Was) ?? Saved(f.First.Type, f.Second.Type, $"{at}.{f.Second.Key}")).FirstOrDefault(f => f is not null),
            (EnumType a, EnumType b) when a.Whole == b.Whole && a.Set == b.Set && a.Optional == b.Optional && a.Values.Count == b.Values.Count && a.Retired.Count == b.Retired.Count => a.Values.Zip(b.Values).Select(v =>
                v.First.Number != v.Second.Number || v.First.Of is null != v.Second.Of is null ? $"{at}.{v.Second.Key}" : Kept(v.First.Key, v.First.Was, v.Second.Key, v.Second.Was) ?? (v.First.Of is { } x ? Saved(x, v.Second.Of!, $"{at}.{v.Second.Key}") : null)).FirstOrDefault(f => f is not null),
            (ArrayType a, ArrayType b) when a.Count == b.Count => Saved(a.Element, b.Element, at),
            (PoolType a, PoolType b) when a.Capacity == b.Capacity && a.Start.Equals(b.Start) => Saved(a.Element, b.Element, at),
            // The pool that a handle names has its key checked where it stands.
            (HandleType a, HandleType b) when a.Capacity == b.Capacity => null,
            _ => was.Equals(now) ? null : at,
        };
    }
}
