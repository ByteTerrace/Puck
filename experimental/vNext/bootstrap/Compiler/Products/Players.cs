
namespace Puck.Compiler;

/// <summary>Makes what <c>puckc run</c> needs beside the author's worlds, or takes it from a build cache: the node and the launcher.</summary>
/// <remarks>Both use the standard library, which is compiled once for them. <see cref="Node"/> and <see cref="Launcher"/> may run at the same time.</remarks>
sealed class Players(string home, Shelf shelf) {
    static bool Windows => OperatingSystem.IsWindows();

    /// <summary>The standard library, compiled when the first of the others is not in the cache.</summary>
    readonly Lazy<Session> standard = new(() => {
        var session = new Session(shelf);
        // The programs that use the library report its mistakes.
        session.Compile(Read(home, Files.Find([Path.Combine(home, "src", "std")])), false);
        return session;
    });

    /// <summary>One session for the node with and without a window, which differ in one module.</summary>
    Session? nodes;

    Session Following() {
        var session = new Session(shelf);
        session.Follow(standard.Value);
        return session;
    }

    static Source[] Read(string home, IEnumerable<string> files) => [.. files.Select(f => Files.Read(home, f))];

    public static IEnumerable<string> StubSources(string home) {
        var src = Path.Combine(home, "src");
        var stub = Path.Combine(src, "stub");
        return new[] { stub, Path.Combine(stub, Windows ? "win" : "linux") }.SelectMany(dir => Directory.GetFiles(dir, "*.puck"))
            .Concat(Directory.GetFiles(Path.Combine(src, "std"), "*.puck", SearchOption.AllDirectories)).Order(StringComparer.Ordinal)
            .Where(f => Path.GetFileName(f) != "root.puck").Append(Path.Combine(stub, "test-root", "root.puck"));
    }

    internal static Source[] NodeSources(string home, bool headless, Func<Source, Source>? swap = null) {
        Source Scheduled(Source s) => headless && s.Path == "src/node/scheduler.puck"
            ? new Source(s.Path, s.Text.Replace("\n  Win()\n", "\n  Headless()\n", StringComparison.Ordinal).Replace("\n  Linux()\n", "\n  Headless()\n", StringComparison.Ordinal)) : s;
        return [.. Read(home, Files.Find(new[] { "node", "std", "os", "gpu" }.Select(d => Path.Combine(home, "src", d)))).Select(Scheduled).Select(s => swap?.Invoke(s) ?? s)];
    }

    /// <summary>Returns the encoded plan of the node, and then the bytes of its artifacts. One call at a time.</summary>
    /// <param name="headless">Whether the node runs without a window.</param>
    public byte[][] Node(bool headless) {
        var sources = NodeSources(home, headless);
        return shelf.Whole(Windows ? "node for Windows" : "node for Linux", sources, () => {
            var made = (nodes ??= Following()).Compile(sources, true);
            if (!made.Succeeded) throw new IOException(string.Join('\n', made.Diagnostics));
            return made.Products.Select(p => p.Value).Prepend(made.Worlds.Single(w => w.World == (Windows ? "Windows" : "Linux")).Plan.Encode());
        });
    }

    /// <summary>Returns the bytes of the launcher, an executable of this OS.</summary>
    public byte[] Launcher() {
        var sources = Read(home, StubSources(home));
        return shelf.Whole("launcher", sources, () =>
            Program.Linked(Following(), sources, Windows ? ExecutablePlatform.Windows : ExecutablePlatform.Linux, false, [], null) is { } made
                ? [made.Bytes] : throw new IOException("Failed to link the launcher executable"))[0];
    }

    /// <summary>Fills <see cref="Shelf.Ahead"/> with the front end's machine code, both nodes, the launcher and the standard library, and deletes what other builds of the compiler left there.</summary>
    public static void Ahead() {
        var home = Programs.Home() ?? Programs.Home(AppContext.BaseDirectory) ?? throw new IOException("Cannot locate the vNext checkout for the launcher and node. Run `puckc ahead` from the checkout.");
        var folder = Directory.CreateDirectory(Shelf.Ahead);
        foreach (var other in folder.Parent!.GetDirectories().Where(d => d.Name != folder.Name)) other.Delete(true);
        Front.Only = folder.FullName;
        Front.Ready();
        // Nothing is taken from the caches of other commands: they are deleted at any time, and this one has to be whole.
        var shelf = new Shelf(folder.FullName);
        var players = new Players(home, shelf);
        Parallel.Invoke(() => {
            foreach (var headless in (bool[])[false, true]) players.Node(headless);
        }, () => players.Launcher());
        shelf.Write();
    }
}
