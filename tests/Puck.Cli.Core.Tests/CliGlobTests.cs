using Xunit;

namespace Puck.Cli.Core.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="CliGlob"/> matches zero or more directories for <c>**/</c> and honors
/// case-sensitivity options.</summary>
public sealed class CliGlobTests {
    [Fact]
    public void DoubleStarSlashMatchesZeroOneAndManyDirectories() {
        var glob = new CliGlob(glob: "src/**/*.cs");

        Assert.True(condition: glob.IsMatch(value: "src/Foo.cs"));
        Assert.True(condition: glob.IsMatch(value: "src/A/Foo.cs"));
        Assert.True(condition: glob.IsMatch(value: "src/A/B/C/Foo.cs"));
        Assert.False(condition: glob.IsMatch(value: "tests/Foo.cs"));

        var leading = new CliGlob(glob: "**/*.cs");

        Assert.True(condition: leading.IsMatch(value: "Foo.cs"));
        Assert.True(condition: leading.IsMatch(value: "a/b/Foo.cs"));
    }
    [Fact]
    public void IgnoreCaseMatchesCaseInsensitively() {
        var sensitive = new CliGlob(glob: "src/**/*.cs");
        var insensitive = new CliGlob(glob: "src/**/*.cs", ignoreCase: true);

        Assert.False(condition: sensitive.IsMatch(value: "SRC/Sub/File.CS"));
        Assert.True(condition: insensitive.IsMatch(value: "SRC/Sub/File.CS"));
    }
}
