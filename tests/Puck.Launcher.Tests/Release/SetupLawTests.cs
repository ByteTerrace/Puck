using System.IO.Compression;
using System.Security.Cryptography;
using Puck.Confinement;
using Puck.Launcher.Release;
using Puck.Launcher.Setup;
using Xunit;

namespace Puck.Launcher.Tests.Release;

/// <summary>The installer trusts the key it carries or the key a person names, and nobody else's; what it makes it takes away
/// again, and what is the person's own it leaves.</summary>
public sealed class SetupLawTests : IDisposable {
    private readonly TempStagingRoot m_root = new();
    private readonly ReleaseTrustAnchor m_test = ReleaseSigner.AnchorOf(root: ECDsa.Create(curve: ECCurve.NamedCurves.nistP256));

    private static OfficialRelease Confirmed => (OfficialRelease.Current with { Confirmed = "a law" });
    private string Install => Path.Combine(path1: m_root.RootPath, path2: "install");
    private string Tree => Path.Combine(path1: m_root.RootPath, path2: "tree");

    public void Dispose() => m_root.Dispose();

    private static Task<(ChannelSubscription? Subscription, string? Refusal)> Subscribe(OfficialRelease official, params string[] arguments) =>
        SetupTrust.SubscribeAsync(arguments: SetupArguments.Parse(args: arguments), cancellationToken: TestContext.Current.CancellationToken, official: official);
    private void PublishKey(string channel, ReleaseTrustAnchor anchor) {
        Directory.CreateDirectory(path: Path.Combine(path1: Tree, path2: channel));
        File.WriteAllBytes(bytes: ChannelSubscription.SerializeAnchor(anchor: anchor), path: Path.Combine(path1: Tree, path2: channel, path3: ChannelSubscription.TrustFileName));
    }

    [Fact]
    public async Task AnInstallThatNamesNothingTrustsTheKeyTheInstallerCarriesAndAsksNobody() {
        var (subscription, refusal) = await Subscribe(official: Confirmed);

        Assert.Null(@object: refusal);
        Assert.Equal(actual: subscription, expected: new ChannelSubscription(Channel: "player", Source: "https://puck.byteterrace.com/official/releases", TrustAnchor: OfficialRelease.Current.TrustAnchor));
    }
    // Everything an install writes is under its data folder: an install with --data baked its meshes into the shared Puck
    // folder once, where nothing of its own should go. Its versions share the store, and none of another install's.
    [Fact]
    public void AnInstallsBakesGoIntoItsOwnDataFolder() {
        var data = Path.Combine(path1: m_root.RootPath, path2: "data");
        var configured = SetupInstall.Configure(channel: "test", data: data, installRoot: Install, start: SetupArguments.DefaultStart);
        var version = Directory.CreateDirectory(path: Path.Combine(path1: Install, path2: "versions", path3: "1.0.0")).FullName;

        File.WriteAllText(contents: """{"complete":true}""", path: Path.Combine(path1: version, path2: PlayerBuildLayout.RecordName));
        var (writable, package) = PlayerBuildLayout.MeshDirectories(cacheRoot: Path.Combine(path1: version, path2: PlayerBuildLayout.CacheDirectoryName), installCaches: configured.CachesDirectory, userMeshes: Path.Combine(path1: m_root.RootPath, path2: "shared"));

        Assert.Equal(expected: Path.Combine(path1: data, path2: "caches", path3: "test"), actual: configured.CachesDirectory);
        Assert.Equal(expected: Path.Combine(path1: data, path2: "caches", path3: "test", path4: PlayerBuildLayout.MeshesDirectoryName), actual: writable);
        Assert.Equal(expected: Path.Combine(path1: version, path2: PlayerBuildLayout.CacheDirectoryName, path3: PlayerBuildLayout.MeshesDirectoryName), actual: package);
    }
    // A person who opened the installer plays when it is done; a script that told it where, or to start nothing, does not.
    [InlineData(true)]
    [InlineData(false, "--to", "elsewhere")]
    [InlineData(false, "--data", "elsewhere")]
    [InlineData(false, "--no-shortcuts")]
    [InlineData(false, "--no-start")]
    [Theory]
    public void OnlyAPersonsInstallStartsTheGame(bool plays, params string[] arguments) {
        Assert.Equal(expected: plays, actual: SetupArguments.Parse(args: arguments).Plays);
        Assert.Contains(actualString: SetupArguments.Usage, expectedSubstring: "--no-start");
    }
    [Fact]
    public async Task AnUnconfirmedOfficialKeyInstallsNothing() =>
        Assert.Contains(actualString: (await Subscribe(official: (OfficialRelease.Current with { Confirmed = null }))).Refusal, expectedSubstring: "before anybody confirmed the official root key");
    [Fact]
    public async Task TheOfficialReleaseIsReadOverHttpsAlone() =>
        Assert.Contains(actualString: (await Subscribe(official: (Confirmed with { Source = "http://puck.byteterrace.com/official/releases" }))).Refusal, expectedSubstring: "only read over https");
    [Fact]
    public async Task AnOfficialMirrorCannotBecomeATestChannelOrConfirmItsOwnKey() {
        const string Mirror = "https://mirror.invalid";
        var pin = Confirmed.TrustAnchor.Domain;

        PublishKey(anchor: Confirmed.TrustAnchor, channel: "player");
        Assert.Contains(actualString: (await Subscribe(Confirmed, Tree, "--trust", pin, "--test")).Refusal, expectedSubstring: "not a test channel");
        Assert.Contains(actualString: (await Subscribe(Confirmed, Tree, "--trust", pin)).Refusal, expectedSubstring: "only read over https");
        Assert.Contains(actualString: (await Subscribe(Confirmed, "http://mirror.invalid", "--trust", pin)).Refusal, expectedSubstring: "only read over https");
        Assert.Contains(actualString: (await Subscribe(Confirmed with { Confirmed = null }, Mirror, "--trust", pin)).Refusal, expectedSubstring: "before anybody confirmed");
        Assert.Equal(expected: new ChannelSubscription(Channel: "player", Source: Mirror, TrustAnchor: Confirmed.TrustAnchor),
            actual: (await Subscribe(Confirmed, Mirror, "--trust", pin)).Subscription);
    }
    // A served key proves nothing: every other channel is trusted for the fingerprint the person names.
    [Fact]
    public async Task AnotherChannelIsTrustedOnlyForTheKeyThePersonNames() {
        PublishKey(anchor: m_test, channel: "test");
        Assert.Contains(actualString: (await Subscribe(Confirmed, Tree, "--channel", "test")).Refusal, expectedSubstring: "--trust");
        Assert.Contains(actualString: (await Subscribe(Confirmed, Tree, "--channel", "test", "--trust", new string(c: '0', count: 64))).Refusal, expectedSubstring: "nothing was installed");
        Assert.Equal(actual: (await Subscribe(Confirmed, Tree, "--channel", "test", "--trust", m_test.Domain)).Subscription?.TrustAnchor, expected: m_test);
    }
    [Fact]
    public async Task PlainHttpIsATestChannelsException() {
        Assert.Contains(actualString: (await Subscribe(Confirmed, "http://192.0.2.1:61102", "--channel", "test", "--trust", m_test.Domain)).Refusal, expectedSubstring: "--test");
        new ChannelSubscription(Channel: "test", Source: "http://192.0.2.1:61102", TrustAnchor: m_test).Write(installRoot: Install);
        Assert.False(condition: ChannelSubscription.TryLoad(error: out var error, installRoot: Install, subscription: out _));
        Assert.Contains(actualString: error, expectedSubstring: "without https");
        new ChannelSubscription(Channel: "test", Source: "http://192.0.2.1:61102", Test: true, TrustAnchor: m_test).Write(installRoot: Install);
        Assert.True(condition: ChannelSubscription.TryLoad(error: out _, installRoot: Install, subscription: out _));
    }
    [Fact]
    public async Task NoOtherKeyCarriesTheOfficialChannelsName() {
        PublishKey(anchor: m_test, channel: "player");
        Assert.Contains(actualString: (await Subscribe(Confirmed, Tree, "--channel", "Player", "--trust", m_test.Domain, "--test")).Refusal, expectedSubstring: "official channel's name");
        Assert.Contains(actualString: Confirmed.RefuseToPublish(channel: "player", rootKey: m_test.Domain), expectedSubstring: "only the official root key");
        Assert.Null(@object: Confirmed.RefuseToPublish(channel: "player", rootKey: OfficialRelease.Current.TrustAnchor.Domain));
        Assert.Contains(actualString: (Confirmed with { Confirmed = null }).RefuseToPublish(channel: "player", rootKey: OfficialRelease.Current.TrustAnchor.Domain), expectedSubstring: "nobody has confirmed");
        Assert.Null(@object: (Confirmed with { Confirmed = null }).RefuseToPublish(channel: "test", rootKey: m_test.Domain));
    }
    [Fact]
    public void TheOfficialFingerprintIsTheOneOfTheKeyBesideIt() {
        using var key = ECDsa.Create();

        key.ImportSubjectPublicKeyInfo(bytesRead: out _, source: Convert.FromBase64String(s: OfficialRelease.Current.TrustAnchor.PublicKeySubjectPublicKeyInfoBase64));
        Assert.Equal(actual: Convert.ToHexStringLower(inArray: SHA256.HashData(source: key.ExportSubjectPublicKeyInfo())), expected: OfficialRelease.Current.TrustAnchor.Domain);
    }
    // One downloaded file, opened without a word, installs from where it came; what stands after a program's end changes
    // nothing about the program, and a file that carries nothing installs the official release.
    [Fact]
    public void AnInstallerFileCarriesItsChannel() {
        var channel = new SetupChannel(Address: "http://192.0.2.1:61102", Channel: "test", Test: true, Trust: m_test.Domain);
        var file = Path.Combine(path1: Directory.CreateDirectory(path: m_root.RootPath).FullName, path2: "Install-Puck.exe");

        File.WriteAllBytes(bytes: [1, 2, 3], path: file);
        Assert.Null(@object: SetupChannel.Read(path: file));
        File.WriteAllBytes(bytes: [1, 2, 3, .. channel.ToTrailer()], path: file);
        Assert.Equal(actual: SetupChannel.Read(path: file), expected: channel);

        var opened = SetupArguments.Parse(args: [], own: channel);

        Assert.Equal(actual: (opened.Source, opened.Channel, opened.Trust, opened.Test), expected: (channel.Address, "test", m_test.Domain, true));
        Assert.EndsWith(actualString: opened.InstallRoot, expectedEndString: "player-test");
        // What the person types wins over what the file carries.
        Assert.Null(@object: SetupArguments.Parse(args: ["https://example.invalid/releases"], own: channel).Trust);
    }
    [Fact]
    public void UninstallingTakesTheInstallAndLeavesTheSaves() {
        var saves = Path.Combine(path1: m_root.RootPath, path2: "saves");

        _ = InstallSeed.Install(installRoot: Install, version: "1.0.0");
        new ChannelSubscription(Channel: "test", Source: "http://192.0.2.1:61102", Test: true, TrustAnchor: m_test).Write(installRoot: Install);
        Directory.CreateDirectory(path: saves);
        File.WriteAllText(contents: "level 7", path: Path.Combine(path1: saves, path2: "one.json"));
        using (var root = ConfinedDirectory.OpenAnchor(create: false, path: Install)!) {
            using var running = Puck.Launcher.Stub.StubInstall.HoldVersion(root: root, version: "1.0.0");

            Assert.Contains(actualString: SetupInstall.Remove(installRoot: Install), expectedSubstring: "still running");
        }
        Assert.True(condition: Directory.Exists(path: Path.Combine(path1: Install, path2: "versions", path3: "1.0.0")));
        Assert.Null(@object: SetupInstall.Remove(installRoot: Install));
        Assert.False(condition: Directory.Exists(path: Install));
        Assert.Equal(actual: File.ReadAllText(path: Path.Combine(path1: saves, path2: "one.json")), expected: "level 7");
        Assert.Contains(actualString: SetupInstall.Remove(installRoot: saves), expectedSubstring: "holds no Puck install");
    }
    [Fact]
    public void AReportHoldsTheLogsAndTheInstallAndNoSaves() {
        var logs = Path.Combine(path1: m_root.RootPath, path2: "logs");
        var output = Path.Combine(path1: m_root.RootPath, path2: "report.zip");

        _ = InstallSeed.Install(installRoot: Install, version: "1.0.0");
        using var running = RunLog.Open(directory: logs, name: "play");

        running.Write(line: "still going");
        Assert.Equal(actual: SetupReport.Write(installRoot: Install, logs: logs, output: output), expected: (output, 1));
        using var archive = ZipFile.OpenRead(archiveFileName: output);

        Assert.Equal(actual: archive.Entries.Select(selector: static entry => entry.FullName).Order(comparer: StringComparer.Ordinal), expected: ["install/release-policy.json", $"logs/{Path.GetFileName(path: running.Path)}"]);
        using var reader = new StreamReader(stream: archive.GetEntry(entryName: $"logs/{Path.GetFileName(path: running.Path)}")!.Open());

        Assert.Contains(actualString: reader.ReadToEnd(), expectedSubstring: "still going");
    }
    // Steam's own list, as its readers describe it: an entry's number stands before its name.
    [Fact]
    public void SteamsListGivesTheNumberItsArtworkIsNamedBy() {
        byte[] list = [0, .. "shortcuts\0"u8, 0, .. "0\0"u8, 2, .. "appid\0"u8, 1, 0, 0, 0x80, 1, .. "appname\0Other\0"u8, 1, .. "Exe\0\"/usr/bin/other\"\0"u8, 0, .. "tags\0"u8, 8, 8,
            0, .. "1\0"u8, 2, .. "appid\0"u8, 0x78, 0x56, 0x34, 0xF2, 1, .. "AppName\0Puck\0"u8, 1, .. "Exe\0\"/home/deck/x\"\0"u8, 0, .. "tags\0"u8, 8, 8, 8, 8];

        Assert.Equal(actual: SetupSteam.IdsOf(list: list, name: "Puck"), expected: [0xF2345678u]);
        Assert.Empty(collection: SetupSteam.IdsOf(list: list, name: "Puck (test, a test)"));
    }
    [Fact]
    public void TheDesktopEntryStartsTheStubWithNoArguments() {
        var lines = SetupShortcuts.DesktopEntry(installRoot: "/home/a b/Puck", name: "Puck").Split(separator: '\n');

        Assert.Contains(collection: lines, filter: static line => (line.StartsWith(comparisonType: StringComparison.Ordinal, value: "Exec=\"") && line.EndsWith(comparisonType: StringComparison.Ordinal, value: $"{InstallLayout.ExecutableFileName(name: "Puck.Launcher.Stub")}\"")));
        Assert.Contains(collection: lines, expected: "Terminal=false");
    }
    // A player's saves never share a folder with a developer's or another channel's.
    [Fact]
    public void EveryChannelKeepsItsOwnSavesBesideALocalBuilds() {
        string[] folders = [Puck.Abstractions.PuckUserDirectory.Resolve(name: "world"), PlayerBuildLayout.SavesDirectory(channel: "player"), PlayerBuildLayout.SavesDirectory(channel: "Test"), PlayerBuildLayout.SavesDirectory(channel: "unpacked")];

        Assert.Equal(actual: folders.Distinct(comparer: StringComparer.OrdinalIgnoreCase).Count(), expected: folders.Length);
        Assert.All(action: folder => Assert.DoesNotContain(collection: folders, filter: other => ((other != folder) && other.StartsWith(comparisonType: StringComparison.OrdinalIgnoreCase, value: (folder + Path.DirectorySeparatorChar)))), collection: folders);
        // An install keeps the folders it was laid with, wherever a later run would put them.
        Directory.CreateDirectory(path: Install);
        File.WriteAllBytes(bytes: new StubConfiguration(AppExecutableFileName: "x", LogsDirectory: "there", SavesDirectory: "here").Serialize(), path: Path.Combine(path1: Install, path2: InstallLayout.StubConfigFileName));
        Assert.Equal(actual: SetupInstall.Configure(channel: "player", data: "elsewhere", installRoot: Install, start: SetupArguments.DefaultStart).SavesDirectory, expected: "here");
        Assert.Null(@object: SetupInstall.Configure(channel: "server", data: null, installRoot: m_root.RootPath, start: "Puck.Cli").SavesDirectory);
    }
}
