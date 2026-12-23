using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Puck.Formats;

namespace Puck.Compiler;

/// <summary>
/// A process of puckc that a command leaves behind, and that answers the commands after it. .NET has compiled the compiler there already, which
/// is most of what a short command takes in a process of its own.
/// </summary>
/// <remarks>
/// <para>It answers a command as a new process does: with a new session, from the files as they are then and the build cache. Between commands it
/// keeps the <see cref="Pieces"/> of single functions, as a session does between saves. It takes one command at a time. While it is at work or not ready, or if it ends before it has answered, the command does its own work.</para>
/// <para>There is one for each checkout and build of the compiler. It runs from a copy, so that a build can replace the compiler, and holds nothing
/// open in the checkout. It ends when nobody has asked for <see cref="Idle"/>, and soon after its compiler was built again or its checkout is gone.</para>
/// </remarks>
static class Standby {
    /// <summary>The verb by which puckc starts itself for this; it is no part of the command line.</summary>
    public const string Verb = "--standby";
    /// <summary>The environment variable that has a command do its own work and leave nothing behind.</summary>
    public const string Alone = "PUCK_ALONE";
    static readonly TimeSpan Idle = TimeSpan.FromMinutes(5);
    /// <summary>The bytes that it may keep on its heap while it waits. Past that it forgets <see cref="pieces"/>. The sources of a world and what is known of their functions take about half.</summary>
    const long MostAtRest = 96L << 20;
    /// <summary>How often it looks whether it still has a use, and how long the command has to read the end of its answer.</summary>
    static readonly TimeSpan Look = TimeSpan.FromSeconds(5);
    /// <summary>How long the copy of a compiler that no command uses any more is kept.</summary>
    static readonly TimeSpan Old = TimeSpan.FromDays(1);

    /// <summary>Whether a command can be answered there: it compiles, ends by itself and measures nothing.</summary>
    static bool Takes(string[] args) => Front.From is null && Environment.GetEnvironmentVariable(Program.InCSharp) is null && args is ["check" or "build" or "compose" or "link" or "ask" or "reference" or "rename" or "change" or "move", _, ..] && Environment.GetEnvironmentVariable(Alone) is not { Length: > 0 };

    /// <summary>The name of the process for a checkout: all that an answer depends on beside the command line, the working directory and the files.</summary>
    internal static string Name(string home) => $"puckc-{Digest.Of(new ByteWriter().D(CompilerIdentity.Running).Str(home).Str(CallRecords.FolderOf(home)).ToArray()).ToString()[..32]}";

    /// <summary>
    /// The pipe of the process with that name. On Linux it is a socket, by default in the folder that `TMPDIR` names. The path of a socket has at most 107 bytes,
    /// and two commands can have different folders there, so this one names its place itself.
    /// </summary>
    static string Pipe(string name) => OperatingSystem.IsWindows() ? name : $"/tmp/{name}";

    /// <summary>Whether a process stays for a checkout. It may not be ready yet, or at work.</summary>
    internal static bool Stands(string name) {
        if (!Mutex.TryOpenExisting(name, out var one)) return false;
        one.Dispose();
        return true;
    }

    // ---- the command

    /// <summary>Has the process that stays answer a command given in <paramref name="directory"/>, and says what it says. Returns the exit code, or null if this process has to do the work.</summary>
    public static int? Answer(string[] args, string directory, TextWriter output, TextWriter error) {
        if (!Takes(args) || Programs.Home(directory) is not { } home || Name(home) is var name && !Stands(name)) return null;
        try {
            using var pipe = new NamedPipeClientStream(".", Pipe(name), PipeDirection.InOut, PipeOptions.CurrentUserOnly);
            pipe.Connect(0);
            var (to, from) = (new BinaryWriter(new BufferedStream(pipe)), new BinaryReader(pipe));
            to.Write(directory);
            to.Write(args.Length);
            foreach (var a in args) to.Write(a);
            to.Flush();
            // Nothing is said before all is there, so that a command whose answer breaks off can begin again. What `ask` says is of use line by line, and `Say` leaves out what was said.
            var said = new List<(TextWriter To, string Text)>();
            while (from.ReadByte() is not 0 and var stream) {
                var (writer, text) = (stream == 1 ? output : error, from.ReadString());
                if (args[0] != "ask") {
                    said.Add((writer, text));
                    continue;
                }
                writer.Write(text);
                if (stream == 1) begun++;
            }
            var exit = from.ReadInt32();
            foreach (var (writer, text) in said) writer.Write(text);
            return exit;
        } catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) {
            return null;
        }
    }

    /// <summary>The texts that <see cref="Answer"/> wrote of an answer that broke off.</summary>
    static int begun;

    /// <summary>Writes a line of a command that began again, unless the process that stays said it before it broke off.</summary>
    internal static void Say(string line) {
        if (begun > 0) begun--;
        else Console.WriteLine(line);
    }

    /// <summary>Starts the process that stays, unless there is one or the command is none for it. What keeps it from starting is no fault of the command.</summary>
    public static void Leave(string[] args, string directory) {
        if (!Takes(args) || Programs.Home(directory) is not { } home || Stands(Name(home))) return;
        try {
            if (CompilerIdentity.Images(AppContext.BaseDirectory) is not { } images || Copied(images) is not { } copy) return;
            // Whoever started this command may read its output to the end, and the end comes when no process holds it open.
            if (OperatingSystem.IsWindows()) {
                foreach (var which in (int[])[-10, -11, -12]) SetHandleInformation(GetStdHandle(which), 1, 0);
            }
            // Only `check` takes nothing but paths and switches.
            var paths = args[0] == "check" ? args[1..].Where(a => !a.StartsWith("--", StringComparison.Ordinal)) : [];
            var start = MachineTrials.Itself(copy, [Verb, typeof(Standby).Assembly.Location, directory, .. paths], stays: true);
            start.Environment["DOTNET_gcServer"] = "0";
            start.WorkingDirectory = Path.GetDirectoryName(copy);
            start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
            using var process = Process.Start(start);
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or BadImageFormatException or System.ComponentModel.Win32Exception) {
        }
    }

    [DllImport("kernel32")] static extern nint GetStdHandle(int which);
    [DllImport("kernel32")] static extern bool SetHandleInformation(nint handle, uint mask, uint flags);

    /// <summary>Copies the running compiler to the user's own data, removes copies that are <see cref="Old"/>, and returns the path of the program. Null for a user without such a place.</summary>
    static string? Copied(IReadOnlyDictionary<string, byte[]> images) {
        if (Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create) is not { Length: > 0 } data) return null;
        var all = Path.Combine(data, "puckc");
        var folder = Directory.CreateDirectory(Path.Combine(all, CompilerIdentity.Running.ToString())).FullName;
        foreach (var (name, image) in images) {
            if (Path.Combine(folder, name + ".dll") is var file && !File.Exists(file)) Files.Whole(file, image);
        }
        const string Settings = "puckc.runtimeconfig.json";
        if (Path.Combine(folder, Settings) is var settings && !File.Exists(settings)) Files.Whole(settings, File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, Settings)));
        Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);
        foreach (var old in new DirectoryInfo(all).GetDirectories().Where(d => d.LastWriteTimeUtc < DateTime.UtcNow - Old)) {
            try {
                old.Delete(true);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                // A process still runs from it. What was deleted of it is copied again when it is wanted.
            }
        }
        return Path.Combine(folder, typeof(Standby).Assembly.GetName().Name + ".dll");
    }

    // ---- the process that stays

    /// <summary>What the commands so far have learned of single functions. Each is known by all that it depends on, so commands for different programs share them.</summary>
    static Pieces pieces = new();

    /// <summary>Answers commands for the checkout around <paramref name="directory"/> until there is no more use for it.</summary>
    /// <param name="original">The compiler that this process is a copy of.</param>
    /// <param name="directory">The working directory of the command that left this process.</param>
    /// <param name="paths">What that command checked, and the next one is likely to check again.</param>
    public static int Stay(string original, string directory, string[] paths) {
        if (Programs.Home(directory) is not { } home) return 0;
        using var only = new Mutex(false, Name(home), out var first);
        if (!first) return 0;
        var built = File.GetLastWriteTimeUtc(original);
        // The standard library is found once in a process, from the working directory.
        Environment.CurrentDirectory = directory;
        Ahead.Finish(paths, Shelf.Of(""), pieces);
        using var pipe = new NamedPipeServerStream(Pipe(Name(home)), PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        while (true) {
            // A working directory in the checkout would keep Windows from deleting it.
            Environment.CurrentDirectory = AppContext.BaseDirectory;
            var asked = pipe.WaitForConnectionAsync();
            var rests = false;
            for (var since = Stopwatch.GetTimestamp(); !asked.Wait(Look); rests = true) {
                if (Stopwatch.GetElapsedTime(since) > Idle || File.GetLastWriteTimeUtc(original) != built || !Directory.Exists(home)) return 0;
                if (!rests) Rest();
            }
            try {
                Reply(pipe);
            } catch (IOException) {
                // The command ended before it had its answer.
            }
            pipe.Disconnect();
        }
    }

    /// <summary>Gives back the memory that only the last commands needed.</summary>
    static void Rest() {
        MachineTrials.Rest();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive);
        if (GC.GetTotalMemory(false) <= MostAtRest) return;
        pieces = new();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive);
    }

    static void Reply(NamedPipeServerStream pipe) {
        var (from, to) = (new BinaryReader(pipe), new BinaryWriter(new BufferedStream(pipe)));
        Environment.CurrentDirectory = from.ReadString();
        var args = new string[from.ReadInt32()];
        for (var i = 0; i < args.Length; i++) args[i] = from.ReadString();
        // The command says nothing more, so this read ends when its process does. Then its work here ends as well.
        var answered = false;
        var gone = pipe.ReadAsync(new byte[1]).AsTask().ContinueWith(_ => {
            if (!Volatile.Read(ref answered)) Environment.Exit(1);
        });
        var (output, error) = (Console.Out, Console.Error);
        int exit;
        try {
            Console.SetOut(new Told(to, 1));
            Console.SetError(new Told(to, 2));
            exit = Program.Run(args, pieces);
        } finally {
            Console.SetOut(output);
            Console.SetError(error);
        }
        Volatile.Write(ref answered, true);
        to.Write((byte)0);
        to.Write(exit);
        to.Flush();
        gone.Wait(Look);
    }

    /// <summary>Writes what a command says into its answer, each text after the number of its stream.</summary>
    sealed class Told(BinaryWriter to, byte stream) : TextWriter {
        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value) => Write(value.ToString());
        public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));
        public override void Write(string? value) {
            lock (to) {
                to.Write(stream);
                to.Write(value ?? "");
            }
        }
        public override void WriteLine(string? value) {
            lock (to) {
                Write(value + NewLine);
                to.Flush();
            }
        }
    }
}
