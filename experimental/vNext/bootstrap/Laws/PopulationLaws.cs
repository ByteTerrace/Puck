using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// front/populations: a population does what a plain model does. Drawn lists of adding, removing, reading through kept names, changing, and going over
/// all while members are removed and added run in the interpreter and as machine code, at the sizes where words of places end. The state that is left
/// has the one form that saves allow (<c>spec/layout.md</c> §3).
/// </summary>
static class PopulationLaws {
    static readonly int[] Sizes = [1, 2, 63, 64, 65, 130];
    const int Names = 16;

    static string Program(int size) => $$"""
        module Cells
        struct Cell { mark: u32 next: cells.Id }
        state {
          cells: [Cell; ..={{size}}]
          kept: [cells.Id; {{Names}}]
          log: u64 = 0
        }
        fn say(own: &State, what: u32) { own.log = wrap((own.log ^ u64(what)) * 1099511628211) }
        fn one(own: &State, what: u8 in '#'.., which: u8) {
          let k = which & 15
          let step = (what - '#') % 8
          if step < 2 {
            if let id = own.cells.add(Cell(mark = u32(which), next = own.kept[k])) {
              own.kept[k] = id
              say(own = &own, what = id.place)
              say(own = &own, what = id.generation)
            } else {
              say(own = &own, what = 999)
            }
          }
          if step == 2 { say(own = &own, what = if own.cells.remove(own.kept[k]) then 1 else 0) }
          if step == 3 {
            if let c = own.cells[own.kept[k]] {
              say(own = &own, what = c.mark)
              if let d = own.cells[c.next] { say(own = &own, what = d.mark) }
            } else {
              say(own = &own, what = 77)
            }
          }
          if step == 4 { if let c = &own.cells[own.kept[k]] { c.mark = wrap(c.mark * 3 + 1) } }
          if step == 7 and which % 8 == 0 { own.cells.clear() }
          if step == 5 {
            var seen: u32 = 0
            for (id, c) in &own.cells {
              seen = wrap(seen * 31 + c.mark + id.place)
              if c.mark % 3 == which % 3 { own.cells.remove(id) }
            }
            say(own = &own, what = seen)
          }
          if step == 6 {
            var seen: u32 = 0
            for (id, c) in own.cells {
              seen = wrap(seen * 31 + c.mark + id.place)
              if c.mark & 1 == which & 1 {
                own.cells.remove(id)
                own.cells.add(Cell(mark = c.mark / 2, next = id))
                own.cells.add(Cell(mark = c.mark / 2 + 1, next = id))
              }
              if c.mark == 60 { break }
            }
            say(own = &own, what = seen)
          }
          say(own = &own, what = own.cells.count)
        }
        fn run(own: &State, todo: [u8]) -> u64 {
          for i in 0..length(todo) / 2 bound 4096 { one(own = &own, what = max(todo[i * 2], '#'), which = todo[i * 2 + 1]) }
          return own.log
        }
        """;

    /// <summary>What a population is, without any thought of words and bits.</summary>
    sealed class Model(int size) {
        readonly (uint Mark, (uint Place, uint Age) Next)?[] cells = new (uint, (uint, uint))?[size];
        readonly uint[] ages = new uint[size];
        readonly (uint Place, uint Age)[] kept = new (uint, uint)[Names];
        public ulong Log;
        void Say(uint what) => Log = unchecked((Log ^ what) * 1099511628211);
        bool Lives((uint Place, uint Age) id) => id.Place < size && cells[id.Place] is not null && ages[id.Place] == id.Age;
        (uint Place, uint Age)? Add(uint mark, (uint, uint) next) {
            var free = Array.FindIndex(cells, c => c is null);
            if (free < 0) return null;
            cells[free] = (mark, next);
            return ((uint)free, ++ages[free]);
        }
        bool Remove((uint Place, uint Age) id) {
            if (!Lives(id)) return false;
            cells[id.Place] = null;
            return true;
        }

        public void One(byte what, byte which) {
            var k = which & 15;
            var step = (what - '#') % 8;
            switch (step) {
                case 0 or 1:
                    if (Add(which, kept[k]) is { } id) {
                        kept[k] = id;
                        Say(id.Place);
                        Say(id.Age);
                    } else {
                        Say(999);
                    }
                    break;
                case 2: Say(Remove(kept[k]) ? 1u : 0); break;
                case 3:
                    if (Lives(kept[k])) {
                        var c = cells[kept[k].Place]!.Value;
                        Say(c.Mark);
                        if (Lives(c.Next)) Say(cells[c.Next.Place]!.Value.Mark);
                    } else {
                        Say(77);
                    }
                    break;
                case 4:
                    if (Lives(kept[k])) cells[kept[k].Place] = cells[kept[k].Place]!.Value is var old ? (unchecked((old.Mark * 3) + 1), old.Next) : null;
                    break;
                case 7:
                    if (which % 8 == 0) Array.Clear(cells);
                    break;
                default: {
                    var seen = 0u;
                    foreach (var (place, age) in Enumerable.Range(0, size).Where(i => cells[i] is not null).Select(i => ((uint)i, ages[i])).ToList()) {
                        if (!Lives((place, age))) continue;
                        var mark = cells[place]!.Value.Mark;
                        seen = unchecked((seen * 31) + mark + place);
                        if (step == 5) {
                            if (mark % 3 == which % 3) Remove((place, age));
                            continue;
                        }
                        if ((mark & 1) == (which & 1)) {
                            Remove((place, age));
                            Add(mark / 2, (place, age));
                            Add((mark / 2) + 1, (place, age));
                        }
                        if (mark == 60) break;
                    }
                    Say(seen);
                    break;
                }
            }
            Say((uint)cells.Count(c => c is not null));
        }
    }

    static Source Standard(string name, Func<string, string>? edit = null) {
        var text = File.ReadAllText(Path.Combine(Paths.Root, "src", "std", $"{name}.puck")).Replace("\r\n", "\n");
        return new Source($"std/{name}.puck", edit?.Invoke(text) ?? text) { Standard = true };
    }

    /// <summary>Runs drawn lists at one size, and returns the first difference from the model, or null.</summary>
    static string? Differs(int size, int seed, int lists, Func<string, string>? edit = null) {
        var rng = new Random(seed);
        var all = Enumerable.Range(0, lists).Select(_ => {
            var todo = new byte[2 * rng.Next(1, 5 + (3 * Math.Min(size, 70)))];
            // Printable, so that the list stands in the program as a text: from `#` to before the backslash.
            for (var i = 0; i < todo.Length; i++) todo[i] = (byte)rng.Next('#', '\\');
            // Most lists fill the population first.
            if (rng.Next(3) > 0) for (var i = 0; i < todo.Length * 2 / 3; i += 2) todo[i] = (byte)'#';
            var model = new Model(size);
            for (var i = 0; i < todo.Length; i += 2) model.One(todo[i], todo[i + 1]);
            return (Todo: todo, model.Log);
        }).ToList();
        var text = Program(size) + "\n" + string.Join('\n', all.Select(x => $"example {{\n  let own = stack(State)\n  run(own = &own, todo = \"{string.Concat(x.Todo.Select(b => (char)b))}\") == {x.Log}\n}}")) + "\n";
        var made = new Session().Check([new Source("cells.puck", text), Standard("populations", edit), Standard("views")]);
        Assert.True(made.All.Count == 0, $"the program at size {size} is refused: {string.Join('\n', made.All.Take(3))}");
        // As machine code, where the interpreter explains a failure.
        if (new Trials().Try(made).FirstOrDefault() is { } wrong) return $"{size} members, as machine code: {wrong}";
        var product = made.Modules["Cells"];
        var linked = made.Linked(Lowering.Lower(product.Symbol!), ["run"]);
        var state = product.Symbol!.State!;
        const int home = 4096;
        foreach (var (todo, log) in all) {
            var memory = new byte[Measure.Round(state.Size, 64) + todo.Length];
            state.Defaults.CopyTo(memory, 0);
            todo.CopyTo(memory, memory.Length - todo.Length);
            var gives = (ulong)new Interpreter(linked, memory) { MemoryBase = home }.Call("run", [home], [home + memory.Length - todo.Length], [todo.Length])[0][0];
            if (gives != log) return $"{size} members, in the interpreter: {gives} is not {log}";
            try {
                Restore.Check(state, memory.AsSpan(0, state.Size));
            } catch (Refusal r) {
                return $"{size} members: the state that is left cannot be saved: {r.Message}";
            }
        }
        return null;
    }

    public static void Hold() => Hold(1);
    public static void Hold(int seed) {
        Parallel.ForEach(Sizes, size => Assert.True(Differs(size, seed * 100 + size, 24) is not { } wrong, Differs(size, seed * 100 + size, 24) ?? ""));
        // Each fault in how places are kept shows in one of three ways.
        foreach (var (what, was, now) in new[] {
            ("a name is asked for its place alone", "!= 0 and now == of", "!= 0"),
            ("the search goes one place past the last", "let before = generation[place] else { return none }", "let before = generation[place] else { if place > 65 { return none } return place }"),
            ("who leaves stays in the bytes", "  Views.clear(of = bytes)\n", ""),
        }) {
            string Planted(string text) => text.Contains(was, StringComparison.Ordinal) ? text.Replace(was, now, StringComparison.Ordinal) : throw new InvalidOperationException($"`{was}` is not in populations.puck");
            Assert.True(Sizes.Any(size => Differs(size, seed * 100 + size, 24, Planted) is not null), $"nobody notices that {what}");
        }
    }
}
