using Xunit;

namespace Puck.Cli.Core.Tests;

/// <summary>
/// <c>puck generate</c> runs every product even after one fails and folds their verdicts: a product that could not run
/// outranks a stale one, which outranks success, so no run that skipped a product or hid a stale one reads as clean.
/// </summary>
public sealed class GenerateFoldLawTests {
    private static (int Exit, List<string> Ran) Fold(params int[] codes) {
        var ran = new List<string>();
        var products = codes.Select(selector: (code, index) => ($"p{index}", (Func<bool, int>)(check => {
            ran.Add(item: $"p{index}:{check}");

            return code;
        }))).ToArray();
        var (exit, _, _) = ConsoleCapture.RunSplit(run: () => GenerateCommand.RunAll(check: true, products: products));

        return (exit, ran);
    }

    [Fact]
    public void EveryProductRunsAndTheWorstVerdictWins() {
        Assert.Equal(expected: 0, actual: Fold(0, 0).Exit);
        Assert.Equal(expected: 1, actual: Fold(0, 1, 0).Exit);

        var (exit, ran) = Fold(2, 1, 0);

        Assert.Equal(expected: 2, actual: exit);
        Assert.Equal(expected: ["p0:True", "p1:True", "p2:True"], actual: ran);
    }
}
