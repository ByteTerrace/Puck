namespace Puck.Laws;

// Points TMP, TEMP, and TMPDIR at this run's ignored `out/laws` directory for libraries and child processes.
// Cleanup on process exit is best-effort; later runs retry stale directories.
public static class Scratch {
    static int next;
    public static string Runs { get; } = Path.Combine(Paths.Root, "out", "laws");
    // Short name (OS prefix character + hex PID) to keep derived store paths brief.
    public static string Run { get; } = Begin();
    public static string Fresh(string name) => Directory.CreateDirectory(Path.Combine(Run, $"{Interlocked.Increment(ref next):x}", name)).FullName;

    static string Begin() {
        var system = OperatingSystem.IsWindows() ? 'w' : 'l';
        Directory.CreateDirectory(Runs);
        // Sweep stale directories with the same OS prefix; shared checkouts may hold runs from the other OS.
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
            return e is System.ComponentModel.Win32Exception;  // keep the directory if the OS cannot confirm exit
        }
    }

    // Deletes a directory with retries because recently exited processes can briefly hold handles.
    static void Remove(string directory, int tries) {
        for (var i = 1; ; i++) {
            try {
                Directory.Delete(directory, recursive: true);
                return;
            } catch (DirectoryNotFoundException) {
                return;
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                if (i == tries) {
                    return;  // left for the next run's sweep
                }
                Thread.Sleep(100);
            }
        }
    }
}
