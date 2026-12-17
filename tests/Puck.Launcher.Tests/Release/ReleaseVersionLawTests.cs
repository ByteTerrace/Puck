using Puck.Launcher.Release;
using Xunit;

namespace Puck.Launcher.Tests.Release;

/// <summary>Releases order as semantic versioning does, so an install on a prerelease is offered the next one, and a name
/// that has no order is refused before anything is signed or installed.</summary>
public sealed class ReleaseVersionLawTests {
    [Fact]
    public void AListInReleaseOrderIsInVersionOrder() {
        string[] released = ["0.9.0", "0.10.0", "1.0.0-alpha.2", "1.0.0-alpha.11", "1.0.0-beta.9", "1.0.0-beta.10", "1.0.0-rc.1", "1.0.0", "1.0.1", "1.2.0", "1.10.0", "2.0.0"];

        for (var index = 1; (index < released.Length); index++) {
            Assert.True(condition: ReleaseVersion.IsStrictlyGreaterThan(left: released[index], right: released[(index - 1)]), userMessage: $"{released[index]} follows {released[(index - 1)]}");
            Assert.False(condition: ReleaseVersion.IsStrictlyGreaterThan(left: released[(index - 1)], right: released[index]));
        }
    }
    [Fact]
    public void BuildMetadataCarriesNoPrecedence() => Assert.Equal(actual: ReleaseVersion.TryCompare(left: "1.0.0+hotfix", right: "1.0.0"), expected: 0);
    [InlineData("canary")]
    [InlineData("v1.0.0")]
    [InlineData("1.0.0-")]
    [Theory]
    public void ANameWithNoOrderNeitherComparesNorShips(string name) {
        Assert.Null(@object: ReleaseVersion.TryCompare(left: name, right: "1.0.0"));
        Assert.False(condition: ReleaseVersion.IsStrictlyGreaterThan(left: name, right: "0.0.1"));
        Assert.Contains(collection: ReleaseCanonicalizer.Validate(document: Manifest(minimumSupported: null, version: name)), filter: static error => (error.Path == "version"));
        Assert.Contains(collection: ReleaseCanonicalizer.Validate(document: Manifest(minimumSupported: name, version: "1.0.0")), filter: static error => (error.Path == "minimumSupported"));
    }

    private static ReleaseManifest Manifest(string version, string? minimumSupported) => new(App: "puck.world", Channel: "player", MinimumSupported: minimumSupported, Notes: null,
        Payloads: [new ReleasePayload(Files: [new ReleasePayloadFile(Executable: false, Hash: $"sha256/{new string(c: 'a', count: 64)}", Path: "file", Size: 1)], Rid: "win-x64")],
        Revoked: null, Rollout: new ReleaseRollout(Percent: 100), Schema: ReleaseManifest.CurrentSchema, Signature: null, StateGeneration: 0, Version: version);
}
