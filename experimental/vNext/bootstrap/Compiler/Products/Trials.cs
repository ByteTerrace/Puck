using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Generates boundary and randomized test inputs for <c>property</c> property tests (<c>spec/lang.md</c>, "Documentation").</summary>
static class Edges {
    /// <summary>Seeded cases per test whose inputs are drawn. One number adds these to its known values.</summary>
    const int Cases = 400;
    /// <summary>Exclusive upper bound on generated view lengths, in elements.</summary>
    public const int Longest = 40;

    /// <summary>One part of an input: a number, or the elements of a view.</summary>
    public abstract record Part;
    /// <summary>A number of <paramref name="Type"/> in <paramref name="Domain"/>, with the values that are tried more often than others.</summary>
    public sealed record Number(PType Type, Range Domain, IReadOnlyList<BigInteger> Known) : Part {
        /// <summary>Gets whether sampling is restricted strictly to <see cref="Known"/> (such as enum variants).</summary>
        public bool Closed { get; init; }
        /// <summary>Whether other numbers are there or not by this one, as the variant of an enum with payloads.</summary>
        public bool Chooses { get; init; }
        /// <summary>How many values there are, and the one at a place among them.</summary>
        public BigInteger Size => Closed ? Known.Count : Domain.High - Domain.Low + 1;
        public BigInteger At(BigInteger place) => Closed ? Known[(int)place] : Domain.Low + place;
    }
    /// <summary>Any number of elements, each made of the numbers in <paramref name="Of"/>, one element's after the other's.</summary>
    public sealed record Elements(IReadOnlyList<Number> Of) : Part;

    /// <summary>The most bytes of the elements of a view, and of what a reference points at.</summary>
    const int Most = 16 << 10;

    /// <summary>Whether values of a type can be drawn: numbers, `bool`, enums, what is made of them, and views for reading.</summary>
    public static bool Makes(Ty t) => t switch {
        Ty.View v => !v.Writes && Lies(v.Element) && (v.Count ?? Longest) * (long)v.Stride <= Most,
        Ty.Record { InPlace: false } r => r.Members.All(m => Makes(m.Type)),
        Ty.Maybe m => m.Of is not Ty.View && Makes(m.Of),
        _ => !t.InPlace && Lies(t),
    };

    /// <summary>Whether `puckc plant` can also give a function what it writes: references and views, which no block takes.</summary>
    public static bool Draws(Ty t) => t switch {
        Ty.Ref r => Lies(r.Target) && Measure.Of(r.Target.InMemory(), LayoutRule.State).Size <= Most,
        Ty.View v => Makes(v with { Writes = false }),
        _ => Makes(t),
    };

    /// <summary>Whether a value can be drawn where it lies in state.</summary>
    static bool Lies(Ty t) => t switch {
        Ty.Plain { Type: var p } => p.IsInt || p.IsFixed || p.Kind is Kind.Bool or Kind.Snorm16,
        Ty.Record r => r.Members.All(m => Lies(m.Type)),
        Ty.Array a => Lies(a.Element),
        Ty.Enum e => e.Values.All(v => v.Of is null || Lies(v.Of)),
        _ => false,
    };

    const int Word = 64;

    static BigInteger One(PType t) => t.IsFixed ? Fixed.Scale(t.Kind) : 1;

    /// <summary>Returns all values for domains of at most 400 values, otherwise candidates near both ends, zero, ±1 step, ±1 unit, 2, 3, a half and a quarter.</summary>
    static IEnumerable<BigInteger> Of(PType t, Range domain) {
        var (low, high, one) = (domain.Low, domain.High, One(t));
        if (high - low < Cases) return Enumerable.Range(0, (int)(high - low) + 1).Select(n => low + n);
        IEnumerable<BigInteger> usual = [0, 1, -1, one, -one, 2 * one, 3 * one, one / 2, one / 4, low, low + 1, high, high - 1];
        // A number of several words is worked out word by word: what one hands to the next shows beside a power of two.
        return t.Width <= Word ? usual : usual.Concat(Enumerable.Range(1, t.Width - 1).Select(k => BigInteger.One << k).SelectMany(n => new[] { n, n - 1, n + 1, -n, 1 - n, -1 - n }));
    }

    /// <summary>What an input for these types is made of, part by part as the items of <see cref="Arguments"/>, with <paramref name="numbers"/> of the code among the known values.</summary>
    public static List<Part> Parts(IEnumerable<Ty> types, IReadOnlyList<BigInteger> numbers) {
        var near = numbers.SelectMany(n => new[] { n, n - 1, n + 1 }).ToList();
        // The lanes of a vector and the elements of an array are alike.
        var known = new Dictionary<(Ty, bool), Number>();
        Number Of(Arguments.Spot s, bool element) {
            if (known.TryGetValue((s.Of, element), out var made)) return made;
            IEnumerable<BigInteger> usual = element ? [] : Edges.Of(s.Lane, s.Of.Domain);
            return known[(s.Of, element)] = s.Of switch {
                Ty.Enum { Set: false } e => new(e.Whole, e.Numbers, e.Values.Select(v => v.Number).ToArray()) { Closed = true, Chooses = e.Holds },
                Ty.Enum e => new(e.Whole, e.Domain, Within(e.Domain, e.Values.Select(v => v.Number).Concat(usual).Concat(near))),
                _ => new(s.Lane, s.Of.Domain, Within(s.Of.Domain, usual.Concat(near))),
            };
        }
        return [.. new Arguments(types).Items.Select(i => i is Arguments.Many m ? new Elements([.. m.Element.Select(s => Of(s, m.Element.Count == 1))]) : (Part)Of((Arguments.Spot)i, false))];
    }

    static List<BigInteger> Within(Range domain, IEnumerable<BigInteger> all) => [.. all.Where(n => n >= domain.Low && n <= domain.High).Distinct()];

    /// <summary>How many inputs are drawn where not all are tried.</summary>
    public static int Drawn(IReadOnlyList<Part> parts) => parts is [Number only] ? only.Known.Count + Cases : Cases;

    /// <summary>How many inputs there are: the product of the ranges, or null where a view may have any length or an enum holds payloads.</summary>
    public static BigInteger? All(IReadOnlyList<Part> parts) => parts.All(p => p is Number { Chooses: false }) ? parts.Aggregate(BigInteger.One, (n, p) => n * ((Number)p).Size) : null;

    /// <summary>The first drawn cases that tell what one costs, and the most interpreter steps that all inputs of a block may take by that. Machine code takes well under a second for them.</summary>
    public const int Few = 4;
    const long MostSteps = 1 << 30;

    /// <summary>
    /// Whether <paramref name="all"/> inputs are tried one and all: where they are no more than the drawn cases, or by the interpreter's steps
    /// for the first <see cref="Few"/>. A count of steps and no clock, so that the same source is tried alike on every machine.
    /// </summary>
    public static bool Whole(BigInteger? all, Func<long> steps) => all <= Cases || all <= MostSteps && all * steps() <= MostSteps * Few;

    /// <summary>The input at a place among all of them, the last number turning fastest.</summary>
    public static BigInteger[][] Nth(IReadOnlyList<Part> parts, BigInteger place) {
        var input = new BigInteger[parts.Count][];
        for (var k = parts.Count - 1; k >= 0; k--) {
            var part = (Number)parts[k];
            place = BigInteger.DivRem(place, part.Size, out var digit);
            input[k] = [part.At(digit)];
        }
        return input;
    }

    /// <summary>Generates case <paramref name="nth"/> deterministically. A lone scalar starts with known values. Other draws may cluster within one step of earlier values.</summary>
    public static BigInteger[][] Input(IReadOnlyList<Part> parts, int nth) {
        if (parts is [Number only] && nth < only.Known.Count) {
            return [[only.Known[nth]]];
        }
        var random = Pcg32.Seed((ulong)nth, 1);
        int Next(int below) => (int)(random.Next() % (uint)below);
        BigInteger Words(int count) => Enumerable.Range(0, count).Aggregate(BigInteger.Zero, (n, _) => n << 32 | random.Next());
        // Whole words of zeros and of ones, among others: a carry runs through these.
        BigInteger Runs(int width) => Enumerable.Range(0, width / Word).Aggregate(BigInteger.Zero, (n, _) => n << Word | (Next(4) switch { 0 => 0, 1 => ulong.MaxValue, 2 => Next(4), _ => Words(2) }));
        var near = new List<BigInteger>();
        var last = 0;
        return [.. parts.Select(p => p is Number n ? [One(n)] : Many(((Elements)p).Of))];

        BigInteger One(Number p) {
            if (p.Closed) {
                return p.Known[Next(p.Known.Count)];
            }
            var one = Edges.One(p.Type);
            var n = Next(6) switch {
                0 => p.Known[Next(p.Known.Count)],
                1 when near.Count > 0 => near[Next(near.Count)] + Next(3) - 1,
                2 or 3 => (Next(9) - 4) * one,
                4 when p.Type.Kind.IsWide => Runs(p.Type.Width),
                4 => (Next(512) - 256) * one / 64,
                _ => Words(Math.Max(p.Type.Width, 128) / 32) * (Next(2) == 0 ? 1 : -1) >> (Math.Max(p.Type.Width, 128) - p.Type.Width + Next(p.Type.Width)),
            };
            // Wrap out-of-range random draws back into the declared domain.
            var (low, size) = (p.Domain.Low, p.Domain.High - p.Domain.Low + 1);
            n = n >= low && n <= p.Domain.High ? n : low + ((n - low) % size + size) % size;
            near.Add(n);
            return n;
        }

        // Up to three elements or a known number of them below Longest, and half the time as many as the view before, since many functions ask for two of one length.
        BigInteger[] Many(IReadOnlyList<Number> of) {
            var lengths = of.SelectMany(p => p.Known).Where(n => n >= 0 && n < Longest).Concat([0, 1, 2, 3]).Distinct().Order().ToList();
            last = last > 0 && Next(2) == 0 ? last : (int)lengths[Next(lengths.Count)];
            if (of is not [var p]) return [.. Enumerable.Range(0, last).SelectMany(_ => of.Select(One))];
            // With probability 1/2, draws are restricted to at most three adjacent gaps in the sorted values.
            var known = p.Known.Order().ToList();
            if (known.Count == 0) known = [p.Domain.Low, p.Domain.High];
            var plain = Next(2) == 0;
            var from = Next(known.Count);
            var to = plain ? Math.Min(known.Count - 1, from + 1 + Next(3)) : Next(known.Count);
            var (low, high) = (BigInteger.Min(known[from], known[to]), BigInteger.Max(known[from], known[to]));
            return [.. Enumerable.Range(0, last).Select(_ => !plain && Next(8) == 0 ? known[Next(known.Count)] : low + Words(p.Type.Kind.IsWide ? p.Type.Width / 32 : 2) % (high - low + 1))];
        }
    }

    /// <summary>Shrinks a failing input toward zero, unit values, known constants, and shorter views while preserving failure.</summary>
    public static BigInteger[][] Smaller(IReadOnlyList<Part> parts, BigInteger[][] now, Func<BigInteger[][], bool> fails) {
        bool Less(int at, BigInteger[] with) {
            BigInteger[][] next = [.. now[..at], with, .. now[(at + 1)..]];
            if (!fails(next)) return false;
            now = next;
            return true;
        }
        for (var again = true; again;) {
            // Views of one length together first, since many functions ask for that.
            var views = Enumerable.Range(0, parts.Count).Where(k => parts[k] is Elements).ToList();
            again = views.GroupBy(Length).Select(g => g.ToArray()).Where(g => g.Length > 1).ToList().Any(Cut);
            for (var k = 0; k < parts.Count; k++) {
                if (parts[k] is Number one) {
                    again |= Values(one, now[k][0]).Any(m => Less(k, [m]));
                    continue;
                }
                again |= Cut([k]);
                // Text stays readable.
                if (((Elements)parts[k]).Of is [{ Type.Kind: Kind.U8 }]) continue;
                var of = ((Elements)parts[k]).Of;
                for (var n = 0; n < now[k].Length; n++) {
                    again |= Values(of[n % of.Count], now[k][n]).Any(m => Less(k, [.. now[k][..n], m, .. now[k][(n + 1)..]]));
                }
            }
        }
        return now;

        int Length(int view) => now[view].Length / ((Elements)parts[view]).Of.Count;

        // Takes the same elements out of each of these views: half of them at a time, then a quarter, and at last one.
        bool Cut(int[] views) {
            var any = false;
            for (var size = Math.Max(1, Length(views[0]) / 2); size > 0; size /= 2) {
                for (var at = 0; at + size <= Length(views[0]);) {
                    BigInteger[][] next = [.. now.Select((v, k) => views.Contains(k) && ((Elements)parts[k]).Of.Count is var each ? [.. v[..(at * each)], .. v[((at + size) * each)..]] : v)];
                    if (fails(next)) (now, any) = (next, true);
                    else at += size;
                }
            }
            return any;
        }

        // Values nearer to zero, the simplest first.
        static IEnumerable<BigInteger> Values(Number of, BigInteger n) {
            var one = One(of.Type);
            return n.IsZero ? [] : new[] { 0, one, -one, n / one * one, n / 2 }.Concat(of.Known.OrderBy(BigInteger.Abs))
                .Where(m => BigInteger.Abs(m) < BigInteger.Abs(n) && m >= of.Domain.Low && m <= of.Domain.High && (!of.Closed || of.Known.Contains(m)));
        }
    }

    /// <summary>Formats inputs for diagnostics. Byte views may contain display-only <c>\xNN</c> escapes.</summary>
    public static string Said(IEnumerable<(string Name, Ty Type)> of, BigInteger[][] input, Kind? chosen = null) {
        var parts = new Queue<BigInteger[]>(input);
        BigInteger Next() => parts.Dequeue()[0];
        return string.Join(", ", of.Select(v => {
            var said = Whole(v.Type);
            return $"{v.Name} = {(v.Type.Scalar is { } t && t.Kind == chosen ? $"{t}({said})" : said)}";
        }));

        // A view of any length is a part of its own: an argument, or a member of a struct that is one.
        string Whole(Ty t) => t switch {
            Ty.Maybe m when Whole(m.Of) is var value => Next().IsZero ? "none" : value,
            Ty.Record r => $"{r}({string.Join(", ", r.Members.Select(m => $"{m.Name} = {Whole(m.Type)}"))})",
            Ty.View { Count: null, Element.Pir.Kind: Kind.U8 } => $"\"{string.Concat(parts.Dequeue().Select(b => b >= 32 && b < 127 && b != '"' && b != '\\' ? $"{(char)(int)b}" : $"\\x{(int)b:X2}"))}\"",
            Ty.View { Count: null } v when new Queue<BigInteger>(parts.Dequeue()) is var all => List(v.Element, all.Count / Arguments.Count(v.Element), all.Dequeue),
            _ => Said(t, Next),
        };
    }

    /// <summary>A value as the language writes it, from its numbers one after the other.</summary>
    public static string Said(Ty t, Func<BigInteger> next) {
        switch (t) {
            case Ty.Record { Names: not null } r: {
                var (place, generation, _) = (next(), next(), next());
                return generation.IsZero ? "none" : $"{r} of place {place}";
            }
            case Ty.Record r: return $"{r}({string.Join(", ", r.Members.Select(m => $"{m.Name} = {Said(m.Type, next)}"))})";
            case Ty.Ref r: return Said(r.Target, next);
            case Ty.Array a: return List(a.Element, a.Count, next);
            case Ty.View { Count: { } n } v: return List(v.Element, (int)n, next);
            case Ty.Maybe m: {
                var value = Said(m.Of, next);
                return next().IsZero ? "none" : value;
            }
            case Ty.Enum e: {
                var number = next();
                var said = e.Optional ? "none" : e.Holds ? $"{e}{e.Spelled(number)}" : e.Spelled(number);
                foreach (var v in e.Values.Where(v => v.Of is not null)) {
                    var value = Said(v.Of!, next);
                    if (v.Number == number) said = e.Optional ? value : $"{said}({value})";
                }
                return said;
            }
            default: {
                var lanes = Enumerable.Range(0, t.Pir!.Lanes).Select(_ => Spelled(t.Pir.Element, next())).ToList();
                return t.Pir.IsVector ? $"({string.Join(", ", lanes)})" : lanes[0];
            }
        }
    }

    /// <summary>A number as the language writes it.</summary>
    public static string Spelled(PType t, BigInteger n) => t.Kind.IsWide ? $"{n}" : Literals.Print(t, Literals.Bits(t, n));

    /// <summary>The place in a value of its number <paramref name="k"/>, as the language writes it, and that number's type.</summary>
    public static (string Place, Ty Of) Place(Ty t, int k) {
        switch (t) {
            case Ty.Ref r: return Place(r.Target, k);
            case Ty.View { Count: { } n } v: return Place(new Ty.Array(v.Element, (int)n), k);
            case Ty.Array a when Arguments.Count(a.Element) is var each && Place(a.Element, k % each) is var (within, of): return ($"[{k / each}]{within}", of);
            case Ty.Maybe m: return k < Arguments.Count(m.Of) ? Place(m.Of, k) : ("", Ty.Bool);
            case Ty.Enum e when k == 0: return ("", e.Holds ? e.Bared : e);
            case Ty.Record or Ty.Enum: {
                var parts = t is Ty.Record r ? r.Members.Select(m => (m.Name, m.Type)) : ((Ty.Enum)t).Values.Where(v => v.Of is not null).Select(v => (v.Name, Type: v.Of!));
                if (t is Ty.Enum) k--;
                foreach (var (name, type) in parts) {
                    var count = Arguments.Count(type);
                    if (k < count) return Place(type, k) is var (within, of) ? ($".{name}{within}", of) : default;
                    k -= count;
                }
                throw new ArgumentOutOfRangeException(nameof(k));
            }
            default: return t.Pir!.IsVector ? ($".{"xyzw"[k]}", new Ty.Plain(t.Pir.Element)) : ("", t);
        }
    }

    static string List(Ty element, int count, Func<BigInteger> next) {
        var all = Enumerable.Range(0, count).Select(_ => Said(element, next)).ToList();
        // Most of a long array is often its last value over and over.
        var same = all.AsEnumerable().Reverse().TakeWhile(v => v == all[^1]).Count();
        return same > 3 ? $"[{string.Concat(all.SkipLast(same).Select(v => $"{v}, "))}{same} times {all[^1]}]" : $"[{string.Join(", ", all)}]";
    }
}

/// <summary>Runs examples and <c>property</c> tests as machine code, caching by body and parameter types. The interpreter explains the first failing case, made smaller.</summary>
public sealed class Trials {
    /// <summary>Failure with input (null where nobody knows it), 1-based line relative to the test declaration (0 if unknown), optional fault and a copy of interpreter memory.</summary>
    internal sealed record Found(BigInteger[][]? Input, int Line, string? Stops, byte[] Report);

    /// <summary>What trying a block gave: the failure, if any, on how many inputs it was tried, and how many there are (null: views of any length).</summary>
    sealed record Tested(Found? Wrong, long Inputs, BigInteger? Of);

    readonly Dictionary<Digest, Tested> known = [];
    /// <summary>Last tested example module, lowered PIR, dependency digest, and root keys per module name.</summary>
    readonly Dictionary<string, (ModuleSymbol Examples, Module Pir, Digest Below, (string Name, Digest Code)[] Roots)> modules = new(StringComparer.Ordinal);

    /// <summary>Gets the number of uncached examples and properties executed in the last run.</summary>
    public int Tried { get; private set; }

    /// <summary>The `property` blocks that the last run tried and that held: the function, its version's name, on how many inputs and out of how many.</summary>
    readonly List<(string Function, int Number, string Version, long Inputs, BigInteger? Of)> held = [];

    /// <summary>Summarizes successful checks, including modules whose tests came from the cache.</summary>
    internal string Passed(Compiled result) {
        var examples = Tried - held.Count;
        var cached = result.Modules.Values.Count(m => m.TestsCached);
        var parts = new List<string>();
        if (examples > 0) parts.Add($"ran {examples} {(examples == 1 ? "example" : "examples")}");
        if (Said() is { } tried) parts.Add(tried);
        if (cached > 0) parts.Add($"reused cached tests for {cached} {(cached == 1 ? "module" : "modules")}");
        if (parts.Count == 0) return "All checks passed. No tests to run.";
        var line = string.Join(", ", parts);
        return $"All checks passed. {char.ToUpperInvariant(line[0])}{line[1..]}.";
    }

    /// <summary>What the last run tried its `property` blocks on, or null if it tried none: each function up to <see cref="Named"/>, and counts past that.</summary>
    public string? Said() {
        const int Named = 4;
        static string Many(BigInteger n) => n < 1_000_000_000 ? n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) : $"about 2^{Math.Round(BigInteger.Log(n, 2))}";
        static bool Whole((string, int, string, long Inputs, BigInteger? Of) e) => e.Of == e.Inputs;
        static string Drawn(BigInteger? of) => of is { } n ? $"of {Many(n)} inputs" : "inputs with views of any length";
        if (held.Count == 0) return null;
        var each = held.GroupBy(e => e.Function).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        if (each.Count > Named || held.Count > 1 && held.Any(e => e.Number > 1)) {
            var all = held.Count(Whole);
            var target = each.Count == 1 ? $" for `{each[0].Key}`" : "";
            var coverage = all == held.Count ? "all inputs" : all == 0 ? "drawn inputs" : $"all inputs for {all}, drawn inputs for {held.Count - all}";
            return $"tried {held.Count} `property` tests{target} ({coverage}, {Many(held.Sum(e => e.Inputs))} total)";
        }
        return "tried " + string.Join(", ", each.Select(g => {
            var (all, some) = (g.Where(Whole).ToList(), g.Where(e => !Whole(e)).ToList());
            if (g.Count() == 1) return all is [var one] ? $"`{g.Key}` on all {Many(one.Of!.Value)} inputs" : $"`{g.Key}` on {some[0].Inputs} {Drawn(some[0].Of)}";
            return some.Count == 0 ? $"`{g.Key}` on all inputs in each version" : all.Count == 0 ? $"`{g.Key}` on drawn inputs in each version"
                : $"`{g.Key}` on all inputs as {string.Join(", ", all.Select(e => $"`{e.Version}`"))} and on drawn ones as {string.Join(", ", some.Select(e => $"`{e.Version}`"))}";
        }));
    }

    /// <summary>Returns whether <paramref name="name"/> is a <c>property</c> or <c>example</c> test block.</summary>
    internal static bool IsTestBlock(string name) => name.EndsWith(FunctionSymbol.Every, StringComparison.Ordinal) || name.EndsWith(FunctionSymbol.Example, StringComparison.Ordinal);

    /// <summary>Extracts the tested function name and 1-based block number from a <c>property</c> or <c>example</c> block name.</summary>
    internal static (string Function, int Number) TestOf(string name) {
        var stem = name.EndsWith(FunctionSymbol.Every, StringComparison.Ordinal) ? name[..^FunctionSymbol.Every.Length] : name[..^FunctionSymbol.Example.Length];
        var last = stem.LastIndexOf(Function.Made, StringComparison.Ordinal);
        return last >= 0 && int.TryParse(stem[(last + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? (stem[..last], n) : (stem, 1);
    }

    /// <summary>Executes uncached examples and <c>property</c> properties in <paramref name="c"/> and returns failing diagnostics sorted by location.</summary>
    /// <param name="only">Which modules to try, or null for those of the standard library where there is no other and else for all but these.</param>
    internal IReadOnlyList<Diagnostic> Try(Compiled c, Func<ModuleProduct, bool>? only = null) {
        static Digest Hash(string text) => Digest.Of(System.Text.Encoding.UTF8.GetBytes(text));
        // Test standard-library examples only when checking std directly, not for importing worlds.
        var ours = c.Modules.Values.All(m => m.Source!.Standard);
        var all = c.Modules.Values.Where(m => m.Examples is not null && (only?.Invoke(m) ?? (ours || !m.Source!.Standard))).ToList();
        if (all.Count == 0) {
            Tried = 0;
            held.Clear();
            return [];
        }
        var linked = all.AsParallel().Select(m => {
            Digest? Body(External e) => c.Modules.TryGetValue(e.Library, out var p) && p.Bodies.TryGetValue(e.Symbol, out var body) ? body : null;
            var stands = modules.TryGetValue(m.Name, out var had) && ReferenceEquals(had.Examples, m.Examples);
            var pir = stands ? had.Pir : Lowering.Lower(m.Examples!, others: c.Modules.Values);
            var below = Hash(string.Join('\n', pir.Externals.Select(Body)));
            if (stands && had.Below == below) return (Module: m, Pir: pir, Below: below, Roots: []);
            var bodies = Bodies.Of(pir, Body);
            // Hash parameter types alongside the body because declared ranges affect generated inputs.
            var roots = m.Internals!.Exports.Where(e => IsTestBlock(e.Name));
            return (Module: m, Pir: pir, Below: below, Roots: roots.Select(f => (Function: f, Pir: pir, Key: Hash($"{bodies[f.Name]} {ModuleInterface.HashOf(f.Parameters)}"))).ToArray());
        }).ToList();
        var found = Look(c, [.. linked.SelectMany(l => l.Roots).DistinctBy(r => r.Key).Where(r => !known.ContainsKey(r.Key))]);
        foreach (var (key, how) in found) known.Add(key, how);
        held.Clear();
        foreach (var (l, r) in linked.SelectMany(l => l.Roots.Select(r => (l, r))).DistinctBy(x => x.r.Key).IntersectBy(found.Select(f => f.Key), x => x.r.Key)) {
            if (r.Function.Name.EndsWith(FunctionSymbol.Every, StringComparison.Ordinal) && known[r.Key] is { Wrong: null } tested) {
                var (function, number) = TestOf(r.Function.Name);
                var parts = function.Split(Function.Made, 2);
                held.Add(($"{l.Module.Name}.{parts[0]}", number, parts.Length == 2 ? parts[1] : "", tested.Inputs, tested.Of));
            }
        }
        Tried = found.Count;
        foreach (var l in linked.Where(l => l.Roots.Length > 0)) modules[l.Module.Name] = (l.Module.Examples!, l.Pir, l.Below, [.. l.Roots.Select(r => (r.Function.Name, r.Key))]);
        // Persist passing example results so unchanged modules skip re-execution.
        foreach (var l in linked.Where(l => l.Roots.Length > 0 && l.Roots.All(r => known[r.Key].Wrong is null))) l.Module.Held?.Invoke();
        var wrong = new Diagnostics();
        // A module whose only blocks are `workload` has nothing to try.
        foreach (var m in all.Where(m => modules.ContainsKey(m.Name))) {
            foreach (var (name, code) in modules[m.Name].Roots) {
                if (known[code].Wrong is { } how) Tell(wrong, m.Internals!.Exports.First(e => e.Name == name), m.Examples!.Functions.First(f => f.Name == name), how);
            }
        }
        return [.. wrong.All.OrderBy(d => d.Source.Path, StringComparer.Ordinal).ThenBy(d => d.Span.Start)];
    }

    /// <summary>Runs the tests of a comparison using just their interfaces and PIR, including for a saved program.</summary>
    internal static IEnumerable<string> Failures(Compiled c, IEnumerable<Planting.Made> modules) {
        var roots = modules.SelectMany(m => m.Blocks.Select(b => (Function: b, Pir: m.Pir, Key: m.Bodies[b.Name]))).ToList();
        foreach (var ((f, pir, _), (_, tested)) in roots.Zip(Look(c, roots))) {
            if (tested.Wrong is not { } wrong) continue;
            var input = wrong.Input is { } given ? Edges.Said(f.Names!.Zip(f.Parameters), given) : "";
            yield return $"{pir.Name}.{f.Name}, line {wrong.Line} of the test: {wrong.Stops ?? "test failed"}{(input.Length > 0 ? $" for {input}" : "")}";
        }
    }

    /// <summary>A block of <paramref name="code"/> with its inputs: at least <paramref name="drawn"/> drawn ones, and all where they are few enough and <paramref name="all"/> allows it.</summary>
    internal static MachineTrials.Block Block(Module code, string name, IReadOnlyList<Ty> takes, int drawn = 0, bool all = true) {
        var parts = Parts(code, takes);
        if (parts.Count == 0) return new(name, takes, parts, null, false, 1, _ => []);
        var of = Edges.All(parts);
        var whole = all && Edges.Whole(of, () => {
            using var one = new Runner(code, name, takes);
            for (var n = 0; n < Edges.Few; n++) one.Fails(Edges.Input(parts, n));
            return one.Spent;
        });
        return new(name, takes, parts, of, whole, Math.Max(drawn, Edges.Drawn(parts)), n => Edges.Input(parts, n));
    }

    /// <summary>What an input for these types is made of, with the constants of the code among the known values.</summary>
    internal static List<Edges.Part> Parts(Module code, IEnumerable<Ty> takes) {
        var numbers = code.Functions.SelectMany(g => Rewrite.All(g.Body)).OfType<Const>().Where(k => k.Result.Type is { IsFloat: false, Kind: not (Kind.Bool or Kind.Ptr) })
            .SelectMany(k => k.Lanes.Select(l => Literals.Value(k.Result.Type.Element, l))).Distinct().Order().ToList();
        return Edges.Parts(takes, numbers);
    }

    /// <summary>
    /// Tries blocks as machine code (<see cref="MachineTrials"/>). The interpreter explains what fails there, and tries the same inputs where the
    /// processor does not run the code.
    /// </summary>
    static List<(Digest Key, Tested Found)> Look(Compiled c, List<(InterfaceExport Function, Module Pir, Digest Key)> roots) {
        var blocks = roots.AsParallel().AsOrdered().Select(r => {
            var code = c.Linked(r.Pir, [r.Function.Name]);
            return (Code: code, Of: Block(code, r.Function.Name, [.. r.Function.Parameters]));
        }).ToList();
        var modules = roots.GroupBy(r => r.Pir, ReferenceEqualityComparer.Instance).ToDictionary(g => g.Key!, g => c.Linked(g.First().Pir, [.. g.Select(r => r.Function.Name)]), ReferenceEqualityComparer.Instance);
        var ended = MachineTrials.Try([.. roots.Zip(blocks, (r, b) => (modules[r.Pir], b.Of))]);
        return [.. roots.Select((r, i) => (r, i)).AsParallel().AsOrdered().Select(x => {
            var ((code, b), how) = (blocks[x.i], ended[x.i]);
            return (x.r.Key, how.How switch {
                MachineTrials.Ending.Held => new Tested(Claimed(code, b), how.Inputs, b.All),
                MachineTrials.Ending.Failed => new(Explained(code, b, how.Whole ? Edges.Nth(b.Parts, how.At) : b.Input((int)how.At), how.Isa), how.Inputs, b.All),
                MachineTrials.Ending.NotRun => Interpreted(code, b),
                MachineTrials.Ending.Stopped => Stopped(code, b, how.At, how.Isa),
                MachineTrials.Ending.Endless => new(new(how.At < 0 ? null : b.Input((int)how.At), 0, "it did not end in 10 seconds of processor time", new byte[ExampleReport.Size]), b.Drawn, b.All),
            });
        })];
    }

    /// <summary>
    /// What the interpreter finds wrong with a block that held as machine code, on its first inputs. A <see cref="Prove"/> makes no machine code, so only the
    /// interpreter meets a claim of the checker that is false. A block that takes more steps than it has shows nothing.
    /// </summary>
    static Found? Claimed(Module code, MachineTrials.Block b) {
        using var one = new Runner(code, b.Name, b.Takes);
        for (var n = 0; n < (b.Parts.Count == 0 ? 1 : Edges.Few); n++) {
            if (one.Fails(b.Input(n)) is { } wrong && !one.Exceeded) return wrong with { Stops = $"the interpreter fails this test and the machine code does not, a fault of puckc{(wrong.Stops is { } why ? $" ({why})" : "")}" };
        }
        return null;
    }

    static string Code(uint isa) => $"the machine code{(isa == 0 ? "" : $" for ISA {isa}")}";
    static string Differs(uint isa) => $"{Code(isa)} fails this test and the interpreter does not, a fault of puckc";
    /// <summary>What the interpreter says of an input that fails as machine code, made smaller.</summary>
    static Found Explained(Module code, MachineTrials.Block b, BigInteger[][] input, uint isa) {
        using var one = new Runner(code, b.Name, b.Takes);
        return one.Fails(input) is null ? new(input, 0, Differs(isa), new byte[ExampleReport.Size])
            : one.Fails(one.Smaller(b.Parts, input, now => one.Fails(now) is not null))!;
    }

    /// <summary>What the interpreter says of a block that ended its process, at the drawn case <paramref name="at"/> or, if that is -1, among all inputs.</summary>
    static Tested Stopped(Module code, MachineTrials.Block b, long at, uint isa) {
        var fault = $"{Code(isa)} stops and the interpreter does not, a fault of puckc";
        if (at < 0) return Interpreted(code, b) is { Wrong: not null } found ? found : new(new(null, 0, fault, new byte[ExampleReport.Size]), b.Drawn, b.All);
        var said = Explained(code, b, b.Input((int)at), isa);
        return new(said.Line == 0 && said.Stops == Differs(isa) ? said with { Stops = fault } : said, b.Drawn, b.All);
    }

    /// <summary>Tries a block in the interpreter, on the inputs that the machine code would be tried on.</summary>
    static Tested Interpreted(Module code, MachineTrials.Block b) {
        var count = b.Whole ? (int)b.All! : b.Drawn;
        BigInteger[][] Input(int n) => b.Whole ? Edges.Nth(b.Parts, n) : b.Input(n);
        var found = Parallel.For(0, count, () => new Runner(code, b.Name, b.Takes), (n, state, runner) => {
            if (runner.Fails(Input(n)) is not null) state.Break();
            return runner;
        }, runner => runner.Dispose());
        if (found.LowestBreakIteration is not { } first) return new(null, count, b.All);
        using var one = new Runner(code, b.Name, b.Takes);
        return new(one.Fails(one.Smaller(b.Parts, Input((int)first), now => one.Fails(now) is not null)), count, b.All);
    }

    static void Tell(Diagnostics wrong, InterfaceExport e, FunctionSymbol f, Found found) {
        var (source, begins) = (f.Syntax.Tree.Source, f.Syntax.Tree.Source.Position(f.Syntax.Span.Start).Line);
        // Place the statements in a block before the statement that holds the block when both share a source line.
        static IEnumerable<Syntax> Lines(Syntax s) => s.Kind is SyntaxKind.For or SyntaxKind.While or SyntaxKind.If or SyntaxKind.Match
            ? [.. s.Nodes.SelectMany(n => n.Kind == SyntaxKind.If ? Lines(n) : (n.Kind == SyntaxKind.Arm ? n.Child(SyntaxKind.Block)?.Nodes : n.Kind == SyntaxKind.Block ? n.Nodes : null)?.SelectMany(Lines) ?? []), s] : [s];
        static IEnumerable<Syntax> All(Syntax s) => s.Nodes.SelectMany(All).Prepend(s);
        var lines = f.Syntax.Child(SyntaxKind.Block)!.Value.Nodes.SelectMany(Lines).ToList();
        var at = lines.Where(s => source.Position(s.Span.Start).Line - begins + 1 == found.Line).Select(s => s.Span).FirstOrDefault(f.Syntax.Span);
        static bool Holds(Span outer, Span inner) => outer.Start <= inner.Start && inner.End <= outer.End;
        string Value(PType t, int offset) => t.IsVector ? $"({string.Join(", ", Enumerable.Range(0, t.Lanes).Select(k => Value(t.Element, offset + k * t.Width / 8)))})"
            : t.IsFloat ? Literals.Print(t, (UInt128)new BigInteger(found.Report.AsSpan(offset, t.Kind.Size), true)) : Edges.Spelled(t, Int.Read(t.Kind, found.Report.AsSpan(offset)));
        // Show preceding captured bindings and counters only while the loops and blocks around them still contain the failure.
        var around = All(f.Syntax).Where(x => x.Kind is SyntaxKind.For or SyntaxKind.Block).Select(x => x.Span).ToList();
        var lets = f.Lets.Select((v, k) => (v, k)).Where(l => l.v.Span.Start < at.Start && around.All(x => !Holds(x, l.v.Span) || Holds(x, at))).Select(l => $"{l.v.Name} is {Value(l.v.Type.Held!, ExampleReport.Lets + ExampleReport.Let * l.k)}").ToList();
        if (found.Report[ExampleReport.Type] is not (0 or (byte)Kind.Bool)) {
            var type = PType.Of((Kind)found.Report[ExampleReport.Type]);
            lets.Add($"{Value(type, ExampleReport.Left)} is not {Value(type, ExampleReport.Right)}");
        }
        var why = found.Stops is { } stops ? $"Execution stopped: {stops}." : lets.Count > 0 ? $"Observed {string.Join(", ", lets)}." : "";
        // Clarify that `stack(State)` runs `begin` automatically when a `begin` block is declared.
        if (f.Syntax.Text.Contains("stack(State)", StringComparison.Ordinal) && f.Syntax.Tree.Root.Nodes.Any(m => m.Nodes.Any(n => n.Kind == SyntaxKind.Begin)))
            why = $"{why} `stack(State)` has run `begin`.".TrimStart();
        var input = found.Input is { } failing ? Edges.Said(e.Names!.Zip(e.Parameters), failing, f.Chosen?.Kind) : "";
        var chose = f.Chosen is { } chosen ? $" (with {string.Join(" and ", new[] { (chosen.Name, chosen.Kind.Name), (chosen.Span, $"{chosen.Lanes}") }.Where(p => p.Item1.Length > 0).Select(p => $"`{p.Item1} = {p.Item2}`"))})" : "";
        wrong.Add("X004", source, at, new(f.Name.EndsWith(FunctionSymbol.Every, StringComparison.Ordinal) ? $"`property` test failed{chose}" : "Example failed") {
            Note = input.Length > 0 ? $"Failing input: `{input}`. {why}".TrimEnd() : why.Length > 0 ? why : null,
            Help = input.Length > 0 ? "Check the result for this input against the condition in `property`." : null,
        });
    }

    /// <summary>Per-thread interpreter runner for a single example or property function.</summary>
    internal sealed class Runner : IDisposable {
        const int Base = 4096;
        readonly string name;
        readonly Arguments arguments;
        readonly Interpreter interpreter;
        /// <summary>Interpreter steps that this runner took so far.</summary>
        public long Spent { get; private set; }

        /// <summary>The most steps of one call, and whether the last one took them all.</summary>
        public long Most { get; init; } = 10_000_000;
        public bool Exceeded => interpreter.Steps < 0;

        /// <param name="asked">The function of whose calls <paramref name="calling"/> is told, with their arguments.</param>
        public Runner(Module code, string name, IReadOnlyList<Ty> takes, string asked, Action<BigInteger[][]> calling) : this(code, name, takes, n => n == asked, (_, args) => calling(args)) { }

        /// <param name="watched">The functions of whose calls <paramref name="calling"/> is told, with their names and arguments, or null for none.</param>
        public Runner(Module code, string name, IReadOnlyList<Ty> takes, Func<string, bool>? watched = null, Action<string, BigInteger[][]>? calling = null) {
            (this.name, arguments) = (name, new Arguments(takes));
            interpreter = new Interpreter(code, new byte[arguments.Size]) { MemoryBase = Base, Watched = watched, Calling = calling };
        }

        public void Dispose() => interpreter.Dispose();

        /// <summary>Returns how the block fails on an input, or null if it holds.</summary>
        public Found? Fails(BigInteger[][] input) {
            string? stops = null;
            var line = 0;
            try {
                line = (int)Call(name, input, true)[0][0];
            } catch (Exception e) when (e is Refusal or InvalidOperationException or ArithmeticException or ArgumentException or IndexOutOfRangeException) {
                stops = e.Message;
                line = BitConverter.ToInt32(interpreter.Memory, ExampleReport.Line);
            }
            return line == 0 && stops is null ? null : new Found(input, line, stops, (byte[])interpreter.Memory.Clone());
        }

        /// <summary>Clears memory and calls a function of the code on an input, with the address of a report where it takes one.</summary>
        public BigInteger[][] Call(string function, BigInteger[][] input, bool reports) {
            Array.Clear(interpreter.Memory);
            arguments.Write(input, interpreter.Memory);
            var args = Registers();
            interpreter.Steps = Most;
            try {
                return interpreter.Call(function, reports ? [.. args, [Base]] : args);
            } finally {
                Spent += Most - Math.Max(0, interpreter.Steps);
            }
        }

        BigInteger[][] Registers() => [.. arguments.Leaves.Select(l => l.Points ? [Base + l.At] : interpreter.Peek(l.Type, (ulong)(Base + l.At)))];

        /// <summary>The input as the last call left it: what it wrote through references and views is new.</summary>
        public BigInteger[][] Left() => arguments.Read(Registers(), Peek)!;

        /// <summary>The steps after which an input is made no smaller: a test that runs long would take minutes to its smallest.</summary>
        const long SmallerSteps = 5_000_000;

        /// <summary>A smaller input for which <paramref name="fails"/>, which asks this runner, still holds.</summary>
        public BigInteger[][] Smaller(IReadOnlyList<Edges.Part> parts, BigInteger[][] input, Func<BigInteger[][], bool> fails) {
            var until = Spent + SmallerSteps;
            return Edges.Smaller(parts, input, now => Spent < until && fails(now));
        }

        /// <summary>One number in the memory of the code that runs.</summary>
        public BigInteger Peek(PType t, int at) => interpreter.Peek(t, (ulong)at)[0];
    }
}
