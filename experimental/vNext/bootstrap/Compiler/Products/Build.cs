using System.Diagnostics;
using System.Text;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Records per-stage elapsed times for a compile in first-run order.</summary>
/// <remarks>
/// Subtracting nested stage durations yields exclusive time per stage. Modules generate code side by side (<see cref="Builder.Build"/>), so the
/// stages of a build can sum to more than it took.
/// </remarks>
public sealed class Stages(CancellationToken stop = default) {
    readonly OrderedDictionary<string, TimeSpan> times = new(StringComparer.Ordinal);
    readonly ThreadLocal<Stack<TimeSpan>> inner = new(() => new());
    public IEnumerable<(string Name, TimeSpan Time)> All => times.Select(t => (t.Key, t.Value));

    public T Run<T>(string stage, Func<T> work) {
        stop.ThrowIfCancellationRequested();
        var start = Stopwatch.GetTimestamp();
        var nested = inner.Value!;
        nested.Push(TimeSpan.Zero);
        try {
            return work();
        } finally {
            var whole = Stopwatch.GetElapsedTime(start);
            var within = nested.Pop();
            Add(stage, whole - within);
            if (nested.Count > 0) nested.Push(nested.Pop() + whole);
        }
    }

    public void Run(string stage, Action work) => Run(stage, () => { work(); return 0; });

    public void Add(string stage, TimeSpan time) {
        lock (times) times[stage] = times.GetValueOrDefault(stage) + time;
    }

    public override string ToString() => string.Join(", ", All.Select(s => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{s.Name} {s.Time.TotalMilliseconds:0.00}")));
}

/// <summary>Compiled graphics pass with shader digests and packed byte offsets of sampled state fields.</summary>
public sealed record PassProduct(string Name, float[]? Clear, bool Depth, Blend Blend, Seq<(int Input, int Field, int Offset, int Size)> Fields, int Size, uint Vertices, uint Instances, Digest Vertex, Digest Fragment);

/// <summary>What code generation gives a module. No module that imports it reads any of this.</summary>
internal sealed record Generated(Digest Image, Digest UpperImage, Seq<PassProduct> Passes, Tiered<MachineCode> Machines, Pkm? Code, Pkm? UpperCode, IReadOnlyDictionary<Digest, byte[]> Shaders, IReadOnlyDictionary<Digest, byte[]> Bytes);

/// <summary>Compiled artifacts for one module. The composer consumes only these products and never reads source files.</summary>
public sealed record ModuleProduct(string Name, ModuleInterface Interface, LayoutDescriptor State, uint Tick, uint Migrate, Seq<string> Imports) {
    /// <summary>Code generation that runs beside the builds of other modules, or null for a product of the build cache. Reading its results waits for it.</summary>
    internal Task<Generated>? Making { get; init; }
    internal Generated? Made => Making?.GetAwaiter().GetResult();
    /// <summary>Digest of the image that every processor can run, or zero for a module without one.</summary>
    public Digest Image { get => Made is { } m ? m.Image : field; init; }
    /// <summary>Digest of the image for <see cref="Isa.Upper"/>: <see cref="Image"/> again where both targets have the same code.</summary>
    public Digest UpperImage { get => Made is { } m ? m.UpperImage : field; init; }
    public Seq<PassProduct> Passes { get => Made?.Passes ?? field; init; } = Seq<PassProduct>.Empty;
    /// <summary>Assembled machine code used by the composer to estimate tick duration and stack usage.</summary>
    public X64.MachineCode? Machine => Machines?.Low;
    /// <summary><see cref="Machine"/> for each target.</summary>
    internal Tiered<MachineCode>? Machines => Made?.Machines ?? (machines ??= LateMachines?.Invoke());
    Tiered<MachineCode>? machines;
    // Products loaded from the build cache populate these lazily on demand.
    internal Func<Tiered<MachineCode>>? LateMachines { get; init; }
    internal Func<Module>? LatePir { get; init; }
    internal Func<Pkm>? LateCode { get; init; }
    internal Func<Pkm>? LateUpperCode { get; init; }
    internal Func<ModuleSymbol>? LateSymbol { get; init; }
    /// <summary>Combined hash of the root function bodies used to build <see cref="Machines"/>.</summary>
    internal Digest MachineKey { get; init; }
    /// <summary>Cross-function dependency queries and digests recorded per function (<see cref="Compiler.Relied"/>).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<(string Question, Digest Answer)>> Relied { get; init; } = new Dictionary<string, IReadOnlyList<(string, Digest)>>();
    /// <summary>Entry functions emitted in image export order.</summary>
    internal IReadOnlyList<string> Roots { get; init; } = [];
    internal Seq<Seq<UInt128>>? Given { get; init; }
    /// <summary>Compiled SPIR-V shader modules keyed by stage body digest.</summary>
    internal IReadOnlyDictionary<Digest, byte[]> Shaders { get => Made?.Shaders ?? field; init; } = new Dictionary<Digest, byte[]>();
    /// <summary>Content digest of each function together with its transitive callees (<see cref="Compiler.Bodies"/>).</summary>
    public IReadOnlyDictionary<string, Digest> Bodies { get; init; } = new Dictionary<string, Digest>();
    /// <summary>Full build key covering all inputs that produced this module (<c>spec/plan.md §1</c>).</summary>
    public Digest BuildKey { get; init; }
    /// <summary>Session lookup key before revalidating queries. Includes source and applicable contract and migration inputs.</summary>
    internal Digest TextKey { get; init; }
    /// <summary>Encoded artifacts (image, interface, layouts, shaders) keyed by content digest.</summary>
    public IReadOnlyDictionary<Digest, byte[]> Bytes { get => Made?.Bytes ?? field; init; } = new Dictionary<Digest, byte[]>();
    /// <summary>Lowered PIR module. Source spans may be stale in long-lived sessions after comment-only edits; <c>ask</c> compiles fresh.</summary>
    public Module? Pir { get => field ??= LatePir?.Invoke(); init; }
    /// <summary>Loadable image, or null for a module with non-Puck externals, which must be linked into an executable (<c>spec/image.md §1</c>).</summary>
    public Pkm? Code => Made is { } m ? m.Code : code ??= LateCode?.Invoke();
    Pkm? code;
    /// <summary><see cref="Code"/> as <see cref="UpperImage"/> names it.</summary>
    public Pkm? UpperCode => Made is { } m ? m.UpperCode : upperCode ??= LateUpperCode?.Invoke();
    Pkm? upperCode;
    /// <summary>This module's image with the digest <paramref name="image"/>, or null if it is not one of its two.</summary>
    public Pkm? Of(Digest image) => image == Image ? Code : image == UpperImage ? UpperCode : null;
    /// <summary>Signatures of private functions and test blocks encoded in the module interface format.</summary>
    public ModuleInterface? Internals { get => internals ??= LateInternals?.Invoke(); init => internals = value; }
    ModuleInterface? internals;
    internal Func<ModuleInterface?>? LateInternals { get; init; }
    /// <summary>Looks up the signature of an exported function, generic specialization, private function or test block.</summary>
    public InterfaceExport? Signature(string name) => Interface.Exports.FirstOrDefault(e => e.Name == name)
        ?? Interface.Generics.SelectMany(g => g.Versions).Select(v => v.As).FirstOrDefault(e => e.Name == name)
        ?? Internals?.Exports.FirstOrDefault(e => e.Name == name);
    /// <summary>What the checker in C# made of the module. A product of the checker in Puck has none, and whoever asks for it says so.</summary>
    public ModuleSymbol? Symbol { get => symbol ??= LateSymbol?.Invoke() ?? (ByPuck ? throw new InvalidOperationException($"something asks for what C# made of `{Name}`, which is of the checker in Puck") : null); init => symbol = value; }
    /// <summary>Whether the checker in Puck took the module.</summary>
    internal bool ByPuck { get; init; }
    ModuleSymbol? symbol;
    /// <summary>Returns whether the currently materialized symbol is <paramref name="of"/> without invoking the lazy checker.</summary>
    internal bool Was(ModuleSymbol of) => symbol == of;
    /// <summary>Source file this product was built from.</summary>
    internal Source? Source { get; init; }
    /// <summary>Cross-module queries recorded during checking (<see cref="Doors"/>).</summary>
    internal IReadOnlyList<(string Question, Digest Answer)> Asked { get; init; } = [];
    /// <summary>Cross-module function queries recorded during code generation.</summary>
    internal IReadOnlyList<(string Question, Digest Answer)> Calls { get; init; } = [];
    /// <summary>Cached constant-evaluation results.</summary>
    internal IReadOnlyDictionary<(Digest Body, string Given), System.Numerics.BigInteger[][]>? Answers { get; init; }
    /// <summary>Checked module with test functions, or null when absent or already covered by cached results.</summary>
    public ModuleSymbol? Examples { get; init; }
    /// <summary>Checks the module with its test functions, for one who needs them also where <see cref="Examples"/> has none.</summary>
    internal Func<ModuleSymbol?>? LateExamples { get; init; }
    /// <summary>What the tools ask of the code beyond the interface.</summary>
    internal Inside Inside { get => inside ??= LateInside?.Invoke() ?? Inside.Of(Symbol!); init => inside = value; }
    Inside? inside;
    internal Func<Inside>? LateInside { get; init; }
    /// <summary>The module as it is written.</summary>
    internal Syntax Syntax { get => syntax ?? Inside.Syntax; init => syntax = value; }
    Syntax? syntax;
    /// <summary>The blocks of tests as they were checked, or null for a module without one.</summary>
    internal Tests? Tests { get => tests ??= LateTests?.Invoke() ?? (Examples is { } checkedBlocks ? Tests.Of(checkedBlocks) : null); init => tests = value; }
    Tests? tests;
    internal Func<Tests?>? LateTests { get; init; }
    /// <summary>What the names in the code and in the blocks of tests stand for, where the checker gave that with the module (<see cref="Session.NamesOf"/>).</summary>
    internal Func<IReadOnlyCollection<Reference>>? LateNames { get; init; }
    /// <summary>The code with a note of every assignment and return, before any pass, and the places where each script waits. <c>puckc why</c> plays it.</summary>
    internal (Module Pir, Front.ScriptWait[] Waits) Explained => explained ??= LateExplained?.Invoke() ?? (Lowering.Explained(Symbol!, Given), Both.WaitsOf(Symbol!));
    (Module, Front.ScriptWait[])? explained;
    internal Func<(Module, Front.ScriptWait[])>? LateExplained { get; init; }
    /// <summary>Whether this check reused passing tests from the on-disk cache.</summary>
    internal bool TestsCached { get; init; }
    /// <summary>What the tests of this module can reach, or null for a module without a block.</summary>
    internal Reach? Reached { get; init; }
    /// <summary>Cross-module queries recorded while checking examples.</summary>
    internal IReadOnlyList<(string Question, Digest Answer)> ExamplesAsked { get; init; } = [];
    /// <summary>Normalized <c>migrate</c> tokens used to derive a per-instance completion marker in the plan (<c>spec/plan.md §6</c>).</summary>
    internal string? Migrated { get; init; }
    /// <summary>Informational diagnostic explaining why a <c>migrate</c> block does not run.</summary>
    internal Diagnostic? Remark { get; init; }
    /// <summary>Callback invoked when this module's examples pass.</summary>
    internal Action? Held { get; init; }
    /// <summary>Diagnostics reported in this module's examples.</summary>
    public IReadOnlyList<Diagnostic> Aside { get; init; } = [];
    /// <summary>Export ordinal of <c>begin</c> in the image, or <see cref="Block.None"/>.</summary>
    public uint Begin { get; init; } = Block.None;
    public bool Migrates => Migrate != Block.None;
    /// <summary>Name of the declared interface implemented by this module, or null.</summary>
    public string? Implements { get; init; }
    public IReadOnlySet<string> Takes { get; init; } = new HashSet<string>();
    public bool Allows(ModuleProduct m) => !m.Interface.Raw || m.Name == Name || Takes.Contains(m.Name);

    /// <summary>Whether callers may include these bodies. Raw modules, interface implementations, shared cells and dependencies that must stay separate prevent this.</summary>
    internal bool Travels { get; init; }

    /// <summary>Returns reachable modules once each in DFS import order.</summary>
    internal static List<ModuleProduct> Reach(IEnumerable<string> roots, Func<string, ModuleProduct?> find) {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var reached = new List<ModuleProduct>();
        void Visit(string name) {
            if (!seen.Add(name) || find(name) is not { } module) return;
            reached.Add(module);
            foreach (var import in module.Imports) Visit(import);
        }
        foreach (var root in roots) Visit(root);
        return reached;
    }
}

/// <summary>What a build reads of a checked module, whichever checker that was.</summary>
/// <param name="Face">Makes the interface that others see, which is that of the declaration where the module implements one.</param>
/// <param name="Exported">The functions of the image in its order, and then <paramref name="Asked"/>, the entries of those that other worlds ask.</param>
/// <param name="Open">The first exported function whose callers need its body, with what makes it so, or null.</param>
/// <param name="Passes">The drawings, asked for where shaders are made.</param>
sealed record Checked(string Name, Syntax Syntax, Module Pir, Func<ModuleInterface> Face, LayoutDescriptor? State, IReadOnlyList<string> Exported, IReadOnlyList<string> Asked,
    bool Ticks, bool Begins, bool Migrates, Seq<string> Imports, (string Name, string What)? Open, Func<IReadOnlyList<PassShape>> Passes) {
    public IReadOnlyDictionary<string, IReadOnlyList<(string Question, Digest Answer)>> Relied { get; init; } = new Dictionary<string, IReadOnlyList<(string, Digest)>>();
    public ModuleSymbol? Symbol { get; init; }
}

/// <summary>A drawing or a kernel before its shaders are made, which are the functions <paramref name="Vertex"/>, also of a kernel, and <paramref name="Fragment"/>.</summary>
sealed record PassShape(PassProduct Of, string Vertex, string? Fragment);

/// <summary>Compiles one checked module into its build artifacts.</summary>
public static class Builder {
    /// <summary>Computes the source digest (<c>spec/plan.md §1</c>) from tokens and line breaks, omitting <c>example</c> blocks unless <paramref name="examples"/> is true.</summary>
    public static Digest Source(Syntax module, string name, bool examples = false) => BuildKey.Source(name, Encoding.UTF8.GetBytes(Told(module, examples)));

    /// <summary>Computes a module build key from its compiler, source, and recorded dependencies (<see cref="Doors.Asked"/> and called functions).</summary>
    public static Digest Key(Digest compiler, Digest source, IEnumerable<(string Name, Digest Of)> from) => BuildKey.Of(source, compiler, BuildKey.Target, "", from);

    internal static string Tokens(Syntax s) => string.Join(' ', Enumerable.Range(s.First, s.End - s.First).Select(i => s.TextOf(s.Tree.TokenAt(i))));

    static string Told(Syntax module, bool all) {
        var (tree, told) = (module.Tree, new StringBuilder(module.Span.Length));
        var examples = new Queue<Syntax>(all ? [] : module.All(SyntaxKind.Example));
        var newline = false;
        for (var i = module.First; i < module.End; i++) {
            var t = tree.TokenAt(i);
            newline |= tree.Source.Text.AsSpan(t.Start - t.Trivia, t.Trivia).Contains('\n');
            if (examples.TryPeek(out var e) && i == e.First) {
                i = examples.Dequeue().End - 1;
                continue;
            }
            if (i > module.First) {
                told.Append(newline ? '\n' : ' ');
            }
            newline = false;
            told.Append(tree.Source.Text, t.Start, t.Length);
        }
        return told.Append('\n').ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
    }

    /// <summary>Lowers a checked module, and generates its code: on another thread if <paramref name="beside"/> is set, where a refusal reaches whoever reads the code. Without <paramref name="coded"/> it makes none.</summary>
    public static ModuleProduct Build(ModuleSymbol symbol, Func<string, ModuleInterface?> faces, Stages stages, DeclaredInterface? implemented, IReadOnlyDictionary<string, ModuleProduct> below, ModuleProduct? before, Shelf? shelf = null, Seq<Seq<UInt128>>? given = null, Pieces? pieces = null, bool beside = false, bool coded = true) {
        var relied = Compiler.Relied.Of(symbol, faces, below);
        var pir = given is null && before?.Was(symbol) == true ? before.Pir! : Lowering.Lower(symbol, given, stages, below.Values);
        if (Both.Mixes) relied = Compiler.Relied.With(pir, relied, faces, below);
        Compiler.Relied.Refuse(pir, symbol.Name, relied);
        // The declaration fixes the binding hash. The module still reports its own raw status.
        return Build(new Checked(symbol.Name, symbol.Syntax, pir, () => implemented is null ? FaceOf(symbol) : InterfaceChecker.Conform(FaceOf(symbol), implemented), symbol.State, ExportsOf(symbol),
            [.. symbol.Functions.Where(f => f.Asker is not null).Concat(symbol.Functions.Where(f => f.Script is { Exported: true })).Select(f => f.Name)],
            symbol.Tick is not null, symbol.Begin is not null, symbol.Migrate is not null, symbol.Imports.Concat(symbol.Through).ToArray(),
            symbol.Functions.FirstOrDefault(f => f.Of is { Syntax.Exported: true } || f.Exported && (f.Any.Count > 0 || f.Parameters.Any(p => p.Type is Ty.Behaviour))) is { } open
                ? (open.Of?.Name ?? open.Name, open.Of is not null ? "generic function" : open.Any.Count == 0 ? "a function that takes behaviour," : "a function that leaves a type open,") : null,
            () => [.. symbol.Passes.Select(p => Shape(symbol, p))]) { Relied = relied, Symbol = symbol }, faces, stages, implemented, below, before, shelf, given, pieces, beside, coded) with {
            LateInternals = Once<ModuleInterface?>(() => PrivateFaceOf(symbol)),
        };
    }

    /// <summary>Generates the code of a module that either checker took.</summary>
    internal static ModuleProduct Build(Checked of, Func<string, ModuleInterface?> faces, Stages stages, DeclaredInterface? implemented, IReadOnlyDictionary<string, ModuleProduct> below, ModuleProduct? before, Shelf? shelf = null, Seq<Seq<UInt128>>? given = null, Pieces? pieces = null, bool beside = false, bool coded = true) {
        var pir = of.Pir;
        var raw = of.Syntax.Child(SyntaxKind.Raw) is not null;
        var bodies = stages.Run("hash", () => Bodies.Of(pir, e => BodyOf(e, below)));
        var travels = !raw && implemented is null && pir.Cells.Count == 0 && pir.Externals.All(e => Travels(e, below));
        if (!travels && of.Open is var (copied, what)) {
            var why = implemented is not null ? "this module implements an interface" : raw ? "this module is `raw`"
                : $"this module calls non-inlinable `{pir.Externals.First(e => !Travels(e, below)).Library}`";
            throw new Refusal("T040", $"Cannot export {what} `{copied}` because {why}; export it from a module whose bodies can be inlined");
        }
        var state = of.State ?? new LayoutDescriptor(LayoutRule.State, new StructType());
        var exported = of.Exported;
        // Keep `begin` and `migrate` after public exports so only plan operations refer to those ordinals. The entries of askable functions come before them.
        string[] asked = [.. of.Asked.Select(f => f + FunctionSymbol.Asked)];
        string[] hidden = [.. asked, .. of.Begins ? ["begin"] : Array.Empty<string>(), .. of.Migrates ? ["migrate"] : Array.Empty<string>()];
        string[] roots = [.. exported, .. hidden];
        var hollow = Hollowed(pir);
        // Non-traveling modules stay behind call slots, so their bodies do not affect this module's machine key.
        var alone = coded ? stages.Run("hash", () => Bodies.Of(hollow, e => Travels(e, below) ? BodyOf(e, below) : null)) : bodies;
        var machineKey = Bodies.Hash(string.Join('\n', roots.Select(r => $"{r} {alone[r]}")));
        var face = of.Face();
        // Only the source of the task is kept with the product, and not the work, which holds the product before.
        var making = coded ? new TaskCompletionSource<Generated>() : null;
        // A recording numbers the functions it meets, and a test that watches the emitter is told of one after the other.
        if (making is null) {
        } else if (beside && CallRecords.Recorded is null && Emitter.Watch.Value is null) {
            ThreadPool.QueueUserWorkItem(_ => {
                try {
                    making.SetResult(Generate());
                } catch (Exception e) {
                    making.SetException(e);
                }
            });
        } else {
            making.SetResult(Generate());
        }
        return new ModuleProduct(of.Name, face, state, of.Ticks ? 0 : Block.None, of.Migrates ? (uint)(roots.Length - 1) : Block.None, of.Imports) {
            Making = making?.Task, Passes = making is null ? of.Passes().Select(p => p.Of).ToArray() : Seq<PassProduct>.Empty, Begin = of.Begins ? (uint)(exported.Count + asked.Length) : Block.None,
            Pir = pir, Given = given, MachineKey = machineKey, Roots = roots, Bodies = bodies, Symbol = of.Symbol, Relied = of.Relied,
            Travels = travels, Implements = implemented?.Name,
            Takes = of.Syntax.Child(SyntaxKind.Takes)?.All(SyntaxKind.Name).Select(n => n.Text).ToHashSet(StringComparer.Ordinal) ?? [],
        };

        Generated Generate() {
            Tiered<MachineCode> Compiled() {
                var made = Coded(hollow, roots, below, stages, pieces);
                shelf?.Keep("machine", machineKey, () => Records.Of(made));
                return made;
            }
            var code = before is not null && before.MachineKey == machineKey ? before.Machines! : KeptMachines(shelf, machineKey) ?? Compiled();
            // Link each shader stage with its callees, including imports. Plans cannot bind shader calls at runtime.
            var shaders = new Dictionary<Digest, byte[]>();
            byte[] Shader(string stage) {
                if (!shaders.TryGetValue(bodies[stage], out var made)) {
                    made = before?.Shaders.GetValueOrDefault(bodies[stage]) ?? shelf?.Take("shader", bodies[stage]);
                    if (made is null) {
                        made = stages.Run("emit", () => Front.Shader(Bodies.Linked(pir, [stage], name => below.GetValueOrDefault(name)?.Pir, true), stage));
                        shelf?.Keep("shader", bodies[stage], () => made);
                    }
                    shaders.Add(bodies[stage], made);
                }
                return made;
            }
            var shapes = of.Passes();
            var stagesOf = shapes.Select(p => (Vertex: Shader(p.Vertex), Fragment: p.Fragment is { } fragment ? Shader(fragment) : null)).ToArray();
            return stages.Run("link", () => {
                var bytes = new Dictionary<Digest, byte[]>();
                Digest Add(byte[] b) {
                    var d = Digest.Of(b);
                    bytes[d] = b;
                    return d;
                }
                bytes[face.Hash] = face.Encode();
                var exports = roots.Select(r => (r, Linker.SignatureOf(pir.Functions.First(f => f.Name == r)))).ToList();
                Pkm? Image(MachineCode code) => pir.Externals.Any(e => e.Convention != Convention.Puck) ? null : Linker.Image(code, face.BindingHash, exports, e => {
                    var target = faces(e.Library)!;
                    return (target.BindingHash, (uint)target.Exports.ToList().FindIndex(x => x.Name == e.Symbol));
                }) with { Raw = face.Raw };
                var image = Image(code.Low);
                var bare = image?.Encode();
                var name = bare is null ? Digest.Zero : Add(bare);
                // A function can ask for its target and still come out the same, so the bytes decide.
                var (upper, upperName) = (image, name);
                if (!code.Alike && Image(code.Upper) is { } other && !other.Encode().AsSpan().SequenceEqual(bare)) {
                    upper = other with { Isa = Isa.Upper };
                    upperName = Add(upper.Encode());
                }
                Add(state.Encode());
                var passes = shapes.Zip(stagesOf, (p, s) => p.Of with { Vertex = Add(s.Vertex), Fragment = s.Fragment is null ? Digest.Zero : Add(s.Fragment) }).ToArray();
                return new Generated(name, upperName, passes, code, image, upper, shaders, bytes);
            });
        }
    }

    // Keep export ordinal slots stable while stubbing GPU-only helpers out of CPU images.
    static Module Hollowed(Module pir) => pir with { Functions = pir.Functions.Select(f => f.Effect == Effect.Gpu && f.Stage == Stage.None ? Versions.Hollow(f) : f).ToArray() };

    static Module Folded(Module hollow, IReadOnlyList<string> roots, IReadOnlyDictionary<string, ModuleProduct> below, Stages stages) {
        var linked = stages.Run("optimize", () => Bodies.Linked(hollow, roots, name => below.GetValueOrDefault(name) is { Travels: true } p ? p.Pir : null));
        return stages.Run("optimize", () => WorkedOut.In(linked));
    }

    /// <summary>What is decided about the long loops of <paramref name="function"/> in a module with a tick: whether they run on several cores, or why not.</summary>
    internal static IReadOnlyList<Splitting.Decision> Loops(ModuleProduct p, IReadOnlyDictionary<string, ModuleProduct> below, string function) {
        if (!p.Roots.Contains("tick")) return [];
        var (stages, whole) = (new Stages(), Folded(Hollowed(p.Pir!), p.Roots, below, new Stages()));
        return Splitting.Decide(whole, p.Roots, stages, null, [.. whole.Functions.Where(f => f.Name.Split(Function.Made)[0] == function)]).Decisions;
    }

    static Tiered<MachineCode> Coded(Module hollow, IReadOnlyList<string> roots, IReadOnlyDictionary<string, ModuleProduct> below, Stages stages, Pieces? pieces) {
        var folded = Folded(hollow, roots, below, stages);
        var split = stages.Run("optimize", () => Splitting.Run(folded, roots, stages, pieces));
        var cpu = stages.Run("optimize", () => Inliner.Run(split, roots));
        Inliner.Refuse(cpu);
        // Instrument recorded functions after optimization and inlining; the inliner keeps their calls out-of-line.
        if (CallRecords.Recorded is { } recording) cpu = recording.Insert(cpu);
        return stages.Run("link", () => Linker.Both(cpu, roots, stages, pieces));
    }

    /// <summary>The machine code of a module for the baseline target, for a product that was made without it.</summary>
    internal static MachineCode Image(ModuleProduct p, IReadOnlyDictionary<string, ModuleProduct> below) => Coded(Hollowed(p.Pir!), p.Roots, below, new Stages(), null).Low;

    /// <summary>Reattaches lazy machine-code loading or recompilation to a product loaded from the build cache.</summary>
    internal static ModuleProduct Coded(ModuleProduct p, IReadOnlyDictionary<string, ModuleProduct> below, Stages stages, Shelf shelf, Pieces? pieces = null) =>
        p with { LateMachines = Once(() => KeptMachines(shelf, p.MachineKey) ?? Coded(Hollowed(p.Pir!), p.Roots, below, stages, pieces)) };

    /// <summary>The machine code in the build cache, or null. It does not hold what <see cref="Emitter.Keeps"/> asks for.</summary>
    static Tiered<MachineCode>? KeptMachines(Shelf? shelf, Digest key) => !Emitter.Keeps.Value && shelf?.Take("machine", key) is { } kept ? Records.Machines(kept) : null;

    /// <summary>Works something out once, however many threads and copies of a product ask for it.</summary>
    internal static Func<T> Once<T>(Func<T> make) {
        var late = new Lazy<T>(make);
        return () => late.Value;
    }

    static bool Travels(External e, IReadOnlyDictionary<string, ModuleProduct> below) => e.Convention == Convention.Puck && below.GetValueOrDefault(e.Library) is { Travels: true };
    /// <summary>Returns the callee body digest if available, or null for an unknown library or symbol.</summary>
    internal static Digest? BodyOf(External e, IReadOnlyDictionary<string, ModuleProduct> below) =>
        below.TryGetValue(e.Library, out var p) && p.Bodies.TryGetValue(e.Symbol, out var body) ? body : null;

    /// <summary>Builds the module interface without generating code.</summary>
    public static ModuleInterface FaceOf(ModuleSymbol symbol, DeclaredInterface? implemented = null) {
        return implemented?.Face.ForImplementation(symbol.Raw, InputsOf(symbol), NumbersOf(symbol)) ?? new ModuleInterface(symbol.Name,
            InputsOf(symbol),
            ExportsOf(symbol).Select(e => symbol.Functions.FirstOrDefault(f => f.Name == e) is { } f
                ? Shown(f, f.Any.Count > 0 ? Signature.Of([], []) : Checker.SignatureOf(f.Parameters.Select(p => symbol.Outward(p.Type)), symbol.Outward(f.Result)))
                // A tick receives its state pointer and TickEnv pointer (spec/abi.md §1).
                : new InterfaceExport(e, Signature.Of([Kind.Ptr, Kind.Ptr], []), new Ty[] { Ty.Ptr, Ty.Ptr }, Ty.None, Effect.Sim) { Names = Seq<string>.Empty }).ToArray(),
            symbol.Types.Values.ToArray(), symbol.Constants.Values.ToArray(), symbol.Raw) {
            Numbers = NumbersOf(symbol),
            Scripts = symbol.Functions.Where(f => f.Script is { Exported: true }).Select(f => f.Script!).Select(s => new InterfaceExport(s.Name, Signature.Of([], []), s.Parameters.Select(p => p.Type.Homed(symbol.Name)).ToArray(), s.Result.Homed(symbol.Name), Effect.Sim) {
                Names = s.Parameters.Select(p => p.Name).ToArray(), Asker = s.Asker,
            }).ToArray(),
            // Emit generics in source and language-type order regardless of call order.
            Generics = symbol.Functions.Where(f => f.Of is { Syntax.Exported: true }).GroupBy(f => f.Of!).OrderBy(g => g.Key.Syntax.First).Select(g => new InterfaceGeneric(g.Key.Name, g.Key.Type, g.Key.Span,
                g.Select(f => (Choice: new Choice(f.Chosen!.Value.Kind, f.Chosen.Value.Lanes), Of: f)).OrderBy(f => g.Key.Choices.ToList().IndexOf(f.Choice)).Select(f => (f.Choice, Shown(f.Of, Signature.Of([], [])))).ToArray())).ToArray(),
        };

        InterfaceExport Shown(FunctionSymbol f, Signature signature) => new(f.Name, signature, f.Parameters.Select(p => symbol.Outward(f.Told(p.Type))).ToArray(), symbol.Outward(f.Told(f.Result)), f.Effect) {
            Names = f.Names, Facts = f.Facts, Keeps = f.Keeps is { } keeps ? (Seq<KeptView>)keeps.Order().ToArray() : null, OutsideGpu = f.OutsideGpu?.Type, Asker = f.Asker,
        };
    }

    static Seq<(string, Ty)> InputsOf(ModuleSymbol symbol) => symbol.Inputs.Select(i => (i.Name, i.Type.Homed(symbol.Name))).ToArray();

    /// <summary>Builds the signatures of private authored functions and test blocks in interface format (PUCKIFC 0D), with the private constants of one number and the state.</summary>
    public static ModuleInterface PrivateFaceOf(ModuleSymbol symbol) {
        var exports = symbol.Functions
            .Where(f => f.Test is not null || Usuals.IsBlock(f.Name)
                || !f.Exported && f.Of is not { Syntax.Exported: true } && f.Syntax.Kind == SyntaxKind.Function && !f.Steps
                    && !f.Name.EndsWith(FunctionSymbol.Asked, StringComparison.Ordinal) && !f.Name.EndsWith(FunctionSymbol.Ask, StringComparison.Ordinal))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .Select(f => {
                var isTest = f.Test is not null || Usuals.IsBlock(f.Name);
                var ps = isTest ? f.Parameters.SkipLast(1).ToArray() : f.Parameters.ToArray();
                return new InterfaceExport(f.Name, Signature.Of([], []), ps.Select(p => f.Told(p.Type).Homed(symbol.Name)).ToArray(), f.Told(f.Result).Homed(symbol.Name), f.Effect) {
                    Names = ps.Select(p => p.Name).ToArray(), Facts = isTest ? Seq<Fact>.Empty : f.Facts,
                };
            }).ToArray();
        return new ModuleInterface(symbol.Name, Seq<(string, Ty)>.Empty, exports, symbol.Holds is { } state && !symbol.Types.ContainsKey("State") ? new[] { state } : Seq<Ty>.Empty, symbol.Worth.Values.Where(c => !symbol.Constants.ContainsKey(c.Name)).ToArray(), symbol.Raw);
    }

    static Seq<InterfaceConstant> NumbersOf(ModuleSymbol symbol) => symbol.Numbers.Select(n => new InterfaceConstant(n.Variable.Name, n.Variable.Type.Homed(symbol.Name), n.Start ?? Seq<UInt128>.Empty)).ToArray();

    static List<string> ExportsOf(ModuleSymbol symbol) => [.. symbol.Tick is null ? Array.Empty<string>() : ["tick"], .. symbol.Functions.Where(f => f.Exported).Select(f => f.Name)];

    static PassShape Shape(ModuleSymbol symbol, PassSymbol pass) {
        var (fields, size) = pass.Shown(symbol.State);
        return new(new PassProduct(pass.Name, pass.Clear, pass.Depth, pass.Blend, fields, size, (uint)(pass.Kernel is null ? pass.Draw : pass.Elements), (uint)(pass.Kernel is null ? pass.Instances : pass.Words), Digest.Zero, Digest.Zero), (pass.Kernel ?? pass.Vertex!).Name, pass.Kernel is null ? pass.Fragment!.Name : null);
    }

    /// <summary>Links a program and its imports into the code of a program of its own for <paramref name="platform"/>, of which <see cref="Front.Executable"/> makes a file.</summary>
    public static MachineCode Executable(ModuleProduct program, IReadOnlyDictionary<string, ModuleProduct> all, ExecutablePlatform platform) {
        var reached = ModuleProduct.Reach([program.Name], name => name == program.Name ? program : all[name]);
        foreach (var m in reached) {
            Require.That(program.Allows(m), "W013", $"Program `{program.Name}` does not allow raw module `{m.Name}`; add `{m.Name}` to `takes` or remove the dependency");
        }
        var modules = reached.Select(m => m.Pir!).ToList();
        var windows = platform == ExecutablePlatform.Windows;
        var (convention, library, symbol) = windows ? (Convention.Win64, "kernel32.dll", "ExitProcess") : (Convention.SysV, "libc.so.6", "exit");
        var main = modules[0];
        // Import the platform exit symbol automatically when the source does not declare it.
        if (modules.SelectMany(m => m.Externals).All(e => e.Symbol != symbol)) {
            main = main with { Externals = main.Externals.Append(new External(symbol, convention, library, symbol, windows ? null : "GLIBC_2.2.5", new[] { windows ? PType.U32 : PType.I32 }, Seq<PType>.Empty, false, Effect.Node)).ToArray() };
        }
        foreach (var e in modules.SelectMany(m => m.Externals).Where(e => e.Convention is not (Convention.Puck or Convention.C) && e.Convention != convention)) {
            throw new Refusal("ABI03", $"Function `{e.Name}` uses calling convention `{e.Convention.ToString().ToLowerInvariant()}`, but {platform} requires `{convention.ToString().ToLowerInvariant()}`");
        }
        // The executable fixes bindings between Puck modules, so the inliner can consider cross-module calls.
        var whole = Linker.Merge([main, .. modules.Skip(1)]);
        whole = Inliner.Run(whole, ["entry", .. whole.Externals.Where(e => e.Symbol == symbol).Select(e => e.Name)]);
        return Linker.Compile(whole, [Thunks.ProcessStart], true, platform: convention);
    }
}
