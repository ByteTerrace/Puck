using System.Buffers.Binary;
using Puck.Executables;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>A function in the text: where it lies, its unwind data, and the most stack a call of it takes, but for what it imports.</summary>
public sealed record PlacedFunction(string Name, int Offset, int Size, byte[]? Unwind, ulong Stack, IReadOnlyList<int> Epilogues) {
    /// <summary>The functions of other modules that it comes to, each with the stack that is taken when the call is made.</summary>
    public IReadOnlyDictionary<External, ulong> Outside { get; init; } = new Dictionary<External, ulong>();
    public IReadOnlyList<(int At, ulong Turns)> Loops { get; init; } = [];
    public IReadOnlyList<int> Guessed { get; init; } = [];
    public IReadOnlyList<(int At, int Statement)> Lines { get; init; } = [];
}

/// <summary>
/// A set of functions as machine code: each on a line of 16 bytes, or of 64, in one text, with the read-only tables beside it. References to other
/// sections are left as <see cref="Fixups"/>, since an image and an executable place those differently.
/// </summary>
/// <remarks><see cref="Platforms"/> are the <c>c</c> signatures an image calls through platform slots, in slot order,
/// after the imports' slots and before the cells'; each has both its outbound thunks in the text.</remarks>
public sealed record MachineCode(byte[] Text, byte[] Tables, IReadOnlyList<PlacedFunction> Functions, IReadOnlyList<Fixup> Fixups,
    IReadOnlyDictionary<string, int> TableOffsets, IReadOnlyList<External> Imports, IReadOnlyList<string> Cells, IReadOnlyList<Signature>? Platforms = null) {
    public PlacedFunction Function(string name) => Functions.First(f => f.Name == name);
}

public static class Linker {
    /// <summary>
    /// What code outside our sight may take of the stack: what Linux gives a thread by default (<c>ulimit -s</c>), where the drivers compile
    /// pipelines on it. Windows gives 1 MiB. It is reserved, and no memory until it is used.
    /// </summary>
    public const ulong ForeignStack = 8 * 1024 * 1024;

    /// <summary>
    /// The modules an executable links, as one: the first module's names stand as they are, another's are
    /// <c>Module.name</c>, and a call of another module's export is a call like any other. A table an importer took by value has
    /// that name already, so the program holds one copy of it.
    /// With <paramref name="stages"/> the first keeps its shaders, and each what those call.
    /// </summary>
    public static Module Merge(IReadOnlyList<Module> modules, bool stages = false) {
        Module Own(Module m, int index) {
            string Named(string name) => index == 0 ? name : $"{m.Name}.{name}";
            // A table of another module is called Module.t here already.
            string Shared(string table) => table.Contains('.', StringComparison.Ordinal) ? table : Named(table);
            var exports = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var e in m.Externals.Where(e => e.Convention == Convention.Puck)) {
                if (Enumerable.Range(0, modules.Count).FirstOrDefault(i => modules[i].Name == e.Library, -1) is >= 0 and var i) {
                    exports.Add(e.Name, i == 0 ? e.Symbol : $"{e.Library}.{e.Symbol}");
                }
            }
            string Symbol(string name) => exports.GetValueOrDefault(name) ?? Named(name);
            Region Over(Region r) => r with {
                Body = r.Body.Select(i => Rewrite.Map(i, v => v, v => v, Over) switch {
                    Call c => c with { Callee = Symbol(c.Callee) }, Lookup l => l with { Table = Shared(l.Table) }, AddressOf a => a with { Symbol = Shared(a.Symbol) }, var same => same,
                }).ToArray(),
            };
            return m with {
                Functions = m.Functions.Where(f => stages ? index == 0 || f.Stage == Stage.None : f.Stage == Stage.None && f.Effect != Effect.Gpu).Select(f => f with { Name = Named(f.Name), Body = Over(f.Body) }).ToArray(),
                Tables = m.Tables.Select(t => t with { Name = Shared(t.Name) }).ToArray(),
                Cells = m.Cells.Select(Named).ToArray(),
                // One that is left names a module nothing gave: Compile says so where the program reaches it.
                Externals = m.Externals.Where(e => !exports.ContainsKey(e.Name)).Select(e => e with { Name = Named(e.Name) }).ToArray(),
            };
        }
        var own = modules.Select(Own).ToList();
        return new Module(modules[0].Name, stages ? modules[0].PushBlocks : Seq<PushBlock>.Empty, own.SelectMany(m => m.Functions).ToArray()) {
            Tables = own.SelectMany(m => m.Tables).DistinctBy(t => t.Name).ToArray(), Cells = own.SelectMany(m => m.Cells).ToArray(), Externals = own.SelectMany(m => m.Externals).ToArray(),
        };
    }

    /// <summary>
    /// Compiles the functions <paramref name="roots"/> reach. An executable holds all it calls but the platform's functions
    /// (<see cref="Merge"/>); an image reaches another module through a binding slot.
    /// </summary>
    /// <param name="platform">An executable's platform convention, for its <c>c</c> calls (this host's when not given).</param>
    public static MachineCode Compile(Module module, IEnumerable<string> roots, bool executable, Convention? platform = null) {
        var target = platform ?? (OperatingSystem.IsWindows() ? Convention.Win64 : Convention.SysV);
        var functions = module.Functions.Where(f => f.Stage == Stage.None && f.Effect != Effect.Gpu).ToDictionary(f => f.Name, StringComparer.Ordinal);
        var imports = module.Externals.Where(e => !executable || e.Convention != Convention.Puck).ToList();
        var made = new Dictionary<string, FunctionCode>(StringComparer.Ordinal);
        var platforms = new List<Signature>();
        var order = new List<string>();
        var waiting = new Queue<string>(roots);
        while (waiting.TryDequeue(out var name)) {
            if (made.ContainsKey(name)) {
                continue;
            }
            var code = Make(name);
            made.Add(name, code);
            order.Add(name);
            // A fixup names every function the code reaches, by a call or by its address.
            foreach (var next in code.Fixups.Where(x => x.Target.Kind == SymbolKind.Function)) {
                waiting.Enqueue(next.Target.Name);
            }
            // A platform slot's signature brings both of its thunks into the text.
            foreach (var slot in code.Fixups.Where(x => x.Target.Kind == SymbolKind.Import && x.Target.Name.StartsWith("c ", StringComparison.Ordinal))) {
                var c = Signature.Parse(slot.Target.Name);
                if (!platforms.Contains(c)) {
                    platforms.Add(c);
                    waiting.Enqueue(Thunks.Outbound(c.On(Convention.SysV)).Name);
                    waiting.Enqueue(Thunks.Outbound(c.On(Convention.Win64)).Name);
                }
            }
        }

        FunctionCode Make(string name) {
            if (name.StartsWith("out ", StringComparison.Ordinal)) {
                return Thunks.MakeOutbound(Signature.Parse(name[4..]));
            }
            if (name.StartsWith("in ", StringComparison.Ordinal)) {
                var g = functions[name[3..]];
                if (g.Params.Any(p => p.Type.IsVector) || g.Results.Any(r => r.IsVector))
                    throw new Refusal("ABI03", "foreign callers must pass vectors by address");
                return Thunks.MakeInbound(name[3..], g.Inbound, SignatureOf(g).Args, SignatureOf(g).Result);
            }
            if (Routines.Make(name, target) is { } routine) {
                return routine;
            }
            if (name == Thunks.ProcessStart) {
                var exit = imports.First(i => i.Symbol is "ExitProcess" or "exit");
                return Thunks.MakeStart(exit.Convention == Convention.Win64, exit.Name);
            }
            if (!functions.TryGetValue(name, out var f)) {
                throw new Refusal("PIR09", module.Externals.FirstOrDefault(e => e.Name == name) is { } missing
                    ? $"@{missing.Symbol} is in module '{missing.Library}', which is not linked; give its source too" : $"nothing linked defines @{name}; give the module that exports it");
            }
            return Emitter.Emit(Selector.Select(module, f, executable, target));
        }

        var text = new List<byte>();
        var placed = new List<PlacedFunction>();
        var fixups = new List<Fixup>();
        var offsets = new Dictionary<string, int>(StringComparer.Ordinal);
        var stacks = new Dictionary<string, (ulong Own, Dictionary<External, ulong> Outside)>(StringComparer.Ordinal);
        foreach (var name in order) {
            var code = made[name];
            while (text.Count % code.Line != 0) {
                text.Add(0xCC);
            }
            offsets.Add(name, text.Count);
            fixups.AddRange(code.Fixups.Select(x => x with { At = x.At + text.Count, Next = x.Next + text.Count }));
            placed.Add(new PlacedFunction(name, text.Count, code.Code.Length, code.Unwind, StackOf(name).Own, code.Epilogues) { Outside = StackOf(name).Outside, Loops = code.Loops, Guessed = code.Guessed, Lines = code.Lines });
            text.AddRange(code.Code);
        }
        // Calls inside the text are final: both ends move together.
        var bytes = text.ToArray();
        foreach (var x in fixups.Where(x => x.Target.Kind == SymbolKind.Function)) {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(x.At), offsets[x.Target.Name] - x.Next);
        }
        var tables = new List<byte>();
        var tableOffsets = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var t in module.Tables) {
            while (tables.Count % 16 != 0) {
                tables.Add(0);
            }
            tableOffsets.Add(t.Name, tables.Count);
            foreach (var v in t.Values) {
                tables.AddRange(BitConverter.GetBytes(v).AsSpan(0, t.Element.Kind.Size));
            }
        }
        return new MachineCode(bytes, [.. tables], placed, [.. fixups.Where(x => x.Target.Kind != SymbolKind.Function)], tableOffsets, imports, module.Cells, platforms);

        (ulong Own, Dictionary<External, ulong> Outside) StackOf(string name) {
            if (stacks.TryGetValue(name, out var known)) {
                return known;
            }
            var code = made[name];
            var (frame, deepest, outside) = ((ulong)code.FrameBytes, 0UL, new Dictionary<External, ulong>());
            foreach (var (own, theirs) in code.Callees.Where(made.ContainsKey).Select(StackOf)) {
                deepest = Math.Max(deepest, own);
                foreach (var (e, before) in theirs) {
                    outside[e] = Math.Max(outside.GetValueOrDefault(e), frame + before);
                }
            }
            if (functions.TryGetValue(name, out var f)) {
                foreach (var i in Rewrite.All(f.Body)) {
                    if (i is Call c && module.Externals.FirstOrDefault(e => e.Name == c.Callee) is { Convention: Convention.Puck } import) {
                        outside[import] = Math.Max(outside.GetValueOrDefault(import), frame);
                    } else if (i is CallPointer || i is Call d && module.Externals.Any(e => e.Name == d.Callee)) {
                        deepest = Math.Max(deepest, ForeignStack);
                    }
                }
            }
            return stacks[name] = (frame + deepest, outside);
        }
    }

    /// <summary>A function's signature, for an export or an inbound thunk.</summary>
    public static Signature SignatureOf(Function f) => SignatureOf(f.Params.Select(p => p.Type), f.Results);

    static Signature SignatureOf(IEnumerable<PType> args, IEnumerable<PType> results) {
        static IEnumerable<Kind> Lanes(PType t) => Checker.AbiOf(t) is { } k ? Enumerable.Repeat(k, t.Lanes)
            : throw new Refusal("ABI03", $"{t} cannot cross a module boundary; pass a pointer to it instead");
        return Signature.Of([.. args.SelectMany(Lanes)], [.. results.SelectMany(Lanes)]);
    }

    /// <summary>
    /// The module's PKM image (spec/image.md §2): text; const holding the tables, then each frame's UNWIND_INFO, then the
    /// RUNTIME_FUNCTION rows; and a binding slot per import, the functions first and the data cells after them.
    /// </summary>
    public static Pkm Image(MachineCode code, Digest interfaceHash, IEnumerable<(string Name, Signature Signature)> exports, Func<External, (Digest Interface, uint Ordinal)> resolve) {
        var constants = new ByteWriter().Bytes(code.Tables).AlignTo(4);
        var framed = code.Functions.Where(f => f.Unwind is not null).ToList();
        var infos = new List<int>();
        foreach (var f in framed) {
            infos.Add(constants.Length);
            constants.Bytes(f.Unwind);
        }
        var constRva = (uint)((code.Text.Length + Pkm.Page - 1) / Pkm.Page * Pkm.Page);
        var rows = framed.Count == 0 ? 0 : constRva + (uint)constants.Length;
        for (var i = 0; i < framed.Count; i++) {
            constants.U32(framed[i].Offset).U32(framed[i].Offset + framed[i].Size).U32(constRva + (uint)infos[i]);
        }
        var imports = code.Imports.Select(e => {
            var (target, ordinal) = resolve(e);
            return PkmImport.Function(target, SignatureOf(e.Params, e.Results).Hash, ordinal);
        }).Concat((code.Platforms ?? []).Select(c => PkmImport.Platform(c.Hash, (uint)code.Function(Thunks.Outbound(c.On(Convention.SysV)).Name).Offset, (uint)code.Function(Thunks.Outbound(c.On(Convention.Win64)).Name).Offset)))
          .Concat(code.Cells.Select(_ => PkmImport.Cell())).ToArray();
        var platformSlots = (code.Platforms ?? []).Select(c => c.Text).ToList();
        var bindingRva = constRva + (uint)((constants.Length + Pkm.Page - 1) / Pkm.Page * Pkm.Page);
        var text = (byte[])code.Text.Clone();
        foreach (var x in code.Fixups) {
            var target = x.Target.Kind switch {
                SymbolKind.Table => constRva + (uint)code.TableOffsets[x.Target.Name],
                SymbolKind.Import when platformSlots.IndexOf(x.Target.Name) is >= 0 and var p => bindingRva + 8 * (uint)(code.Imports.Count + p),
                SymbolKind.Import => bindingRva + 8 * (uint)code.Imports.ToList().FindIndex(e => e.Name == x.Target.Name),
                _ => bindingRva + 8 * (uint)(code.Imports.Count + platformSlots.Count + code.Cells.ToList().IndexOf(x.Target.Name)),
            };
            BinaryPrimitives.WriteInt32LittleEndian(text.AsSpan(x.At), (int)((long)target + x.Past - x.Next));
        }
        return new Pkm(interfaceHash, text, constants.ToArray(), imports,
            exports.Select((e, i) => code.Function(e.Name) is var f ? new PkmExport((uint)i, (uint)f.Offset, (uint)f.Size, e.Signature.Hash) : null!).ToArray(), rows, (uint)framed.Count);
    }

    /// <summary>The stub's image for the executable writers (bootstrap/Executables): the sections and what they patch.</summary>
    public static ExecutableImage Executable(MachineCode code, ExecutablePlatform platform) {
        // Names are module-local. Slots belong to the loader, which sees one library/symbol pair
        // on Windows (case-insensitive DLL), and a versioned symbol on Linux.
        var imports = new List<ExecutableImport>();
        var offsets = new Dictionary<ExecutableImport, uint>();
        var slots = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (var e in code.Imports) {
            var import = new ExecutableImport(e.Library, e.Symbol, e.Version);
            var key = platform == ExecutablePlatform.Windows ? new ExecutableImport(e.Library.ToLowerInvariant(), e.Symbol) : import;
            if (offsets.TryAdd(key, (uint)imports.Count * 8)) {
                imports.Add(import);
            }
            slots.Add(e.Name, offsets[key]);
        }
        var fixups = code.Fixups.Select(x => x.Target.Kind switch {
            SymbolKind.Table => new Rel32Fixup((uint)x.At, (uint)x.Next, FixupTarget.ReadOnly, (uint)(code.TableOffsets[x.Target.Name] + x.Past)),
            SymbolKind.Import => new Rel32Fixup((uint)x.At, (uint)x.Next, FixupTarget.Import, slots[x.Target.Name]),
            _ => new Rel32Fixup((uint)x.At, (uint)x.Next, FixupTarget.Data, (uint)(64 * code.Cells.ToList().IndexOf(x.Target.Name) + x.Past)),
        }).ToList();
        return new ExecutableImage(platform, code.Text, code.Tables, new byte[64 * code.Cells.Count],
            imports, fixups, (uint)code.Function(Thunks.ProcessStart).Offset,
            [.. code.Functions.Where(f => f.Unwind is not null).Select(f => new UnwindEntry((uint)f.Offset, (uint)(f.Offset + f.Size), f.Unwind))],
            Symbols: [.. code.Functions.Select(f => new ExecutableSymbol(f.Name.Replace(' ', ':'), (uint)f.Offset, (uint)f.Size,
                f.Name == Thunks.ProcessStart ? FrameKind.Entry : f.Unwind is null ? FrameKind.Leaf : FrameKind.Rbp, f.Name == Thunks.ProcessStart || f.Unwind is null ? null : [.. f.Epilogues.Select(e => (uint)e)]))]);
    }
}
