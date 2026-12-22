namespace Puck.Compiler;

/// <summary>Has .NET compile what a command will run, while the command still starts: each thread takes a small module of the standard library through every step of a check.</summary>
/// <remarks>
/// A command calls some ten thousand methods for the first time, a third of them versions of the library's generic types for a type of ours. Only
/// running the steps names those. The modules differ in what they use, so that the threads seldom wait for the same method.
/// </remarks>
static class Ahead {
    static readonly string[] Modules = ["rates", "chance", "integers", "sorts"];

    static readonly Lazy<Thread[]> threads = new(() => {
        var modules = Programs.StandardModules();
        if (modules.Count == 0) return [];
        Thread[] all = [.. Modules.Take(Environment.ProcessorCount - 1).Select(m => new Thread(() => Rehearse([modules[m]], null, null)) { IsBackground = true })];
        foreach (var t in all) t.Start();
        return all;
    });

    /// <summary>Begins on as many threads as the machine can spare, once in a process.</summary>
    public static void Start() => _ = threads.Value;

    /// <summary>
    /// Does the same for a check of <paramref name="paths"/>, if any: from nothing, which leaves <paramref name="pieces"/>, and with what <paramref name="shelf"/> keeps. Waits for the end of all.
    /// </summary>
    public static void Finish(string[] paths, Shelf shelf, Pieces pieces) {
        Start();
        if (paths.Length > 0) {
            Rehearse(paths, null, pieces);
            Rehearse(paths, shelf, pieces);
        }
        foreach (var t in threads.Value) t.Join();
    }

    /// <summary>Checks sources and tries their blocks. What comes of it is dropped, and so is a mistake in them: the command says what is wrong with the sources that it reads.</summary>
    static void Rehearse(string[] paths, Shelf? shelf, Pieces? pieces) {
        try {
            var files = Files.Find(paths);
            var root = Files.Root(files);
            new Trials().Try(new Session(shelf, pieces).Check([.. files.Select(f => Files.Read(root, f))]));
        } catch (Exception) {
        }
    }
}
