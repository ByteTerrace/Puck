namespace Puck.Laws;

// Where the laws write everything: out/laws/<run> of the checkout that runs them, which git ignores, and which goes when the run ends.
// The runner makes it this process's temporary directory before any law runs, so whatever asks the system for one, a library's file or a
// program a law starts, lands there too, and a law that needs a directory asks Fresh. Nothing goes to the machine's own.
public static class Scratch {
    static int next;
    // Every run's directory lies here.
    public static string Runs { get; } = Path.Combine(Paths.Root, "out", "laws");
    // This run's. Its name is short, since a store's paths grow from it: the system's letter and the process's number.
    public static string Run { get; } = Begin();
    // An empty directory of this run, by its name.
    public static string Fresh(string name) => Directory.CreateDirectory(Path.Combine(Run, $"{Interlocked.Increment(ref next):x}", name)).FullName;

    static string Begin() {
        var system = OperatingSystem.IsWindows() ? 'w' : 'l';
        Directory.CreateDirectory(Runs);
        // What a run that was killed left: its process is gone. A checkout on a Windows disk may hold the other system's runs, whose numbers say nothing here.
        foreach (var old in Directory.GetDirectories(Runs, $"{system}*")) {
            if (int.TryParse(Path.GetFileName(old)[1..], System.Globalization.NumberStyles.HexNumber, null, out var id) && (id == Environment.ProcessId || !Alive(id))) {
                Remove(old, 1);
            }
        }
        var mine = Path.Combine(Runs, $"{system}{Environment.ProcessId:x}");
        Directory.CreateDirectory(mine);
        foreach (var name in new[] { "TMP", "TEMP", "TMPDIR" }) Environment.SetEnvironmentVariable(name, mine);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Remove(mine, 20);
        return mine;
    }

    static bool Alive(int id) {
        try {
            using var p = System.Diagnostics.Process.GetProcessById(id);
            return !p.HasExited;
        } catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) {
            return e is System.ComponentModel.Win32Exception;  // there, and not ours to ask about
        }
    }

    // Removes a directory. A program that has just ended may hold its file a moment longer.
    static void Remove(string directory, int tries) {
        for (var i = 1; ; i++) {
            try {
                Directory.Delete(directory, recursive: true);
                return;
            } catch (DirectoryNotFoundException) {
                return;
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                if (i == tries) {
                    return;  // the next run's sweep takes it
                }
                Thread.Sleep(100);
            }
        }
    }
}
