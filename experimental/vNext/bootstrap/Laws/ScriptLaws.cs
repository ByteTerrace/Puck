using System.Buffers.Binary;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Holds scripts (<c>spec/lang.md §8</c>) to a judge that knows nothing of how they are compiled: each drawn program is also a C# iterator, which yields where
/// the script waits. Both are played for a number of ticks beside a <c>tick</c> block, a second script and one that each of three structs has, in the
/// interpreter and as machine code, and every field is compared after every tick.
/// </summary>
static unsafe class ScriptLaws {
    const int Ticks = 90, Many = 3;

    // ---- the judge

    /// <summary>A <c>wait</c>: for a number of ticks, or until a condition that is first asked in the next tick.</summary>
    sealed record Pause(uint Ticks, Func<bool>? Until);
    enum Exit { None, Break, Continue, Return }

    /// <summary>The state of the module, as the judge keeps it.</summary>
    sealed class World {
        public uint Log, A, B, Time, Gate;
        /// <summary>The number that <c>mode</c> holds, or null for <c>.idle</c>.</summary>
        public uint? Mode;
        public ulong Now;
        /// <summary>The number in each of the structs that have a script of their own.</summary>
        public readonly uint[] Units = new uint[Many];
        public readonly Dictionary<string, Running> Scripts = [];

        /// <summary>The members of the population, each at its place, how often each place was given, and the name that <c>last</c> holds.</summary>
        public Moth?[] Flock = [];
        public uint[] Ages = [];
        public (uint Place, uint Age) Last;
        /// <summary>Makes the script of a member that comes.</summary>
        public Func<Moth, Running> Roams = null!;

        public (uint Place, uint Age)? Add(uint v) {
            var free = Array.IndexOf(Flock, null);
            if (free < 0) return null;
            var made = Flock[free] = new Moth((uint)free, ++Ages[free]) { V = v };
            made.Script = Roams(made);
            return (made.Place, made.Age);
        }
        public Moth? Find((uint Place, uint Age) name) => name.Age > 0 && Flock[name.Place] is { } m && m.Age == name.Age ? m : null;
        public void Remove((uint Place, uint Age) name) {
            if (Find(name) is not null) Flock[name.Place] = null;
        }
        /// <summary>Goes on with the scripts of the members: those that are due when the first goes on, and still are when their turn comes, in the order of their places.</summary>
        public void Roam() {
            foreach (var m in Flock.Where(m => m is { Script.Comes: true }).ToList()) {
                if (Find((m!.Place, m.Age)) == m) m.Script.Step();
            }
        }
    }
    sealed class Moth(uint place, uint age) {
        public uint Place => place;
        public uint Age => age;
        public uint V;
        public Running Script = null!;
    }

    /// <summary>One script: the iterator that stands at a <c>wait</c>, and when it goes on.</summary>
    /// <param name="unit">Which struct it belongs to, or 0 for a script of the module.</param>
    sealed class Running(string name, World world, int unit) {
        public string Name => name;
        public int Unit => unit;
        public Func<Running, uint, IEnumerable<Pause>> Body = null!;
        IEnumerator<Pause>? at;
        ulong due;
        Func<bool>? until;
        /// <summary>Draws made since the script last went on.</summary>
        public uint Drawn;
        public bool Runs => at is not null;
        /// <summary>The member of the population whose script this is, if it is one of these.</summary>
        public Moth? Of { get; init; }
        /// <summary>Whether its turn has come, though it may ask in vain.</summary>
        public bool Comes => Runs && due <= world.Now;
        public uint Left => due > world.Now ? (uint)(due - world.Now) : 0;
        public void Start(uint p) => (at, due, until) = (Body(this, p).GetEnumerator(), 0, null);
        public void Stop() => (at, due, until) = (null, 0, null);
        public void Step() {
            if (at is not { } mine || due > world.Now || until?.Invoke() == false) return;
            until = null;
            Drawn = 0;
            var waits = mine.MoveNext();
            if (at != mine) return;  // Its struct was written whole meanwhile, and what it did until here was its last.
            if (waits) (due, until) = (world.Now + mine.Current.Ticks, mine.Current.Until);
            else Stop();
        }
    }

    /// <summary>The locals of one run of a script, by name, and how the last statement ended.</summary>
    sealed class Locals(Running self) {
        public Running Self => self;
        public readonly Dictionary<string, uint> Of = new(StringComparer.Ordinal);
        public Exit Exit;
    }

    sealed record Value(string Text, Func<Locals, uint> Of);
    sealed record Code(List<string> Lines, Func<Locals, IEnumerable<Pause>> Run);

    // ---- drawing a program

    sealed class Drawer(Random rng, World world) {
        int names;
        string script = "";
        bool starts, each, roams;
        /// <summary>Whether the program has a population whose members have scripts.</summary>
        public bool Flocks { get; init; }
        readonly (uint, uint, uint) instance = Philox.Instance(Philox.ExampleWorld.Bytes, "M");

        static IEnumerable<Pause> Once(Action act) {
            act();
            yield break;
        }
        static Code Line(string text, Action<Locals> act) => new([text], l => Once(() => act(l)));
        string Fresh(string stem) => $"{stem}{names++}";

        Value Term(List<string> scope) {
            switch (rng.Next(scope.Count > 0 ? 8 : 5)) {
                case 0:
                    var n = (uint)rng.Next(12);
                    return new($"{n}u32", _ => n);
                case 1: return roams ? new("u.v", l => l.Self.Of!.V) : each ? new("u.v", l => world.Units[l.Self.Unit]) : new("a", _ => world.A);
                case 2: return new("b", _ => world.B);
                case 3: return new("gate", _ => world.Gate);
                case 4: return new("time", _ => world.Time);
                default:
                    var name = scope[rng.Next(scope.Count)];
                    return new(name, l => l.Of[name]);
            }
        }
        /// <summary>A <c>u32</c> that wraps, in one pair of parentheses.</summary>
        Value Number(List<string> scope) {
            var (x, y) = (Term(scope), Term(scope));
            return rng.Next(4) switch {
                0 => new($"wrap({x.Text} * 5 + {y.Text})", l => unchecked(x.Of(l) * 5 + y.Of(l))),
                1 => new($"wrap(1u32 * {x.Text} + {y.Text})", l => unchecked(x.Of(l) + y.Of(l))),
                2 => new($"wrap(1u32 * {x.Text} - {y.Text})", l => unchecked(x.Of(l) - y.Of(l))),
                _ => new($"wrap(1u32 * {x.Text})", x.Of),
            };
        }
        (string Text, Func<Locals, bool> Of) Condition(List<string> scope) {
            var (x, m) = (Number(scope), (uint)rng.Next(2, 5));
            var r = (uint)rng.Next((int)m);
            return rng.Next(3) == 0 ? ($"{x.Text} % {m} < {r + 1}", l => x.Of(l) % m <= r) : ($"{x.Text} % {m} == {r}", l => x.Of(l) % m == r);
        }

        /// <summary>A block, whose names end with it. Every program that it can draw ends or waits in each tick.</summary>
        Code Block(List<string> outer, List<string> given, int depth, bool loops, int most = 5) {
            var (scope, all) = (new List<string>([.. outer, .. given]), new List<Code>());
            for (var i = rng.Next(1, most); i >= 0; i--) {
                all.Add(Statement(scope, depth, loops));
            }
            return new([.. all.SelectMany(c => c.Lines)], Run);
            IEnumerable<Pause> Run(Locals l) {
                foreach (var c in all) {
                    foreach (var p in c.Run(l)) yield return p;
                    if (l.Exit != Exit.None) yield break;
                }
            }
        }
        static List<string> Braced(string head, Code body, string tail = "}") => [head + " {", .. body.Lines.Select(x => "  " + x), tail];

        /// <summary>A name that is written: what is read of it after a <c>wait</c> must be kept, and so it declares its type.</summary>
        readonly HashSet<string> written = [];

        /// <summary>Something done with the members: some come and go, and scripts are started and stopped by a name, by a reference and through a function.</summary>
        Code Among(List<string> scope) {
            var (x, y, c, n) = (Number(scope), Number(scope), Condition(scope), (uint)rng.Next(1, 4));
            switch (rng.Next(roams ? 14 : 11)) {
                case 8 or 9:
                    // Another one takes the place that comes free, maybe before the turn of who was there.
                    return new([$"if {c.Text} {{ let v = {x.Text} flock.remove(last) if let k = flock.add(Moth(v = v)) {{ last = k flock[k].roam(p = {n}) }} wait {n} }}"], Taken);
                case 0 or 1:
                    return Line($"if let k = flock.add(Moth(v = {x.Text})) {{ last = k flock[k].roam(p = {y.Text} % 7) }}", l => {
                        var (v, p) = (x.Of(l), world.Flock.Any(m => m is null) ? y.Of(l) : 0);
                        if (world.Add(v) is not { } k) return;
                        world.Last = k;
                        world.Find(k)!.Script.Start(p % 7);
                    });
                case 2: return Line($"flock.add(Moth(v = {x.Text}))", l => world.Add(x.Of(l)));
                case 3: return Line($"flock[last].roam(p = {y.Text} % 7)", l => world.Find(world.Last)?.Script.Start(y.Of(l) % 7));
                case 4: return Line("flock[last].roam.stop()", _ => world.Find(world.Last)?.Script.Stop());
                case 5: return Line($"if let m = &flock[last] {{ rouse(m = &m, p = {y.Text} % 7) }}", l => world.Find(world.Last)?.Script.Start(y.Of(l) % 7));
                case 6: return Line($"if let m = &flock[last] {{ log = wrap(log + stir(m = &m, p = {y.Text} % 7)) }}", l => {
                    if (world.Find(world.Last) is not { } m) return;
                    var (p, log) = (y.Of(l) % 7, world.Log);
                    m.Script.Start(p);
                    world.Log = unchecked(log + m.V);
                });
                case 7: return Line($"for (k, m) in &flock {{ if m.v % 5 == {n} {{ m.roam(p = {n}) }} }}", _ => {
                    foreach (var m in world.Flock.Where(m => m is not null && m.V % 5 == n)) m!.Script.Start(n);
                });
                case 10:
                    // Whoever is gone is not used after it, and after a wait each reference is there again.
                    return new([$"if {c.Text} {{ flock.remove(last) wait {n} }}"], l => Gone(l, world.Last));
                case 11: return Line($"if {c.Text} {{ flock.remove(id) return }}", l => {
                    if (!c.Of(l)) return;
                    world.Remove((l.Self.Of!.Place, l.Self.Of.Age));
                    l.Exit = Exit.Return;
                });
                case 12: return new([$"if {c.Text} {{ flock.remove(id) log = wrap(log + {n}) wait {n} log = 0 }}"], l => Gone(l, (l.Self.Of!.Place, l.Self.Of.Age), true));
                default: return Line($"if {c.Text} and gate % 7 == 1 {{ flock.clear() return }}", l => {
                    if (!c.Of(l) || world.Gate % 7 != 1) return;
                    Array.Clear(world.Flock);
                    l.Exit = Exit.Return;
                });
            }
            IEnumerable<Pause> Taken(Locals l) {
                if (!c.Of(l)) yield break;
                var v = x.Of(l);
                world.Remove(world.Last);
                if (world.Add(v) is { } k) {
                    world.Last = k;
                    world.Find(k)!.Script.Start(n);
                }
                yield return new Pause(n, null);
            }
            IEnumerable<Pause> Gone(Locals l, (uint, uint) name, bool itself = false) {
                if (!c.Of(l)) yield break;
                world.Remove(name);
                if (itself) world.Log = unchecked(world.Log + n);
                yield return new Pause(n, null);
                if (itself) world.Log = 0;
            }
        }

        Code Statement(List<string> scope, int depth, bool loops) {
            if (Flocks && (roams || starts && !each) && rng.Next(roams ? 5 : 8) == 0) return Among(scope);
            switch (rng.Next(depth > 0 ? 24 : 15)) {
                case 0 or 1: {
                    var x = Number(scope);
                    return Line($"log = wrap(log * 31 + {x.Text})", l => world.Log = unchecked(world.Log * 31 + x.Of(l)));
                }
                case 2: {
                    var x = Number(scope);
                    return roams && rng.Next(2) == 0 ? Line($"u.v = {x.Text}", l => l.Self.Of!.V = x.Of(l)) : each && !roams && rng.Next(2) == 0 ? Line($"u.v = {x.Text}", l => world.Units[l.Self.Unit] = x.Of(l)) : rng.Next(2) == 0 ? Line($"a = {x.Text}", l => world.A = x.Of(l)) : Line($"b = {x.Text} % 8", l => world.B = x.Of(l) % 8);
                }
                case 3 or 4: {
                    var (x, name) = (Number(scope), Fresh("v"));
                    var changes = rng.Next(2) == 0;
                    if (changes) written.Add(name);
                    scope.Add(name);
                    return Line($"{(changes ? "var" : "let")} {name}: u32 = {x.Text}", l => l.Of[name] = x.Of(l));
                }
                case 5 or 6 when scope.Where(written.Contains).ToList() is { Count: > 0 } vars: {
                    var (x, name) = (Number(scope), vars[rng.Next(vars.Count)]);
                    return Line($"{name} = wrap({name} * 3 + {x.Text})", l => l.Of[name] = unchecked(l.Of[name] * 3 + x.Of(l)));
                }
                case 7: {
                    // Without a type, since nothing after a wait reads it.
                    var (x, name) = (Number(scope), Fresh("q"));
                    return new([$"let {name} = {x.Text}", $"log = wrap(log + {name})"], l => Once(() => world.Log = unchecked(world.Log + x.Of(l))));
                }
                case 8 when !roams: {
                    var x = Number(scope);
                    return Line($"bump(own = &state, by = {x.Text})", l => world.Log = unchecked(world.Log ^ x.Of(l) * 7));
                }
                case 9: {
                    var name = script;
                    return Line("log = wrap(log + next_random(sea))", l => world.Log = unchecked(world.Log + Philox.Draw(instance, Philox.Source("sea", name), false, world.Now, (ulong)(uint)(l.Self.Unit << 16) + l.Self.Drawn++)));
                }
                case 13 when each && !roams: {
                    var (x, y) = (Number(scope), Number(scope));
                    return Line($"units[{x.Text} % 3] = Unit(v = {y.Text})", l => {
                        var (at, v) = (x.Of(l) % Many, y.Of(l));
                        world.Scripts[$"turns[{at}]"].Stop();
                        world.Units[at] = v;
                    });
                }
                case 10 when starts: {
                    var x = Number(scope);
                    return rng.Next(4) == 0 ? Line("second.stop()", _ => world.Scripts["second"].Stop()) : Line($"second(p = {x.Text} % 7)", l => world.Scripts["second"].Start(x.Of(l) % 7));
                }
                case 11 when loops: {
                    var (c, exit) = (Condition(scope), rng.Next(2) == 0 ? Exit.Break : Exit.Continue);
                    return Line($"if {c.Text} {{ {(exit == Exit.Break ? "break" : "continue")} }}", l => l.Exit = c.Of(l) ? exit : Exit.None);
                }
                case 12 when rng.Next(3) == 0: {
                    var c = Condition(scope);
                    return Line($"if {c.Text} {{ return }}", l => l.Exit = c.Of(l) ? Exit.Return : Exit.None);
                }
                case 15 or 16: return If(scope, depth, loops);
                case 17 or 18: return For(scope, depth);
                case 19 or 20: return While(scope, depth);
                case 21: return Match(scope, depth, loops);
                case 22: return IfLet(scope, depth, loops);
                default: return Wait(scope);
            }
        }

        Code Wait(List<string> scope) {
            switch (rng.Next(4)) {
                case 0 or 1:
                    var n = (uint)rng.Next(1, 5);
                    return new([$"wait {n}{(rng.Next(2) == 0 ? "" : n == 1 ? " tick" : " ticks")}"], _ => [new Pause(n, null)]);
                case 2:
                    var x = Number(scope);
                    return new([$"wait {x.Text} % 3 + 1"], l => Lasting(x, l));
                default:
                    var c = Condition(scope);
                    // The gate changes in every tick, so that it does not wait for ever.
                    return new([$"wait until {c.Text} or gate % 5 == 0"], l => [new Pause(1, () => c.Of(l) || world.Gate % 5 == 0)]);
            }
            static IEnumerable<Pause> Lasting(Value x, Locals l) {
                yield return new Pause(x.Of(l) % 3 + 1, null);
            }
        }

        Code If(List<string> scope, int depth, bool loops) {
            var (c, then) = (Condition(scope), Block(scope, [], depth - 1, loops, 3));
            var way = rng.Next(3);
            if (way == 0) return new(Braced($"if {c.Text}", then), l => c.Of(l) ? then.Run(l) : []);
            if (way == 1) {
                var other = Block(scope, [], depth - 1, loops, 3);
                return new([.. Braced($"if {c.Text}", then, "} else {"), .. other.Lines.Select(x => "  " + x), "}"], l => c.Of(l) ? then.Run(l) : other.Run(l));
            }
            var (d, second, last) = (Condition(scope), Block(scope, [], depth - 1, loops, 3), Block(scope, [], depth - 1, loops, 2));
            return new([.. Braced($"if {c.Text}", then, $"}} else if {d.Text} {{"), .. second.Lines.Select(x => "  " + x), "} else {", .. last.Lines.Select(x => "  " + x), "}"],
                l => c.Of(l) ? then.Run(l) : d.Of(l) ? second.Run(l) : last.Run(l));
        }

        Code For(List<string> scope, int depth) {
            var (i, inclusive, low) = (Fresh("i"), rng.Next(3) == 0, (uint)rng.Next(3));
            List<string> before = [];
            (string Text, Func<Locals, uint> Of) end;
            Action<Locals> ready = _ => { };
            switch (rng.Next(4)) {
                case 0:
                    var n = (uint)rng.Next(6);
                    end = ($"{n}", _ => n);
                    break;
                case 1:
                    end = ("b", _ => world.B);
                    break;
                default:
                    var (x, name) = (Number(scope), Fresh("n"));
                    before.Add($"let {name}: u32 in 0..=4 = {x.Text} % 5");
                    ready = l => l.Of[name] = x.Of(l) % 5;
                    end = (name, l => l.Of[name]);
                    scope.Add(name);
                    break;
            }
            var body = Block(scope, [i], depth - 1, true, 4);
            return new([.. before, .. Braced($"for {i} in {low}..{(inclusive ? "=" : "")}{end.Text}", body)], Run);
            IEnumerable<Pause> Run(Locals l) {
                ready(l);
                var last = end.Of(l) + (inclusive ? 1u : 0);
                for (var k = low; k < last; k++) {
                    l.Of[i] = k;
                    foreach (var p in body.Run(l)) yield return p;
                    if (Left(l)) yield break;
                }
            }
        }
        /// <summary>Whether a turn that ended in <paramref name="l"/> ends its loop.</summary>
        static bool Left(Locals l) {
            var exit = l.Exit;
            if (exit != Exit.Return) l.Exit = Exit.None;
            return exit is Exit.Break or Exit.Return;
        }

        Code While(List<string> scope, int depth) {
            var (c, most) = (Fresh("c"), (uint)rng.Next(1, 6));
            var (wait, body) = (Wait(scope), Block(scope, [c], depth - 1, true, 4));
            // One that waits first in each turn needs no bound. Others turn at most `most` times.
            var free = rng.Next(2) == 0;
            var always = !free && rng.Next(2) == 0;
            var head = always ? "while true" : $"while {c} < {most}{(free ? $" bound {most + 1}" : "")}";
            return new([$"var {c}: u32 = 0", head + " {", $"  {c} = wrap({c} + 1)", .. free ? [] : wait.Lines.Select(x => "  " + x),
                .. always ? [$"  if {c} > {most} {{ break }}"] : Array.Empty<string>(), .. body.Lines.Select(x => "  " + x), "}"], Run);
            IEnumerable<Pause> Run(Locals l) {
                for (l.Of[c] = 0; always || l.Of[c] < most;) {
                    l.Of[c]++;
                    if (!free) {
                        foreach (var p in wait.Run(l)) yield return p;
                    }
                    if (always && l.Of[c] > most) break;
                    foreach (var p in body.Run(l)) yield return p;
                    if (Left(l)) yield break;
                }
            }
        }

        Code Match(List<string> scope, int depth, bool loops) {
            var (name, held) = (Fresh("k"), Fresh("h"));
            var (idle, deep) = (Block(scope, [], depth - 1, loops, 3), Block(scope, [held], depth - 1, loops, 3));
            return new(["match mode {", "  idle {", .. idle.Lines.Select(x => "    " + x), "  }", $"  deep({name}) {{", $"    let {held}: u32 = {name}", .. deep.Lines.Select(x => "    " + x), "  }", "}"], Run);
            IEnumerable<Pause> Run(Locals l) {
                if (world.Mode is not { } n) return idle.Run(l);
                l.Of[held] = n;
                return deep.Run(l);
            }
        }

        Code IfLet(List<string> scope, int depth, bool loops) {
            var (x, name, held) = (Number(scope), Fresh("k"), Fresh("h"));
            var (then, other) = (Block(scope, [held], depth - 1, loops, 3), Block(scope, [], depth - 1, loops, 2));
            return new([$"if let {name} = odd(v = {x.Text}) {{", $"  let {held}: u32 = {name}", .. then.Lines.Select(t => "  " + t), "} else {", .. other.Lines.Select(t => "  " + t), "}"], Run);
            IEnumerable<Pause> Run(Locals l) {
                var v = x.Of(l);
                if (v % 2 == 0) return other.Run(l);
                l.Of[held] = v;
                return then.Run(l);
            }
        }

        /// <summary>Draws a script of one parameter, and gives the judge its body.</summary>
        public List<string> Script(string name, bool starts, int depth, bool each = false, bool roams = false) {
            (script, this.starts, this.each, this.roams) = (name, starts, each, roams);
            var body = Block([], ["p"], depth, false, 7);
            if (roams) world.Roams = m => new Running(name, world, (int)m.Place) { Body = Begun, Of = m };
            for (var i = 0; i < (roams ? 0 : each ? Many : 1); i++) {
                world.Scripts[each ? $"{name}[{i}]" : name] = new Running(name, world, i) { Body = Begun };
            }
            return Braced($"script {name}({(roams ? "id: flock.Id, u: &Moth, " : each ? "u: &Unit, " : "")}p: u32 in 0..=6)", body);
            IEnumerable<Pause> Begun(Running self, uint p) {
                var l = new Locals(self);
                l.Of["p"] = p;
                foreach (var pause in body.Run(l)) yield return pause;
            }
        }
    }

    const string Head = """
        /// Drawn.
        module M
        random sea
        enum Mode { idle deep(u32 in 0..=9) }
        struct Unit { v: u32 = 0 }
        state {
          units: [Unit; 3]
          log: u32 = 0
          a: u32 = 0
          b: u32 in 0..=7 = 0
          time: u32 = 0
          gate: u32 = 0
          mode: Mode = .idle
        }
        fn bump(own: &State, by: u32) { own.log = own.log ^ wrap(by * 7) }
        fn odd(v: u32) -> u32? {
          if v % 2 == 0 { return none }
          return v
        }

        """;
    const string Block = """

        tick {
          time = wrap(time + 1)
          gate = wrap(time * 2654435761) >> 20
          mode = if gate % 3 == 0 then .idle else .deep(gate % 10)
          if gate % 11 == 3 { first(p = gate % 7) }
          if gate % 13 == 5 and first.running { first.stop() }
          log = wrap(log * 31 + first.ticks_left)
          if second.running { log = wrap(log + 17) }
          if gate % 5 < 2 { units[gate % 3].turns(p = gate % 7) }
          if gate % 19 == 6 { units[gate % 3].turns.stop() }
          if gate % 23 == 1 { units[1] = Unit(v = 5) }
          log = wrap(log + units[0].turns.ticks_left)
          if units[2].turns.running { log = wrap(log + 3) }
          if gate % 17 == 4 { return }
          a = wrap(a + 1)
        }
        """;

    /// <summary>What a program with a population has besides.</summary>
    const string Moths = """
        fn rouse(m: &Moth, p: u32 in 0..=6) { m.roam(p = p) }
        fn stir(m: &Moth, p: u32 in 0..=6) -> u32 {
          rouse(m = &m, p = p)
          return m.v
        }

        """;
    const string MothsTick = """
          if time == 1 { for i in 0..FILL { flock.add(Moth(v = i)) } }
          if gate % 7 == 2 { if let k = flock.add(Moth(v = gate)) { last = k flock[k].roam(p = gate % 7) } }
          if gate % 29 == 9 { flock.remove(last) }
          for (k, m) in &flock { if wrap(m.v + time) % 37 == 5 { m.roam(p = time % 7) } }
          log = wrap(log + flock.count * 3 + flock[last].roam.ticks_left)
          if flock[last].roam.running { log = wrap(log + 1) }

        """;
    static void TickMoths(World w, uint fill) {
        if (w.Time == 1) for (var i = 0u; i < fill; i++) w.Add(i);
        if (w.Gate % 7 == 2 && w.Add(w.Gate) is { } k) {
            w.Last = k;
            w.Find(k)!.Script.Start(w.Gate % 7);
        }
        if (w.Gate % 29 == 9) w.Remove(w.Last);
        foreach (var m in w.Flock.Where(m => m is not null && unchecked(m.V + w.Time) % 37 == 5)) m!.Script.Start(w.Time % 7);
        var last = w.Find(w.Last)?.Script;
        w.Log = unchecked(w.Log + ((uint)w.Flock.Count(m => m is not null) * 3) + (last?.Left ?? 0) + (last?.Runs == true ? 1u : 0));
    }

    /// <summary>What <see cref="Block"/> does, and the scripts after it in the order of their declaration.</summary>
    static void Tick(World w, IReadOnlyList<string> order, uint fill) {
        var (first, second) = (w.Scripts["first"], w.Scripts["second"]);
        w.Now++;
        w.Time++;
        w.Gate = unchecked(w.Time * 2654435761) >> 20;
        w.Mode = w.Gate % 3 == 0 ? null : w.Gate % 10;
        if (w.Gate % 11 == 3) first.Start(w.Gate % 7);
        if (w.Gate % 13 == 5 && first.Runs) first.Stop();
        w.Log = unchecked(w.Log * 31 + first.Left);
        if (second.Runs) w.Log = unchecked(w.Log + 17);
        var units = Enumerable.Range(0, Many).Select(i => w.Scripts[$"turns[{i}]"]).ToArray();
        if (w.Gate % 5 < 2) units[w.Gate % 3].Start(w.Gate % 7);
        if (w.Gate % 19 == 6) units[w.Gate % 3].Stop();
        if (w.Gate % 23 == 1) {
            units[1].Stop();  // It is given its start values, and its script with them.
            w.Units[1] = 5;
        }
        w.Log = unchecked(w.Log + units[0].Left + (units[2].Runs ? 3u : 0));
        if (w.Flock.Length > 0) TickMoths(w, fill);
        if (w.Gate % 17 != 4) w.A = unchecked(w.A + 1);
        foreach (var name in order) {
            if (name == "roam") w.Roam();
            foreach (var s in w.Scripts.Values.Where(s => s.Name == name)) s.Step();
        }
    }

    /// <summary>Plays one drawn program, and returns how many <c>wait</c>s it holds.</summary>
    static int Play(int seed, int number) {
        var (rng, world) = (new Random(seed * 100_003 + number), new World());
        // Every second program has a population, of a size at which the words of places end.
        var room = number % 2 == 0 ? 0 : new[] { 2, 7, 63, 64, 65, 130 }[rng.Next(6)];
        var fill = room == 0 ? 0 : (uint)rng.Next(room + 1);
        (world.Flock, world.Ages) = (new Moth?[room], new uint[room]);
        var drawer = new Drawer(rng, world) { Flocks = room > 0 };
        var scripts = new Dictionary<string, List<string>> { ["first"] = drawer.Script("first", true, 3), ["second"] = drawer.Script("second", false, 2), ["turns"] = drawer.Script("turns", true, 2, true) };
        if (room > 0) scripts["roam"] = drawer.Script("roam", true, 2, true, true);
        var order = scripts.Keys.OrderBy(_ => rng.Next()).ToArray();
        var text = Head + string.Join("\n\n", order.Select(n => string.Join('\n', scripts[n]))) + "\n" + Block + "\n";
        if (room > 0) {
            text = text.Replace("fn bump(", Moths + "fn bump(").Replace("  if gate % 17 == 4 { return }\n", MothsTick.Replace("FILL", $"{fill}") + "  if gate % 17 == 4 { return }\n")
                .Replace("struct Unit {", "struct Moth { v: u32 = 0 }\nstruct Unit {").Replace("  units: [Unit; 3]\n", $"  units: [Unit; 3]\n  flock: [Moth; ..={room}]\n  last: flock.Id\n");
        }
        // Every second program with a population keeps it in a struct, whose rows lie in it.
        var herded = room > 0 && number % 4 == 3;
        if (herded) {
            text = System.Text.RegularExpressions.Regex.Replace(text, @"\bflock\b", "herd.flock")
                .Replace($"  herd.flock: [Moth; ..={room}]\n  last: herd.flock.Id\n", "  herd: Herd\n  last: Herd.flock.Id\n")
                .Replace("struct Moth { v: u32 = 0 }\n", $"struct Moth {{ v: u32 = 0 }}\nstruct Herd {{ flock: [Moth; ..={room}] }}\n").Replace("id: herd.flock.Id", "id: Herd.flock.Id");
        }
        var which = $"program {number} of seed {seed}";
        var made = new Session().Compile(room > 0 ? With("scripts.puck", text) : [new Source("scripts.puck", text)], false);
        Assert.True(made.Succeeded, $"{which} is refused:\n{string.Join('\n', made.Diagnostics.Take(3))}\n{text}");
        var product = made.Modules["M"];
        var linked = Bodies.Linked(product.Pir!, ["tick"], n => made.Modules.GetValueOrDefault(n)?.Pir);
        var pir = Inliner.Run(linked, ["tick"]);
        using var native = Native.Load(pir, ["tick"]);
        const int Env = 48;
        var size = (product.State.Size + 15) / 16 * 16;
        var memory = new byte[size + Env];
        product.State.Defaults.CopyTo(memory, 0);
        var (d0, d1, d2) = Philox.Instance(Philox.ExampleWorld.Bytes, "M");
        foreach (var (d, i) in new[] { d0, d1, d2 }.Select((d, i) => (d, i))) BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(size + 16 + 4 * i), d);
        var machine = (byte[])memory.Clone();
        for (var t = 1; t <= Ticks; t++) {
            Tick(world, order, fill);
            foreach (var m in new[] { memory, machine }) BinaryPrimitives.WriteUInt64LittleEndian(m.AsSpan(size), (ulong)t);
            new Interpreter(linked, memory).Call("tick", [[0], [size]]);
            fixed (byte* at = machine) native.Call("tick", (nint)at, (nint)(at + size));
            uint Field(string name) => BinaryPrimitives.ReadUInt32LittleEndian(memory.AsSpan((int)product.State.Locate(name).Offset));
            foreach (var (name, value) in new[] { ("log", world.Log), ("a", world.A), ("b", world.B), ("gate", world.Gate) }) {
                Assert.True(Field(name) == value, $"{which}, tick {t}: `{name}` is {Field(name)}, and the iterator says {value}\n{text}");
            }
            var (all, type) = product.State.Locate("units");
            var (unit, (size1, align, places)) = ((StructType)((ArrayType)type).Element, Measure.Struct((StructType)((ArrayType)type).Element, LayoutRule.State));
            int Lies(Running s) => s.Name == "turns" ? all + s.Unit * Measure.Round(size1, align) : 0;
            foreach (var s in world.Scripts.Values) {
                if (s.Name == "turns") {
                    var v = BinaryPrimitives.ReadUInt32LittleEndian(memory.AsSpan(Lies(s)));
                    Assert.True(v == world.Units[s.Unit], $"{which}, tick {t}: `units[{s.Unit}].v` is {v}, and the iterator says {world.Units[s.Unit]}\n{text}");
                }
                var at = s.Name == "turns" ? Lies(s) + places[1] + 8 : product.State.Locate($"{s.Name}/{ScriptSymbol.At}").Offset;
                Assert.True(memory[at] != 0 == s.Runs, $"{which}, tick {t}: `{s.Name}` {(s.Runs ? "still runs in the iterator" : "has ended in the iterator")}\n{text}");
            }
            if (room > 0) Flocked(product.State, memory, world, $"{which}, tick {t}", text, herded ? "herd/" : "");
            Assert.Bytes(memory, machine, $"{which}, tick {t}: the code's state against the interpreter's\n{text}");
        }
        return text.Split("wait ").Length - 1;
    }

    /// <summary>
    /// Compares the members and their scripts with the judge's, and holds what lets the tick look past those that wait: no script is due before the word of its row says
    /// (<see cref="Scripts.Rows"/>). A place that is free is empty, as a save has it.
    /// </summary>
    /// <param name="within">The path of the struct that holds the flock and its rows, with its slash, or nothing for the state.</param>
    static void Flocked(LayoutDescriptor state, byte[] memory, World world, string which, string text, string within) {
        Restore.Check(state, memory.AsSpan(0, state.Size));
        var (at, type) = state.Locate(within + "flock");
        var pool = (PoolType)type;
        var (_, ages, slots, stride, _) = Measure.Pool(pool, LayoutRule.State);
        var script = Measure.Struct((StructType)pool.Element, LayoutRule.State).Offsets[1];
        var rows = state.Locate(within + Scripts.Rows).Offset;
        ulong Word(int offset) => BinaryPrimitives.ReadUInt64LittleEndian(memory.AsSpan(offset));
        for (var i = 0; i < pool.Capacity; i++) {
            var (there, slot) = ((Word(at + (8 * (i / 64))) >> (i % 64) & 1) != 0, at + slots + (i * stride));
            var said = $"{which}: `flock[{i}]`";
            Assert.True(there == world.Flock[i] is not null, $"{said} {(there ? "lives, and not in the judge" : "is gone, and lives in the judge")}\n{text}");
            if (world.Flock[i] is not { } m) {
                Assert.True(memory.AsSpan(slot, stride).IndexOfAnyExcept((byte)0) < 0, $"{said} is free and not empty\n{text}");
                continue;
            }
            var (v, due, tag) = (BinaryPrimitives.ReadUInt32LittleEndian(memory.AsSpan(slot)), Word(slot + script), memory[slot + script + 8]);
            Assert.True(BinaryPrimitives.ReadUInt32LittleEndian(memory.AsSpan(at + ages + (4 * i))) == m.Age, $"{said} is another member than the judge's\n{text}");
            Assert.True(v == m.V, $"{said}.v is {v}, and the judge says {m.V}\n{text}");
            Assert.True(tag != 0 == m.Script.Runs, $"{said}.roam {(m.Script.Runs ? "still runs in the judge" : "has ended in the judge")}\n{text}");
            Assert.True(tag == 0 || Word(rows + (8 * (i / 64))) <= due, $"{said}.roam is due at tick {due}, and its row says {Word(rows + (8 * (i / 64)))}\n{text}");
        }
    }

    // ---- edits

    const string Edited = """
        module M
        state { n: u32 = 0 }
        script go(p: u32 in 0..=6) {
          n = p
          BODY
          n = 9
        }
        tick { if n == 0 { go(p = 3) } }
        LAST
        world w { rate 30 M() budget { cpu 1 MiB, gpu 1 MiB } }

        """;

    /// <summary>The same for the script of the second of two structs.</summary>
    const string EditedEach = """
        module M
        struct Unit { n: u32 = 0 }
        state { units: [Unit; 2] }
        script go(u: &Unit, p: u32 in 0..=6) {
          u.n = p
          BODY
          u.n = 9
        }
        tick { if units[1].n == 0 { units[1].go(p = 3) } }
        LAST
        world w { rate 30 M() budget { cpu 1 MiB, gpu 1 MiB } }

        """;

    /// <summary>The same for the script of the second of two members of a population.</summary>
    const string EditedMember = """
        module M
        struct Unit { n: u32 = 0 }
        state { units: [Unit; ..=ROOM] }
        script go(id: units.Id, u: &Unit, p: u32 in 0..=6) {
          u.n = p
          BODY
          u.n = 9
        }
        begin { units.add(Unit()) units.add(Unit()) }
        tick { for (id, u) in &units { if id.slot == 1 and u.n == 0 { u.go(p = 3) } } }
        LAST
        world w { rate 30 M() budget { cpu 1 MiB, gpu 1 MiB } }

        """;

    /// <summary>A program beside what a population takes from std.</summary>
    static Source[] With(string path, string text) => [new Source(path, text), PopulationLaws.Standard("populations"), PopulationLaws.Standard("views")];

    /// <summary>
    /// Plays a script to a <c>wait</c>, changes its source and migrates its state: it goes on at the same <c>wait</c> when that is still there, whatever its time
    /// is now, and else it stops. A plan that is not an author's run is refused then, with an edit that stops the script itself.
    /// </summary>
    public static void Edits() {
        // The body before and after, the key at which the script stands then or null where it stops, and the tick at which it goes on.
        (string Before, string After, string? At)[] edits = [
            ("wait 2 seconds", "wait 5 seconds", "seconds_1_of_1"),
            ("wait 2 seconds", "wait 1\n  wait 2 seconds", "seconds_1_of_1"),
            ("wait 2 seconds", "wait until n == 7\n  wait 2 seconds\n  wait until n == 8", "seconds_1_of_1"),
            ("wait 2 seconds", "wait 1 second\n  wait 2 seconds", null),
            ("wait 2 seconds", "n = 4", null),
            ("wait until n == 4", "wait until n == 5", "until_n_1_of_1"),
            ("let k: u32 = n\n  wait 60\n  n = k", "let k: u32 = n\n  let j: u32 = 7\n  wait 60\n  n = max(k, j)", null),
            ("let k: u32 = n\n  let j: u32 = 7\n  wait 60\n  n = max(k, j)", "let k: u32 = n\n  wait 60\n  n = k", "ticks_1_of_1"),
            // The end of the loop counts before the edit and not after it, and a counter that stands at it would be past its loop.
            ("let m: u32 = n\n  for i in 0..=m { wait 60 }", "let m: u32 = n\n  for i in 0..m { wait 60 }", null),
            ("let k: u32 = n\n  wait 60\n  n = k", "let k: u64 = n\n  wait 60\n  n = min(k, 9)", null),
        ];
        // Where the script lies: in the state, in a struct of an array, or in a member of a population with room for so many before and after.
        (string Where, int Before, int After)[] homes = [("the state", 0, 0), ("a struct", 0, 0), ("a member", 2, 2), ("a member with more room", 2, 70), ("a member with less room", 70, 3)];
        Parallel.ForEach(edits.SelectMany(e => homes.Select(h => (Edit: e, Home: h))), new() { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, one => {
            var ((before0, after0, key), home) = one;
            var (each, member) = (home.Where != "the state", home.Before > 0);
            var at = each ? key?.Replace("until_n", "until_u_n") : key;
            string Mine(string body) => each ? System.Text.RegularExpressions.Regex.Replace(body, @"\bn\b", "u.n") : body;
            var (from, to, program0) = (Mine(before0), Mine(after0), member ? EditedMember.Replace("ROOM", $"{home.After}") : each ? EditedEach : Edited);
            var which = $"from `{from.Replace("\n", ";")}` to `{to.Replace("\n", ";")}` in {home.Where}";
            Compiled Made(Session of, string body, string last = "") {
                var made = of.Compile(With("edited.puck", program0.Replace("BODY", body).Replace("LAST", last)), true);
                Assert.True(made.Succeeded, $"{which}: {string.Join('\n', made.Diagnostics)}");
                return made;
            }
            var author = new Session { Cuts = true };
            if (member) program0 = EditedMember.Replace("ROOM", $"{home.Before}");
            var first = Made(author, from);
            if (member) program0 = EditedMember.Replace("ROOM", $"{home.After}");
            var old = first.Worlds.Single();
            author.Accept(old);
            const ulong Played = 20;
            var arena = CallRecords.Play(first.Modules, old, Philox.ExampleWorld, Played, (_, m, roots, memory) => new Interpreter(Bodies.Linked(m.Pir!, roots, n => first.Modules.GetValueOrDefault(n)?.Pir), memory) { MemoryBase = CallRecords.Begins });
            var made = Made(author, to);
            var now = made.Worlds.Single();
            (ulong Due, byte At, uint K) Stood(WorldProduct w, byte[] of) {
                var (state, block) = (made.Modules["M"].State, w.Plan.Blocks[1]);
                if (w == old) state = first.Modules["M"].State;
                var field = (int)block.Offset + state.Locate(each ? "units" : "go").Offset;
                if (each) {
                    var unit = Unit(state.Root.Fields[0].Type);
                    var (size, align, places) = Measure.Struct(unit, LayoutRule.State);
                    field += Measure.Round(size, align) + places[1];
                    // A bit and a count for each place, and the number of the population, stand before the members.
                    if (state.Root.Fields[0].Type is PoolType { Capacity: var room }) field += Measure.Round((8 * ((room + 63) / 64)) + (4 * room) + 4, align);
                }
                return (BinaryPrimitives.ReadUInt64LittleEndian(of.AsSpan(field)), of[field + 8], BinaryPrimitives.ReadUInt32LittleEndian(of.AsSpan(field + 12)));
            }
            var before = Stood(old, arena);
            Assert.True(before.At == 2, $"{which}: the script stands at its first wait");
            if (now.Plan.ArenaDigest == old.Plan.ArenaDigest) {
                Assert.True(at is not null, $"{which}: the layout stands, and the script should stop");
                return;
            }
            var program = now.Plan.MigrationFrom(old.Plan.ArenaDigest)!;
            var after = Stood(now, Arena.Migrate(program, arena, now.Plan, d => old.Layouts.TryGetValue(d, out var l) ? l : now.Layouts[d], Played));
            var root = made.Modules["M"].State.Root;
            var places = (EnumType)((StructType)(each ? Unit(root.Fields[0].Type) : root).Fields.Single(f => f.Key == "go").Type).Fields[1].Type;
            Assert.Equal(at ?? Scripts.Idle, places.Values[after.At].Key, $"{which}: where the script stands");
            Assert.Equal(at is null ? 0 : before.Due, after.Due, $"{which}: when it goes on");
            if (at == "ticks_1_of_1") Assert.Equal(before.K, after.K, $"{which}: the local that it keeps");
            Assert.Equal(at is null, program.Any(op => op is MigrationOp.Gone), $"{which}: whether the author is told of a script that stops");
            // A plan for players.
            var strict = new Session();
            strict.Accept(old);
            var released = strict.Compile(With("edited.puck", program0.Replace("BODY", to).Replace("LAST", "")), true);
            Assert.Equal(at is not null, released.Succeeded, $"{which}: whether a release takes the edit\n{string.Join('\n', released.Diagnostics)}");
            if (at is null) {
                Assert.True(released.Diagnostics is [{ Code: "LAY07" } only] && only.Problem.Contains("go`"), $"{which}: {string.Join('\n', released.Diagnostics)}");
                var mended = strict.Compile(With("edited.puck", Diagnostics.Apply(released.Diagnostics[0].Source, released.Diagnostics)), true);
                Assert.True(mended.Succeeded, $"{which}: the edit that the message offers\n{Diagnostics.Apply(released.Diagnostics[0].Source, released.Diagnostics)}\n{string.Join('\n', mended.Diagnostics)}");
            }
        });
        Console.WriteLine($"front/scripts-edited: {homes.Length * edits.Length} edits of a script that waits");
        static StructType Unit(LType units) => (StructType)(units is PoolType pool ? pool.Element : ((ArrayType)units).Element);
    }

    /// <summary>
    /// A struct that takes the value of another one while its own script runs, with the same script at the same place, and one that is copied out of a run: a copy
    /// goes on where the first one stood.
    /// </summary>
    const string Copied = """
        /// Rides.
        module Rides
        struct Car { n: u32 = 0 }
        state { cars: [Car; 2] twin: [Car; 2] t: u32 = 0 }
        script ride(car: &Car, me: u32 in 0..2, to: u32) {
          while true {
            wait 2
            car.n = to
            if me == 0 and t == 3 { cars[0] = cars[1] }
            if me == 1 and t == 7 { twin[0] = cars[1] }
          }
        }
        begin {
          cars[0].ride(me = 0, to = 5)
          cars[1].ride(me = 1, to = 7)
        }
        tick { t = min(t + 1, 99) }
        example {
          let own = stack(State)
          for i in 0..8 { tick(own = &own) }
          own.cars[0].n == 7 and own.cars[1].n == 7
          own.twin[0].ride.running
          own.twin[0].n = 1
          for i in 0..3 { tick(own = &own) }
          own.twin[0].n == 7 and own.twin[0].ride.ticks_left > 0
        }

        """;

    /// <summary>
    /// What a member of a population can do with its script and with those of others, tick by tick: its copy takes its place, it starts and stops itself by its
    /// name, it removes all others or itself. Then ways to a script that go round the member's name, each after a time in which every row said that nobody is due.
    /// Then structs within members and in several fields, and a state that is started over by a member's script.
    /// </summary>
    static readonly string[] Told = [
        """
        module Corners
        struct Unit { hp: u32 = 0 steps: u32 = 0 }
        state { units: [Unit; ..=70] who: units.Id log: u32 = 0 mode: u32 = 0 }
        fn wake(u: &Unit) { u.live() }
        script live(id: units.Id, u: &Unit) {
          u.steps = wrap(u.steps + 1)
          wait 1
          u.steps = wrap(u.steps + 10)
          if mode == 1 {
            // Its own copy takes the place that it leaves: the copy goes on where it stood, not where this run stops.
            let copy: Unit = Unit(hp = u.hp, steps = u.steps)
            let whole = units[id] else { return }
            units.remove(id)
            if copy.steps == 11 { who = units.add(whole) else { return } }
          }
          if mode == 2 { units[id].live() }
          if mode == 3 { units.clear() }
          if mode == 4 { for (other, v) in units { if other != id { units.remove(other) } } }
          if mode == 5 { units[id].live.stop() }
          log = wrap(log + 1)
          wait 3
          log = wrap(log + 100)
        }
        fn two(own: &State) {
          own.units.add(Unit(hp = 1))
          if let id = own.units.add(Unit(hp = 2)) { own.who = id }
          for (id, u) in &own.units { u.live() }
        }
        example {
          // Undisturbed.
          let own = stack(State)
          two(own = &own)
          tick(own = &own)
          own.units[own.who].live.running and own.units[own.who].live.ticks_left == 1
          tick(own = &own)
          own.log == 2 and own.units[own.who].live.ticks_left == 3
          for i in 0..3 { tick(own = &own) }
          own.log == 202 and not own.units[own.who].live.running
        }
        example {
          // The copy stands at the first wait: in the next tick it adds 10 again, is 21 and stays gone.
          let own = stack(State)
          two(own = &own)
          tick(own = &own)
          own.mode = 1
          tick(own = &own)
          own.log == 2 and own.units.count == 2
          let a = own.units[own.who] else { return false }
          a.steps == 11
          tick(own = &own)
          own.units.count == 0 and own.log == 4
          for i in 0..5 { tick(own = &own) }
          own.log == 4
        }
        example {
          // Started over by its own name: what follows up to its next wait is the last of this run.
          let own = stack(State)
          two(own = &own)
          own.mode = 2
          tick(own = &own)
          tick(own = &own)
          own.log == 2
          let a = own.units[own.who] else { return false }
          a.steps == 11
          tick(own = &own)
          let b = own.units[own.who] else { return false }
          b.steps == 12
          for i in 0..9 { tick(own = &own) }
          own.log == 12
        }
        example {
          // The first clears all: the second never has its turn, though it was due.
          let own = stack(State)
          two(own = &own)
          own.mode = 3
          tick(own = &own)
          tick(own = &own)
          own.log == 1 and own.units.count == 0
          for i in 0..5 { tick(own = &own) }
          own.log == 1
        }
        example {
          let own = stack(State)
          two(own = &own)
          own.mode = 4
          tick(own = &own)
          tick(own = &own)
          own.log == 1 and own.units.count == 1 and not own.units[own.who].live.running and own.units[own.who].live.ticks_left == 0
        }
        example {
          let own = stack(State)
          two(own = &own)
          own.mode = 5
          for i in 0..9 { tick(own = &own) }
          own.log == 2 and own.units.count == 2 and not own.units[own.who].live.running
          // Nobody can be started and stopped.
          own.units.clear()
          own.units[own.who].live()
          own.units[own.who].live.stop()
          tick(own = &own)
          own.log == 2 and own.units.count == 0
        }
        """,
        """
        module Ways
        struct Dog { barks: u32 = 0 }
        struct Herd { size: u32 = 0 dog: Dog }
        state { herds: [Herd; ..=130] pack: [Dog; ..=130] a: herds.Id b: pack.Id log: u32 = 0 }
        script bark(d: &Dog, n: u32 in 0..=9) { wait 3 d.barks = wrap(d.barks + n) }
        script graze(id: herds.Id, h: &Herd) { while true { wait 2 h.size = wrap(h.size + 1) h.dog.bark(n = 1) } }
        fn deep(d: &Dog) { d.bark(n = 2) }
        fn deeper(h: &Herd) -> u32 { deep(d = &h.dog) return h.size }
        fn all(of: &pack, n: u32 in 0..=9) { for (id, d) in &of { if d.barks == 0 { d.bark(n = n) } } }
        fn run(do: fn()) { do() }
        fn whole(d: &Dog, from: &Dog) { d = from }
        fn fill(own: &State) {
          for i in 0..130 { own.pack.add(Dog()) own.herds.add(Herd(size = i)) }
          for (id, d) in own.pack { if id.slot == 129 { own.b = id } }
          for (id, d) in own.herds { if id.slot == 129 { own.a = id } }
        }
        fn one(own: &State) { if let h = &own.herds[own.a] { own.log = deeper(h = &h) } }
        fn two(own: &State) { if let d = &own.pack[own.b] { run(do = () { d.bark(n = 4) }) } }
        fn three(own: &State) {
          let a = place(own = &own, n = 128)
          let b = place(own = &own, n = 1)
          if let to = &own.pack[a] { if let from = &own.pack[b] { whole(d = &to, from = &from) } }
        }
        // Runs for some ticks with nothing due, so that every row says that nobody is.
        fn quiet(own: &State) { fill(own = &own) }
        example {
          let own = stack(State)
          quiet(own = &own)
          for i in 0..3 { tick(own = &own) }
          // By a reference within a member.
          one(own = &own)
          for i in 0..5 { tick(own = &own) }
          let h = own.herds[own.a] else { return false }
          h.dog.barks == 2
          // By a function that is given the population, and in a block.
          all(of = &own.pack, n = 3)
          for i in 0..5 { tick(own = &own) }
          for d in own.pack { d.barks == 3 }
          two(own = &own)
          for i in 0..5 { tick(own = &own) }
          let d = own.pack[own.b] else { return false }
          d.barks == 7
        }
        fn place(own: &State, n: u32) -> pack.Id {
          for (id, d) in own.pack { if id.slot == n { return id } }
          return none
        }
        example {
          // A whole value whose script waits, written by an assignment, by a function, and with all the others.
          let own = stack(State)
          let other = stack(State)
          quiet(own = &own)
          quiet(own = &other)
          for i in 0..3 { tick(own = &own) }
          own.pack[place(own = &own, n = 1)].bark(n = 5)
          tick(own = &own)
          let wise = own.pack[place(own = &own, n = 1)] else { return false }
          own.pack[place(own = &own, n = 70)] = wise else { return false }
          three(own = &own)
          own.pack[place(own = &own, n = 128)].bark.running
          own.pack.remove(place(own = &own, n = 100))
          own.pack.add(wise)
          other.pack = own.pack
          for i in 0..4 { tick(own = &own) }
          for i in 0..5 { tick(own = &other) }
          for n in 0..130 {
            let d = own.pack[place(own = &own, n = n)] else { return false }
            d.barks == (if n == 1 or n == 70 or n == 100 or n == 128 then 5 else 0)
            let e = other.pack[place(own = &other, n = n)] else { return false }
            e.barks == d.barks
          }
        }
        """,
        """
        module Homes
        random sea
        struct Dog { barks: u32 = 0 word: u32 = 0 }
        struct Herd { size: u32 = 0 first: Dog second: Dog }
        state { yard: [Dog; 2] herds: [Herd; ..=65] strays: [Dog; ..=3] boss: strays.Id log: u32 = 0 n: u32 = 0 }
        script bark(d: &Dog, times: u32 in 0..=9) {
          var left: u32 in 0..=9 = times
          while left > 0 { d.barks = wrap(d.barks + 1) d.word = next_random(sea) left -= 1 wait 1 }
        }
        script late(d: &Dog) { d.barks = wrap(d.barks + 1000) }
        script calls(d: &Dog) {
          wait 1
          if let id = strays.add(Dog(barks = 7)) { strays[id].late() strays[id].bark(times = 1) boss = id }
          wait until not strays[boss].bark.running
          log = wrap(log + 1)
        }
        fn begins(d: &Dog, times: u32 in 0..=9) { d.bark(times = times) }
        tick {
          if n == 0 {
            yard[1].bark(times = 2)
            let h = herds.add(Herd(size = 3)) else { return }
            let k = herds.add(Herd(size = 4)) else { return }
            herds[k].second.bark(times = 3)
            if let one = &herds[h] { one.first.bark(times = 4) begins(d = &one.second, times = 1) }
            yard[0].calls()
          }
          n = wrap(n + 1)
        }
        fn sum(own: &State) -> u32 {
          var all: u32 = 0
          for h in own.herds { all = wrap(all * 10 + h.first.barks * 2 + h.second.barks) }
          return all
        }
        fn differ(own: &State) -> bool {
          let word = own.yard[1].word
          for h in own.herds { if h.second.barks > 0 and (h.second.word == word or h.second.word == h.first.word or h.second.word == 0) { return false } }
          return word != 0
        }
        example {
          let own = stack(State)
          tick(own = &own)
          own.yard[1].barks == 1 and own.herds.count == 2
          // The first herd has 1 and 1, the second 0 and 1.
          sum(own = &own) == 31
          differ(own = &own)
          own.log == 0
          tick(own = &own)
          // `calls` ran after `late` and `bark`, so both begin in the next tick.
          own.strays.count == 1 and own.strays[own.boss].late.running
          tick(own = &own)
          let s = own.strays[own.boss] else { return false }
          s.barks == 1008
          own.log == 0
          tick(own = &own)
          own.log == 1
          for i in 0..9 { tick(own = &own) }
          // 4 and 1 in the first herd, 0 and 3 in the second.
          sum(own = &own) == 93 and own.log == 1 and own.yard[1].barks == 2
        }
        """,
        """
        module Over
        struct Unit { hp: u32 = 0 }
        state { units: [Unit; ..=70] round: u32 = 0 n: u32 = 0 seen: u32 = 0 }
        script live(id: units.Id, u: &Unit) {
          u.hp = wrap(u.hp + 1)
          wait 2
          if round == 0 {
            state = State(round = 1)
            if let k = units.add(Unit(hp = 10)) { units[k].live() }
            seen = wrap(seen + 1)
            wait 1
            seen = 100
          } else {
            u.hp = wrap(u.hp + 5)
          }
        }
        tick { if round == 0 and n == 0 { for i in 0..70 { if let k = units.add(Unit()) { units[k].live() } } } n = wrap(n + 1) }
        example {
          let own = stack(State)
          tick(own = &own)
          tick(own = &own)
          own.units.count == 70
          tick(own = &own)
          // The first starts all over: the others have no turn, and the new member begins in the next tick.
          own.units.count == 1 and own.round == 1 and own.seen == 1 and own.n == 0
          for u in own.units { u.hp == 10 }
          tick(own = &own)
          for u in own.units { u.hp == 11 }
          tick(own = &own)
          tick(own = &own)
          for u in own.units { u.hp == 16 }
          for i in 0..5 { tick(own = &own) }
          own.seen == 1 and own.units.count == 1
        }
        """,
    ];

    /// <summary>Members that hold arrays, written in their places in every way while the script of the one that is copied waits.</summary>
    const string InPlace = """
        module Squads
        struct Dog { barks: u32 = 0 }
        struct Squad { name: [u8; 5] = 0 hp: u32 = 0 dog: Dog log: [u32; 40] }
        state { squads: [Squad; ..=130] a: squads.Id b: squads.Id c: squads.Id n: u32 = 0 }
        script march(id: squads.Id, s: &Squad, by: u32 in 0..=9) {
          for i in 0..by { s.log[i] = i + 1 wait 1 }
          s.hp = wrap(s.hp + 100)
        }
        script bark(d: &Dog) { wait 2 d.barks = wrap(d.barks + 1) }
        fn fill(own: &State) {
          for i in 0..130 {
            if let id = own.squads.add(Squad(hp = i)) {
              if i == 1 { own.a = id }
              if i == 70 { own.b = id }
              if i == 129 { own.c = id }
            }
          }
        }
        fn hp(own: &State, id: squads.Id) -> u32 { if let s = own.squads[id] { return s.hp } return 0 }
        fn barks(own: &State, id: squads.Id) -> u32 { if let s = own.squads[id] { return s.dog.barks } return 0 }
        fn copy(own: &State) { own.squads[own.b] = own.squads[own.a] else { return } }
        fn by_reference(own: &State) { if let s = &own.squads[own.b] { if let from = &own.squads[own.a] { s = from } } }
        fn whole(s: &Squad, from: &Squad) { s = from }
        fn by_function(own: &State) { if let s = &own.squads[own.b] { if let from = &own.squads[own.a] { whole(s = &s, from = &from) } } }
        fn added(own: &State) { own.squads.remove(own.c) own.c = own.squads.add(own.squads[own.a]) else { return } }
        fn given(own: &State) {
          let s = own.squads[own.a] else { return }
          own.squads[own.b] = Squad(hp = 7, dog = s.dog) else { return }
        }
        fn quiet(own: &State) { fill(own = &own) }
        example {
          let own = stack(State)
          quiet(own = &own)
          for i in 0..3 { tick(own = &own) }
          own.squads[own.a].march(by = 2)
          tick(own = &own)
          // Each way takes the waiting script along, into rows that said that nobody is due.
          copy(own = &own)
          own.squads[own.b].march.running
          added(own = &own)
          own.squads[own.c].march.running
          for i in 0..4 { tick(own = &own) }
          hp(own = &own, id = own.a) == 101 and hp(own = &own, id = own.b) == 101 and hp(own = &own, id = own.c) == 101
          own.squads[own.a].march(by = 3)
          tick(own = &own)
          by_reference(own = &own)
          for i in 0..5 { tick(own = &own) }
          hp(own = &own, id = own.a) == 201 and hp(own = &own, id = own.b) == 201
          own.squads[own.a].march(by = 3)
          tick(own = &own)
          by_function(own = &own)
          for i in 0..5 { tick(own = &own) }
          hp(own = &own, id = own.b) == 301
          own.squads[own.a].dog.bark()
          tick(own = &own)
          given(own = &own)
          own.squads[own.b].dog.bark.running and not own.squads[own.b].march.running
          for i in 0..5 { tick(own = &own) }
          barks(own = &own, id = own.a) == 1 and barks(own = &own, id = own.b) == 1 and hp(own = &own, id = own.b) == 7
        }
        """;

    /// <summary>
    /// All go on in the second tick. The first takes the second away and gives its place to another one, whose script begins in the third: which place comes free
    /// says nothing of when. The third is started over before its turn, and so begins at its turn.
    /// </summary>
    const string Instead = """
        module Instead
        struct Unit { hp: u32 = 0 }
        state { units: [Unit; ..=3] ids: [units.Id; 3] fresh: units.Id }
        script live(u: &Unit, boss: bool) {
          u.hp = wrap(u.hp + 1)
          wait 1
          u.hp = wrap(u.hp + 10)
          if boss {
            units.remove(ids[1])
            if let k = units.add(Unit(hp = 100)) { fresh = k units[k].live(boss = false) }
            units[ids[2]].live(boss = false)
          }
          wait 9
        }
        fn fill(own: &State) {
          for i in 0..3 { if let k = own.units.add(Unit()) { own.ids[i] = k own.units[k].live(boss = i == 0) } }
        }
        fn hp(own: &State, id: units.Id) -> u32 {
          let u = own.units[id] else { return 0 }
          return u.hp
        }
        example {
          let own = stack(State)
          fill(own = &own)
          tick(own = &own)
          hp(own = &own, id = own.ids[2]) == 1
          tick(own = &own)
          own.fresh.slot == 1 and own.units[own.fresh].live.running
          hp(own = &own, id = own.ids[0]) == 11 and hp(own = &own, id = own.ids[2]) == 2
          hp(own = &own, id = own.fresh) == 100
          tick(own = &own)
          hp(own = &own, id = own.fresh) == 101 and hp(own = &own, id = own.ids[2]) == 12
          tick(own = &own)
          hp(own = &own, id = own.fresh) == 111 and own.units[own.fresh].live.ticks_left == 9
        }

        """;

    /// <summary>A block `property` that draws a population, and starts scripts there.</summary>
    const string Drawn = """
        module Drawn
        struct Unit { hp: u32 in 0..=9 = 0 }
        state { pad: [u32; 40] units: [Unit; ..=70] more: [u32; 90] n: u32 = 0 }
        script live(u: &Unit, by: u32 in 0..=9) { u.hp = by wait 1 u.hp = 0 }
        fn wake(of: &units, by: u32 in 0..=9) { for (id, u) in &of { u.live(by = by) } }
        property(of: &units, by: u32 in 0..=9) {
          wake(of = &of, by = by)
          for u in of { u.live.running }
        }

        """;

    static void Members() {
        Parallel.ForEach(Told.Append(Instead).Append(InPlace), new() { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, text => {
            var made = new Session().Check(With("told.puck", text));
            Assert.True(made.All.Count == 0, string.Join('\n', made.All.Take(3)));
            var wrong = new Trials().Try(made).FirstOrDefault();
            Assert.True(wrong is null, $"as machine code: {wrong}");
        });
        // What a start writes lies behind the population in the state, and so within the buffer that is drawn.
        var drawn = new Session().Check(With("drawn.puck", Drawn));
        Assert.True(drawn.All.Count == 0, string.Join('\n', drawn.All.Take(3)));
        var state = drawn.Modules["Drawn"].Symbol!.State!;
        var (rows, type) = state.Locate(Scripts.Rows);
        var reach = rows + Measure.Of(type, LayoutRule.State).Size - state.Locate("units").Offset;
        var code = Printer.Print(Lowering.Lower(drawn.Modules["Drawn"].Examples!));
        Assert.True(code.Contains($"= stack {reach}\n"), $"a population that `property` draws has {reach} bytes up to the last of its rows");
    }

    static void Copies() {
        var made = new Session().Compile([new Source("rides.puck", Copied)], false);
        Assert.True(made.All.Count == 0, string.Join('\n', made.All.Take(3)));
        var pir = made.ExampleCode(made.Modules["Rides"].Examples!, out var names);
        var report = new byte[ExampleReport.Size];
        Assert.True(names.Length == 1 && new Interpreter(pir, report) { MemoryBase = CallRecords.Begins }.Call(names[0], [CallRecords.Begins])[0][0].IsZero, $"a copy of a struct goes on where the first one stood: line {BinaryPrimitives.ReadUInt32LittleEndian(report)} of the example fails");
    }

    public static void Hold() => Hold(Random.Shared.Next(1_000_000), 60);

    public static void Hold(int seed, int programs) {
        Copies();
        Members();
        var waits = 0;
        Parallel.For(0, programs, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, i => Interlocked.Add(ref waits, Play(seed, i)));
        Assert.True(waits > 2 * programs, $"seed {seed}: only {waits} waits in {programs} programs");
        Console.WriteLine($"front/scripts: seed {seed}: {programs} programs with {waits} waits played {Ticks} ticks as their iterators do");
    }

    /// <summary>Checks that the law sees a wait that is one tick short, a local that is not kept for the next turn of a loop, and draws that repeat those of the tick.</summary>
    public static void Planted() {
        foreach (var plant in new[] { Plants.WaitShort, Plants.TurnUnkept, Plants.RowUnstirred, Plants.PlaceUnmarked }) {
            var found = false;
            // The programs with odd numbers have a population, and take what it needs of std.
            for (var i = plant is Plants.RowUnstirred or Plants.PlaceUnmarked ? 1 : 0; i < 60 && !found; i += 2) {
                Plants.Now = plant;
                try {
                    Play(7, i);
                } catch (LawFailure) {
                    found = true;
                } finally {
                    Plants.Now = null;
                }
            }
            Assert.True(found, $"no program notices the plant `{plant}`");
        }
    }
}
