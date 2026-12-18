using System.Diagnostics;
using System.Security.Cryptography;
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
    public bool Migrates => Migrate != Block.None;
    /// <summary>The declared interface this module implements, or null: its interface product is that one's.</summary>
    public string? Implements { get; init; }
}

/// <summary>Compiles one checked module to its products.</summary>
public static class Builder {
    /// <summary>
    /// The compiler's identity (spec/plan.md §1): the SHA-256 of its deterministic Release build, which is puckc and the
    /// vNext libraries it runs on, each as its file name and bytes, in name order.
    /// </summary>
    public static Digest CompilerId { get; } = Identify();

    static Digest Identify() {
        var own = typeof(Builder).Assembly;
        var names = own.GetReferencedAssemblies().Select(a => a.Name!).Where(n => n.StartsWith("Puck.", StringComparison.Ordinal)).Append(own.GetName().Name!).Order(StringComparer.Ordinal);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var name in names) {
            var path = Path.Combine(AppContext.BaseDirectory, name + ".dll");
            if (File.Exists(path)) {
                hash.AppendData(Encoding.ASCII.GetBytes(name + "\n"));
                hash.AppendData(File.ReadAllBytes(path));
            }
        }
        return new Digest(hash.GetHashAndReset());
    }

    /// <summary>
    /// A module's build key. A module that migrates also imports its predecessor's state layout, named <c>old</c>: its
    /// image depends on it, so its key does (spec/plan.md §1).
    /// </summary>
    public static Digest Key(Syntax module, string name, IEnumerable<(string Name, Digest Interface)> imports, LayoutDescriptor? previous) =>
        BuildKey.Of(BuildKey.Source([($"{module.Tree.Source.Path}/{name}", Encoding.UTF8.GetBytes(module.Text))]), CompilerId, BuildKey.Target, "",
            previous is null ? imports : imports.Append(("old", previous.Hash)));

    public static ModuleProduct Build(ModuleSymbol symbol, Digest key, IReadOnlyDictionary<string, ModuleInterface> imports, Stages stages, DeclaredInterface? implemented = null) {
        var pir = stages.Run("lower", () => Lowering.Lower(symbol));
        var state = symbol.State ?? new LayoutDescriptor(LayoutRule.State, new StructType());
        var exported = ExportsOf(symbol);
        ulong ImportCost(External e, Func<InterfaceExport, byte> cost) => 1UL << Math.Min(62, (int)cost(imports[e.Library].Exports.First(x => x.Name == e.Symbol)));
        var cpu = CpuPart(pir, exported.Append(symbol.Migrate is null ? null : "migrate").OfType<string>());
        var code = stages.Run("x86-64", () => Linker.Compile([cpu], exported.Append(symbol.Migrate is null ? null : "migrate").OfType<string>(), false, e => ImportCost(e, x => x.Stack)));
        var signatures = cpu.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        ulong Operations(string f) => Cost.Operations(cpu, f, e => ImportCost(e, x => x.Operations));
        var face = new ModuleInterface(symbol.Name, symbol.Inputs.Select(i => (i.Name, new LayoutDescriptor(LayoutRule.State, (StructType)i.Type.ToLayout()).Hash)).ToArray(),
            exported.Select(e => new InterfaceExport(e, Linker.SignatureOf(signatures[e]), ParameterTypes(symbol, e, signatures[e]), signatures[e].Results.Count == 0 ? "" : signatures[e].Results[0].ToString(), signatures[e].Effect, ModuleInterface.Class(Operations(e)), ModuleInterface.Class(code.Function(e).Stack))).ToArray());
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
            var faceHash = Add(face.Encode());
            var exports = exported.Select(e => (e, Linker.SignatureOf(signatures[e]))).ToList();
            if (symbol.Migrate is not null) {
                // A migrate stands between two versions of one module, so no importer sees it: it is last, and not in the interface.
                exports.Add(("migrate", Linker.SignatureOf(signatures["migrate"])));
            }
            var image = pir.Externals.Any(e => e.Convention != Convention.Puck) ? null : Linker.Image(code, faceHash, CodeKey(cpu, imports), exports, e => {
                var target = imports[e.Library];
                return (target.Hash, (uint)target.Exports.ToList().FindIndex(x => x.Name == e.Symbol));
            });
            var name = image is null ? Digest.Zero : Add(image.Encode());
            Add(state.Encode());
            var pass = symbol.Pass is null ? null : Pass(symbol, shaders.Vertex, shaders.Fragment, Add);
            var last = (uint)(exports.Count - 1);
            return new ModuleProduct(symbol.Name, key, face, name, state, symbol.Tick is null ? Block.None : 0, symbol.Migrate is null ? Block.None : last, pass,
                symbol.Imports.ToArray(), symbol.Tick is null ? 0 : Operations("tick"), code.Functions.Select(f => f.Stack).DefaultIfEmpty(0UL).Max()) {
                Bytes = bytes, Pir = pir, Code = image, Symbol = symbol, Implements = implemented?.Name,
            };
        });
    }

    /// <summary>An export's parameter types as importers check them: the HostTable stays Host, so an importer passes it on.</summary>
    static Seq<string> ParameterTypes(ModuleSymbol symbol, string export, Function f) {
        var declared = symbol.Functions.FirstOrDefault(x => x.Name == export);
        return f.Params.Select((p, i) => declared is not null && i < declared.Parameters.Count && declared.Parameters[i].Type == Ty.Host ? "Host" : p.Type.ToString()).ToArray();
    }

    static List<string> ExportsOf(ModuleSymbol symbol) => [.. symbol.Tick is null ? Array.Empty<string>() : ["tick"], .. symbol.Functions.Where(f => f.Exported).Select(f => f.Name)];

    /// <summary>
    /// What an image is made from (spec/plan.md §1): not the source, which also holds the pass, so an edit that changes
    /// only presentation leaves the image, and with it <c>sim_plan</c> and every state hash, as they were.
    /// </summary>
    static Digest CodeKey(Module cpu, IReadOnlyDictionary<string, ModuleInterface> imports) {
        var used = cpu.Externals.Where(e => e.Convention == Convention.Puck).Select(e => e.Library).Distinct().ToList();
        var w = new ByteWriter().D(CompilerId).Str(BuildKey.Target).U32(used.Count);
        foreach (var name in used) {
            w.Str(name).D(imports[name].Hash);
        }
        var text = Encoding.UTF8.GetBytes(Printer.Print(cpu));
        return Hash.Tagged("puck.code.v1", w.U64((ulong)text.Length).Bytes(text).ToArray());
    }

    /// <summary>The functions the exports reach, with the tables, cells and externals those use.</summary>
    static Module CpuPart(Module m, IEnumerable<string> roots) {
        var functions = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        void Visit(string name) {
            if (reached.Add(name) && functions.TryGetValue(name, out var f)) {
                Names(f.Body, Visit);
            }
        }
        foreach (var r in roots) {
            Visit(r);
        }
        return m with {
            PushBlocks = Seq<PushBlock>.Empty,
            Functions = m.Functions.Where(f => reached.Contains(f.Name)).ToArray(),
            Tables = m.Tables.Where(t => reached.Contains(t.Name)).ToArray(),
            Cells = m.Cells.Where(reached.Contains).ToArray(),
            Externals = m.Externals.Where(e => reached.Contains(e.Name)).ToArray(),
        };
    }

    static void Names(Region r, Action<string> use) {
        foreach (var i in r.Body) {
            switch (i) {
                case Call c: use(c.Callee); break;
                case Lookup l: use(l.Table); break;
                case AddressOf a: use(a.Symbol); break;
            }
            foreach (var n in i.Regions) {
                Names(n, use);
            }
        }
    }

    // ---- the pass

    static PassProduct Pass(ModuleSymbol symbol, byte[] vertex, byte[] fragment, Func<byte[], Digest> add) {
        var pass = symbol.Pass!;
        LayoutDescriptor? push = null;
        var parts = new List<PushPart>();
        if (pass.Push.Count > 0) {
            push = new LayoutDescriptor(LayoutRule.Gpu, new StructType(pass.Push.Select(p => new Field(p.Variable.Name, p.Variable.Type.ToLayout())).ToArray()));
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
                    var size = t.Kind == Kind.Fixed ? 8 : 4;
                    Join(new PushPart(to, (uint)lanes, null, t.Kind switch { Kind.Fixed => PushSource.PresentFixed, Kind.Fixed32 => PushSource.PresentFixed32, _ => PushSource.PresentRaw },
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
        return Linker.Executable(Linker.Compile([main, .. modules.Skip(1)], [Thunks.ProcessStart], true, platform: convention), platform);
    }
}
