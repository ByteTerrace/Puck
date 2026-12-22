using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;
using Puck.Pir;
using Binding = Puck.Pir.Binding;

namespace Puck.Pir {
    /// <summary>Prints a module in the canonical text form (<c>PirText.write</c>).</summary>
    public static class Printer {
        public static string Print(Module m) => Compiler.Rows.Print(m);
    }

    /// <summary>Reads the text form of a module (<c>PirText.read</c>).</summary>
    public static class Parser {
        public static Module Parse(string text) => Compiler.Rows.Parse(text);
    }

    /// <summary>Checks a module (<c>Verifier.verify</c>), and throws what is wrong with it.</summary>
    public static class Verifier {
        public static void Verify(Module m) => Compiler.Rows.Verify(m);
    }
}

namespace Puck.Compiler {
    /// <summary>A whole module as the tables of <c>Pir</c>, there and back.</summary>
    public sealed unsafe partial class Rows {
        // The rows of `Pir` that no pass reads, in the order there.
        struct Typed { public byte Kind, Lanes; public ushort Open; }
        internal struct Bound { public uint Name, Number; public bool Numbered; }
        internal struct Param { public Bound Binding; public uint Holds, Times, Behind; }
        struct Outcome { public Typed Type; public Bound Binding; }
        struct Opened { public uint Name; public bool IsType; public Span Takes, Gives; }
        struct Pushed { public uint Name, Size; public Span Members; }
        struct Member { public uint Name, Offset; public Typed Type; }
        struct Tabled { public uint Name; public Typed Type; public uint Count, At; }
        struct Outside { public uint Name; public byte Convention, Effect; public bool Variadic, Versioned; public uint Library, Symbol, Version; public Span Takes, Gives; }
        struct Shaped { public Typed Type; public uint Each, Count; public Span Parts; public uint Align; }
        struct Past { public uint Shape, Nth; public bool Part; }
        struct Filled { public uint Symbol, Shape; }
        struct Coded {
            public uint Name;
            public byte Effect, Stage, Inbound;
            public bool Counted;
            public uint Push, X, Y, Z, Depth;
            public ulong Calls;
            public Span Params, Gives, Takes, Steps, Values, Regions, Operands, Numbers, Distances, Fillers, Names;
        }

        /// <summary><c>Maps.Index</c>.</summary>
        internal struct Slotted { public Tree.View Slots; public uint Count; public ulong Seed; }
        /// <summary><c>Lists.List</c>.</summary>
        internal struct Listed {
            public Tree.View Items;
            public uint Count;
            public readonly ReadOnlySpan<T> Of<T>() where T : unmanaged => new(Items.At, (int)Count);
            public readonly ReadOnlySpan<T> Of<T>(Span s) where T : unmanaged => Of<T>().Slice((int)s.At, (int)s.Count);
        }

#pragma warning disable CS0169, CS0649 // Puck alone writes and reads some of what follows.
        struct Marked { public uint Step, Call; }
        /// <summary><c>Pir.Module</c>.</summary>
        internal struct Tables {
            public uint Name;
            public Listed Text, Symbols;
            public Slotted SymbolIndex;
            public Listed Shapes;
            public Slotted ShapeIndex;
            public Listed Parts, Types, Pushes, Members, All, Data, Cells, Externals, Functions, Params, Outcomes, Openings;
            public Listed Steps, Values, Regions, Operands, Numbers, Distances, Fillers, Names, Marks;
        }

        /// <summary><c>Front.Modular</c>.</summary>
        internal struct Modular {
            readonly Tree.Arena arena;
            Tables module;
            public Tree.View Text;

#pragma warning restore CS0169, CS0649
            /// <summary>What this thread hands over, whose arena stays open.</summary>
            [ThreadStatic] static Modular* own;
            static Modular* Own => own == null ? own = (Modular*)NativeMemory.AllocZeroed((nuint)sizeof(Modular)) : own;

            /// <summary>Has <paramref name="entry"/> of <c>Front</c> work on <paramref name="module"/>, or on <paramref name="text"/> for none. Throws what it refuses.</summary>
            internal static Modular* Asked(string entry, Module? module, ReadOnlySpan<byte> text) {
                var job = Own;
                fixed (byte* at = text) {
                    job->Text = new(at, text.Length);
                    var room = module is null ? [] : new Whole(module).Handed(out job->module);
                    try {
                        if (Front.Modular(entry, job)) return job;
                        var said = Encoding.UTF8.GetString(job->Text.Of<byte>());
                        if (said.IndexOf(' ') is > 0 and var code) throw new Refusal(said[..code], said[(code + 1)..]);
                        throw new InvalidOperationException("the system gave no memory for the tables of a module");
                    } finally {
                        room.ForEach(static at => NativeMemory.Free((void*)at));
                    }
                }
            }

            internal static Module Read(string text) => new Read(Asked("read_module", null, Encoding.UTF8.GetBytes(text))->module).Module();
        }

        /// <summary>
        /// Puts small functions of <paramref name="m"/> into those that call them (<c>Inliner.run</c>). A function that nothing changes comes back itself.
        /// </summary>
        public static Module Inlined(Module m, Func<Function, Says> says) {
            if (Front.Passed(null)) return m;
            var said = m.Functions.Select(says).ToArray();
            var whole = new Whole(m);
            Passing job = new() { Which = Passes.Inline, Worked = worked.Worked, Start = worked.Start };
            var room = whole.Handed(out job.Module);
            try {
                fixed (Says* each = said) {
                    job.Says = new(each, said.Length);
                    Front.Passed(&job);
                }
                worked = (job.Worked, job.Start);
                return m with { Functions = new Read(job.Module, whole).Functions(m.Functions, whole.Functions) };
            } finally {
                room.ForEach(static at => NativeMemory.Free((void*)at));
            }
        }

        /// <summary><c>Inliner.Says</c>.</summary>
        [Flags]
        public enum Says : byte { None, Kept = 1, Stays = 2 }

        internal static string Print(Module m) => Encoding.UTF8.GetString(Modular.Asked("write_module", m, [])->Text.Of<byte>());
        internal static void Verify(Module m) => Modular.Asked("verify_module", m, []);
        internal static Module Parse(string text) => Modular.Read(text);

        readonly Whole? whole;
        readonly List<Past> distances = [];
        readonly List<Filled> fillers = [];
        readonly string name = "";

        Rows(Function f, Whole whole) {
            (this.whole, name) = (whole, f.Name);
            Add(f.Body, uint.MaxValue, 0);
        }

        /// <summary>The number of the value that a step reads. A name says it no longer in the tables, so what is wrong with one is refused here.</summary>
        uint Used(Value v) {
            if (whole is null) return at[v.Name];
            if (!at.TryGetValue(v.Name, out var number)) throw new Refusal("PIR03", $"Function `@{name}`: SSA value `{v}` is not defined on any enclosing path. Define it before use in this or an enclosing region.");
            return named[(int)number].Type is var type && type == v.Type ? number : throw new Refusal("PIR04", $"Function `@{name}`: `{v}` was defined as `{type}`, used as `{v.Type}`. Use the defined type or insert a conversion.");
        }

        void Fresh(Value v) {
            if (whole is not null && at.ContainsKey(v.Name)) throw new Refusal("PIR02", $"Function `@{name}`: SSA value `{v}` is defined more than once. Rename one definition.");
        }

        /// <summary>Adds what no pass reads to the row of <paramref name="i"/>, or without a module the number of <paramref name="i"/> itself.</summary>
        void Rest(Instr i, ref Stage step) {
            if (whole is null) {
                step.Symbol = step.Mark = (uint)instructions.Count;
                step.Member = MemberOf(i);
                if (i is AddressOf a && module?.Tables.FirstOrDefault(t => t.Name == a.Symbol) is { } table) step.Holds = (uint)(table.Values.Count * table.Element.Kind.Size);
                return;
            }
            Span Beyond(Seq<Distance> past) {
                foreach (var d in past) distances.Add(new() { Shape = whole.Shape(d.Of), Nth = (uint)d.Nth, Part = d.Part });
                return new() { At = (uint)(distances.Count - past.Count), Count = (uint)past.Count };
            }
            step.Mark = whole.Mark(i, name);
            switch (i) {
                case Prove p:
                    var type = p.A.Type.Element;
                    var own = CollectionsMarshal.AsSpan(Numbers)[^2..];
                    if (Literals.Value(type, own[0]) != p.Low || Literals.Value(type, own[1]) != p.High) throw new Refusal("PIR04", $"Function `@{name}`: `prove` range `{p.Low}..={p.High}` for `{p.A}` exceeds the raw storage range for `{type}`");
                    break;
                case Pir.Load l: step.Extra = Beyond(l.Past); break;
                case Pir.Store s: step.Extra = Beyond(s.Past); break;
                case Offset o: (step.Extra, step.Holds) = (Beyond(o.Past), (uint)o.Holds.Bytes); break;
                case PushLoad p: (step.Symbol, step.Member) = (whole.Symbol(p.Block), whole.Symbol(p.Member)); break;
                case Lookup l: step.Symbol = whole.Symbol(l.Table); break;
                case AddressOf a: step.Symbol = whole.Symbol(a.Symbol); break;
                case Pir.Split s: step.Symbol = whole.Symbol(s.Body); break;
                case Indexed x: step.Shape = whole.Shape(x.Of); break;
                case CallPointer c: (step.Convention, step.Traits) = ((byte)c.Convention, (byte)(c.Variadic ? 8 : 0)); break;
                case Pir.Call c:
                    step.Symbol = whole.Symbol(c.Callee);
                    if (!c.Hands) break;
                    foreach (var w in c.With) fillers.Add(w is Filler.Type t ? new() { Shape = whole.Shape(t.Shape) } : new() { Symbol = whole.Symbol(((Filler.Function)w).Name) });
                    step.Extra = new() { At = (uint)(fillers.Count - c.With.Count), Count = (uint)c.With.Count };
                    (step.Carried, step.Shared) = ((uint)c.Carried.Count, (uint)c.Shared.Count);
                    break;
            }
        }

        /// <summary>The rows of a module, one table after another.</summary>
        sealed class Whole {
            readonly Dictionary<string, uint> symbols = new(StringComparer.Ordinal) { [""] = 0 };
            readonly uint name;
            readonly List<byte> text = [], data = [], names = [];
            readonly List<Span> texts = [default];
            readonly List<Shaped> shapes = [default];
            readonly List<uint> parts = [], cells = [], operands = [];
            readonly List<Typed> types = [];
            readonly List<Pushed> pushes = [];
            readonly List<Member> members = [];
            readonly List<Tabled> tables = [];
            readonly List<Outside> externals = [];
            readonly List<Coded> functions = [];
            readonly List<Param> parameters = [];
            readonly List<Outcome> outcomes = [];
            readonly List<Opened> openings = [];
            readonly List<Stage> steps = [];
            readonly List<Held> values = [];
            readonly List<Part> regions = [];
            readonly List<UInt128> numbers = [];
            readonly List<Past> distances = [];
            readonly List<Filled> fillers = [];
            /// <summary>The instruction of each step.</summary>
            internal readonly List<Instr> Instructions = [];
            readonly List<Marked> marks = [default];
            /// <summary>The instruction of each mark but the first, and the function that it stands in.</summary>
            internal readonly List<(Instr Step, string In)> Marks = [];

            internal ReadOnlySpan<Coded> Functions => CollectionsMarshal.AsSpan(functions);

            internal uint Mark(Instr i, string within) {
                Marks.Add((i, within));
                marks.Add(new() { Step = (uint)Marks.Count });
                return (uint)Marks.Count;
            }

            static Span Put<T>(List<T> to, IEnumerable<T> more) {
                var at = to.Count;
                to.AddRange(more);
                return new() { At = (uint)at, Count = (uint)(to.Count - at) };
            }

            internal uint Symbol(string? called) {
                if (symbols.TryGetValue(called ??= "", out var number)) return number;
                texts.Add(Put(text, Encoding.UTF8.GetBytes(called)));
                symbols.Add(called, number = (uint)symbols.Count);
                return number;
            }

            static Typed Of(PType t) => new() { Kind = (byte)t.Kind, Lanes = (byte)t.Lanes, Open = (ushort)t.At };

            internal uint Shape(Shape? shape) {
                if (shape is null) return 0;
                var row = shape switch {
                    Pir.Shape.Leaf l => new Shaped { Type = Of(l.Type) },
                    Pir.Shape.Many m => new() { Each = Shape(m.Each), Count = (uint)m.Count },
                    Pir.Shape.Parts p => new() { Parts = Put(parts, p.Each.Select(Shape).ToArray()), Align = (uint)p.Align },
                    _ => throw new InvalidOperationException($"no row for `{shape}`"),
                };
                shapes.Add(row);
                return (uint)shapes.Count - 1;
            }

            Span Types(Seq<PType> all) => Put(types, all.Select(Of));
            Bound Binding(Binding? b) => b is null ? default : new() { Name = Symbol(b.Builtin), Number = b.Location < 0 ? 0 : (uint)b.Location, Numbered = b.Location >= 0 };

            internal Whole(Module m) {
                name = Symbol(m.Name);
                foreach (var p in m.PushBlocks) pushes.Add(new() { Name = Symbol(p.Name), Size = (uint)p.Size, Members = Put(members, p.Members.Select(x => new Member { Name = Symbol(x.Name), Offset = (uint)x.Offset, Type = Of(x.Type) })) });
                Span<byte> bytes = stackalloc byte[16];
                foreach (var t in m.Tables) {
                    var (at, size) = (data.Count, t.Element.Kind.Size);
                    CollectionsMarshal.SetCount(data, at + size * t.Values.Count);
                    var to = CollectionsMarshal.AsSpan(data)[at..];
                    for (var k = 0; k < t.Values.Count; k++) {
                        MemoryMarshal.Write(bytes, t.Values[k]);
                        bytes[..size].CopyTo(to[(k * size)..]);
                    }
                    tables.Add(new() { Name = Symbol(t.Name), Type = Of(t.Element), Count = (uint)t.Values.Count, At = (uint)at });
                }
                foreach (var c in m.Cells) cells.Add(Symbol(c));
                foreach (var e in m.Externals) {
                    externals.Add(new() {
                        Name = Symbol(e.Name), Convention = (byte)e.Convention, Effect = (byte)e.Effect, Variadic = e.Variadic, Versioned = e.Version is not null,
                        Library = Symbol(e.Library), Symbol = Symbol(e.Symbol), Version = Symbol(e.Version), Takes = Types(e.Params), Gives = Types(e.Results),
                    });
                }
                foreach (var f in m.Functions) Add(f);
            }

            void Add(Function f) {
                var own = new Rows(f, this);
                Instructions.AddRange(own.instructions);
                Param Said(Value v, int k) {
                    var (holds, behind) = (k < f.Holds.Count ? f.Holds[k] : default, k < f.Behind.Count ? f.Behind[k] : null);
                    return new() { Binding = Binding(f.ParamBindings[k]), Holds = (uint)holds.Bytes, Times = holds.Times is { } n ? own.Used(n) : uint.MaxValue, Behind = Shape(behind) };
                }
                Opened Left(Opening o) => o is Behaviour b ? new() { Name = Symbol(b.Name), Takes = Types(b.Params), Gives = Types(b.Results) } : new() { Name = Symbol(o.Name), IsType = true };
                functions.Add(new() {
                    Name = Symbol(f.Name), Effect = (byte)f.Effect, Stage = (byte)f.Stage, Inbound = (byte)f.Inbound, Counted = f.Counted, Push = Symbol(f.Push), Depth = f.Depth, Calls = f.Calls,
                    X = (uint)f.LocalSize.ElementAtOrDefault(0), Y = (uint)f.LocalSize.ElementAtOrDefault(1), Z = (uint)f.LocalSize.ElementAtOrDefault(2),
                    Params = Put(parameters, f.Params.Select(Said)), Gives = Put(outcomes, f.Results.Select((t, k) => new Outcome { Type = Of(t), Binding = Binding(f.ResultBindings[k]) })), Takes = Put(openings, f.Takes.Select(Left)),
                    Steps = Put(steps, own.Steps), Values = Put(values, own.Values), Regions = Put(regions, own.Regions), Operands = Put(operands, own.Operands), Numbers = Put(numbers, own.Numbers),
                    Distances = Put(distances, own.distances), Fillers = Put(fillers, own.fillers), Names = Put(names, own.Names),
                });
            }

            /// <summary>Copies the tables to where no collector moves them. Returns the places to free.</summary>
            internal List<nint> Handed(out Tables to) {
                var room = new List<nint>();
                Listed In<T>(List<T> rows) where T : unmanaged {
                    if (rows.Count == 0) return default;
                    var at = (T*)NativeMemory.Alloc((nuint)rows.Count, (nuint)sizeof(T));
                    room.Add((nint)at);
                    CollectionsMarshal.AsSpan(rows).CopyTo(new(at, rows.Count));
                    return new() { Items = new(at, rows.Count), Count = (uint)rows.Count };
                }
                to = new() {
                    Name = name, Text = In(text), Symbols = In(texts), Shapes = In(shapes), Parts = In(parts), Types = In(types), Pushes = In(pushes), Members = In(members), All = In(tables), Data = In(data),
                    Cells = In(cells), Externals = In(externals), Functions = In(functions), Params = In(parameters), Outcomes = In(outcomes), Openings = In(openings), Steps = In(steps), Values = In(values),
                    Regions = In(regions), Operands = In(operands), Numbers = In(numbers), Distances = In(distances), Fillers = In(fillers), Names = In(names), Marks = In(marks),
                };
                return room;
            }
        }

        /// <summary>A module as its tables say it.</summary>
        sealed class Read {
            readonly Tables t;
            readonly string[] symbols;
            /// <summary>What the tables were made of, for the marks of their steps.</summary>
            readonly Whole? from;

            static PType Of(Typed t) => (Kind)t.Kind == Kind.Open ? PType.Open(t.Open) : PType.Vec((Kind)t.Kind, t.Lanes);
            internal string Symbol(uint number) => symbols[number];
            PType[] Types(Span s) => Each<Typed, PType>(t.Types.Of<Typed>(s), Of);
            Binding? Binding(Bound b) => b.Name == 0 ? null : new(Symbol(b.Name), b.Numbered ? (int)b.Number : -1);
            static TTo[] Each<TFrom, TTo>(ReadOnlySpan<TFrom> all, Func<TFrom, TTo> make) {
                var made = new TTo[all.Length];
                for (var k = 0; k < all.Length; k++) made[k] = make(all[k]);
                return made;
            }

            internal Shape? Shape(uint number) => number == 0 ? null : t.Shapes.Of<Shaped>()[(int)number] is var s && s.Type.Kind != 0 ? new Shape.Leaf(Of(s.Type))
                : s.Each != 0 ? new Shape.Many(Shape(s.Each)!, (int)s.Count) : new Shape.Parts(Each(t.Parts.Of<uint>(s.Parts), p => Shape(p)!), (int)s.Align);

            internal Distance[] Beyond(in Coded f, Span s) => Each(t.Distances.Of<Past>(f.Distances).Slice((int)s.At, (int)s.Count), d => new Distance(Shape(d.Shape)!, (int)d.Nth, d.Part));
            internal Filler[] With(in Coded f, Span s) => Each(t.Fillers.Of<Filled>(f.Fillers).Slice((int)s.At, (int)s.Count), w => w.Shape != 0 ? new Filler.Type(Shape(w.Shape)!) : (Filler)new Filler.Function(Symbol(w.Symbol)));

            internal Read(in Tables tables, Whole? from = null) {
                (t, this.from) = (tables, from);
                symbols = new string[t.Symbols.Count];
                for (var k = 0; k < symbols.Length; k++) symbols[k] = Encoding.UTF8.GetString(t.Text.Of<byte>(t.Symbols.Of<Span>()[k]));
            }

            internal Module Module() => new(Symbol(t.Name), Each(t.Pushes.Of<Pushed>(), p => new PushBlock(Symbol(p.Name), (int)p.Size, Each(t.Members.Of<Member>(p.Members), x => new PushMember((int)x.Offset, Symbol(x.Name), Of(x.Type))))), Each(t.Functions.Of<Coded>(), Function)) {
                    Tables = Each(t.All.Of<Tabled>(), Table), Cells = Each(t.Cells.Of<uint>(), Symbol),
                    Externals = Each(t.Externals.Of<Outside>(), e => new External(Symbol(e.Name), (Convention)e.Convention, Symbol(e.Library), Symbol(e.Symbol), e.Versioned ? Symbol(e.Version) : null, Types(e.Takes), Types(e.Gives), e.Variadic, (Effect)e.Effect)),
                };

            Table Table(Tabled s) {
                var (type, size, values) = (Of(s.Type), ((Kind)s.Type.Kind).Size, new UInt128[s.Count]);
                Span<byte> bytes = stackalloc byte[16];
                bytes.Clear();
                for (var k = 0; k < values.Length; k++) {
                    t.Data.Of<byte>().Slice((int)s.At + k * size, size).CopyTo(bytes);
                    values[k] = MemoryMarshal.Read<UInt128>(bytes);
                }
                return new(Symbol(s.Name), type, values);
            }

            /// <summary>The functions, but `was` where that is one that nothing changed: its steps still stand at the place that they had.</summary>
            internal Function[] Functions(Seq<Function> was, ReadOnlySpan<Coded> at) {
                var made = new Function[was.Count];
                for (var k = 0; k < made.Length; k++) made[k] = t.Functions.Of<Coded>()[k] is var f && f.Steps.At == at[k].Steps.At ? was[k] : Function(f);
                return made;
            }

            /// <summary><paramref name="made"/> with what the tables leave out: where it comes from, and what a <c>workload</c> measured of it.</summary>
            internal Instr Marked(Instr made, in Stage row) {
                if (from is null || t.Marks.Of<Marked>()[(int)row.Mark] is not { Step: > 0 } mark) return made;
                var (was, home) = from.Marks[(int)mark.Step - 1];
                var at = was.Mark;
                if (mark.Call != 0) at = new(from.Marks[(int)mark.Call - 1].Step.Mark.At, at.In ?? home, at.In is null ? at.At : at.Of);
                return (made, was) switch {
                    (Loop a, Loop b) => a with { Usual = b.Usual, Mark = at },
                    (If a, If b) => a with { Holds = b.Holds, Mark = at },
                    (Compare a, Compare b) => a with { Holds = b.Holds, Mark = at },
                    (Binary a, Binary b) => a with { Holds = b.Holds, Bits = b.Bits, Mark = at },
                    _ => made with { Mark = at },
                };
            }

            Function Function(Coded f) {
                var own = Each(t.Params.Of<Param>(f.Params), p => p);
                var gives = Each(t.Outcomes.Of<Outcome>(f.Gives), g => g);
                var values = Each(t.Values.Of<Held>(f.Values), v => v);
                var names = t.Names.Of<byte>(f.Names);
                var made = new Value[values.Length];
                for (var k = 0; k < made.Length; k++) made[k] = new(Encoding.UTF8.GetString(names.Slice((int)values[k].Name.At, (int)values[k].Name.Count)), Of(new() { Kind = values[k].Kind, Lanes = values[k].Lanes, Open = values[k].Open }));
                var body = new Reading(this, f, made, t.Steps.Of<Stage>(f.Steps), t.Regions.Of<Part>(f.Regions), t.Operands.Of<uint>(f.Operands), t.Numbers.Of<UInt128>(f.Numbers)).Region(0);
                return new(Symbol(f.Name), Each<Param, Binding?>(own, p => Binding(p.Binding)), Each(gives, g => Of(g.Type)), Each<Outcome, Binding?>(gives, g => Binding(g.Binding)), (Effect)f.Effect, (Pir.Stage)f.Stage, f.Push == 0 ? null : Symbol(f.Push), body, f.X == 0 ? [] : [(int)f.X, (int)f.Y, (int)f.Z]) {
                    Inbound = (Convention)f.Inbound, Depth = f.Depth, Counted = f.Counted, Calls = f.Calls,
                    Takes = Each<Opened, Opening>(t.Openings.Of<Opened>(f.Takes), o => o.IsType ? new AnyType(Symbol(o.Name)) : new Behaviour(Symbol(o.Name), Types(o.Takes), Types(o.Gives))),
                    Holds = own.Any(p => p.Holds > 0 || p.Times != uint.MaxValue) ? Each(own, p => new Extent((int)p.Holds, p.Times == uint.MaxValue ? null : made[p.Times])) : [],
                    Behind = own.Any(p => p.Behind != 0) ? Each(own, p => Shape(p.Behind)) : [],
                };
            }
        }

        readonly ref partial struct Reading {
            public Reading(Read whole, in Coded function, Value[] values, ReadOnlySpan<Stage> steps, ReadOnlySpan<Part> regions, ReadOnlySpan<uint> operands, ReadOnlySpan<UInt128> numbers) {
                (this.whole, this.function, this.values, rows) = (whole, function, values, null!);
                this.steps = steps;
                this.regions = regions;
                this.operands = operands;
                this.numbers = numbers;
            }

            /// <summary>A step of a module as it was read, or null for one that <see cref="New"/> makes too.</summary>
            Instr? Whole(in Stage s, Seq<Value> gives, Value[] reads) => whole is null ? null : s.Op switch {
                18 or 19 => new Carry(gives[0], gives[1], s.Op == 19, reads[0], reads[1], reads[2]),
                20 or 21 => new Deposit(gives[0], reads[0], reads[1], s.Op == 21),
                23 => new MatchLanes(gives[0], reads[0], reads[1]),
                24 => new BlendLanes(gives[0], reads[0], reads[1], reads[2]),
                >= 25 and < 28 => new GatherLanes(gives[0], (Gather)(s.Op - 25), reads[0]),
                28 => new Disjoint(gives[0], reads[0], reads[1], reads[2], reads[3]),
                29 => new Checksum(gives[0], reads[0], reads[1]),
                >= 40 and < 43 => new Sha256Step(gives[0], (Sha256Op)(s.Op - 40), reads),
                43 => new Xcr0(gives[0]),
                44 => new CpuId(gives[0], reads[0], reads[1]),
                51 => (s.Traits & 1) == 0 ? new HashValues(gives[0], reads, null) : new HashValues(gives[0], reads[..^1], reads[^1]),
                53 => new Clamp(gives[0], reads[0], reads[1], reads[2]),
                >= 54 and < 64 => new Shade(gives[0], (ShadeOp)(s.Op - 54), reads),
                73 => new Insert(gives[0], reads[0], (int)s.Number, reads[1]),
                74 => new Pir.Load(gives[0], reads[0], (int)s.Number) { Holds = (int)s.Holds, Buffer = (int)s.Buffer, Past = whole.Beyond(function, s.Extra) },
                75 => new Pir.Store(reads[0], reads[1], (int)s.Number) { Past = whole.Beyond(function, s.Extra) },
                >= 76 and < 79 => new Atomic(gives[0], (AtomicOp)(s.Op - 76), reads[0], (int)s.Number, s.Op == 78 ? reads[1] : null, reads[^1]),
                79 => new Offset(gives[0], reads[0], (int)s.Number) { Past = whole.Beyond(function, s.Extra), Holds = new((int)s.Holds, reads.Length > 1 ? reads[1] : null) },
                80 => new PushLoad(gives[0], whole.Symbol(s.Symbol), whole.Symbol(s.Member)),
                81 => new Discard(),
                82 or 83 => new ShownLoad(gives[0], reads[0], s.Op == 83),
                84 => new Lookup(gives[0], whole.Symbol(s.Symbol), reads[0]),
                85 => new AddressOf(gives[0], whole.Symbol(s.Symbol)),
                86 => new Pir.Stack(gives[0], (int)s.Number, reads.Length > 0 ? reads[0] : null),
                87 => new Indexed(gives[0], reads[0], reads[1], (int)s.Number) { Of = whole.Shape(s.Shape) },
                88 => reads.Length - (int)(s.Carried + s.Shared) is var handed && handed + (int)s.Carried is var changed
                    ? new Pir.Call(gives, whole.Symbol(s.Symbol), reads[..handed]) { With = whole.With(function, s.Extra), Carried = reads[handed..changed], Shared = reads[changed..] } : null,
                89 => new CallPointer(gives, (Convention)s.Convention, (s.Traits & 8) != 0, reads[0], reads[1..]),
                90 => new Pir.Split(gives[0], whole.Symbol(s.Symbol), reads[0], reads[1], (int)s.Number),
                91 => new If(gives, reads[0], Region(s.Region), s.Other == 0 ? null : Region(s.Other)) { Answers = (Answers)s.Answers },
                92 => new Loop(gives, (s.Traits & 2) != 0, s.Number, reads, Region(s.Region), (s.Traits & 4) != 0),
                93 => new Pir.Fault(reads[0]),
                96 => new Return(reads),
                _ => null,
            };
        }
    }
}
