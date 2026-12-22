using Puck.Compiler;

namespace Puck.Laws;

/// <summary>front/rename: what <c>puckc rename</c>, <c>move</c> and <c>change</c> write into a small program, and what they refuse.</summary>
static class RenameLaws {
    const string Shapes = """
        /// Boxes and what they cover.
        module Shapes

        /// A box on the ground.
        export struct Box {
          wide: u32 in 0..=100
          deep: u32 in 0..=100
        }

        /// What lies on a pile.
        export struct Crate { weight: u32 }

        /// How a box is painted.
        export enum Paint: u32 {
          red = 0
          blue = 1
        }

        /// What a box covers, as [Box.wide] times [Box.deep].
        export fn area(of: Box, times: u32 in 0..=4) -> u32 { return of.wide * of.deep * times }

        /// What goes around it.
        export fn around(of: Box) -> u32 { return (of.wide + of.deep) * 2 }

        example { area(of = Box(wide = 2, deep = 3), times = 2) == 12 }

        """, Yard = """
        /// A yard with one box, by [Shapes.area].
        module Yard
        import Shapes

        const most: u32 = 7

        state {
          box: Shapes.Box = Shapes.Box(wide = 2, deep = 3)
          paint: Shapes.Paint = .blue
          pile: [Shapes.Crate; ..=4]
          sum: u32 = 0
        }

        /// The larger of two numbers.
        fn larger(a: u32, b: u32) -> u32 {
          let area = max(a, b)
          return area
        }

        tick {
          let covered = Shapes.area(of = box, times = 1)
          sum = larger(a = covered, b = min(Shapes.around(of = box), most))
          if paint == .blue { box.wide = 5 }
          pile.add(Shapes.Crate(weight = covered))
        }

        /// Another module of the same file.
        module Fence

        /// Its posts, two more than `sides`.
        export fn posts(sides: u32 in 0..=9) -> u32 { return sides + 2 }

        world yard {
          rate 60
          Yard()
          budget { cpu 64 KiB, gpu 1 MiB }
        }

        """, Gates = """
        /// A gate for each house.
        module Gates
        state { opened: u32 = 0 }

        /// Opens the gate of [house].
        export fn open(own: &State, who: asker in 0..8, house: u32) { own.opened = sat(own.opened + 1) }

        /// Shuts it.
        export fn shut(own: &State, who: asker in 0..8, house: u32) { own.opened = 0 }

        module Guest
        import Gates
        input gate: Gates.open
        state { last: u32 = 0 }
        tick {
          if let to = gate.question { last = to.house }
          if not gate.waits { let _ = gate.ask(house = 3) }
        }

        world gates by house {
          rate 60
          Gates()
          export open = Gates.open
          export shut = Gates.shut
          budget { cpu 64 KiB, gpu 1 MiB }
        }

        world guest {
          rate 60
          port gate from gates.open
          Guest(gate = gate)
          budget { cpu 64 KiB, gpu 1 MiB }
        }

        """;

    delegate int Verb(IReadOnlyList<IReadOnlyList<string>> programs, string asked, string now, Shelf shelf, Pieces? pieces, Action<string> say);

    public static void Hold() {
        var folder = Scratch.Fresh("rename");
        var shelf = new Shelf(Path.Combine(folder, "kept"));
        // What a population needs of the library stands beside, where the files are not compared.
        var library = Directory.CreateDirectory(Path.Combine(folder, "std")).FullName;
        Source[] standard = [.. new[] { "collections/populations.puck", "memory/views.puck" }.Select(f => {
            var text = File.ReadAllText(Path.Combine(Paths.Root, "src", "std", f));
            File.WriteAllText(Path.Combine(library, Path.GetFileName(f)), text);
            return new Source(f, text);
        })];
        var (files, said) = (new SortedDictionary<string, string>(StringComparer.Ordinal), new List<string>());
        void Begin() {
            files = new(StringComparer.Ordinal) { ["shapes.puck"] = Shapes, ["yard.puck"] = Yard };
            foreach (var (name, text) in files) File.WriteAllText(Path.Combine(folder, name), text);
        }
        SortedDictionary<string, string> Now() => new(Directory.GetFiles(folder, "*.puck").ToDictionary(f => Path.GetFileName(f), File.ReadAllText), StringComparer.Ordinal);
        int Run(Verb verb, string asked, string now) {
            said.Clear();
            var exit = verb([[folder]], asked, now, shelf, null, said.Add);
            shelf.Write();
            return exit;
        }
        // Does it, and holds each file against what it should be: the text before with these words in place of those.
        void Writes(Verb verb, string asked, string now, params (string File, string Was, string Is)[] edits) {
            Assert.Equal(0, Run(verb, asked, now), $"{asked} -> {now}: {string.Join('\n', said)}");
            foreach (var (file, was, next) in edits) {
                Assert.True(files[file].Contains(was, StringComparison.Ordinal), $"the law looks for `{was}` in {file}, which is not there:\n{files[file]}");
                files[file] = files[file].Replace(was, next, StringComparison.Ordinal);
            }
            var found = Now();
            foreach (var (file, text) in files) Assert.Equal(text, found.GetValueOrDefault(file, "no file"), $"{asked} -> {now} in {file}");
            Assert.Equal(files.Count, found.Count, $"files after {asked} -> {now}");
        }
        void Refuses(Verb verb, string asked, string now, string says) {
            Assert.Equal(1, Run(verb, asked, now), $"{asked} -> {now} is refused: {string.Join('\n', said)}");
            Assert.True(string.Join('\n', said).Contains(says, StringComparison.Ordinal), $"{asked} -> {now} says `{says}`, not:\n{string.Join('\n', said)}");
            foreach (var (file, text) in Now()) Assert.Equal(files[file], text, $"{file} after the refused {asked} -> {now}");
        }

        Begin();
        // A function, with its calls, its example and the link to it, and not the local of that name.
        Writes(ReferencePages.Rename, "Shapes.area", "cover", ("shapes.puck", "area(", "cover("), ("yard.puck", "Shapes.area", "Shapes.cover"));
        Writes(ReferencePages.Rename, "Shapes.cover.times", "often", ("shapes.puck", "times: u32", "often: u32"), ("shapes.puck", "deep * times", "deep * often"), ("shapes.puck", "times = 2", "often = 2"), ("yard.puck", "times = 1", "often = 1"));
        // What a save holds tells its old name.
        Writes(ReferencePages.Rename, "Box.wide", "broad", ("shapes.puck", "wide", "broad"), ("shapes.puck", "broad: u32 in 0..=100", "broad: u32 in 0..=100 from wide"), ("yard.puck", "wide", "broad"));
        Writes(ReferencePages.Rename, "Crate.weight", "mass", ("shapes.puck", "{ weight: u32 }", "{ mass: u32 from weight }"), ("yard.puck", "weight =", "mass ="));
        Writes(ReferencePages.Rename, "Yard.state.sum", "total", ("yard.puck", "sum: u32 = 0", "total: u32 = 0 from sum"), ("yard.puck", "sum = larger", "total = larger"));
        Writes(ReferencePages.Rename, "Paint.blue", "green", ("shapes.puck", "blue = 1", "green = 1 from blue"), ("yard.puck", ".blue", ".green"));
        // A module goes on in a file of its name.
        files["forms.puck"] = files["shapes.puck"];
        files.Remove("shapes.puck");
        Writes(ReferencePages.Rename, "Shapes", "Forms", ("forms.puck", "module Shapes", "module Forms"), ("yard.puck", "Shapes", "Forms"));
        Refuses(ReferencePages.Rename, "Forms.cover", "around", "N002");
        Refuses(ReferencePages.Rename, "Yard.most", "covered", "N002");
        Refuses(ReferencePages.Rename, "Yard.larger", "tick", "N002");
        // A local of another module would stand before the module's new name.
        Refuses(ReferencePages.Rename, "Forms", "covered", "yard.puck");
        Refuses(ReferencePages.Rename, "Forms.nothing", "something", "No declaration matches");
        // The key of a world, in its head and in all that it exports.
        File.WriteAllText(Path.Combine(folder, "gates.puck"), files["gates.puck"] = Gates);
        Writes(ReferencePages.Rename, "Gates.shut.house", "family", ("gates.puck", "house: u32", "family: u32"), ("gates.puck", "[house]", "[family]"), ("gates.puck", "to.house", "to.family"), ("gates.puck", "house =", "family ="), ("gates.puck", "by house", "by family"));

        File.Delete(Path.Combine(folder, "gates.puck"));
        File.Delete(Path.Combine(folder, "forms.puck"));
        Begin();
        Writes(ReferencePages.Move, "Yard.larger", "Shapes",
            ("yard.puck", "/// The larger of two numbers.\nfn larger(a: u32, b: u32) -> u32 {\n  let area = max(a, b)\n  return area\n}\n\n", ""), ("yard.puck", "sum = larger", "sum = Shapes.larger"),
            ("shapes.puck", "times = 2) == 12 }\n", "times = 2) == 12 }\n\n/// The larger of two numbers.\nexport fn larger(a: u32, b: u32) -> u32 {\n  let area = max(a, b)\n  return area\n}\n"));
        Refuses(ReferencePages.Move, "Shapes.area", "Yard", "");
        Writes(ReferencePages.Move, "Fence.posts", "Shapes",
            ("yard.puck", "\n/// Its posts, two more than `sides`.\nexport fn posts(sides: u32 in 0..=9) -> u32 { return sides + 2 }\n", ""),
            ("shapes.puck", "  return area\n}\n", "  return area\n}\n\n/// Its posts, two more than `sides`.\nexport fn posts(sides: u32 in 0..=9) -> u32 { return sides + 2 }\n"));
        Writes(ReferencePages.Change, "Shapes.around", "(of: Box, plus: u32 in 0..=9 = 0)", ("shapes.puck", "around(of: Box)", "around(of: Box, plus: u32 in 0..=9)"), ("yard.puck", "around(of = box)", "around(of = box, plus = 0)"));

        // What the comparison itself tells apart, on edits by hand that check.
        string? Changed(string shapes, string yard) {
            Source[] was = [new("shapes.puck", Shapes), new("yard.puck", Yard), .. standard], now = [new("shapes.puck", shapes), new("yard.puck", yard), .. standard];
            var after = new Session().Check(now);
            Assert.True(after.All.Count == 0, string.Join('\n', after.All));
            return Unnamed.Changed(new Session().Check(was), was, after, now, [], new HashSet<string> { "Yard" });
        }
        var broad = (Shapes.Replace("wide", "broad"), Yard.Replace("wide", "broad"));
        Assert.Equal(null, Changed(Shapes, Yard), "nothing changed");
        Assert.Equal(null, Changed(broad.Item1.Replace("broad: u32 in 0..=100", "broad: u32 in 0..=100 from wide"), broad.Item2), "a member that tells its old name");
        Assert.True(Changed(broad.Item1, broad.Item2)?.Contains("state.box.broad") == true, "a member without its old name changes a save");
        foreach (var (what, shapes, yard) in new[] {
            ("another function of the same type", Shapes, Yard.Replace("larger(a = covered, b = min(", "larger(a = covered, b = max(")),
            ("values that change places", Shapes.Replace("of.wide * of.deep * times", "of.deep * of.wide * times"), Yard),
            ("a number", Shapes, Yard.Replace("most: u32 = 7", "most: u32 = 8")),
            ("a function that is called", Shapes.Replace("+ of.deep) * 2", "+ of.deep) * 3"), Yard),
            ("what the state begins with", Shapes, Yard.Replace("sum: u32 = 0", "sum: u32 = 1")),
        }) Assert.True(Changed(shapes, yard) is not null, $"{what} is told");
        Console.WriteLine("front/rename: 8 renames, 2 moves and a change write what they should; 6 are refused, and of 8 edits by hand the comparison tells the 6 that change more than names");
    }
}
