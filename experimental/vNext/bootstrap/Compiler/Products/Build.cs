using System.Diagnostics;
using System.Text;
using Puck.Compiler.X64;
using Puck.Executables;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>A compile's stages and the time each took, in the order they first ran.</summary>
public sealed class Stages {
    readonly List<string> order = [];
    readonly Dictionary<string, TimeSpan> times = new(StringComparer.Ordinal);
    public IEnumerable<(string Name, TimeSpan Time)> All => order.Select(n => (n, times[n]));

    public T Run<T>(string stage, Func<T> work) {
        var start = Stopwatch.GetTimestamp();
        try {
            return work();
        } finally {
            Add(stage, Stopwatch.GetElapsedTime(start));
        }
    }

    public void Add(string stage, TimeSpan time) {
        if (times.TryAdd(stage, time)) {
            order.Add(stage);
        } else {
            times[stage] += time;
        }
    }

    public override string ToString() => string.Join(", ", All.Select(s => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{s.Name} {s.Time.TotalMilliseconds:0.00}")));
}

/// <summary>One member of a pass's push block, as the composer turns it into push sources (spec/frame.md §4.1).</summary>
public sealed record PushPart(uint To, uint Count, byte[]? Constant, uint Kind, int Field, int Offset, int Size);

/// <summary>A pass's part of a frame program, before an instance places it: offsets into the state are the block's.</summary>
public sealed record PassProduct(string Name, float[] Clear, LayoutDescriptor? Push, Seq<PushPart> Parts, uint Vertices, Digest Vertex, Digest Fragment);

/// <summary>
/// What one module compiles to. The composer reads names and layouts only, never source, so anything that has these
/// products (a channel, a vector) composes the same plan.
/// </summary>
public sealed record ModuleProduct(string Name, Digest BuildKey, ModuleInterface Interface, Digest Image, LayoutDescriptor State,
    uint Tick, uint Migrate, PassProduct? Pass, Seq<string> Imports, ulong Operations, ulong Stack) {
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
    /// <summary>The declared interface this module implements, or null: its interface product is that one's.</summary>
    public string? Implements { get; init; }
    public IReadOnlySet<string> Takes { get; init; } = new HashSet<string>();
    public bool Allows(ModuleProduct m) => !m.Interface.Raw || m.Name == Name || Takes.Contains(m.Name);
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
        return told.Append('\n').ToString();
    }

    public static ModuleProduct Build(ModuleSymbol symbol, Digest key, IReadOnlyDictionary<string, ModuleInterface> imports, Stages stages, DeclaredInterface? implemented = null) {
        var pir = stages.Run("lower", () => Lowering.Lower(symbol));
        var state = symbol.State ?? new LayoutDescriptor(LayoutRule.State, new StructType());
        var exported = ExportsOf(symbol);
        ulong ImportCost(External e, Func<InterfaceExport, byte> cost) => 1UL << Math.Min(62, (int)cost(imports[e.Library].Exports.First(x => x.Name == e.Symbol)));
        string[] roots = [.. exported, .. symbol.Migrate is null ? Array.Empty<string>() : ["migrate"]];
        var cpu = stages.Run("inline", () => Inliner.Run(pir, roots));
        var code = stages.Run("x86-64", () => Linker.Compile(cpu, roots, false, e => ImportCost(e, x => x.Stack)));
        var signatures = cpu.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        ulong Operations(string f) => Cost.Operations(cpu, f, e => ImportCost(e, x => x.Operations));
        var face = new ModuleInterface(symbol.Name, symbol.Inputs.Select(i => (i.Name, new LayoutDescriptor(LayoutRule.State, (StructType)i.Type.ToLayout()).Hash)).ToArray(),
            exported.Select(e => TypesOf(symbol, e, signatures[e]) is var (parameters, result) ? new InterfaceExport(e, Linker.SignatureOf(signatures[e]), parameters, result, signatures[e].Effect, ModuleInterface.Class(Operations(e)), ModuleInterface.Class(code.Function(e).Stack)) { Names = symbol.Functions.FirstOrDefault(f => f.Name == e) is { } named ? named.Names : Seq<string>.Empty } : null!).ToArray(),
            symbol.Types.Values.ToArray(), symbol.Constants.Values.ToArray(), symbol.Raw);
        // An implementation's interface is the declared one, once it conforms: so every implementation has one hash.
        if (implemented is not null) {
            face = InterfaceChecker.Conform(face, implemented);
        }
        // One SPIR-V module per stage (P2's back end): each entry on its own, its calls inlined.
        var shaders = symbol.Pass is null ? (Vertex: [], Fragment: []) : stages.Run("spir-v", () => (Vertex: SpirV.Backend.Compile(pir, symbol.Pass.Vertex!.Name), Fragment: SpirV.Backend.Compile(pir, symbol.Pass.Fragment!.Name)));
        return stages.Run("image", () => {
            var bytes = new Dictionary<Digest, byte[]>();
            Digest Add(byte[] b) {
                var d = Digest.Of(b);
                bytes[d] = b;
                return d;
            }
            Add(face.Encode());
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
            var pass = symbol.Pass is null ? null : Pass(symbol, shaders.Vertex, shaders.Fragment, Add);
            var last = (uint)(exports.Count - 1);
            return new ModuleProduct(symbol.Name, key, face, name, state, symbol.Tick is null ? Block.None : 0, symbol.Migrate is null ? Block.None : last, pass,
                symbol.Imports.ToArray(), symbol.Tick is null ? 0 : Operations("tick"), code.Functions.Select(f => f.Stack).DefaultIfEmpty(0UL).Max()) {
                Bytes = bytes, Pir = pir, Code = image, Symbol = symbol, Implements = implemented?.Name,
                Takes = symbol.Syntax.Child(SyntaxKind.Takes)?.All(SyntaxKind.Name).Select(n => n.Text).ToHashSet(StringComparer.Ordinal) ?? [],
            };
        });
    }

    /// <summary>A checked module's interface before code is built: what importers and worlds check against when no build runs.</summary>
    public static ModuleInterface FaceOf(ModuleSymbol symbol, DeclaredInterface? implemented = null) =>
        implemented?.Face.ForImplementation(symbol.Raw) ?? new ModuleInterface(symbol.Name,
            symbol.Inputs.Select(i => (i.Name, new LayoutDescriptor(LayoutRule.State, (StructType)i.Type.ToLayout()).Hash)).ToArray(),
            ExportsOf(symbol).Select(e => symbol.Functions.FirstOrDefault(f => f.Name == e) is { } f
                ? new InterfaceExport(e, Signature.Of([.. f.Parameters.SelectMany(p => Checker.Crossing(symbol.Outward(p.Type)) ?? [Kind.I32])], f.Result == Ty.None ? [] : Checker.Crossing(symbol.Outward(f.Result)) ?? [Kind.I32]),
                    f.Parameters.Select(p => symbol.Outward(p.Type)).ToArray(), symbol.Outward(f.Result), f.Effect, 0, 0) { Names = f.Names }
                : new InterfaceExport(e, Signature.Of([.. Enumerable.Repeat(Kind.Ptr, 1 + symbol.Inputs.Count)], []),
                    Enumerable.Repeat((Ty)Ty.Ptr, 1 + symbol.Inputs.Count).ToArray(), Ty.None, Effect.Sim, 0, 0)).ToArray(),
            symbol.Types.Values.ToArray(), symbol.Constants.Values.ToArray(), symbol.Raw);

    /// <summary>An export's types as importers check them: what it declares, or for a tick the addresses it takes.</summary>
    static (Seq<Ty> Parameters, Ty Result) TypesOf(ModuleSymbol symbol, string export, Function f) =>
        symbol.Functions.FirstOrDefault(x => x.Name == export) is { } declared ? (declared.Parameters.Select(p => symbol.Outward(p.Type)).ToArray(), symbol.Outward(declared.Result))
            : (f.Params.Select(p => (Ty)new Ty.Plain(p.Type)).ToArray(), Ty.None);

    static List<string> ExportsOf(ModuleSymbol symbol) => [.. symbol.Tick is null ? Array.Empty<string>() : ["tick"], .. symbol.Functions.Where(f => f.Exported).Select(f => f.Name)];

    // ---- the pass

    static PassProduct Pass(ModuleSymbol symbol, byte[] vertex, byte[] fragment, Func<byte[], Digest> add) {
        var pass = symbol.Pass!;
        LayoutDescriptor? push = null;
        var parts = new List<PushPart>();
        if (pass.Push.Count > 0) {
            push = new LayoutDescriptor(LayoutRule.Gpu, PassSymbol.PushLayout(pass.Push));
            add(push.Encode());
            var (_, _, offsets) = Measure.Struct(push.Root, LayoutRule.Gpu);
            for (var i = 0; i < pass.Push.Count; i++) {
                parts.AddRange(Parts(symbol, pass.Push[i].Value, (uint)offsets[i]));
            }
        }
        return new PassProduct(pass.Name, pass.Clear, push, parts.ToArray(), (uint)pass.Draw, add(vertex), add(fragment));
    }

    /// <summary>A push member's value as sources, in order: constants as bytes, shown state as a read; neighbours join.</summary>
    static List<PushPart> Parts(ModuleSymbol symbol, Expr value, uint to) {
        var parts = new List<PushPart>();
        void Walk(Expr e) {
            switch (e) {
                case Build b:
                    foreach (var p in b.Parts) {
                        Walk(p);
                    }
                    return;
                case Literal l:
                    Join(new PushPart(to, (uint)l.Lanes.Count, [.. l.Lanes.SelectMany(x => BitConverter.GetBytes((uint)x))], PushSource.Constant, 0, 0, 4));
                    break;
                case Shown s: {
                    var t = s.Place.Root.Type.Leaves.ElementAt(s.Place.Leaf);
                    var lanes = s.Place.Lane >= 0 ? 1 : t.Lanes;
                    var size = t.Kind == Kind.Fixed64 ? 8 : 4;
                    Join(new PushPart(to, (uint)lanes, null, t.Kind switch { Kind.Fixed64 => PushSource.PresentFixed, Kind.Fixed32 => PushSource.PresentFixed32, _ => PushSource.PresentRaw },
                        s.Place.Root.Index, ModuleSymbol.OffsetOf(symbol.State!, s.Place.Root.Index, s.Place.Leaf, s.Place.Lane >= 0 ? s.Place.Lane : -1), size));
                    break;
                }
            }
            to = parts[^1].To + (4 * parts[^1].Count);
        }
        void Join(PushPart p) {
            if (parts.Count > 0 && parts[^1] is var last && last.Kind == p.Kind && last.To + (4 * last.Count) == p.To && (p.Constant is not null || last.Offset + (last.Size * last.Count) == p.Offset)) {
                parts[^1] = last with { Count = last.Count + p.Count, Constant = p.Constant is null ? null : [.. last.Constant!, .. p.Constant] };
            } else {
                parts.Add(p);
            }
        }
        Walk(value);
        return parts;
    }

    // ---- the stub

    /// <summary>
    /// Links a program and the modules it imports into the image the executable writers take (bootstrap/Executables): the
    /// stub's path, which has no host above it, so its foreign functions are the platform's imports.
    /// </summary>
    public static ExecutableImage Executable(ModuleProduct program, IReadOnlyDictionary<string, ModuleProduct> all, ExecutablePlatform platform) {
        var modules = new List<Module>();
        void Add(ModuleProduct m) {
            if (modules.All(x => x.Name != m.Name)) {
                Require.That(program.Allows(m), "W013", $"'{m.Name}' is raw; name it in the takes list of '{program.Name}' or use views");
                modules.Add(m.Pir!);
                foreach (var i in m.Imports) {
                    Add(all[i]);
                }
            }
        }
        Add(program);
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
