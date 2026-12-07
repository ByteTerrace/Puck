using Puck.Transpiler.Ast;
using Puck.Transpiler.Formatting;
using Puck.Transpiler.Parsing;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>What the syntax tree carries for the printer: the comments, the blank lines, and the line breaks the
/// author chose. A tree that dropped any of them could not print a source back as it was written.</summary>
public class PrinterTriviaTests {
    // Each source below is already in the printer's own layout, so formatting it is the round trip: parse, print,
    // and compare against the bytes that went in.
    private static void RoundTrips(string source) {
        Assert.Equal(
            actual: PuckFormat.Format(source: source),
            expected: source
        );
    }

    [Fact]
    public void ACommentKeepsItsPlaceWhereverItWasWritten() {
        RoundTrips(source: """
            // A header above the schema.
            schema: "puck.world.definition.v1"
            // Above the first statement.
            host {
              // Above a property.
              authority: "test.host" // Beside a property.
              /* A block comment inside the body. */
              presentation: windowed
              // Above the closing brace.
            }
            // At the end of the file.

            """);
    }
    [Fact]
    public void ABlankLineTheAuthorLeftIsStillThere() {
        RoundTrips(source: """
            host {
              authority: "test.host"

              presentation: windowed
            }

            views {
              count: 1
            }

            """);
    }
    [Fact]
    public void ARunOfBlankLinesKeepsItsLength() {
        const string Source = "host {\n  a: 1\n\n\n\n  b: 2\n}\n";

        Assert.Equal(
            actual: PuckFormat.Format(source: Source),
            expected: Source
        );
    }
    [Fact]
    public void AnArrayWrittenOnOneLineStaysOnOneLine() {
        RoundTrips(source: """
            placement "seat" {
              position [0, 1, 2]
            }

            """);
    }
    [Fact]
    public void AnArrayWrittenOverSeveralLinesKeepsThem() {
        RoundTrips(source: """
            tile {
              pixels [
                "33000000"
                "33000000"
              ]
            }

            """);
    }
    [Fact]
    public void NumbersWrittenOneToALineFillTheirLines() {
        Assert.Equal(
            actual: PuckFormat.Format(source: "palette {\n  colors [\n    6209\n    32767\n  ]\n}\n"),
            expected: "palette {\n  colors [6209, 32767]\n}\n"
        );

        var run = $"map [\n{string.Concat(values: Enumerable.Repeat(count: 100, element: "  0\n"))}]\n";
        var filled = PuckFormat.Format(source: run);

        Assert.True(condition: (filled.Split(separator: '\n').Length < 10), userMessage: filled);
        Assert.Equal(actual: PuckFormat.Format(source: filled), expected: filled);
    }
    [Fact]
    public void ACommentInsideAnArrayKeepsItsElement() {
        RoundTrips(source: """
            palette {
              colors [
                // The background entry.
                6209
                32767 // The brightest entry.
              ]
            }

            """);
    }
    [Theory]
    [InlineData("""
        function slope(i) = let a = (i + 1) in // Keep the sampled height.
        // Both endpoints contribute to the depth.
        let depth = a * 2 in
        // Read back the depth.
        depth

        """)]
    [InlineData("""
        let clamped = clamp(
          // Sample to clamp.
          1, // The current sample.
          // Inclusive lower bound.
          0,
          2 // Inclusive upper bound.
        )

        """)]
    [InlineData("""
        let samples = [
          // First sample.
          1, // Measured at the start.
          // Second sample.
          2 // Measured at the end.
        ]

        """)]
    [InlineData("""
        let point = {
          // Easting.
          x: 1 // Local coordinates.
          // Northing.
          y: 2
        }

        """)]
    [InlineData("""
        let extent = true ? // Pick the authored extent.
          // The selected arm.
          1 : // The fallback follows.
          // The inactive arm.
          2

        """)]
    [InlineData("""
        let total = (1 + // Start with the base.
          // The first increment.
          2 +
          /* The second increment. */
          3)

        """)]
    [InlineData("""
        let total = ((1) +
          // The increment.
          (2))

        """)]
    [InlineData("""
        function slope(i) =
        // The first binding.
        let a = i + 1 in a

        """)]
    [InlineData("""
        let value = [1][
          // Read the first element.
          0 // The array is zero-based.
        ]

        """)]
    [InlineData("""
        let extent = false ? 1 :
          // The second condition.
          true ? 2 :
          // The final arm.
          3

        """)]
    [InlineData("""
        let values = [
          for i in
          // The input samples.
          [1, 2] {
            i * 2
          }
        ]

        """)]
    [InlineData("""
        let values = [
          for (
            // The value to double.
            item
          // The binder is ready.
          ) in [1, 2] {
            item * 2
          }
        ]

        """)]
    [InlineData("""
        let values = [
          for (item,
            // The index within the sequence.
            index) in [1, 2] {
            item + index
          }
        ]

        """)]
    [InlineData("""
        let value = (
          // The grouped value.
          1 + 2
        // The group ends here.
        )

        """)]
    public void AnExpressionCommentKeepsItsPart(string expected) {
        var source = expected.Replace("\n  ", "\n       ", StringComparison.Ordinal);
        Assert.Equal(expected, PuckFormat.Format(source));
        RoundTrips(expected);
    }
    [Fact]
    public void ExpressionSpellingForLoweringIgnoresComments() {
        const string Source = "let value = let a = 1 in // Use the bound value.\na +\n// The offset.\n2\n";
        var declaration = Assert.IsType<LetNode>(Assert.Single(PuckParser.ParseDocument(Source).Statements));

        Assert.Equal("let a = 1 in a + 2", PuckPrinter.PrintExpression(declaration.Value));
    }
    [Fact]
    public void AnArrayKeepsTheRowsItsAuthorWrote() {
        RoundTrips(source: """
            // Cell ordinal = row * 3 + file.
            let opening = [
              0, 0, 0
              0, 2, 0
              0, 0, 0
            ]

            """);
    }
    // A base is the author's, not the reader's: an address written in hexadecimal is unreadable as a decimal.
    [Fact]
    public void AHexadecimalLiteralKeepsItsBase() {
        RoundTrips(source: """
            let busAx = 0xC200
            let busAy = -0x01

            """);
    }
    [MemberData(nameof(GetShippedWorldSources))]
    [Theory]
    public void AShippedSourceRoundTripsByteIdentical(string relativePath) {
        var source = File.ReadAllText(path: Path.Combine(
            path1: ShippedWorlds.FindDirectory(),
            path2: relativePath
        ));

        Assert.Equal(
            actual: PuckFormat.Format(source: source),
            expected: source
        );
    }
    public static TheoryData<string> GetShippedWorldSources() => ShippedWorlds.Sources();
}
