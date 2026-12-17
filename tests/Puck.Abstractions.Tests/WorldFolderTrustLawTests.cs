using Puck.Testing;

namespace Puck.Abstractions.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="WorldFolderTrust"/> is the one answer to what a world folder may do, and nothing
/// a folder holds can widen it. Sources build only in a checkout whose repository the engine came from or the person
/// enrolled, worktrees included; native extensions load only from beside the engine, its checkout and named folders; a
/// document's listener is a request; and no save lands inside an installed release.</summary>
public sealed class WorldFolderTrustLawTests {
    private static WorldFolderTrust Trust(TemporaryDirectory files, string engine) => new(
        engineDirectory: files.PathOf(name: engine),
        enrolments: files.PathOf(name: "user/checkouts"),
        ownWorlds: files.PathOf(name: "documents/Puck")
    );
    private static string Checkout(TemporaryDirectory files, string name) {
        _ = files.WriteText(name: $"{name}/Puck.slnx", text: "<Solution />");
        _ = files.WriteText(name: $"{name}/.git/HEAD", text: "ref: refs/heads/main\n");
        _ = Directory.CreateDirectory(path: files.PathOf(name: $"{name}/wasm"));
        return files.PathOf(name: name);
    }
    // A linked worktree as `git worktree add` leaves one: its .git file names the repository's record of it, and, unless the
    // folder only claims to be one, that record names the folder back.
    private static string Worktree(TemporaryDirectory files, string of, string name, bool recorded) {
        var record = $"{of}/.git/worktrees/{name}";

        _ = files.WriteText(name: $"{name}/Puck.slnx", text: "<Solution />");
        _ = files.WriteText(name: $"{name}/.git", text: $"gitdir: {PuckPaths.Slashed(path: files.PathOf(name: record))}\n");
        _ = files.WriteText(name: $"{record}/gitdir", text: $"{PuckPaths.Slashed(path: files.PathOf(name: (recorded ? $"{name}/.git" : "elsewhere/.git")))}\n");
        _ = Directory.CreateDirectory(path: files.PathOf(name: $"{name}/wasm"));
        return files.PathOf(name: name);
    }

    [Fact]
    public void AFolderNobodyEnrolledIsNeverBuiltWhateverItClaims() {
        using var files = new TemporaryDirectory(prefix: "puck-trust-");
        var own = Checkout(files: files, name: "own");
        var trust = Trust(engine: "own/src/Puck.World/bin", files: files);

        // A plain folder, a folder that is a checkout of its own, one whose .git file points at the person's repository
        // without being a worktree of it, and one inside the person's own checkout.
        _ = Directory.CreateDirectory(path: files.PathOf(name: "plain/wasm"));
        _ = Directory.CreateDirectory(path: files.PathOf(name: "own/worlds/downloaded/wasm"));
        foreach (var folder in new[] { files.PathOf(name: "plain"), Checkout(files: files, name: "stranger"), Worktree(files: files, name: "claimant", of: "own", recorded: false), files.PathOf(name: "own/worlds/downloaded") }) {
            Assert.False(condition: trust.MayBuild(refusal: out var refusal, sources: Path.Combine(path1: folder, path2: "wasm")), userMessage: folder);
            Assert.Contains(actualString: refusal, expectedSubstring: "run 'puck setup' in it");
        }
        Assert.True(condition: trust.MayBuild(refusal: out var none, sources: Path.Combine(path1: own, path2: "wasm")));
        Assert.Empty(collection: none);
    }
    [Fact]
    public void EveryWorktreeOfTheEnginesRepositoryIsEnrolledWithoutAsking() {
        using var files = new TemporaryDirectory(prefix: "puck-trust-");

        _ = Checkout(files: files, name: "own");
        var first = Worktree(files: files, name: "first", of: "own", recorded: true);

        // An engine built in one worktree, one built in the main checkout, and one published into the repository, as the CLI
        // is.
        foreach (var engine in new[] { "first/bin", "own/bin", "own/.git/puck-cli/key" }) {
            var trust = Trust(engine: engine, files: files);
            // Made after the engine started, as an agent's new worktree is.
            var later = Worktree(files: files, name: $"later-{engine.Replace(newChar: '-', oldChar: '/')}", of: "own", recorded: true);

            foreach (var checkout in new[] { first, files.PathOf(name: "own"), later }) {
                Assert.True(condition: trust.MayBuild(refusal: out var refusal, sources: Path.Combine(path1: checkout, path2: "wasm")), userMessage: $"{engine} {checkout}: {refusal}");
            }
        }
        Assert.False(condition: Directory.Exists(path: files.PathOf(name: "user")));
    }
    [Fact]
    public void AnEnrolledRepositoryIsTrustedByEveryEngineUntilItIsWithdrawn() {
        using var files = new TemporaryDirectory(prefix: "puck-trust-");
        var clone = Checkout(files: files, name: "clone");
        var worktree = Worktree(files: files, name: "branch", of: "clone", recorded: true);
        var trust = Trust(engine: "installed/versions/1.0.0", files: files);

        Assert.False(condition: trust.IsEnrolled(checkout: clone));
        _ = trust.Enroll(checkout: worktree);
        foreach (var checkout in new[] { clone, worktree }) {
            Assert.True(condition: Trust(engine: "another", files: files).IsEnrolled(checkout: checkout), userMessage: checkout);
        }
        Assert.False(condition: trust.IsEnrolled(checkout: Checkout(files: files, name: "stranger")));
        _ = Assert.ThrowsAny<ArgumentException>(testCode: () => trust.Enroll(checkout: files.PathOf(name: "installed")));
        trust.Withdraw(checkout: clone);
        Assert.False(condition: trust.IsEnrolled(checkout: worktree));
    }
    [Fact]
    public void ARepositoryThatIsGoneLeavesNoTrustBehindAtItsPath() {
        using var files = new TemporaryDirectory(prefix: "puck-trust-");
        var trust = Trust(engine: "engine", files: files);
        var gone = Checkout(files: files, name: "gone");

        _ = trust.Enroll(checkout: gone);
        Directory.Delete(path: gone, recursive: true);
        _ = trust.Enroll(checkout: Checkout(files: files, name: "kept"));
        // A download unpacked where the person's checkout used to be.
        Assert.False(condition: trust.IsEnrolled(checkout: Checkout(files: files, name: "gone")));
        Assert.True(condition: trust.IsEnrolled(checkout: files.PathOf(name: "kept")));
    }
    [Fact]
    public void ExtensionsComeFromBesideTheEngineItsCheckoutAndNamedFoldersAlone() {
        using var files = new TemporaryDirectory(prefix: "puck-trust-");
        var own = Checkout(files: files, name: "own");
        var stranger = Checkout(files: files, name: "stranger");
        var trust = Trust(engine: "own/bin", files: files);
        string[] hosts = [files.PathOf(name: Path.Combine("own", "bin", "extensions")), Path.Combine(path1: own, path2: "extensions")];

        Assert.Equal(actual: trust.ExtensionDirectories(named: []), expected: hosts);
        Assert.DoesNotContain(collection: trust.ExtensionDirectories(named: []), expected: Path.Combine(path1: Environment.CurrentDirectory, path2: "extensions"));
        // A command's own checkout adds to them only when it is enrolled.
        Assert.Equal(actual: trust.ExtensionDirectories(named: [], workingIn: Path.Combine(path1: stranger, path2: "worlds")), expected: hosts);
        _ = trust.Enroll(checkout: stranger);
        Assert.Equal(actual: trust.ExtensionDirectories(named: [], workingIn: Path.Combine(path1: stranger, path2: "worlds")), expected: [.. hosts, Path.Combine(path1: stranger, path2: "extensions")]);
        // A folder the person names is searched alone.
        Assert.Equal(actual: trust.ExtensionDirectories(named: [stranger]), expected: [stranger]);
    }
    [Fact]
    public void AListenerOpensOnlyWhereThePersonAllowedIt() {
        var asked = WorldFolderTrust.Listener(allowed: null, asked: "0.0.0.0:7777", howToAllow: "start it with --listen 0.0.0.0:7777");

        Assert.Null(@object: asked.Endpoint);
        Assert.Contains(actualString: asked.Withheld, expectedSubstring: "0.0.0.0:7777, which no one allowed; to allow them, start it with --listen 0.0.0.0:7777");
        Assert.Equal(actual: WorldFolderTrust.Listener(allowed: "127.0.0.1:5000", asked: "0.0.0.0:7777", howToAllow: string.Empty), expected: new WorldListener(Endpoint: "127.0.0.1:5000", Withheld: null));
        Assert.Equal(actual: WorldFolderTrust.Listener(allowed: null, asked: null, howToAllow: string.Empty), expected: default);
    }
    [Fact]
    public void NoSaveLandsInsideAnInstalledRelease() {
        using var files = new TemporaryDirectory(prefix: "puck-trust-");
        var trust = Trust(engine: "elsewhere", files: files);
        var installed = files.WriteText(name: "install/versions/1.2.0/worlds/starter/starter.puck", text: "installed");

        // A folder that only happens to be named versions is the person's own.
        Assert.True(condition: trust.MayWrite(path: installed, refusal: out _));
        _ = files.WriteText(name: "install/stub.json", text: "{}");
        Assert.False(condition: trust.MayWrite(path: installed, refusal: out var refusal));
        Assert.Contains(actualString: refusal, expectedSubstring: "the installed release 1.2.0");
        Assert.Contains(actualString: refusal, expectedSubstring: PuckPaths.Normalize(path: files.PathOf(name: "documents/Puck/worlds/starter/starter.puck")));
        // A file that does not exist yet, and the install's own state beside the versions, which no update deletes.
        Assert.False(condition: trust.MayWrite(path: files.PathOf(name: "install/versions/1.2.0/worlds/new.puck"), refusal: out _));
        Assert.True(condition: trust.MayWrite(path: files.PathOf(name: "install/state/world/own.puck"), refusal: out _));

        // The person's own folder reaching into the install through a link is judged by where the write lands.
        var link = files.PathOf(name: "mine");

        DirectoryLinks.Create(link: link, target: files.PathOf(name: "install/versions/1.2.0/worlds"));
        try {
            Assert.False(condition: trust.MayWrite(path: Path.Combine(path1: link, path2: "starter", path3: "starter.puck"), refusal: out _));
        } finally {
            DirectoryLinks.Remove(link: link);
        }
    }
}
