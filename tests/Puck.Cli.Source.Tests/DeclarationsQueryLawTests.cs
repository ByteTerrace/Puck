using Puck.Testing;
using Xunit;

namespace Puck.Cli.Source.Tests;

/// <summary>
/// <c>puck declarations</c> takes its name and kind words as <c>puck references</c> takes them: <c>--name</c> is the
/// exact simple name unless <c>--contains</c> makes it a substring, <c>--ignore-case</c> drops case, and <c>--kind</c>
/// reads the one vocabulary (<c>type</c>, <c>member</c> and each kind), the record's kind column printing the same
/// words. A word it does not know, <c>namespace</c> included, is a usage error, never an empty answer.
/// </summary>
public sealed class DeclarationsQueryLawTests {
    private const string Source = """
        namespace Fixture;

        public interface IWidget { void Spin(); }
        public sealed class Widget : IWidget { public void Spin() { } public int Count { get; } }
        public sealed class WidgetFactory { public Widget Make() => new(); }
        """;

    private static (int Exit, string[] Lines) Run(TemporaryDirectory directory, params string[] options) {
        var (exit, output, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["declarations", directory.RootPath, .. options]));

        return (exit, output.Split(separator: '\n', options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)));
    }

    [Fact]
    public void NameAndKindMeanWhatReferencesMeans() {
        using var directory = new TemporaryDirectory(prefix: "puck-declarations-");

        directory.WriteText(name: "Widget.cs", text: Source);

        var exact = Run(directory: directory, "--name", "Widget");

        Assert.Equal(expected: 0, actual: exact.Exit);
        Assert.Equal(expected: ["class Fixture.Widget : IWidget"], actual: exact.Lines.Select(selector: static line => line[(line.IndexOf(value: " decl ", comparisonType: StringComparison.Ordinal) + 6)..]));

        var contained = Run(directory: directory, "--name", "widget", "--contains", "--ignore-case");

        Assert.Equal(expected: 3, actual: contained.Lines.Length);

        var interfaces = Run(directory: directory, "--kind", "interface");

        Assert.Single(collection: interfaces.Lines);
        Assert.Contains(expectedSubstring: " decl interface Fixture.IWidget", actualString: interfaces.Lines[0]);

        var members = Run(directory: directory, "--kind", "member", "--name", "Spin");

        Assert.Equal(expected: 2, actual: members.Lines.Length);
        Assert.All(collection: members.Lines, action: static line => Assert.Contains(expectedSubstring: " decl method ", actualString: line));
        Assert.Equal(expected: 1, actual: Run(directory: directory, "--name", "Widge").Exit);
        Assert.Equal(expected: 2, actual: Run(directory: directory, "--kind", "namespace").Exit);
        Assert.Equal(expected: 2, actual: Run(directory: directory, "--contains").Exit);
    }
}
