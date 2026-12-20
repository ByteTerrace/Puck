using System.Diagnostics;
using System.Text;
using Puck.Compiler.X64;
using Puck.Executables;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>A compile's stages and the time each took, in the order they first ran.</summary>
public sealed class Stages {
    readonly OrderedDictionary<string, TimeSpan> times = new(StringComparer.Ordinal);
    public IEnumerable<(string Name, TimeSpan Time)> All => times.Select(t => (t.Key, t.Value));

    public T Run<T>(string stage, Func<T> work) {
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
public sealed record PassProduct(string Name, float[]? Clear, bool Depth, Blend Blend, Seq<(int Field, int Offset, int Size)> Fields, int Size, uint Vertices, uint Instances, Digest Vertex, Digest Fragment);

/// <summary>
/// What one module compiles to. The composer reads names and layouts only, never source, so anything that has these
/// products (a channel, a vector) composes the same plan.
/// </summary>
public sealed record ModuleProduct(string Name, Digest BuildKey, ModuleInterface Interface, Digest Image, LayoutDescriptor State,
    uint Tick, uint Migrate, Seq<PassProduct> Passes, Seq<string> Imports, ulong Stack) {
    /// <summary>The machine code before it is an image: by it a world's composer reckons its ticks' time.</summary>
    internal X64.MachineCode? Machine { get; init; }
    /// <summary>Every product's bytes by their hash: the image, the interface, the layouts, the shaders.</summary>
    public IReadOnlyDictionary<Digest, byte[]> Bytes { get; init; } = new Dictionary<Digest, byte[]>();
    public Module? Pir { get; init; }
    /// <summary>The image, or null for a module that imports from the OS: only a program does that (spec/image.md §1), so
    /// such a module has an interface and PIR to link, and no image.</summary>
    public Pkm? Code { get; init; }
    /// <summary>The checked module, when it was compiled here: where a composer's refusal points.</summary>
    public ModuleSymbol? Symbol { get; init; }
    /// <summary>The module with its examples as functions, when it has any: what a test runs, and no product is made of.</summary>
    public ModuleSymbol? Examples { get; init; }
    /// <summary>What is wrong with the examples.</summary>
    public IReadOnlyList<Diagnostic> Aside { get; init; } = [];
    public bool Migrates => Migrate != Block.None;
    /// <summary>The declared interface this module implements, or null: it binds by the declared hash.</summary>
    public string? Implements { get; init; }
    public IReadOnlySet<string> Takes { get; init; } = new HashSet<string>();
    public bool Allows(ModuleProduct m) => !m.Interface.Raw || m.Name == Name || Takes.Contains(m.Name);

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
    /// A module's build key. A module that migrates also imports its predecessor's state layout, named <c>old</c>: its
    /// image depends on it, so its key does (spec/plan.md §1). Of its source it has what can change a product: the tokens but for examples, and where lines begin.
    /// </summary>
    public static Digest Key(Digest compiler, Syntax module, string name, IEnumerable<(string Name, Digest Interface)> imports, LayoutDescriptor? previous) =>
        BuildKey.Of(BuildKey.Source(name, Encoding.UTF8.GetBytes(Told(module))), compiler, BuildKey.Target, "",
            previous is null ? imports : imports.Append(("old", previous.Hash)));

    static Function Hollow(Function f) => f with {
        ParamBindings = Seq<Puck.Pir.Binding?>.Empty, Results = Seq<PType>.Empty, ResultBindings = Seq<Puck.Pir.Binding?>.Empty, Effect = Effect.Present,
        Body = new Region(Seq<Value>.Empty, new Instr[] { new Return(Seq<Value>.Empty) }),
    };

    static string Told(Syntax module) {
        var (tree, told) = (module.Tree, new StringBuilder(module.Span.Length));
        var examples = new Queue<Syntax>(module.All(SyntaxKind.Example));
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

    public static ModuleProduct Build(ModuleSymbol symbol, Digest key, IReadOnlyDictionary<string, ModuleInterface> imports, Stages stages, DeclaredInterface? implemented = null, IReadOnlyList<Module>? reached = null) {
        var pir = stages.Run("lower", () => Lowering.Lower(symbol));
        var state = symbol.State ?? new LayoutDescriptor(LayoutRule.State, new StructType());
        var exported = ExportsOf(symbol);
        ulong ImportCost(External e, Func<InterfaceExport, byte> cost) => 1UL << Math.Min(62, (int)cost(imports[e.Library].Exports.First(x => x.Name == e.Symbol)));
        string[] roots = [.. exported, .. symbol.Migrate is null ? Array.Empty<string>() : ["migrate"]];
        // An export keeps its place in the image. One that is a shader's has no code there, and nothing that the checker lets pass calls it.
        var cpu = stages.Run("inline", () => Inliner.Run(pir with { Functions = pir.Functions.Select(f => f.Effect == Effect.Gpu && f.Stage == Stage.None ? Hollow(f) : f).ToArray() }, roots));
        Inliner.Refuse(cpu);
        var code = stages.Run("x86-64", () => Linker.Compile(cpu, roots, false, e => ImportCost(e, x => x.Stack)));
        var signatures = cpu.Functions.Select(f => pir.Functions.First(x => x.Name == f.Name) is { Effect: Effect.Gpu } shades ? f with { Effect = shades.Effect } : f).ToDictionary(f => f.Name, StringComparer.Ordinal);
        var cost = new Cost(code, e => ImportCost(e, x => x.Time));
        ulong Time(string f) => stages.Run("time", () => cost.Time(f));
        var face = new ModuleInterface(symbol.Name, symbol.Inputs.Select(i => (i.Name, new LayoutDescriptor(LayoutRule.State, (StructType)i.Type.ToLayout()).Hash)).ToArray(),
            exported.Select(e => TypesOf(symbol, e, signatures[e]) is var (parameters, result) ? new InterfaceExport(e, Linker.SignatureOf(signatures[e]), parameters, result, signatures[e].Effect, ModuleInterface.Class(Time(e)), ModuleInterface.Class(code.Function(e).Stack)) { Names = symbol.Functions.FirstOrDefault(f => f.Name == e) is { } named ? named.Names : Seq<string>.Empty, End = symbol.Functions.FirstOrDefault(f => f.Name == e)?.End } : null!).ToArray(),
            symbol.Types.Values.ToArray(), symbol.Constants.Values.ToArray(), symbol.Raw);
        // The declaration fixes the binding hash. The module still reports its own raw status.
        if (implemented is not null) {
            face = InterfaceChecker.Conform(face, implemented);
        }
        // One SPIR-V module per stage (P2's back end): each entry on its own, its calls inlined, an import's too: no plan binds a shader.
        var whole = symbol.Passes.Count == 0 || reached is null or [] ? pir : Inliner.Reached(Linker.Merge([pir, .. reached], true), [.. symbol.Passes.SelectMany(p => new[] { p.Vertex!.Name, p.Fragment!.Name })]) with { PushBlocks = pir.PushBlocks };
        var shaders = symbol.Passes.Count == 0 ? [] : stages.Run("spir-v", () => symbol.Passes.Select(p => (Vertex: SpirV.Backend.Compile(whole, p.Vertex!.Name), Fragment: SpirV.Backend.Compile(whole, p.Fragment!.Name))).ToArray());
        return stages.Run("image", () => {
            var bytes = new Dictionary<Digest, byte[]>();
            Digest Add(byte[] b) {
                var d = Digest.Of(b);
                bytes[d] = b;
                return d;
            }
            bytes[face.Hash] = face.Encode();
            var exports = exported.Select(e => (e, Linker.SignatureOf(signatures[e]))).ToList();
            if (symbol.Migrate is not null) {
                // A migrate stands between two versions of one module, so no importer sees it: it is last, and not in the interface.
                exports.Add(("migrate", Linker.SignatureOf(signatures["migrate"])));
            }
            var image = pir.Externals.Any(e => e.Convention != Convention.Puck) ? null : Linker.Image(code, face.BindingHash, exports, e => {
                var target = imports[e.Library];
                return (target.BindingHash, (uint)target.Exports.ToList().FindIndex(x => x.Name == e.Symbol));
            }) with { Raw = face.Raw };
            var name = image is null ? Digest.Zero : Add(image.Encode());
            Add(state.Encode());
            var passes = symbol.Passes.Zip(shaders, (p, s) => Pass(symbol, p, s.Vertex, s.Fragment, Add)).ToArray();
            var last = (uint)(exports.Count - 1);
            return new ModuleProduct(symbol.Name, key, face, name, state, symbol.Tick is null ? Block.None : 0, symbol.Migrate is null ? Block.None : last, passes,
                symbol.Imports.ToArray(), code.Functions.Select(f => f.Stack).DefaultIfEmpty(0UL).Max()) {
                Bytes = bytes, Pir = pir, Code = image, Machine = code, Symbol = symbol, Implements = implemented?.Name,
                Takes = symbol.Syntax.Child(SyntaxKind.Takes)?.All(SyntaxKind.Name).Select(n => n.Text).ToHashSet(StringComparer.Ordinal) ?? [],
            };
        });
    }

    /// <summary>A checked module's interface before code is built: what importers and worlds check against when no build runs.</summary>
    public static ModuleInterface FaceOf(ModuleSymbol symbol, DeclaredInterface? implemented = null) =>
        implemented?.Face.ForImplementation(symbol.Raw) ?? new ModuleInterface(symbol.Name,
            symbol.Inputs.Select(i => (i.Name, new LayoutDescriptor(LayoutRule.State, (StructType)i.Type.ToLayout()).Hash)).ToArray(),
            ExportsOf(symbol).Select(e => symbol.Functions.FirstOrDefault(f => f.Name == e) is { } f
                ? new InterfaceExport(e, Checker.SignatureOf(f.Parameters.Select(p => symbol.Outward(p.Type)), symbol.Outward(f.Result)),
                    f.Parameters.Select(p => symbol.Outward(p.Type)).ToArray(), symbol.Outward(f.Result), f.Effect, 0, 0) { Names = f.Names, End = f.End }
                : new InterfaceExport(e, Signature.Of([.. Enumerable.Repeat(Kind.Ptr, 1 + symbol.Inputs.Count)], []),
                    Enumerable.Repeat((Ty)Ty.Ptr, 1 + symbol.Inputs.Count).ToArray(), Ty.None, Effect.Sim, 0, 0)).ToArray(),
            symbol.Types.Values.ToArray(), symbol.Constants.Values.ToArray(), symbol.Raw);

    /// <summary>An export's types as importers check them: what it declares, or for a tick the addresses it takes.</summary>
    static (Seq<Ty> Parameters, Ty Result) TypesOf(ModuleSymbol symbol, string export, Function f) =>
        symbol.Functions.FirstOrDefault(x => x.Name == export) is { } declared ? (declared.Parameters.Select(p => symbol.Outward(p.Type)).ToArray(), symbol.Outward(declared.Result))
            : (f.Params.Select(p => (Ty)new Ty.Plain(p.Type)).ToArray(), Ty.None);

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
