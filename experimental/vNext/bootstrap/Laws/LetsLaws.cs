using Puck.Compiler;

namespace Puck.Laws;

/// <summary>Checks that extracting an expression into a local binding preserves its meaning.</summary>
static class LetsLaws {
    /// <summary>Each change breaks a proof about a local binding. The extraction check must detect each change separately.</summary>
    static readonly (int Plant, string What)[] Plants = [(1, "comparisons not read exactly"), (2, "a quotient in a ring tree"),
        (5, "a var taken as unchanging"), (8, "an else made exact"),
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
