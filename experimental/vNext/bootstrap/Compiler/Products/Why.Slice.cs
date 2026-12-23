using System.Numerics;
using Puck.Formats;
using Puck.Pir;
using ValuesAt = System.Collections.Generic.IReadOnlyDictionary<string, System.Numerics.BigInteger[]>;

namespace Puck.Compiler;

internal static partial class Why {
    readonly record struct Site(Source Source, int Line, string Function, Type Operation) {
        public string Code => Source.Line(Line).Trim();
        public override string ToString() => $"{Path.GetFileName(Source.Path)}:{Line}  {Code}";
    }

    // A dynamic dependence graph (Agrawal and Horgan, PLDI 1990). Nodes describe occurrences,
    // not instructions. A loop can give the very same SSA name a different parent on each turn.
    sealed class Cause(string? text, Cause[] parents) {
        public string? Text { get; set; } = text;
        public Cause[] Parents { get; set; } = parents;
        public (ulong Tick, int Offset)? Earlier { get; init; }
        public Series? Group { get; init; }
        public long Ordinal { get; init; }
        public If? Test { get; set; }
        public Site? Where { get; init; }
        public bool? Held { get; set; }
        public bool FromPeer { get; init; }
        public Cause?[]? Parts { get; init; }
        /// <summary>The place in the tick of a node with a site. Every replay of the tick gives it the same number.</summary>
        public long Number { get; init; }
        /// <summary>The variable that this node writes.</summary>
        public Place? Of { get; init; }
        /// <summary>The value that a branch passed on, where this node adds only the condition of the branch.</summary>
        public Cause? Passed { get; set; }
        /// <summary>Gets this cause without the conditions of the branches that passed it on.</summary>
        public Cause Bare {
            get {
                var bare = this;
                while (bare.Passed is { } passed) bare = passed;
                return bare;
            }
        }
    }

    sealed class Branches {
        public long Yes, No;
    }

    // Group the writes of one place by one assignment during one invocation of a loop, with the loops
    // inside it. Each member still has its own value and dependencies. The grouping only changes how they are printed.
    sealed class Series(Instr by, Cause? before, Turns within) {
        public Instr By { get; } = by;
        public long Count;
        public Cause? Before { get; } = before;
        /// <summary>The innermost invocation that holds all members.</summary>
        public Turns Within = within;
        /// <summary>The innermost invocation that holds the last member.</summary>
        public Turns Last = within;
        public Branches? Conditions;
    }

    /// <summary>A local during one life, or an address of the arena, with the series of writes that its value can still depend on.</summary>
    sealed class Place {
        readonly List<Series> series = [];

        public Series? Written(Instr by, Turns? turns, Cause? before) {
            // A write outside an inner loop starts the place over for the next invocation of that loop.
            series.RemoveAll(s => s.Last != turns && (turns is null || s.Last.Shared(turns) == turns));
            if (turns is null) return null;
            var found = series.Find(s => ReferenceEquals(s.By, by) && s.Within.Shared(turns) is not null);
            if (found is null) series.Add(found = new(by, before, turns));
            found.Within = found.Within.Shared(turns)!;
            found.Last = turns;
            found.Count++;
            return found;
        }
    }

    sealed class Turns(Loop loop, object frame, Turns? around, Cause?[] carried) {
        public Loop Loop { get; } = loop;
        public object Frame { get; } = frame;
        public Turns? Around { get; } = around;
        /// <summary>The causes of the carried values at the start of this turn.</summary>
        public Cause?[] Carried = carried;
        public long Turn;
        /// <summary>The loop variable and its value, such as <c>x = 7</c>.</summary>
        public string? Counter;
        public readonly Dictionary<If, Branches> Conditions = new(ReferenceEqualityComparer.Instance);

        /// <summary>Returns the innermost invocation that holds both, or <see langword="null"/>.</summary>
        public Turns? Shared(Turns other) {
            for (var a = this; a is not null; a = a.Around)
                for (var b = other; b is not null; b = b.Around)
                    if (a == b) return a;
            return null;
        }
    }

    readonly record struct Origin(string? Name, int Returns, int[]? Arguments, int[]? Results) {
        public Origin(Function f) : this(f.Name, f.Results.Count, null, null) { }
    }

    sealed partial class Slice(Compiled made, WorldProduct world, ulong[] last, ulong tick, ulong startTick, Population? removed, Dictionary<Function, Origin> origins, Dictionary<string, Dictionary<string, Front.ScriptWait>> scriptWaits) {
        public Cause? Removal { get; private set; }
        sealed class Frame(Source source, string name, string[] results, Function body) {
            public Function Body { get; } = body;
            public Site? Invoked { get; set; }
            public InterfaceExport? Declared { get; init; }
            /// <summary>Where <see cref="Declared"/> stands, if it says something of its numbers beside each other.</summary>
            public Header? Header { get; init; }
            public int? ScriptAt { get; set; }
            public ScriptPlace? Script { get; set; }
            public int? Seeking { get; set; }
            public Origin Origin { get; init; }
            public int Returns => Origin.Returns;
            /// <summary>Whether the function only calls another one, which is told instead: one that the compiler made to fit a block to a callee, or that enters a cycle of calls.</summary>
            public bool Adapter => Origin.Name is null || Enters;
            public bool Enters { get; init; }
            public Source Source { get; } = source;
            public string Function { get; } = name;
            public string Result(int k) => k < results.Length && results[k] != "" ? $"{results[k]} = " : "";
            public readonly Dictionary<string, Cause?> Values = new(StringComparer.Ordinal);
            public readonly Dictionary<string, string> Comparisons = new(StringComparer.Ordinal);
            /// <summary>The words of a longer number that a line has named so far.</summary>
            public readonly List<Select> Words = [];
            public Cause? Of(Value v) => Values.GetValueOrDefault(v.Name);
            public void Bind(Seq<Value> names, Cause?[] inputs, int skip = 0) {
                for (var i = 0; i < inputs.Length; i++) Values[names[skip + i].Name] = inputs[i];
            }
        }

        sealed class Scope(Frame frame, Cause? guard) {
            public Frame Frame { get; } = frame;
            public Cause? Guard { get; } = guard;
            public Cause?[] Outputs = [];
        }

        readonly Stack<Scope> scopes = [];
        readonly Stack<Turns> loops = [];
        readonly Dictionary<Module, Dictionary<string, Function>> functions = new(ReferenceEqualityComparer.Instance);
        readonly Dictionary<(string, string), (string[] Names, InterfaceExport? Declared, Header? Header, bool Enters)> members = [];
        Dictionary<string, Function> current = null!;
        Pir.Interpreter run = null!;
        string module = "";
        Frame frame = null!;
        Cause? guard;
        public Dictionary<int, Cause> Writes { get; } = [];
        readonly Dictionary<int, Place> places = [];
        long numbered;

        public void Enter(Pir.Interpreter interpreter, Module linked, string name) {
            // Each block has its own interpreter stack. Only arena memory crosses the boundary.
            foreach (var at in Writes.Keys.Where(a => !InArena(a)).ToArray()) Writes.Remove(at);
            run = interpreter;
            module = linked.Name;
            if (!functions.TryGetValue(linked, out current!))
                functions.Add(linked, current = linked.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal));
            frame = NewFrame(name);
            guard = null;
        }

        Frame NewFrame(string name) {
            // Only the original name carries a module qualifier. A version can also
            // contain names of other modules and dots in the names of adapters.
            var called = current[name];
            var original = origins.GetValueOrDefault(called, new Origin(called));
            if (original.Name is null) return new(frame.Source, "block", [], called);
            name = original.Name;
            int dot = name.IndexOf('.');
            var owner = dot > 0 ? name[..dot] : module;
            var product = made.Modules[owner];
            if (!members.TryGetValue((owner, name), out var info)) {
                var local = name[(dot + 1)..];
                var declared = product.Signature(Suffixes.Written(local));
                info = (declared?.Result is Ty.Record r ? [.. Labels(r, "")] : [], declared, declared is { Facts.Count: > 0 } ? Header.Of(product.Source!, owner, local) : null, product.Explained.Pir.Functions.Any(f => f.Name == local + Suffixes.Recursive));
                members.Add((owner, name), info);
            }
            return new(product.Source!, Suffixes.Written(name), info.Names, called) { Declared = info.Declared, Header = info.Header, Origin = original, Enters = info.Enters };
        }

        /// <summary>The names of the parameters of a function as it is written, and where it and each of its relations begin.</summary>
        sealed record Header(string[] Parameters, int At, (string Text, int At)[] Facts) {
            public static Header? Of(Source source, string module, string name) {
                using var tree = Front.Parse(source, new Diagnostics());
                var f = tree.Root.All(SyntaxKind.Module).Where(m => m.Name(1) == module).SelectMany(m => m.All(SyntaxKind.Function))
                    .FirstOrDefault(f => f.Declared is { } d && f.TextOf(d) == name.Split(Function.Made)[0]);
                return f.Tree is null ? null : new([.. f.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter).Select(p => p.Name() ?? "") ?? []], f.Span.Start,
                    [.. f.All(SyntaxKind.Fact).Select(s => (s.Text, s.Span.Start))]);
            }
        }

        static IEnumerable<string> Labels(Ty type, string prefix) => type is Ty.Record record
            ? record.Members.SelectMany(m => Labels(m.Type, prefix == "" ? m.Name : $"{prefix}.{m.Name}"))
            : type.Leaves.Select(_ => prefix);

        Site At(Instr i) => new(frame.Source, frame.Source.Position(i.Mark.At).Line, frame.Function, i.GetType());

        static Cause? Join(params IEnumerable<Cause?> links) {
            Cause? first = null;
            List<Cause>? many = null;
            foreach (var link in links) {
                if (link is null || link == first) continue;
                if (first is null) first = link;
                else (many ??= [first]).Add(link);
            }
            return many is null ? first : new Cause(null, [.. many]);
        }

        Cause Note(Instr i, string text, params Cause?[] why) {
            var site = At(i);
            return new($"{site}  {text}", [.. why.OfType<Cause>().Distinct()]) { Where = site, Number = ++numbered };
        }

        /// <summary>Notes an assignment to a local. Its marker <paramref name="s"/> also holds the value that it replaces.</summary>
        Cause Assigned(Select s, string text, params Cause?[] why) {
            var site = At(s);
            var old = frame.Of(s.B)?.Bare;
            var place = old?.Of ?? new Place();
            var group = place.Written(s, loops.TryPeek(out var turns) && turns.Frame == frame ? turns : null, old);
            return new($"{site}  {text}{Turn}", [.. why.OfType<Cause>().Distinct()]) {
                Where = site, Number = ++numbered, Of = place, Group = group, Ordinal = group?.Count ?? 0,
            };
        }

        /// <summary>Notes a marked value: what a <c>return</c> gives, or an assignment.</summary>
        Cause Marked(Select s, bool returned, string text, params Cause?[] why) => returned ? Note(s, text, why) : Assigned(s, text, why);

        /// <summary>The turn of each loop of one function, from the outermost to the innermost.</summary>
        string Turn {
            get {
                var said = "";
                if (!loops.TryPeek(out var inner)) return said;
                for (var t = inner; t is not null && t.Frame == inner.Frame; t = t.Around) {
                    if (frame.Script?.Counters.Contains(t.Loop.Mark.At) != true) said = $", {t.Counter ?? $"iteration {t.Turn}"}{said}";
                }
                return said;
            }
        }
        bool InArena(int at) => (uint)(at - CallRecords.Begins) < last.Length;

        static string Show(PType type, BigInteger[] values) {
            string One(BigInteger n) => type.Kind == Kind.Bool ? n.IsZero ? "false" : "true" : Bounds.Spell(type.Kind, n);
            string Lanes(IEnumerable<string> items) => values.Length == 1 ? items.First() : $"({string.Join(", ", items)})";
            return Lanes(values.Select(One)) + (type.IsFixed ? $" (raw {Lanes(values.Select(n => n.ToString()))})" : "");
        }

        // A number of several words is read and written word by word, and is one number here: the words of one line share a cause.
        readonly Dictionary<int, (string Site, BigInteger Old, int Words, Cause Cause)> parts = [];
        readonly Dictionary<int, (string Text, Cause? From, Cause Cause)> seen = [];

        /// <summary>The wide number at an address of the arena, with one word replaced where <paramref name="word"/> is given.</summary>
        BigInteger Whole(Kind kind, int start, (int Past, BigInteger Value)? word = null) {
            var number = BigInteger.Zero;
            for (var at = 0; at < kind.Size; at += sizeof(ulong)) {
                number |= (word is var (past, value) && past == at ? value : run.Peek(PType.Of(Kind.U64), (ulong)(start + at))[0]) << (8 * at);
            }
            return Int.Wrap(kind, number);
        }

        static Cause? Vector(Cause?[] parts) => parts.All(v => v == parts[0]) ? parts[0] :
            new Cause(null, [.. parts.OfType<Cause>().Distinct()]) { Parts = parts };

        static Cause? WithGuard(Cause? value, Cause? condition) {
            if (value is null || condition is null || value == condition) return value ?? condition;
            var made = value.Parts is { } parts ? Vector([.. parts.Select(part => WithGuard(part, condition))])! : new Cause(null, [value, condition]);
            if (made != condition) made.Passed = value;
            return made;
        }

        Cause? Read(Load load, int at, BigInteger[] value) {
            var type = load.Result.Type;
            if (type.Kind == Kind.Ptr) return null;
            var from = frame.Of(load.Address);
            // A vector load can cover several independent assignments. Its first lane cannot
            // tell us who supplied the rest, even if all of them were written on the same tick.
            if (type.Lanes > 1) {
                var parts = new Cause?[type.Lanes];
                for (int i = 0; i < parts.Length; i++)
                    parts[i] = ReadOne(type.Element, at + i * type.Kind.Size, [value[i]], from);
                return Vector(parts);
            }
            return ReadOne(type, at, value, from);
        }

        Cause? ReadOne(PType type, int at, BigInteger[] value, Cause? from) {
            var offset = at - CallRecords.Begins;
            if (Writes.TryGetValue(at, out var write)) return Join(write, from);
            if (!InArena(at)) return from;
            var prior = last[offset];
            var when = prior != 0 ? $" from tick {prior}" : startTick != 0 ? $" in the save at tick {startTick}" : " at the start";
            var name = Name(made, world, offset, scalar: true, scriptWaits, out var kept, out var wide);
            if (wide is var (kind, past)) {
                var (start, text) = (at - past, $"{name} was {Whole(kind, at - past)}{when}");
                if (seen.TryGetValue(start, out var one) && one.Text == text && one.From == from) return one.Cause;
                var cause = new Cause(text, from is null ? [] : [from]) { Earlier = prior > 0 && prior < tick ? (prior, offset) : null };
                seen[start] = (text, from, cause);
                return cause;
            }
            return new Cause((kept ? $"{name} position and locals" : $"{name} was {Show(type, value)}") + when,
                from is null ? [] : [from]) { Earlier = prior > 0 && prior < tick ? (prior, offset) : null };
        }

        void Write(Pir.Store s, int address, BigInteger[] value) {
            var type = s.Stored.Type;
            var old = run.Peek(type, (ulong)address);
            Series? group = null;
            if (InArena(address)) {
                if (!places.TryGetValue(address, out var place)) places.Add(address, place = new());
                group = place.Written(s, loops.TryPeek(out var loop) ? loop : null, Writes.GetValueOrDefault(address));
                // Count a condition over the invocation that holds all of these writes.
                // On skipped turns there is no address to inspect. Only a fixed offset
                // from this function's parameter is known to address the same destination.
                if (group is not null) group.Conditions = guard?.Test is { } test && group.Within.Frame == frame && frame.Body.Params.Contains(s.Address)
                    ? group.Within.Conditions.GetValueOrDefault(test) : null;
            }
            var kept = false;
            (Kind Kind, int Past)? wide = null;
            var name = InArena(address) ? Name(made, world, address - CallRecords.Begins, type.Lanes == 1, scriptWaits, out kept, out wide) + " " : "";
            var stored = frame.Of(s.Stored);
            if (wide is var (kind, past)) {
                var (start, line, bit) = (address - past, $"{At(s)}{Turn}", 1 << (past / sizeof(ulong)));
                var number = Whole(kind, start, (past, value[0]));
                if (parts.TryGetValue(start, out var part) && part.Site == line && (part.Words & bit) == 0) {
                    parts[start] = part with { Words = part.Words | bit };
                    part.Cause.Parents = [.. part.Cause.Parents.Append(stored).OfType<Cause>().Distinct()];
                    part.Cause.Text = $"{At(s)}  {name}= {number} (was {part.Old}, tick {tick}{Turn})";
                    for (var k = 0; k < type.Kind.Size; k++) Writes[address + k] = part.Cause;
                    return;
                }
            }
            var label = kept ? $"{At(s)}  {name}position and locals (tick {tick}{Turn})"
                : wide is var (whole, before) ? $"{At(s)}  {name}= {Whole(whole, address - before, (before, value[0]))} (was {Whole(whole, address - before)}, tick {tick}{Turn})"
                : $"{At(s)}  {name}= {Show(type, value)} (was {Show(type, old)}, tick {tick}{Turn})";
            // In a reduction the carried value includes the preceding turn's guard. Show
            // the current one first so grouping keeps the test of the displayed increment.
            Cause?[] links = group is null ? [stored, guard, frame.Of(s.Address)] : [guard, stored, frame.Of(s.Address)];
            var caller = frame.Invoked is { } site && InArena(address)
                ? new Cause(site.ToString(), []) { Where = site } : null;
            var node = new Cause(label, [.. links.Prepend(caller).OfType<Cause>()]) {
                Group = group, Ordinal = group?.Count ?? 0, Where = At(s), Number = ++numbered,
            };
            // A later add can reuse this very place (and word) in the same tick.
            if (removed is { } p && address == CallRecords.Begins + p.Word &&
                ((ulong)old[0] & p.Bit) != 0 && ((ulong)value[0] & p.Bit) == 0 &&
                run.Peek(PType.U32, (ulong)(CallRecords.Begins + p.Offset + p.Layout.Generations + sizeof(uint) * p.Place))[0] == p.Generation)
                Removal = node;
            if (wide is var (of, from)) parts[address - from] = ($"{At(s)}{Turn}", Whole(of, address - from), 1 << (from / sizeof(ulong)), node);
            for (int k = 0; k < type.Kind.Size * type.Lanes; k++) Writes[address + k] = node;
        }

        // A declared relation can justify arithmetic without generating a branch. Give the
        // actual operands at the call, and distinguish this from a test that ran.
        static Cause? Facts(Frame callee, Pir.Call call, ValuesAt env) {
            if (callee is not { Declared: { Facts.Count: > 0 } function, Header: { } header }) return null;
            var facts = new List<Cause>();
            // Versions append the captured variables after the declared results.
            var absent = function.Result is Ty.Maybe maybe && (maybe.Of is Ty.View { Count: null }
                ? env[call.Results[callee.Returns - 1].Name][0] == ulong.MaxValue : env[call.Results[callee.Returns - 1].Name][0].IsZero);
            foreach (var clause in function.Facts.Where(f => !absent || !f.OfResult).GroupBy(f => f.Said)) {
                var inputs = new List<string>();
                foreach (var term in clause.SelectMany(f => f.Names).DistinctBy(n => (n.Of, n.Leaf, n.Lane))) {
                    var result = term.Of < 0;
                    var values = result ? call.Results : call.Args;
                    var index = term.Leaf + (result ? 0 : function.Parameters.Take(term.Of).Sum(p => p.Leaves.Count()));
                    if ((result ? callee.Origin.Results : callee.Origin.Arguments) is { } map) index = Array.IndexOf(map, index);
                    if ((uint)index >= values.Count) continue;
                    var v = values[index];
                    if (v.Type.Kind == Kind.Ptr) continue;
                    var name = result ? "result" : header.Parameters[term.Of];
                    var type = result ? function.Result : function.Parameters[term.Of];
                    if (type is Ty.Maybe maybeResult) type = maybeResult.Of;
                    if (type is Ty.Record) name = Labels(type, name).ElementAt(term.Leaf);
                    if (type is Ty.View { Count: null } && term.Leaf == 1) name = $"length({name})";
                    inputs.Add(term.Lane < 0 ? $"{name} = {Show(v.Type, env[v.Name])}"
                        : $"{name}.{Lanes[term.Lane]} = {Show(v.Type.Element, [env[v.Name][term.Lane]])}");
                }
                var at = header.Facts.Where(s => s.Text.Contains(clause.Key, StringComparison.Ordinal)).Select(s => s.At).FirstOrDefault(header.At);
                var line = callee.Source.Position(at).Line;
                // An else can have checked this relation dynamically. Only the trace says which tests ran.
                facts.Add(new Cause($"{Path.GetFileName(callee.Source.Path)}:{line}  where {clause.Key}  {string.Join(", ", inputs)}", []));
            }
            return Join(facts);
        }

        public void Observe(Instr i, ValuesAt env, bool entering) {
            BigInteger[] Get(Value v) => env[v.Name];
            int Address(Value v, int offset) => (int)Get(v)[0] + offset;
            if (entering) {
                switch (i) {
                    case Pir.Store s:
                        Write(s, Address(s.Address, s.Offset), Get(s.Stored));
                        break;
                    case Pir.Fault f:
                        Fail(f);
                        break;
                    case Pir.Call c:
                        scopes.Push(new(frame, guard));
                        var args = c.Args.Select(frame.Of).ToArray();
                        var site = frame.Adapter ? frame.Invoked : At(i);
                        frame = NewFrame(c.Callee);
                        frame.Invoked = site;
                        frame.Bind(current[c.Callee].Params, args);
                        var local = Suffixes.Written(frame.Function.Contains('.') ? frame.Function[(frame.Function.IndexOf('.') + 1)..] : frame.Function);
                        if (scriptWaits.TryGetValue(module, out var byName) && byName.TryGetValue(local, out var script)) {
                            // State script passes (self, env); member script passes (self, env, member).
                            var stateField = made.Modules[module].State?.Root.Fields.FirstOrDefault(f => f.Name == script.Name);
                            if (stateField is { Type: StructType st }) {
                                Start(script, frame.Source, made.Modules[module].State!.Root, st, Address(c.Args[0], 0) - CallRecords.Begins);
                            } else if (made.Modules[module].State is { } state && ScriptPlace.Holder(state.Root, script.Name) is { } holder) {
                                Start(script, frame.Source, holder, (StructType)holder.Fields.First(f => f.Name == script.Name).Type, Address(c.Args[2], 0) - CallRecords.Begins);
                            }
                        }
                        break;
                    case If b:
                        scopes.Push(new(frame, guard));
                        var held = Get(b.Cond)[0] != 0;
                        var numbers = frame.Comparisons.GetValueOrDefault(b.Cond.Name, "");
                        // Re-entering the saved branch skips its original condition.
                        // The successful dispatch to this wait precedes its actual until test.
                        if (frame.Seeking is { } wait) {
                            if (held && i.Mark.At == wait) frame.Seeking = null;
                            guard = Join(frame.Of(b.Cond), guard);
                            break;
                        }
                        // Follow internal flags without describing them as a second source test.
                        if (b.Cond.Name.StartsWith("'here", StringComparison.Ordinal) || frame.Script?.Counters.Contains(i.Mark.At) == true) {
                            guard = Join(frame.Of(b.Cond), guard);
                            break;
                        }
                        guard = Note(i, $"{numbers}was {(held ? "true" : "false")}{Turn}", frame.Of(b.Cond), guard);
                        guard.Held = held;
                        if (frame.ScriptAt is { } at && b.Cond.Name.StartsWith("'until", StringComparison.Ordinal)) {
                            WaitTests[at] = guard;
                        }
                        for (var turns = loops.TryPeek(out var inner) ? inner : null; turns is not null && turns.Frame == inner!.Frame; turns = turns.Around) {
                            if (!turns.Conditions.TryGetValue(b, out var branches)) turns.Conditions.Add(b, branches = new());
                            if (held) branches.Yes++; else branches.No++;
                            guard.Test = b;
                        }
                        break;
                    case Loop l:
                        scopes.Push(new(frame, guard));
                        var starts = l.Inits.Select(frame.Of).ToArray();
                        loops.Push(new(l, frame, loops.TryPeek(out var around) ? around : null, starts));
                        frame.Bind(l.Body.Params, starts, l.Index ? 1 : 0);
                        break;
                    case Next n:
                        var turn = loops.Peek();
                        var loop = turn.Loop;
                        turn.Turn++;
                        turn.Counter = null;
                        // A turn that wrote nothing to a variable is no cause of its value.
                        var carried = n.Values.Select((v, k) => frame.Of(v) is { } now && now.Bare == turn.Carried[k]?.Bare ? turn.Carried[k] : frame.Of(v)).ToArray();
                        turn.Carried = carried;
                        scopes.Peek().Outputs = carried;
                        frame.Bind(loop.Body.Params, carried, loop.Index ? 1 : 0);
                        break;
                    case Yield y:
                        scopes.Peek().Outputs = y.Values.Select(v => WithGuard(frame.Of(v), guard)).ToArray();
                        break;
                    case Return r when scopes.Count != 0:
                        scopes.Peek().Outputs = r.Values.Select(frame.Of).ToArray();
                        break;
                }
                return;
            }
            switch (i) {
                case Pir.Call or If or Loop: {
                    if (i is Loop) loops.Pop();
                    var scope = scopes.Pop();
                    var callee = frame;
                    (frame, guard) = (scope.Frame, scope.Guard);
                    if (i is Pir.Call call) {
                        if (frame.Adapter) {
                            frame.Bind(call.Results, scope.Outputs);
                            break;
                        }
                        var facts = Facts(callee, call, env);
                        var words = callee.Declared?.Result.WordOf.ToArray() ?? [];
                        for (var k = 0; k < call.Results.Count; k++) {
                            var result = call.Results[k];
                            var own = callee.Origin.Results?[k] ?? k;
                            if (k < callee.Returns && own < words.Length && words[own] is var (of, word)) {
                                // The first word speaks for all of its number.
                                if (word == 0) {
                                    var number = Int.Wrap(of, Enumerable.Range(0, PType.WideWords).Aggregate(BigInteger.Zero, (n, w) => n | (Get(call.Results[k + w])[0] << (64 * w))));
                                    var gave = Note(i, $"{callee.Function} returned {callee.Result(own)}{number}", [facts, .. scope.Outputs[k..(k + PType.WideWords)]]);
                                    for (var w = 0; w < PType.WideWords; w++) frame.Values[call.Results[k + w].Name] = gave;
                                }
                                continue;
                            }
                            var optional = callee.Declared?.Result is Ty.Maybe { Of: not Ty.View { Count: null } } && k == callee.Returns - 1;
                            var label = k < callee.Returns ? callee.Result(callee.Origin.Results?[k] ?? k) : "";
                            var what = optional ? (Get(result)[0].IsZero ? "none" : "a value") : label + Show(result.Type, Get(result));
                            var action = k < callee.Returns ? "returned" : "passed back";
                            frame.Values[result.Name] = Note(i, $"{callee.Function} {action} {what}", facts, scope.Outputs[k]);
                        }
                    } else frame.Bind(i is If b ? b.Results : ((Loop)i).Results, scope.Outputs);
                    break;
                }
                case Pir.Store: break;
                case Compare c:
                    var op = c.Op switch {
                        Cmp.Lt => "<", Cmp.Le => "<=", Cmp.Gt => ">", Cmp.Ge => ">=", Cmp.Eq => "==", Cmp.Ne => "!=",
                    };
                    Compared(c.A, Get(c.A));
                    Compared(c.B, Get(c.B));
                    frame.Comparisons[c.Result.Name] = $"{Show(c.A.Type, Get(c.A))} {op} {Show(c.B.Type, Get(c.B))} ";
                    frame.Values[c.Result.Name] = Join(frame.Of(c.A), frame.Of(c.B));
                    break;
                case Load l:
                    frame.Values[l.Result.Name] = Read(l, Address(l.Address, l.Offset), Get(l.Result));
                    break;
                case Extract e: {
                    var vector = frame.Of(e.Vector);
                    frame.Values[e.Result.Name] = vector?.Parts is { } parts ? parts[e.Lane] : vector;
                    break;
                }
                case Insert insert: {
                    var vector = frame.Of(insert.Vector);
                    var parts = vector?.Parts is { } lanes ? (Cause?[])lanes.Clone() : Enumerable.Repeat(vector, insert.Result.Type.Lanes).ToArray();
                    parts[insert.Lane] = frame.Of(insert.Part);
                    frame.Values[insert.Result.Name] = Vector(parts);
                    break;
                }
                case Construct c when c.Parts.Count == c.Result.Type.Lanes:
                    frame.Values[c.Result.Name] = Vector([.. c.Parts.Select(frame.Of)]);
                    break;
                case Pir.Stack s: {
                    int at = Address(s.Result, 0);
                    for (var j = 0; j < s.Bytes; j++) Writes.Remove(at + j);
                    frame.Values[s.Result.Name] = null;
                    break;
                }
                case Select s when s.Result.Name.StartsWith("'for'", StringComparison.Ordinal):
                    loops.Peek().Counter = $"{s.Result.Name["'for'".Length..].Split('.')[0]} = {Show(s.Result.Type, Get(s.Result))}";
                    frame.Values[s.Result.Name] = frame.Of(s.A);
                    break;
                case Select s when s.Result.Name.StartsWith("'until", StringComparison.Ordinal):
                    frame.Comparisons[s.Result.Name] = frame.Comparisons.GetValueOrDefault(s.Cond.Name, "");
                    frame.Values[s.Result.Name] = frame.Of(s.Cond);
                    break;
                case Select s when s.Result.Name.StartsWith("'why'", StringComparison.Ordinal) && s.Result.Name.Split('.')[0].Split('\'') is [_, _, var place, var first, var kind, var nth] && Kinds.Named(kind) is { IsWide: true } many: {
                    frame.Words.Add(s);
                    frame.Values[s.Result.Name] = frame.Of(s.A);
                    if (int.Parse(nth, System.Globalization.CultureInfo.InvariantCulture) != PType.WideWords - 1) break;
                    var full = Int.Wrap(many, frame.Words.Select((w, k) => Get(w.Result)[0] << (64 * k)).Aggregate(BigInteger.Zero, (a, b) => a | b));
                    var called = place == "return" ? frame.Result(int.Parse(first, System.Globalization.CultureInfo.InvariantCulture)) : frame.ScriptAt is null ? "" : place + " = ";
                    var made = Marked(s, place == "return", $"{(called == "" ? "= " : called)}{full}", [.. frame.Words.Select(w => frame.Of(w.A)), guard]);
                    foreach (var w in frame.Words) frame.Values[w.Result.Name] = made;
                    frame.Words.Clear();
                    break;
                }
                case Select s when s.Result.Name.StartsWith("'why'", StringComparison.Ordinal):
                    const string prefix = "'why'return'";
                    var member = s.Result.Name.StartsWith(prefix, StringComparison.Ordinal)
                        ? frame.Result(int.Parse(s.Result.Name[prefix.Length..].Split('.')[0], System.Globalization.CultureInfo.InvariantCulture)) : "";
                    if (frame.ScriptAt is not null) member = s.Result.Name["'why'".Length..].Split('.')[0] + " = ";
                    frame.Values[s.Result.Name] = Marked(s, s.Result.Name["'why'".Length..].Split('.', '\'')[0] == "return",
                        $"{(member == "" ? "= " : member)}{Show(s.Result.Type, Get(s.Result))}", frame.Of(s.A), guard);
                    break;
                case Select s:
                    frame.Values[s.Result.Name] = Join(frame.Of(s.Cond), frame.Of(Get(s.Cond)[0].IsZero ? s.B : s.A));
                    break;
                default:
                    var links = Join(i.Uses.Select(frame.Of));
                    foreach (var result in i.Defines) frame.Values[result.Name] = links;
                    break;
            }
        }
    }
}
