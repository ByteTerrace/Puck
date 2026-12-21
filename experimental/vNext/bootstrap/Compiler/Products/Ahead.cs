namespace Puck.Compiler;

/// <summary>Has .NET compile what a command will run, while the command still starts: each thread takes a small module of the standard library through every step of a check.</summary>
/// <remarks>
/// A command calls some ten thousand methods for the first time, a third of them versions of the library's generic types for a type of ours. Only
/// running the steps names those. The modules differ in what they use, so that the threads seldom wait for the same method.
/// </remarks>
static class Ahead {
    static readonly string[] Modules = ["rates", "chance", "wholes", "sorts"];

    static readonly Lazy<Thread[]> threads = new(() => {
        Thread[] all = [.. Modules.Take(Environment.ProcessorCount - 1).Select(m => new Thread(() => Rehearse(m)) { IsBackground = true })];
        foreach (var t in all) t.Start();
        return all;
    });

    /// <summary>Begins on as many threads as the machine can spare, once in a process.</summary>
    public static void Start() => _ = threads.Value;

    /// <summary>Begins and waits for the end.</summary>
    public static void Finish() {
        foreach (var t in threads.Value) t.Join();
    }

    /// <summary>Checks a module from nothing and tries its blocks. What comes of it is dropped, and so is a mistake in it: the command says what is wrong with the sources that it reads.</summary>
    static void Rehearse(string module) {
        if (Programs.Standard is not { } standard) return;
        try {
            new Trials().Try(new Session().Check([Files.Read(standard, Path.Combine(standard, module + ".puck"))]));
        } catch (Exception) {
        }
    }
}
