using System.Text;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Caches per-function artifacts across builds in one session (<c>spec/plan.md §1</c>, "Pieces of a function"): checked body with
/// the PIR lowered from it, price of a loop's steps, post-inlining body, and emitted machine code, keyed by everything each pass reads so edits rebuild only affected functions.
/// </summary>
/// <remarks>
/// Content digests enable early cutoff: functions whose inputs produce identical outputs are reused even when their module rebuilds.
/// Source positions are excluded from keys; cached code remaps <see cref="FunctionCode.Lines"/> to updated offsets.
/// </remarks>
public sealed class Pieces {
    /// <summary>Maximum cached entries per kind before clearing that cache.</summary>
    public const int Most = 1 << 15;
    /// <summary>Builds of a module after which a checked body that none of them took is dropped: enough to undo and redo a few edits.</summary>
    public const int Rounds = 8;
    readonly Dictionary<string, OfModule> bodies = new(StringComparer.Ordinal);
    int round;
    readonly Dictionary<(string Module, Digest Text), Inlining> inlined = [];
    readonly Dictionary<Digest, (Tiered<FunctionCode> Code, int[] Marks)> emitted = [];
    readonly Dictionary<Digest, ulong> prices = [];
    readonly Dictionary<Digest, Function[]> split = [];
    readonly Lock gate = new();
    /// <summary>Counts of bodies checked, inlined, and emitted fresh vs. reused from cache since session creation.</summary>
    public int Checks, Inlined, Emitted, KeptChecked, KeptInlined, KeptEmitted;
    // Fault-injection flags stay scoped to the current async context so parallel tests cannot interfere.
    static readonly AsyncLocal<bool> alone = new(), unsited = new(), tableless = new(), faceless = new(), unfolded = new();
    /// <summary>Test-only fault injection: keys a checked body by its own text, omitting what the names in it mean.</summary>
    public static bool Alone { get => alone.Value; set => alone.Value = value; }
    /// <summary>Test-only fault injection: reuses cached inlining without verifying callee site counts.</summary>
    public static bool Unsited { get => unsited.Value; set => unsited.Value = value; }
    /// <summary>Test-only fault injection: omits table values from the emitter cache key.</summary>
    public static bool Tableless { get => tableless.Value; set => tableless.Value = value; }
    /// <summary>Test-only fault injection: looks at no function twice for calls that fold.</summary>
    public static bool Unfolded { get => unfolded.Value; set => unfolded.Value = value; }
    /// <summary>Test-only fault injection: keeps what is said of comments whatever the imported modules offer.</summary>
    public static bool Faceless { get => faceless.Value; set => faceless.Value = value; }

    /// <summary>
    /// Call-site record checked by the inliner: callee digest, call-site count and whether it stayed emitted (<see cref="Counted"/> when consulted), and whether the call was inlined.
    /// </summary>
    public readonly record struct Asked(string Callee, Digest Made, int Sites, bool Kept, bool Counted, bool Inlined) {
        /// <summary>Gets whether the callee is never inlined, whatever its size. Only this is recorded of it then.</summary>
        public bool Separate { get; init; }
    }
    /// <summary>Inlined function result, its digest, whether it stayed emitted itself, and its ordered call-site records.</summary>
    public sealed record Inlining((Function Function, int Size, bool Leaf) Result, Digest Digest, bool KeptSelf, IReadOnlyList<Asked> Asked);

    /// <summary>Returns the inliner cache key for a function (module name and own PIR); callees are revalidated on hit (<see cref="Asked"/>).</summary>
    internal static (string Module, Digest Text) InlineKey(string module, Function f) => (module, Bodies.Own.Of(f).Text);

    internal Inlining? Inline((string Module, Digest Text) key) {
        lock (gate) {
            return inlined.TryGetValue(key, out var hit) ? hit : null;
        }
    }

    internal void Inline((string Module, Digest Text) key, Inlining made, bool fresh) {
        lock (gate) {
            if (fresh) {
                if (inlined.Count >= Most) inlined.Clear();
                inlined[key] = made;
                Inlined++;
            } else {
                KeptInlined++;
            }
        }
    }

    /// <summary>The bodies kept of one module, each with the last round in which it was taken or checked.</summary>
    sealed class OfModule {
        public readonly Dictionary<Digest, (KeptBody Body, int Round)> Kept = [];
        /// <summary>The last builds that checked the module.</summary>
        public readonly Queue<int> Rounds = [];
        public int Last;
    }

    /// <summary>Takes the checked body kept under <paramref name="key"/> for a module, if any.</summary>
    internal KeptBody? Checked(string module, Digest key) {
        lock (gate) {
            if (!bodies.TryGetValue(module, out var of) || !of.Kept.TryGetValue(key, out var hit)) return null;
            (of.Kept[key], of.Last) = ((hit.Body, round), round);
            KeptChecked++;
            return hit.Body;
        }
    }

    internal void Check(string module, Digest key, KeptBody body) {
        lock (gate) {
            if (!bodies.TryGetValue(module, out var of)) bodies.Add(module, of = new());
            (of.Kept[key], of.Last) = ((body, round), round);
            Checks++;
        }
    }

    /// <summary>Adds the pieces of <paramref name="other"/>, which nothing uses any more, as if this build had made them.</summary>
    internal void Adopt(Pieces other) {
        lock (gate) {
            foreach (var (module, of) in other.bodies) {
                if (!bodies.TryGetValue(module, out var here)) bodies.Add(module, here = new());
                foreach (var (key, (body, _)) in of.Kept) here.Kept.TryAdd(key, (body, round));
            }
            foreach (var (key, one) in other.inlined) inlined.TryAdd(key, one);
            foreach (var (key, one) in other.emitted) emitted.TryAdd(key, one);
        }
    }

    /// <summary>Begins a build. A module's bodies that its last <see cref="Rounds"/> builds did not take are dropped once it is checked again, as each holds a source.</summary>
    internal void Begin() {
        lock (gate) round++;
    }

    /// <summary>Ends the checks of a module in this build.</summary>
    internal void End(string module) {
        lock (gate) {
            if (!bodies.TryGetValue(module, out var of) || of.Last != round || of.Rounds.Contains(round)) return;
            of.Rounds.Enqueue(round);
            if (of.Rounds.Count <= Rounds) return;
            of.Rounds.Dequeue();
            var oldest = of.Rounds.Peek();
            foreach (var (key, _) in of.Kept.Where(b => b.Value.Round < oldest).ToList()) of.Kept.Remove(key);
        }
    }

    /// <summary>Returns instruction marks in walk order for remapping statement offsets on cache hits.</summary>
    static int[] Marks(Function f) => [.. Rewrite.All(f.Body).Select(i => i.Mark.At)];

    /// <summary>Emits <paramref name="f"/> for an image at both targets, or returns cached machine code when emission inputs are unchanged.</summary>
    internal Tiered<FunctionCode> Emit(Module module, Function f, Convention platform, Func<Tiered<FunctionCode>> make) {
        var key = EmitKey(module, f, platform);
        var marks = Marks(f);
        lock (gate) {
            if (emitted.TryGetValue(key, out var hit)) {
                KeptEmitted++;
                if (hit.Marks.SequenceEqual(marks)) return hit.Code;
                var low = Moved(hit.Code.Low, hit.Marks, marks);
                return new(low, hit.Code.Alike ? low : Moved(hit.Code.Upper, hit.Marks, marks));
            }
        }
        var made = make();
        lock (gate) {
            if (emitted.Count >= Most) emitted.Clear();
            emitted[key] = (made, marks);
            Emitted++;
        }
        return made;
    }

    /// <summary>
    /// Returns a function as <see cref="Splitting"/> leaves it, with those of its loops' steps after it, or null if it was not decided about. <paramref name="of"/> is the digest of its body
    /// and of all that it calls, on which the steps and their price hang.
    /// </summary>
    internal Function[]? Split(Digest of) {
        lock (gate) return split.GetValueOrDefault(of);
    }

    internal void Split(Digest of, Function[] made) {
        lock (gate) {
            if (split.Count >= Most) split.Clear();
            split[of] = made;
        }
    }

    /// <summary>Returns the price of the steps of a loop (<see cref="Splitting"/>), which hangs on their machine code alone. The decision to split is in the text of the function that has the loop, and so in its keys.</summary>
    internal ulong Price(Digest code, Func<ulong> make) {
        lock (gate) {
            if (prices.TryGetValue(code, out var known)) return known;
        }
        var made = make();
        lock (gate) {
            if (prices.Count >= Most) prices.Clear();
            return prices[code] = made;
        }
    }

    /// <summary>Remaps cached statement offsets when source positions shifted between identical instruction sequences.</summary>
    static FunctionCode Moved(FunctionCode code, int[] was, int[] now) {
        var map = new Dictionary<int, int>();
        foreach (var (a, b) in was.Zip(now)) map.TryAdd(a, b);
        return code with { Lines = [.. code.Lines.Select(l => (l.At, map.TryGetValue(l.Statement, out var s) ? s : l.Statement))] };
    }

    /// <summary>
    /// Hashes instruction-selection and emission inputs: the function's PIR, the platform's calling convention, referenced externals, table elements and values (value numbering folds constant lookups), cells, and callee conventions and effects (value numbering merges pure calls).
    /// </summary>
    static Digest EmitKey(Module module, Function f, Convention platform) {
        var bare = new Module("", Seq<PushBlock>.Empty, Seq<Function>.Empty);
        var text = new StringBuilder("puck.emit.v3\n").Append(platform).Append('\n')
            .Append(Bodies.Own.Of(f).Text).Append('\n');
        foreach (var name in Bodies.Own.Of(f).Uses) {
            text.Append(name).Append(' ');
            if (module.Externals.FirstOrDefault(e => e.Name == name) is { } e) text.Append(Printer.Print(bare with { Externals = new[] { e } }));
            else if (module.Tables.FirstOrDefault(t => t.Name == name) is { } t) text.Append($"table {t.Element} {(Tableless ? t.Values.Count : string.Join(',', t.Values))}");
            else if (module.Cells.Contains(name)) text.Append("cell");
            else if (module.Functions.FirstOrDefault(g => g.Name == name) is { } g) text.Append($"fn {g.Inbound} {g.Effect}");
            text.Append('\n');
        }
        return Bodies.Hash(text.ToString());
    }
}
