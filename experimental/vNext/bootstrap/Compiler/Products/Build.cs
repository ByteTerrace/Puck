using System.Diagnostics;
using System.Text;
using Puck.Compiler.X64;
using Puck.Executables;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>A compile's stages and the time each took, in the order they first ran.</summary>
public sealed class Stages(CancellationToken stop = default) {
    readonly OrderedDictionary<string, TimeSpan> times = new(StringComparer.Ordinal);
    public IEnumerable<(string Name, TimeSpan Time)> All => times.Select(t => (t.Key, t.Value));

    public T Run<T>(string stage, Func<T> work) {
        stop.ThrowIfCancellationRequested();
        var start = Stopwatch.GetTimestamp();
        try {
            return work();
        } finally {
            Add(stage, Stopwatch.GetElapsedTime(start));
        }
    }

    public void Add(string stage, TimeSpan time) => times[stage] = times.GetValueOrDefault(stage) + time;

    public override string ToString() => string.Join(", ", All.Select(s => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{s.Name} {s.Time.TotalMilliseconds:0.00}")));
}

/// <summary>A pass: its shaders, and the state fields it shows with where each lies in the bytes that are copied for it.</summary>
public sealed record PassProduct(string Name, float[]? Clear, bool Depth, Blend Blend, Seq<(int Input, int Field, int Offset, int Size)> Fields, int Size, uint Vertices, uint Instances, Digest Vertex, Digest Fragment);

/// <summary>
/// What one module compiles to. The composer reads names and layouts only, never source, so anything that has these
/// products (a channel, a vector) composes the same plan.
/// </summary>
public sealed record ModuleProduct(string Name, ModuleInterface Interface, Digest Image, LayoutDescriptor State,
    uint Tick, uint Migrate, Seq<PassProduct> Passes, Seq<string> Imports) {
    /// <summary>The machine code before it is an image: by it the composer reckons a tick's time and the stack.</summary>
    internal X64.MachineCode? Machine { get => field ??= LateMachine?.Invoke(); init; }
    // A product from the shelf reads or makes these when somebody asks.
    internal Func<X64.MachineCode>? LateMachine { get; init; }
    internal Func<Module>? LatePir { get; init; }
    internal Func<Pkm>? LateCode { get; init; }
    internal Func<ModuleSymbol>? LateSymbol { get; init; }
    /// <summary>The hashes of the functions that it was made from.</summary>
    internal Digest MachineKey { get; init; }
    /// <summary>The functions that its image is entered by, in their order there.</summary>
    internal IReadOnlyList<string> Roots { get; init; } = [];
    /// <summary>The shaders, each by the hash of its stage.</summary>
    internal IReadOnlyDictionary<Digest, byte[]> Shaders { get; init; } = new Dictionary<Digest, byte[]>();
    /// <summary>The hash of each function with all that it comes to (<see cref="Compiler.Bodies"/>).</summary>
    public IReadOnlyDictionary<string, Digest> Bodies { get; init; } = new Dictionary<string, Digest>();
    /// <summary>The key of all that it was made from (spec/plan.md §1).</summary>
    public Digest BuildKey { get; init; }
    /// <summary>The key of its text: a session looks a module up by it, and then asks its questions again (<see cref="Doors"/>).</summary>
    internal Digest TextKey { get; init; }
    /// <summary>Every product's bytes by their hash: the image, the interface, the layouts, the shaders.</summary>
    public IReadOnlyDictionary<Digest, byte[]> Bytes { get; init; } = new Dictionary<Digest, byte[]>();
    /// <summary>Its functions. Their marks, and the machine code's lines, are places in the text that they were lowered from. In a session that lives on a comment may have
    /// moved them since: only <c>ask</c> reads them, which compiles once.</summary>
    public Module? Pir { get => field ??= LatePir?.Invoke(); init; }
    /// <summary>The image, or null for a module that imports from the OS: only a program does that (spec/image.md §1), so
    /// such a module has an interface and PIR to link, and no image.</summary>
    public Pkm? Code { get => field ??= LateCode?.Invoke(); init; }
    /// <summary>The checked module: where a composer's refusal points.</summary>
    public ModuleSymbol? Symbol { get => symbol ??= LateSymbol?.Invoke(); init => symbol = value; }
    ModuleSymbol? symbol;
    /// <summary>Whether it was made from this checked module.</summary>
    internal bool Was(ModuleSymbol of) => symbol == of;
    /// <summary>Where its text stands.</summary>
    internal Source? Source { get; init; }
    /// <summary>What its check asked other modules, with the answers: the check stands while they do (<see cref="Doors"/>).</summary>
    internal IReadOnlyList<(string Question, Digest Answer)> Asked { get; init; } = [];
    /// <summary>The same for the functions of others that its code calls: the product stands while these do.</summary>
    internal IReadOnlyList<(string Question, Digest Answer)> Calls { get; init; } = [];
    /// <summary>What its constants were worked out to.</summary>
    internal IReadOnlyDictionary<(Digest Body, string Given), System.Numerics.BigInteger[][]>? Answers { get; init; }
    /// <summary>The module with its examples as functions, when it has any: what a test runs, and no product is made of.</summary>
    public ModuleSymbol? Examples { get; init; }
    /// <summary>What was asked of others for its examples, with the answers: what was found of them stands while these do.</summary>
    internal IReadOnlyList<(string Question, Digest Answer)> ExamplesAsked { get; init; } = [];
    /// <summary>The migrate in its text, token for token: what a plan remembers, so that it runs once (spec/plan.md §6).</summary>
    internal string? Migrated { get; init; }
    /// <summary>That its migrate does not run, and why.</summary>
    internal Diagnostic? Remark { get; init; }
    /// <summary>What to call when its examples have been tried and hold.</summary>
    internal Action? Held { get; init; }
    /// <summary>What is wrong with the examples.</summary>
    public IReadOnlyList<Diagnostic> Aside { get; init; } = [];
    /// <summary>The ordinal of its begin in the image.</summary>
    public uint Begin { get; init; } = Block.None;
    public bool Migrates => Migrate != Block.None;
    /// <summary>The declared interface this module implements, or null: it binds by the declared hash.</summary>
    public string? Implements { get; init; }
    public IReadOnlySet<string> Takes { get; init; } = new HashSet<string>();
    public bool Allows(ModuleProduct m) => !m.Interface.Raw || m.Name == Name || Takes.Contains(m.Name);

    /// <summary>
    /// Whether its functions may be put into another module's image: what they do is all in their PIR. A raw module's stay where the composer and
    /// the launcher find them by its mark, and a cell is one for all who reach it.
    /// </summary>
    internal bool Travels { get; init; }

    /// <summary>Each module once, in the order its code is first reached through imports.</summary>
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

/// <summary>Compiles one checked module to its products.</summary>
public static class Builder {
    /// <summary>
    /// The hash of a module's text (spec/plan.md §1). It has what can change a product: the tokens, and where lines begin. Its examples are in it only where they are asked for.
    /// </summary>
    public static Digest Source(Syntax module, string name, bool examples = false) => BuildKey.Source(name, Encoding.UTF8.GetBytes(Told(module, examples)));

    /// <summary>
    /// A module's key over its text and what it is made from besides: what its check asked of others (<see cref="Doors.Asked"/>), and what its code calls there.
    /// </summary>
    public static Digest Key(Digest compiler, Digest source, IEnumerable<(string Name, Digest Of)> from) => BuildKey.Of(source, compiler, BuildKey.Target, "", from);

    static Function Hollow(Function f) => f with {
        ParamBindings = Seq<Puck.Pir.Binding?>.Empty, Results = Seq<PType>.Empty, ResultBindings = Seq<Puck.Pir.Binding?>.Empty, Effect = Effect.Present,
        Body = new Region(Seq<Value>.Empty, new Instr[] { new Return(Seq<Value>.Empty) }),
    };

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

    public static ModuleProduct Build(ModuleSymbol symbol, IReadOnlyDictionary<string, ModuleInterface> imports, Stages stages, DeclaredInterface? implemented, IReadOnlyDictionary<string, ModuleProduct> below, ModuleProduct? before, Shelf? shelf = null, Seq<Seq<UInt128>>? given = null) {
        var pir = given is null && before?.Was(symbol) == true ? before.Pir! : stages.Run("lower", () => Lowering.Lower(symbol, given));
        var bodies = stages.Run("hash", () => Bodies.Of(pir, e => BodyOf(e, below)));
        var travels = !symbol.Raw && implemented is null && pir.Cells.Count == 0 && pir.Externals.All(e => Travels(e, below));
        if (!travels && symbol.Functions.FirstOrDefault(f => f.Of is { Syntax.Exported: true }) is { } copied) {
            var why = implemented is not null ? "this module implements an interface, so its own stays in it"
                : $"this module calls {pir.Externals.First(e => !Travels(e, below)).Library}, whose code stays where it is";
            throw new Refusal("T040", $"'{copied.Of!.Name}' is for several types, so its code goes into its callers', and {why}; export it from a module that does without");
        }
        var state = symbol.State ?? new LayoutDescriptor(LayoutRule.State, new StructType());
        var exported = ExportsOf(symbol);
        // The composer's alone, behind the exports: no importer sees a begin, or a migrate, which stands between two versions of one module.
        string[] hidden = [.. symbol.Begin is null ? Array.Empty<string>() : ["begin"], .. symbol.Migrate is null ? Array.Empty<string>() : ["migrate"]];
        string[] roots = [.. exported, .. hidden];
        var hollow = Hollowed(pir);
        // What a module that does not travel does changes no code here: it stays a call through a slot.
        var alone = stages.Run("hash", () => Bodies.Of(hollow, e => Travels(e, below) ? BodyOf(e, below) : null));
        var machineKey = Bodies.Hash(string.Join('\n', roots.Select(r => $"{r} {alone[r]}")));
        MachineCode Compiled() {
            var made = Coded(hollow, roots, below, stages);
            shelf?.Keep("machine", machineKey, () => Records.Of(made));
            return made;
        }
        var code = before is not null && before.MachineKey == machineKey ? before.Machine! : shelf?.Take("machine", machineKey) is { } kept ? Records.Machine(kept) : Compiled();
        // The declaration fixes the binding hash. The module still reports its own raw status.
        var face = implemented is null ? FaceOf(symbol) : InterfaceChecker.Conform(FaceOf(symbol), implemented);
        // One SPIR-V module per stage (P2's back end): each entry on its own, its calls inlined, an import's too: no plan binds a shader.
        var shaders = new Dictionary<Digest, byte[]>();
        byte[] Shader(string stage) {
            if (!shaders.TryGetValue(bodies[stage], out var made)) {
                made = before?.Shaders.GetValueOrDefault(bodies[stage]) ?? shelf?.Take("shader", bodies[stage]);
                if (made is null) {
                    made = stages.Run("spir-v", () => SpirV.Backend.Compile(Bodies.Linked(pir, [stage], name => below.GetValueOrDefault(name)?.Pir, true), stage));
                    shelf?.Keep("shader", bodies[stage], () => made);
                }
                shaders.Add(bodies[stage], made);
            }
            return made;
        }
        var stagesOf = symbol.Passes.Select(p => (Vertex: Shader(p.Vertex!.Name), Fragment: Shader(p.Fragment!.Name))).ToArray();
        return stages.Run("image", () => {
            var bytes = new Dictionary<Digest, byte[]>();
            Digest Add(byte[] b) {
                var d = Digest.Of(b);
                bytes[d] = b;
                return d;
            }
            bytes[face.Hash] = face.Encode();
            var exports = roots.Select(r => (r, Linker.SignatureOf(pir.Functions.First(f => f.Name == r)))).ToList();
            var image = pir.Externals.Any(e => e.Convention != Convention.Puck) ? null : Linker.Image(code, face.BindingHash, exports, e => {
                var target = imports[e.Library];
                return (target.BindingHash, (uint)target.Exports.ToList().FindIndex(x => x.Name == e.Symbol));
            }) with { Raw = face.Raw };
            var name = image is null ? Digest.Zero : Add(image.Encode());
            Add(state.Encode());
            var passes = symbol.Passes.Zip(stagesOf, (p, s) => Pass(symbol, p, s.Vertex, s.Fragment, Add)).ToArray();
            var last = (uint)(exports.Count - 1);
            return new ModuleProduct(symbol.Name, face, name, state, symbol.Tick is null ? Block.None : 0, symbol.Migrate is null ? Block.None : last, passes,
                symbol.Imports.ToArray()) {
                Begin = symbol.Begin is null ? Block.None : (uint)exported.Count,
                Bytes = bytes, Pir = pir, Code = image, Machine = code, MachineKey = machineKey, Roots = roots, Shaders = shaders, Bodies = bodies, Symbol = symbol,
                Travels = travels, Implements = implemented?.Name,
                Takes = symbol.Syntax.Child(SyntaxKind.Takes)?.All(SyntaxKind.Name).Select(n => n.Text).ToHashSet(StringComparer.Ordinal) ?? [],
            };
        });
    }

    // An export keeps its place in the image. One that is a shader's has no code there, and nothing that the checker lets pass calls it.
    static Module Hollowed(Module pir) => pir with { Functions = pir.Functions.Select(f => f.Effect == Effect.Gpu && f.Stage == Stage.None ? Hollow(f) : f).ToArray() };

    static MachineCode Coded(Module hollow, IReadOnlyList<string> roots, IReadOnlyDictionary<string, ModuleProduct> below, Stages stages) {
        var cpu = stages.Run("inline", () => Inliner.Run(WorkedOut.In(Bodies.Linked(hollow, roots, name => below.GetValueOrDefault(name) is { Travels: true } p ? p.Pir : null)), roots));
        Inliner.Refuse(cpu);
        return stages.Run("x86-64", () => Linker.Compile(cpu, roots, false));
    }

    /// <summary>A product from the shelf with its machine code, which lies there too or is made again.</summary>
    internal static ModuleProduct Coded(ModuleProduct p, IReadOnlyDictionary<string, ModuleProduct> below, Stages stages, Shelf shelf) =>
        p with { LateMachine = () => shelf.Take("machine", p.MachineKey) is { } kept ? Records.Machine(kept) : Coded(Hollowed(p.Pir!), p.Roots, below, stages) };

    static bool Travels(External e, IReadOnlyDictionary<string, ModuleProduct> below) => e.Convention == Convention.Puck && below.GetValueOrDefault(e.Library) is { Travels: true };
    /// <summary>The hash of a function of another module, or null for one of a declared interface.</summary>
    internal static Digest? BodyOf(External e, IReadOnlyDictionary<string, ModuleProduct> below) =>
        below.TryGetValue(e.Library, out var p) && p.Bodies.TryGetValue(e.Symbol, out var body) ? body : null;

    /// <summary>A checked module's interface, which no code is needed for.</summary>
    public static ModuleInterface FaceOf(ModuleSymbol symbol, DeclaredInterface? implemented = null) {
        return implemented?.Face.ForImplementation(symbol.Raw, InputsOf(symbol), NumbersOf(symbol)) ?? new ModuleInterface(symbol.Name,
            InputsOf(symbol),
            ExportsOf(symbol).Select(e => symbol.Functions.FirstOrDefault(f => f.Name == e) is { } f
                ? Shown(f, Checker.SignatureOf(f.Parameters.Select(p => symbol.Outward(p.Type)), symbol.Outward(f.Result)))
                // A tick takes its state and its TickEnv (spec/abi.md §1).
                : new InterfaceExport(e, Signature.Of([Kind.Ptr, Kind.Ptr], []), new Ty[] { Ty.Ptr, Ty.Ptr }, Ty.None, Effect.Sim) { Names = Seq<string>.Empty }).ToArray(),
            symbol.Types.Values.ToArray(), symbol.Constants.Values.ToArray(), symbol.Raw) {
            Numbers = NumbersOf(symbol),
            // In the order of the source and of the language's types, whatever was called first.
            Generics = symbol.Functions.Where(f => f.Of is { Syntax.Exported: true }).GroupBy(f => f.Of!).OrderBy(g => g.Key.Syntax.First).Select(g => new InterfaceGeneric(g.Key.Name, g.Key.Type,
                g.OrderBy(f => g.Key.Kinds.ToList().IndexOf(f.Chosen!.Value.Kind)).Select(f => (f.Chosen!.Value.Kind, Shown(f, Signature.Of([], [])))).ToArray())).ToArray(),
        };

        InterfaceExport Shown(FunctionSymbol f, Signature signature) => new(f.Name, signature, f.Parameters.Select(p => symbol.Outward(p.Type)).ToArray(), symbol.Outward(f.Result), f.Effect) {
            Names = f.Names, End = f.End, OutsideGpu = f.OutsideGpu?.Type,
        };
    }

    static Seq<(string, Ty)> InputsOf(ModuleSymbol symbol) => symbol.Inputs.Select(i => (i.Name, i.Type.Homed(symbol.Name))).ToArray();

    static Seq<InterfaceConstant> NumbersOf(ModuleSymbol symbol) => symbol.Numbers.Select(n => new InterfaceConstant(n.Variable.Name, n.Variable.Type.Homed(symbol.Name), n.Start ?? Seq<UInt128>.Empty)).ToArray();

    static List<string> ExportsOf(ModuleSymbol symbol) => [.. symbol.Tick is null ? Array.Empty<string>() : ["tick"], .. symbol.Functions.Where(f => f.Exported).Select(f => f.Name)];

    // ---- the pass

    static PassProduct Pass(ModuleSymbol symbol, PassSymbol pass, byte[] vertex, byte[] fragment, Func<byte[], Digest> add) {
        var (fields, size) = pass.Shown(symbol.State);
        return new PassProduct(pass.Name, pass.Clear, pass.Depth, pass.Blend, fields, size, (uint)pass.Draw, (uint)pass.Instances, add(vertex), add(fragment));
    }

    // ---- the stub

    /// <summary>
    /// Links a program and the modules it imports into the image the executable writers take (bootstrap/Executables): the
    /// stub's path, which has no host above it, so its foreign functions are the platform's imports.
    /// </summary>
    public static ExecutableImage Executable(ModuleProduct program, IReadOnlyDictionary<string, ModuleProduct> all, ExecutablePlatform platform) {
        var reached = ModuleProduct.Reach([program.Name], name => name == program.Name ? program : all[name]);
        foreach (var m in reached) {
            Require.That(program.Allows(m), "W013", $"'{m.Name}' is raw; name it in the takes list of '{program.Name}' or use views");
        }
        var modules = reached.Select(m => m.Pir!).ToList();
        var windows = platform == ExecutablePlatform.Windows;
        var (convention, library, symbol) = windows ? (Convention.Win64, "kernel32.dll", "ExitProcess") : (Convention.SysV, "libc.so.6", "exit");
        var main = modules[0];
        // The program ends by handing its code to the platform; it imports that function when its source did not.
        if (modules.SelectMany(m => m.Externals).All(e => e.Symbol != symbol)) {
            main = main with { Externals = main.Externals.Append(new External(symbol, convention, library, symbol, windows ? null : "GLIBC_2.2.5", new[] { windows ? PType.U32 : PType.I32 }, Seq<PType>.Empty, false, Effect.Node)).ToArray() };
        }
        foreach (var e in modules.SelectMany(m => m.Externals).Where(e => e.Convention is not (Convention.Puck or Convention.C) && e.Convention != convention)) {
            throw new Refusal("ABI03", $"'{e.Name}' is {e.Convention.ToString().ToLowerInvariant()}, and {platform} calls {convention.ToString().ToLowerInvariant()}; link the module written for this platform");
        }
        // Every binding in a program is final, so a call between its modules inlines as one within a module does.
        var whole = Linker.Merge([main, .. modules.Skip(1)]);
        whole = Inliner.Run(whole, ["entry", .. whole.Externals.Where(e => e.Symbol == symbol).Select(e => e.Name)]);
        return Linker.Executable(Linker.Compile(whole, [Thunks.ProcessStart], true, platform: convention), platform);
    }
}
