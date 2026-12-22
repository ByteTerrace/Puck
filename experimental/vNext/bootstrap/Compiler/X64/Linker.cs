using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>Function location, unwind data and estimated maximum stack bytes through local calls, excluding imported Puck callees.</summary>
public sealed record PlacedFunction(string Name, int Offset, int Size, byte[]? Unwind, ulong Stack, IReadOnlyList<int> Epilogues) {
    /// <summary>Imported Puck callees mapped to maximum stack bytes already in use at the call.</summary>
    public IReadOnlyDictionary<External, ulong> Outside { get; init; } = new Dictionary<External, ulong>();
    public IReadOnlyList<(int At, ulong Turns)> Loops { get; init; } = [];
    /// <summary>The number of the cycle of calls on which the function lies, or 0, and the most calls of that cycle from one call from outside.</summary>
    public (int Number, ulong Calls) Cycle { get; init; }
    public Hints Hints { get; init; } = Hints.None;
    public IReadOnlyList<(int At, int Statement)> Lines { get; init; } = [];
    public Work? Work { get; init; }
}

/// <summary>
/// Machine code aligned per function to 16 or 64 bytes, constant tables and fixups left for image or executable layout.
/// </summary>
/// <remarks><see cref="Platforms"/> lists the <c>c</c> signatures called through image platform slots in slot order,
/// after import slots and before cell slots; both outbound thunks are emitted in <see cref="Text"/>.</remarks>
public sealed record MachineCode(byte[] Text, byte[] Tables, IReadOnlyList<PlacedFunction> Functions, IReadOnlyList<Fixup> Fixups,
    IReadOnlyDictionary<string, int> TableOffsets, IReadOnlyList<External> Imports, IReadOnlyList<string> Cells, IReadOnlyList<Signature>? Platforms = null) {
    public PlacedFunction Function(string name) => Functions.First(f => f.Name == name);
    /// <summary>The functions that have a place of their own. Of several versions of a function that came out the same, the first has the code and the others lie at its place.</summary>
    public IEnumerable<PlacedFunction> Standing => Functions.DistinctBy(f => f.Offset);
    /// <summary>The calls and addresses of functions here, whose numbers are in <see cref="Text"/> already.</summary>
    public IReadOnlyList<Fixup> Inside { get; init; } = [];
    /// <summary>Whether a loop here runs on several cores, through the slot after the platform slots.</summary>
    public bool Splits => Fixups.Any(f => Selector.SplitBody(f.Target) is not null);
}

public static class Linker {
    /// <summary>
    /// Stack allowance for foreign and indirect calls on both platforms. GPU drivers can compile pipelines on this stack.
    /// The 8 MiB allowance reflects a common Linux stack limit (<c>ulimit -s</c>). Windows commonly reserves 1 MiB.
    /// </summary>
    public const ulong ForeignStack = 8 * 1024 * 1024;

    /// <summary>Stack allowance for the stub's <c>split</c> under the ranges of a loop that it runs for its caller.</summary>
    public const ulong SplitStack = 4096;

    /// <summary>Modules as <see cref="Merge"/> links them, without and with their shader stages. A <see cref="Module"/> never changes.</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Module, Module>[] Owned = [[], []];

    /// <summary>
    /// Merges modules for an executable link: module 0 keeps bare names, other modules are prefixed <c>Module.name</c>,
    /// and cross-module Puck calls become direct calls.
    /// </summary>
    /// <remarks>
    /// Tables imported by value already carry qualified names so one copy is retained. When <paramref name="stages"/> is true,
    /// module 0 keeps its shader entries and all modules keep non-entry functions, including GPU helpers.
    /// </remarks>
    public static Module Merge(IReadOnlyList<Module> modules, bool stages = false) {
        // A module whose Puck imports are all linked to its imports becomes the same whatever else is linked.
        Module Own(Module m, int index) => index > 0 && m.Externals.All(e => e.Convention != Convention.Puck || modules.Skip(1).Any(o => o.Name == e.Library))
            ? Owned[stages ? 1 : 0].GetValue(m, _ => Over(m, index)) : Over(m, index);
        Module Over(Module m, int index) {
            string Named(string name) => index == 0 ? name : $"{m.Name}.{name}";
            // Imported tables are already qualified as `Module.table`.
            string Shared(string table) => table.Contains('.', StringComparison.Ordinal) ? table : Named(table);
            var exports = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var e in m.Externals.Where(e => e.Convention == Convention.Puck)) {
                if (Enumerable.Range(0, modules.Count).FirstOrDefault(i => modules[i].Name == e.Library, -1) is >= 0 and var i) {
                    exports.Add(e.Name, i == 0 ? e.Symbol : $"{e.Library}.{e.Symbol}");
                }
            }
            string Symbol(string name) => exports.GetValueOrDefault(name) ?? Named(name);
            Region Renamed(Region r) => r with {
                Body = r.Body.Select(i => Rewrite.Map(i, v => v, v => v, Renamed) switch {
                    Call c => c with { Callee = Symbol(c.Callee), With = c.With.Select(w => w.Renamed(Symbol)).ToArray() }, Lookup l => l with { Table = Shared(l.Table) }, AddressOf a => a with { Symbol = Shared(a.Symbol) }, Pir.Split s => s with { Body = Symbol(s.Body) }, var same => same,
                }).ToArray(),
            };
            return m with {
                Functions = m.Functions.Where(f => stages ? index == 0 || f.Stage == Stage.None : f.Stage == Stage.None && f.Effect != Effect.Gpu).Select(f => f with { Name = Named(f.Name), Body = Renamed(f.Body), Takes = f.Takes.Select(t => t.Renamed(Named)).ToArray() }).ToArray(),
                Tables = m.Tables.Select(t => t with { Name = Shared(t.Name) }).ToArray(),
                Cells = m.Cells.Select(Named).ToArray(),
                // Unresolved externals remain here so Compile reports them if reachable.
                Externals = m.Externals.Where(e => !exports.ContainsKey(e.Name)).Select(e => e with { Name = Named(e.Name) }).ToArray(),
            };
        }
        var own = modules.Select(Own).ToList();
        return new Module(modules[0].Name, stages ? modules[0].PushBlocks : Seq<PushBlock>.Empty, own.SelectMany(m => m.Functions).ToArray()) {
            Tables = own.SelectMany(m => m.Tables).DistinctBy(t => t.Name).ToArray(), Cells = own.SelectMany(m => m.Cells).ToArray(), Externals = own.SelectMany(m => m.Externals).ToArray(),
        };
    }

    /// <summary>
    /// Compiles and links the transitive closure of <paramref name="roots"/> into machine code for one target.
    /// </summary>
    /// <remarks>
    /// Executables link all Puck callees directly (<see cref="Merge"/>); PKM images call external modules through binding slots.
    /// </remarks>
    /// <param name="platform">Target platform ABI for executable <c>c</c> calls (defaults to the host OS).</param>
    /// <param name="tier">The target, or null for <see cref="Tier.Low"/>.</param>
    public static MachineCode Compile(Module module, IEnumerable<string> roots, bool executable, Convention? platform = null, Tier? tier = null) {
        var target = platform ?? Host;
        var making = new Making(module, executable, target, f => new(Emitter.Emit(Selector.Select(module, f, executable, target, tier))), new Stages());
        return making.Link([.. roots], code => code.Low);
    }

    /// <summary>
    /// Compiles and links the transitive closure of <paramref name="roots"/> once for each target. Where no function asked for its
    /// target, both are the same object. Imports and platform slots stand in one order at both, because a plan binds them once (<c>spec/plan.md</c> §2).
    /// </summary>
    /// <param name="executable">Whether the code is for this process, as in <see cref="Compile"/>, and not for an image.</param>
    /// <param name="stages">Timer that counts emission under <c>emit</c>.</param>
    /// <param name="pieces">Build cache for images that reuses emitted code whose inputs are unchanged.</param>
    /// <param name="platform">As in <see cref="Compile"/>.</param>
    public static Tiered<MachineCode> Both(Module module, IReadOnlyList<string> roots, Stages stages, Pieces? pieces = null, bool executable = false, Convention? platform = null) {
        var target = platform ?? Host;
        var making = new Making(module, executable, target, f => pieces is null ? Ends(module, f, executable, target) : pieces.Emit(module, f, target, () => Ends(module, f, executable, target)), stages);
        var low = making.Link(roots, code => code.Low);
        return making.Alike ? new(low) : new(low, making.Link(roots, code => code.Upper, low.Platforms));
    }

    /// <summary>Makes a function for each target, side by side, or once where nothing was asked of the target. Where only the last pass asked, the others run once.</summary>
    static Tiered<FunctionCode> Ends(Module module, Function f, bool executable, Convention platform) {
        var tier = new Asking(Tier.Low);
        var passed = Selector.Passed(module, f, tier);
        FunctionCode Low() => Emitter.Emit(Selector.Chosen(module, passed, executable, platform));
        FunctionCode Upper() => Emitter.Emit(Selector.Chosen(module, tier.Early ? Selector.Passed(module, f, new(Tier.Upper)) : Rows.Covered(passed), executable, platform));
        if (!tier.Asked) return new(Low());
        if (Emitter.Watch.Value is not null) return new(Low(), Upper());
        var upper = Task.Run(Upper);
        return new(Low(), upper.GetAwaiter().GetResult());
    }

    static Convention Host => OperatingSystem.IsWindows() ? Convention.Win64 : Convention.SysV;

    /// <summary>The functions of one module as code, each made once, and what links them.</summary>
    sealed class Making(Module module, bool executable, Convention target, Func<Function, Tiered<FunctionCode>> emit, Stages stages) {
        readonly Dictionary<string, Function> functions = module.Functions.Where(f => f.Stage == Stage.None && f.Effect != Effect.Gpu).ToDictionary(f => f.Name, StringComparer.Ordinal);
        readonly List<External> imports = module.Externals.Where(e => !executable || e.Convention != Convention.Puck).ToList();
        readonly Dictionary<string, Tiered<FunctionCode>> all = new(StringComparer.Ordinal);
        Dictionary<string, Func<Tiered<FunctionCode>>>? ahead;

        /// <summary>Whether every function made so far is the same at both targets.</summary>
        public bool Alike => all.Values.All(f => f.Alike);

        Tiered<FunctionCode> Of(string name) {
            if (all.TryGetValue(name, out var known)) return known;
            return all[name] = ahead!.TryGetValue(name, out var one) ? one() : stages.Run("emit", () => Make(name));
        }

        Tiered<FunctionCode> Make(string name) {
            if (name.StartsWith("out ", StringComparison.Ordinal)) {
                return new(Thunks.MakeOutbound(Signature.Parse(name[4..])));
            }
            if (name.Split(' ') is ["in", .. var by, var called]) {
                var g = functions[called];
                if (g.Params.Any(p => p.Type.IsVector) || g.Results.Any(r => r.IsVector))
                    throw new Refusal("ABI03", "Foreign callers must pass and return vectors by pointer");
                return new(Thunks.MakeInbound(called, by is [var own] ? Enum.Parse<Convention>(own) : g.Inbound, SignatureOf(g).Args, SignatureOf(g).Result, name));
            }
            if (Routines.Make(name, target) is { } routine) {
                return new(routine);
            }
            if (name == Thunks.ProcessStart) {
                var exit = imports.First(i => i.Symbol is "ExitProcess" or "exit");
                return new(Thunks.MakeStart(exit.Convention == Convention.Win64, exit.Name));
            }
            if (!functions.TryGetValue(name, out var f)) {
                throw new Refusal("PIR09", module.Externals.FirstOrDefault(e => e.Name == name) is { } missing
                    ? $"Function `@{missing.Symbol}` is imported from unlinked module `{missing.Library}`; include its source" : $"No linked module defines `@{name}`; include the module that exports it");
            }
            return emit(f);
        }

        /// <summary>Places what the roots reach, with the code that <paramref name="end"/> takes of each function.</summary>
        /// <param name="slots">Platform slots that come first, so that the code of another target finds them in the same order.</param>
        public MachineCode Link(IReadOnlyList<string> roots, Func<Tiered<FunctionCode>, FunctionCode> end, IReadOnlyList<Signature>? slots = null) {
            var made = new Dictionary<string, FunctionCode>(StringComparer.Ordinal);
            var platforms = new List<Signature>(slots ?? []);
            var called = new HashSet<Signature>();
            var order = new List<string>();
            var waiting = new Queue<string>(roots);
            // What the roots reach is made side by side, as no function needs another's code. A test that watches the emitter is told of one after the other.
            ahead ??= Emitter.Watch.Value is null ? stages.Run("emit", () => Ahead([.. Bodies.Reached(waiting, functions)], Make)) : [];
            Place();
            // A slot that only the other target calls has its thunks here too.
            foreach (var c in platforms.ToList()) Slot(c);
            Place();

            void Place() {
                while (waiting.TryDequeue(out var name)) {
                    if (made.ContainsKey(name)) {
                        continue;
                    }
                    var code = end(Of(name));
                    made.Add(name, code);
                    order.Add(name);
                    // Enqueue every function referenced by a direct call or address fixup.
                    foreach (var next in code.Fixups.Where(x => x.Target.Kind == SymbolKind.Function)) {
                        waiting.Enqueue(next.Target.Name);
                    }
                    foreach (var slot in code.Fixups.Where(x => x.Target.Kind == SymbolKind.Import && x.Target.Name.StartsWith("c ", StringComparison.Ordinal))) {
                        Slot(Signature.Parse(slot.Target.Name));
                    }
                }
            }

            // Platform slot signatures require both SysV and Win64 outbound thunks.
            void Slot(Signature c) {
                if (!called.Add(c)) return;
                if (!platforms.Contains(c)) platforms.Add(c);
                waiting.Enqueue(Thunks.Outbound(c.On(Convention.SysV)).Name);
                waiting.Enqueue(Thunks.Outbound(c.On(Convention.Win64)).Name);
            }

            var text = new List<byte>();
            var placed = new List<PlacedFunction>();
            var fixups = new List<Fixup>();
            var offsets = new Dictionary<string, int>(StringComparer.Ordinal);
            var stacks = new Dictionary<string, (ulong Own, Dictionary<External, ulong> Outside)>(StringComparer.Ordinal);
            var recursion = new Recursion(order, name => made[name].Callees, name => functions.TryGetValue(name, out var f) && f.Counted);
            var stand = Joined();
            foreach (var name in order) {
                var code = made[name];
                if (stand[name] != name) {
                    offsets.Add(name, offsets[stand[name]]);
                } else {
                    while (text.Count % code.Line != 0) {
                        text.Add(0xCC);
                    }
                    offsets.Add(name, text.Count);
                    fixups.AddRange(code.Fixups.Select(x => x with { At = x.At + text.Count, Next = x.Next + text.Count }));
                    text.AddRange(code.Code);
                }
                placed.Add(new PlacedFunction(name, offsets[name], code.Code.Length, code.Unwind, StackOf(name).Own, code.Epilogues) { Outside = StackOf(name).Outside, Loops = code.Loops, Cycle = recursion.Cycle(name) is not 0 and var cycle ? (cycle, order.Where(g => recursion.Cycle(g) == cycle).Max(g => functions[g].Calls)) : default, Hints = code.Hints, Lines = code.Lines, Work = code.Work });
            }
            // Intra-section function relocations are final once placed because sender and target move together.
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
            // Vector constants follow, one copy each regardless of caller count, aligned to their size so no load splits a cache line.
            foreach (var (name, lanes) in order.SelectMany(n => made[n].Constants).OrderBy(c => c.Key, StringComparer.Ordinal)) {
                if (tableOffsets.ContainsKey(name)) {
                    continue;
                }
                while (tables.Count % lanes.Length != 0) {
                    tables.Add(0);
                }
                tableOffsets.Add(name, tables.Count);
                tables.AddRange(lanes);
            }
            return new MachineCode(bytes, [.. tables], placed, [.. fixups.Where(x => x.Target.Kind != SymbolKind.Function)], tableOffsets, imports, module.Cells, platforms) { Inside = [.. fixups.Where(x => x.Target.Kind == SymbolKind.Function)] };

            // For each function the one whose code stands for it: itself, or the first version of the same function with the same code, whose calls may go to
            // versions that are the same. Only versions, so that a trace never tells of a function that did not run, and only where the bounds of the
            // loops, the lines and the hints agree too, so that every price is still that of the function it names.
            Dictionary<string, string> Joined() {
                var stand = order.ToDictionary(n => n, StringComparer.Ordinal);
                string First(string name) => stand[name] == name ? name : First(stand[name]);
                IEnumerable<Fixup> Targets(FunctionCode c) => c.Fixups.Select(x => x.Target.Kind == SymbolKind.Function ? x with { Target = x.Target with { Name = First(x.Target.Name) } } : x);
                static bool Alike(Hints a, Hints b) => a.Guessed.SequenceEqual(b.Guessed) && a.Seldom.SequenceEqual(b.Seldom) && a.Widths.SequenceEqual(b.Widths)
                    && (a.Taken ?? []).SequenceEqual(b.Taken ?? []) && (a.Turns ?? []).SequenceEqual(b.Turns ?? []);
                bool Same(FunctionCode a, FunctionCode b) => a.Code.AsSpan().SequenceEqual(b.Code) && a.Line == b.Line && a.FrameBytes == b.FrameBytes
                    && a.Loops.SequenceEqual(b.Loops) && a.Lines.SequenceEqual(b.Lines) && Alike(a.Hints, b.Hints) && Targets(a).SequenceEqual(Targets(b));
                var versions = order.Where(n => functions.ContainsKey(n) && recursion.Cycle(n) == 0)
                    .GroupBy(n => n.Split(FunctionSymbol.Made)[0], StringComparer.Ordinal).Select(g => g.ToList()).Where(g => g.Count > 1).ToList();
                for (var found = true; found;) {
                    found = false;
                    foreach (var all in versions) {
                        for (var k = 1; k < all.Count; k++) {
                            if (all.Take(k).FirstOrDefault(first => Same(made[first], made[all[k]])) is not { } twin) continue;
                            (stand[all[k]], found) = (twin, true);
                            all.RemoveAt(k--);
                        }
                    }
                }
                return order.ToDictionary(n => n, First, StringComparer.Ordinal);
            }

            (ulong Own, Dictionary<External, ulong> Outside) StackOf(string name) {
                if (stacks.TryGetValue(name, out var known)) {
                    return known;
                }
                if (recursion.Cycle(name) is not 0 and var cycle) {
                    // The deepest calls out of the cycle can come at its full depth.
                    var (open, below, beyond) = (Open(name), 0UL, new Dictionary<External, ulong>());
                    foreach (var member in order.Where(n => recursion.Cycle(n) == cycle)) {
                        var (own, theirs) = Under(member, open, callee => recursion.Cycle(callee) != cycle);
                        below = Math.Max(below, own);
                        foreach (var (e, before) in theirs) beyond[e] = Math.Max(beyond.GetValueOrDefault(e), before);
                    }
                    return stacks[name] = (open + below, beyond);
                }
                var frame = (ulong)made[name].FrameBytes;
                var (deepest, outside) = Under(name, frame, _ => true);
                return stacks[name] = (frame + deepest, outside);
            }

            // The most bytes of the calls that are open at once on the cycle of a function, from a call of it on.
            ulong Open(string name) {
                var ways = new Dictionary<string, ulong>(StringComparer.Ordinal);
                IEnumerable<string> Inside(string f) => made[f].Callees.Where(g => recursion.Cycle(g) == recursion.Cycle(name));
                // The most bytes until the next call of a counted function. Without those, a cycle has a proved depth.
                ulong Way(string f) {
                    if (ways.TryGetValue(f, out var way)) return way;
                    var part = recursion.Proved(f);
                    string[] members = part == 0 ? [f] : [.. order.Where(g => recursion.Proved(g) == part)];
                    way = members.Max(g => (ulong)made[g].FrameBytes) * (part == 0 ? 1 : functions[f].Depth)
                        + members.SelectMany(Inside).Where(g => !functions[g].Counted && (part == 0 || recursion.Proved(g) != part)).Select(Way).Append(0UL).Max();
                    foreach (var g in members) ways[g] = way;
                    return way;
                }
                var counted = order.Where(g => recursion.Cycle(g) == recursion.Cycle(name) && functions[g].Counted).ToList();
                return Way(name) + (counted.Count == 0 ? 0 : counted.Max(Way) * (functions[counted[0]].Depth - (functions[name].Counted ? 1UL : 0)));
            }

            // The most bytes that calls of a function take, and for each import what is in use when it is called. `frame` is in use before.
            (ulong Deepest, Dictionary<External, ulong> Outside) Under(string name, ulong frame, Func<string, bool> counts) {
                var code = made[name];
                var (deepest, outside) = (0UL, new Dictionary<External, ulong>());
                var split = code.Fixups.Select(x => Selector.SplitBody(x.Target)).OfType<string>().Select(b => (b, SplitStack));
                foreach (var (callee, above) in code.Callees.Where(c => made.ContainsKey(c) && counts(c)).Select(c => (c, 0UL)).Concat(split)) {
                    var (own, theirs) = StackOf(callee);
                    deepest = Math.Max(deepest, above + own);
                    foreach (var (e, before) in theirs) {
                        outside[e] = Math.Max(outside.GetValueOrDefault(e), frame + above + before);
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
                return (deepest, outside);
            }
        }
    }

    /// <summary>Makes the code of each name on several threads. Asking for one that failed throws what it threw; one that nobody asks for fails silently.</summary>
    static Dictionary<string, Func<T>> Ahead<T>(string[] names, Func<string, T> make) {
        var made = new Func<T>[names.Length];
        Parallel.For(0, names.Length, i => {
            try {
                var code = make(names[i]);
                made[i] = () => code;
            } catch (Exception e) {
                var wrong = ExceptionDispatchInfo.Capture(e);
                made[i] = () => { wrong.Throw(); return default!; };
            }
        });
        return names.Zip(made).ToDictionary(StringComparer.Ordinal);
    }

    /// <summary>Returns the ABI signature for an exported function or inbound thunk.</summary>
    public static Signature SignatureOf(Function f) => f.Types > 0 ? Signature.Of([], []) : SignatureOf(f.Params.Select(p => p.Type), f.Results);

    static Signature SignatureOf(IEnumerable<PType> args, IEnumerable<PType> results) {
        static IEnumerable<Kind> Lanes(PType t) => Checker.Words(t)
            ?? throw new Refusal("ABI03", $"`{t}` cannot cross a module boundary; pass a pointer instead");
        return Signature.Of([.. args.SelectMany(Lanes)], [.. results.SelectMany(Lanes)]);
    }

    /// <summary>
    /// Builds a module PKM image (spec/image.md §2) containing machine code, constant tables, <c>UNWIND_INFO</c>,
    /// <c>RUNTIME_FUNCTION</c> entries, and binding slots (imports, platform thunks, <c>split</c>, then data cells).
    /// </summary>
    public static Pkm Image(MachineCode code, Digest interfaceHash, IEnumerable<(string Name, Signature Signature)> exports, Func<External, (Digest Interface, uint Ordinal)> resolve) {
        var constants = new ByteWriter().Bytes(code.Tables).AlignTo(4);
        var framed = code.Standing.Where(f => f.Unwind is not null).ToList();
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
          .Concat(code.Splits ? [PkmImport.Split()] : []).Concat(code.Cells.Select(_ => PkmImport.Cell())).ToArray();
        var platformSlots = (code.Platforms ?? []).Select(c => c.Text).ToList();
        var split = code.Imports.Count + platformSlots.Count;
        var bindingRva = constRva + (uint)((constants.Length + Pkm.Page - 1) / Pkm.Page * Pkm.Page);
        var text = (byte[])code.Text.Clone();
        foreach (var x in code.Fixups) {
            var target = x.Target.Kind switch {
                SymbolKind.Table => constRva + (uint)code.TableOffsets[x.Target.Name],
                SymbolKind.Import when platformSlots.IndexOf(x.Target.Name) is >= 0 and var p => bindingRva + 8 * (uint)(code.Imports.Count + p),
                SymbolKind.Import when Selector.SplitBody(x.Target) is not null => bindingRva + 8 * (uint)split,
                SymbolKind.Import => bindingRva + 8 * (uint)code.Imports.ToList().FindIndex(e => e.Name == x.Target.Name),
                SymbolKind.Cell => bindingRva + 8 * (uint)(split + (code.Splits ? 1 : 0) + code.Cells.ToList().IndexOf(x.Target.Name)),
                SymbolKind.Function => throw new UnreachableException("a call is placed when the module links"),
            };
            BinaryPrimitives.WriteInt32LittleEndian(text.AsSpan(x.At), (int)((long)target + x.Past - x.Next));
        }
        return new Pkm(interfaceHash, text, constants.ToArray(), imports,
            exports.Select((e, i) => code.Function(e.Name) is var f ? new PkmExport((uint)i, (uint)f.Offset, (uint)f.Size, e.Signature.Hash) : null!).ToArray(), rows, (uint)framed.Count);
    }
}
