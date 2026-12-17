using Xunit;

namespace Puck.Cli.Core.Tests;

/// <summary>Every version the dependency verbs compare orders as its ecosystem orders it, and keeps the spelling the file
/// it is written back into uses.</summary>
public sealed class DependencyVersionsLawTests {
    [InlineData("1.0.0-beta.9", "1.0.0-beta.10")]
    [InlineData("v6.1.0", "v7.0.1")]
    [InlineData("10.0.28000.9", "10.0.28000.87")]
    [InlineData("11.0.100-rc.2.26504.105", "11.0.100")]
    [InlineData("3", "3.1")]
    [Theory]
    public void TheLaterVersionIsHigher(string earlier, string later) => Assert.True(condition: (DependencyVersions.Parse(text: earlier).CompareTo(other: DependencyVersions.Parse(text: later)) < 0));
    [Fact]
    public void AVersionKeepsItsSpellingWithoutTheTagPrefixAndBuildMetadata() {
        Assert.Equal(actual: DependencyVersions.Parse(text: "v7.0").OriginalVersion, expected: "7.0");
        Assert.Equal(actual: DependencyVersions.Parse(text: "1.2.3+sha").OriginalVersion, expected: "1.2.3");
    }
    [Fact]
    public void TheHighestStableVersionSkipsPrereleasesAndNames() =>
        Assert.Equal(actual: DependencyVersions.HighestStable(spellings: ["1.9.0", "latest", "2.0.0-preview.1", "1.10.0"])?.OriginalVersion, expected: "1.10.0");
    [InlineData("https://example.invalid/a.tgz")]
    [InlineData("[11.*, )")]
    [InlineData("")]
    [InlineData(null)]
    [Theory]
    public void ASpecThatIsNoVersionIsNotOne(string? text) => Assert.False(condition: DependencyVersions.TryParse(text: text, version: out _));
}
