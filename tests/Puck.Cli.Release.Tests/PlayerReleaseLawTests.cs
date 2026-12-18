using System.Net;
using System.Text.Json.Nodes;
using Puck.Cli.Channel;
using Puck.Launcher.Release;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Release.Tests;

/// <summary>A player release is every platform at once, from one state of the sources, with the same worlds; a release that is
/// not is refused where it is written and again where it is signed.</summary>
public sealed class PlayerReleaseLawTests : IDisposable {
    private readonly TemporaryDirectory m_directory = new(prefix: "puck-player-release-");

    private string Tree => m_directory.PathOf(name: "tree");

    public void Dispose() => m_directory.Dispose();

    private (string Rid, string Input) Build(string rid, string sources = "abc", string world = "a hill", bool complete = true, string? runtime = null, bool launcher = true) {
        var folder = Directory.CreateDirectory(path: m_directory.PathOf(name: $"{rid}-{Guid.NewGuid():N}")).FullName;

        void Write(string path, string text) {
            var full = Path.Combine(path1: folder, path2: path);

            Directory.CreateDirectory(path: Path.GetDirectoryName(path: full)!);
            File.WriteAllText(contents: text, path: full);
        }

        Write(path: "worlds/official/official.world.json", text: world);
        Write(path: $"engine-{rid}.dll", text: rid);
        if (launcher) {
            Write(path: PlayerRelease.LauncherFile(name: "Puck.Launcher.Setup", rid: rid), text: $"setup {rid}");
            Write(path: PlayerRelease.LauncherFile(name: "Puck.Launcher.Stub", rid: rid), text: $"stub {rid}");
        }
        Write(path: PlayerBuildLayout.RecordName, text: new JsonObject { ["schema"] = "puck.player-build.v1", ["complete"] = complete, ["runtime"] = (runtime ?? rid), ["sources"] = sources }.ToJsonString());
        return (rid, folder);
    }
    private static ReleaseManifest Manifest(string channel) => new(App: ChannelReleaseCommand.App, Channel: channel, MinimumSupported: null, Notes: null, Payloads: [], Revoked: null, Rollout: new ReleaseRollout(Percent: 100),
        Schema: ReleaseManifest.CurrentSchema, Signature: null, StateGeneration: 0, Version: "1.0.0");
    // Written as any publisher could write it, without this repository's command, so the refusal is the rule's and not the
    // command's.
    private string? Refusal(params (string Rid, string Input)[] builds) => PlayerRelease.Refuse(manifest: new DirectoryReleaseSource(root: Tree).Publish(inputs: builds, manifest: Manifest(channel: "test"), pack: true), tree: Tree);

    [Fact]
    public void BothPlatformsOfTheSameSourcesAreOneRelease() => Assert.Null(@object: Refusal(Build(rid: "win-x64"), Build(rid: "linux-x64")));
    [Fact]
    public void AReleaseWithoutOneOfItsPlatformsIsRefused() {
        Assert.Contains(actualString: Refusal(Build(rid: "win-x64")), expectedSubstring: "it lacks linux-x64");
        Assert.Contains(actualString: Refusal(Build(rid: "linux-x64")), expectedSubstring: "it lacks win-x64");
    }
    [Fact]
    public void MissingRecordsOrTwoUnknownSourcesCannotEstablishOneRelease() {
        Assert.Contains(actualString: Refusal(Build(rid: "win-x64", sources: ""), Build(rid: "linux-x64", sources: "")), expectedSubstring: "sources");
        var windows = Build(rid: "win-x64");

        File.Delete(path: Path.Combine(path1: windows.Input, path2: PlayerBuildLayout.RecordName));
        Assert.Contains(actualString: Refusal(windows), expectedSubstring: "player.json");
    }
    [Fact]
    public void ARefusedPublishLeavesThePreviousReleaseInPlace() {
        var previous = Path.Combine(path1: Tree, path2: "test", path3: ChannelSubscription.ManifestFileName);

        Assert.Null(@object: Refusal(Build(rid: "win-x64"), Build(rid: "linux-x64")));
        var bytes = File.ReadAllBytes(path: previous);

        Assert.Equal(expected: CliExit.Failed, actual: ChannelPublishCommand.Publish(inputs: [Build(complete: false, rid: "win-x64")], manifest: Manifest(channel: "test"), outputRoot: Tree, verb: "channel publish"));
        Assert.Equal(expected: bytes, actual: File.ReadAllBytes(path: previous));
    }
    [Fact]
    public void PlatformsOfDifferentSourcesAreRefused() {
        Assert.Contains(actualString: Refusal(Build(rid: "win-x64"), Build(rid: "linux-x64", sources: "abc+edited")), expectedSubstring: "built from different sources");
        Assert.Contains(actualString: Refusal(Build(rid: "win-x64"), Build(rid: "linux-x64", world: "another hill")), expectedSubstring: "ship different worlds");
        Assert.Contains(actualString: Refusal(Build(rid: "win-x64"), Build(rid: "linux-x64", runtime: "win-x64")), expectedSubstring: "holds a build for win-x64");
        Assert.Contains(actualString: Refusal(Build(rid: "win-x64"), Build(complete: false, rid: "linux-x64")), expectedSubstring: "is not complete");
        Assert.Contains(actualString: Refusal(Build(rid: "win-x64"), Build(launcher: false, rid: "linux-x64")), expectedSubstring: "carries no launcher/");
    }
    [Fact]
    public async Task TheSignatureRefusesWhatThePublisherLetThrough() {
        var key = m_directory.PathOf(name: "test.pk8");
        var host = ReleaseChannelHost.Open(directory: Tree, keyFile: key, name: null);

        async Task<int> Push(string channel, params (string Rid, string Input)[] builds) {
            _ = new DirectoryReleaseSource(root: Tree).Publish(inputs: builds, manifest: Manifest(channel: channel), pack: true);
            return await ChannelCommand.PushAsync(cancellationToken: TestContext.Current.CancellationToken, channel: channel, host: host, sequence: 1, tree: Tree, validity: ReleaseSigner.DefaultValidity);
        }

        Assert.Equal(actual: await Push("test", Build(rid: "win-x64")), expected: CliExit.Refused);
        // The official channel's name is refused before any key is so much as created.
        Assert.Equal(actual: await Push("player", Build(rid: "win-x64"), Build(rid: "linux-x64")), expected: CliExit.Refused);
        var other = Directory.CreateDirectory(path: Path.Combine(path1: Tree, path2: "other"));

        File.Copy(sourceFileName: Path.Combine(path1: Tree, path2: "player", path3: ChannelSubscription.ManifestFileName), destFileName: Path.Combine(path1: other.FullName, path2: ChannelSubscription.ManifestFileName));
        Assert.Equal(actual: await ChannelCommand.PushAsync(cancellationToken: TestContext.Current.CancellationToken, channel: "other", host: host, sequence: 1, tree: Tree, validity: ReleaseSigner.DefaultValidity), expected: CliExit.Refused);
        Assert.False(condition: File.Exists(path: key));
        Assert.Equal(actual: await Push("test", Build(rid: "win-x64"), Build(rid: "linux-x64")), expected: CliExit.Success);
        Assert.True(condition: File.Exists(path: key));
    }
    [Fact]
    public async Task ReadingAKeyThatDoesNotExistCreatesNone() {
        var key = m_directory.PathOf(name: "absent.pk8");

        _ = await Assert.ThrowsAsync<InvalidOperationException>(testCode: () => ReleaseChannelHost.Open(directory: Tree, keyFile: key, name: null).LoadSigningKeyAsync(cancellationToken: TestContext.Current.CancellationToken, create: false));
        Assert.False(condition: File.Exists(path: key));
    }
    // Serving beyond this machine is something a person asks for.
    [Fact]
    public void AServerStandsOnThisMachineAloneUntilItIsAskedForMore() {
        Assert.Equal(actual: ChannelServeCommand.Addresses(lan: false), expected: [IPAddress.Loopback]);
        Assert.DoesNotContain(collection: ChannelServeCommand.Addresses(lan: true), expected: IPAddress.Any);
    }
    [Fact]
    public void ADownloadInstallsItsOwnChannelWithNothingToType() {
        var manifest = new DirectoryReleaseSource(root: Tree).Publish(inputs: [Build(rid: "win-x64"), Build(rid: "linux-x64")], manifest: Manifest(channel: "test"), pack: true);
        var anchor = new ReleaseTrustAnchor(Algorithm: "ecdsa-p256-sha256", Domain: new string(c: 'f', count: 64), PublicKeySubjectPublicKeyInfoBase64: "AA==");
        var test = new ChannelDownloads(Address: "http://192.0.2.1:61102", Anchor: anchor, Manifest: manifest);
        var script = test.Write(name: ChannelDownloads.Shell)!.Value.Text;
        var page = test.Write(name: ChannelDownloads.Page)!.Value.Text;

        Assert.Contains(actualString: script, expectedSubstring: $"http://192.0.2.1:61102 --channel test --trust {anchor.Domain} --test");
        // Each platform's one file is its installer program, which carries the channel at its end: a desktop entry needs the
        // right to run, which KDE never offers to grant one, so a Steam Deck could not open it.
        Assert.Contains(actualString: page, expectedSubstring: $"href=\"{ChannelDownloads.Windows}\"");
        Assert.Contains(actualString: page, expectedSubstring: $"href=\"{ChannelDownloads.Linux}\"");
        Assert.DoesNotContain(actualString: page, expectedSubstring: ".desktop");
        Assert.Equal(expected: ["linux-x64", "win-x64"], actual: new[] { ChannelDownloads.Linux, ChannelDownloads.Windows }.Select(selector: static name => ChannelDownloads.RuntimeOf(name: name)!).Order(comparer: StringComparer.Ordinal));
        Assert.All(collection: ((string[])["win-x64", "linux-x64"]), action: rid => Assert.NotNull(@object: test.Installer(rid: rid)));
        Assert.NotEmpty(collection: test.InstallerTrailer());

        // The official downloads name no address, no key and no test: the installer knows them.
        var official = new ChannelDownloads(Address: OfficialRelease.Current.Source, Anchor: OfficialRelease.Current.TrustAnchor, Manifest: (manifest with { Channel = OfficialRelease.Current.Channel }));

        Assert.Contains(actualString: official.Write(name: ChannelDownloads.Shell)!.Value.Text, expectedSubstring: "\n\"$setup\" \"$@\"\n");
        Assert.Empty(collection: official.InstallerTrailer());
        Assert.DoesNotContain(actualString: official.Write(name: ChannelDownloads.Page)!.Value.Text, expectedSubstring: "not an official release");
    }
}
