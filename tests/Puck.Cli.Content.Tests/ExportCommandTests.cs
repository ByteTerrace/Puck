using Puck.Cli.Export;
using Puck.HumbleGamingBrick;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Content.Tests;

public sealed class ExportCommandTests {
    [Fact]
    public void AgbMissingSourceRefusesBeforeTouchingOutput() {
        using var directory = new TemporaryDirectory(prefix: "puck-export tests ");
        var image = Path.Combine(
            path1: directory.RootPath,
            path2: "existing.bin"
        );
        byte[] previous = [9, 2, 6, 5];

        File.WriteAllBytes(
            bytes: previous,
            path: image
        );
        // Both tool paths exist, but must never launch: required source validation comes first.
        var executable = Environment.ProcessPath!;
        var result = ExportCommand.RunAgbBios(
            source: directory.RootPath,
            output: image,
            clang: executable,
            linker: executable
        );

        Assert.Equal(
            actual: result,
            expected: CliExit.Refused
        );
        Assert.Equal(
            expected: previous,
            actual: File.ReadAllBytes(path: image)
        );
        Assert.Single(collection: Directory.GetFiles(path: directory.RootPath));
    }
    [Fact]
    public void HgbExportCoversEveryRevision() {
        using var directory = new TemporaryDirectory(prefix: "puck-export tests ");

        Assert.Equal(
            expected: 0,
            actual: SuiteRoot.Invoke(args: ["export", "hgb-boot", "--output", directory.RootPath])
        );
        var expectedNames = Enum.GetValues<ConsoleModel>().Select(selector: static model => (model.ToString().ToLowerInvariant() + ".bin")).Order(comparer: StringComparer.Ordinal).ToArray();
        var actualNames = Directory.GetFiles(path: directory.RootPath).Select(selector: static file => Path.GetFileName(path: file)).Order(comparer: StringComparer.Ordinal).ToArray();

        Assert.Equal(
            actual: actualNames,
            expected: expectedNames
        );

        foreach (var model in Enum.GetValues<ConsoleModel>()) {
            var path = Path.Combine(
                path1: directory.RootPath,
                path2: (model.ToString().ToLowerInvariant() + ".bin")
            );

            Assert.Equal(
                expected: (model.SupportsColor()
                ? BootRomBuilder.ColorLength
                : BootRomBuilder.MonochromeLength),
                actual: new FileInfo(fileName: path).Length
            );
        }


    }
    [Fact]
    public void MissingOrUnknownOptionsAreUsageErrors() {
        Assert.Equal(
            expected: 2,
            actual: SuiteRoot.Invoke(args: ["export", "hgb-boot"])
        );
        Assert.Equal(
            expected: 2,
            actual: SuiteRoot.Invoke(args: ["export", "hgb-boot", "--output", "unused", "--unknown"])
        );
        Assert.Equal(
            expected: 2,
            actual: SuiteRoot.Invoke(args: ["export", "agb-bios", "--source", "unused"])
        );
    }
    /// <summary>LAW: a Deck cartridge that does not compile is a refusal (exit 2), as every export's failure to build
    /// is, and writes no image; before <c>export</c>, <c>cartridges deck</c> exited 1 for it while its sibling
    /// firmware export exited 2.</summary>
    [Fact]
    public void ADeckCartridgeThatDoesNotCompileIsRefused() {
        using var directory = new TemporaryDirectory(prefix: "puck-export tests ");
        var source = Path.Combine(path1: directory.RootPath, path2: "source");
        var output = Path.Combine(path1: directory.RootPath, path2: "output");

        _ = Directory.CreateDirectory(path: source);
        File.WriteAllText(contents: "this is not a cartridge\n", path: Path.Combine(path1: source, path2: "broken.hgd.puck"));

        var (exitCode, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["export", "deck", "--output", output, "--source", source]));

        Assert.True(condition: (exitCode == CliExit.Refused), userMessage: error);
        Assert.Contains(expectedSubstring: "puck export deck: ", actualString: error, comparisonType: StringComparison.Ordinal);
        Assert.False(condition: Directory.Exists(path: output) && Directory.EnumerateFiles(path: output).Any(predicate: static file => file.EndsWith(value: "broken.nes", comparisonType: StringComparison.Ordinal)));
    }
}
