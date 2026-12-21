using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// Laws of a `let` that stands for its expression (design/lets.md). front/lets-corpus: the std and every world give the same images
/// with the rule and with today's (Session.Unstood), so nothing accepted before changes a byte. front/lets-plants: the extraction law
/// fails with each mistake the judges named planted in the compiler (Session.LetsPlant), so it is not blind to them.
/// </summary>
static class LetsLaws {
    public static void Corpus() {
        var (modules, same) = (0, 0);
        var folders = Directory.GetDirectories(Path.Combine(Paths.Root, "worlds")).Order(StringComparer.Ordinal).Prepend(Programs.Standard!);
        foreach (var folder in folders) {
            var files = Files.Find([folder]);
            var root = Files.Root(files);
            Compiled Made(bool unstood) => new Session { Unstood = unstood }.Compile([.. files.Select(f => Files.Read(root, f))], true);
            var (now, before) = (Made(false), Made(true));
            Assert.True(now.Succeeded && before.Succeeded, $"{Path.GetFileName(folder)} is refused: {string.Join('\n', now.All.Concat(before.All).Take(3))}");
            foreach (var (name, product) in before.Modules) {
                modules++;
                Assert.True(now.Modules.TryGetValue(name, out var mine) && mine.Image == product.Image, $"{Path.GetFileName(folder)}: module {name} gives another image with the rule");
                same++;
            }
        }
        Console.WriteLine($"front/lets-corpus: the std and {folders.Count() - 1} worlds, {same} of {modules} module images the same with the rule as without");
    }

    /// <summary>The plants of design/lets.md that the compiler takes by number: comparisons not read exactly (1), `/` and `%` in a ring tree (2),
    /// a `var` read as if it could not change (5), the `else` of an untyped `let` made exact (8), the sum of one lane left out of ring trees (9), and a constant part outside the type, such as `32 - 72` in `u32`, kept from standing (10). Plant 4, W from the first of mixed
    /// types, has no program to change: a sum of mixed types is T001 in a `let` before the rule is reached, so W never comes from them.</summary>
    static readonly (int Plant, string What)[] Plants = [(1, "comparisons not read exactly"), (2, "a quotient in a ring tree"),
        (5, "a var taken as unchanging"), (8, "an else made exact"), (9, "the sum of one lane not a ring tree"),
        (10, "a constant part outside the type kept from standing")];

    public static void Planted() => Planted(Random.Shared.Next(1_000_000));

    public static void Planted(int seed) {
        foreach (var (plant, what) in Plants) {
            ExtractionLaws.Plant = plant;
            var caught = false;
            try {
                ExtractionLaws.Check(new Random(seed), seed, 1);
            } catch (LawFailure) {
                caught = true;
            } finally {
                ExtractionLaws.Plant = 0;
            }
            Assert.True(caught, $"seed {seed}: the extraction law holds with plant {plant} ({what}) in the compiler");
        }
        Console.WriteLine($"front/lets-plants: seed {seed}, the extraction law fails with each of {Plants.Length} plants in the compiler: {string.Join(", ", Plants.Select(p => p.What))}");
    }
}
