namespace Puck.Cli;

/// <summary>
/// Finds the program a command line names the way the shell it was typed in would: the first match along PATH.
/// <see cref="System.Diagnostics.Process"/> searches elsewhere first. Windows looks in the running program's directory, the
/// working directory and the system directory before PATH, so <c>bash</c> named from Git Bash starts WSL's
/// <c>System32\bash.exe</c>, where the caller's drive paths do not exist. .NET on Unix likewise tries the running program's
/// directory and the working directory first.
/// </summary>
public static class CommandPath {
    // The endings a Windows name may omit: the files Windows starts without a shell, in PATHEXT's own order.
    private static readonly string[] Startable = [".com", ".exe", ".bat", ".cmd"];

    /// <summary>Finds the program <paramref name="name"/> names along this process's PATH.</summary>
    /// <param name="name">A bare name, or a path, which resolves against the working directory.</param>
    /// <returns>The program's full path, or <see langword="null"/> when nothing startable has that name.</returns>
    public static string? Find(string name) => Find(name: name, path: Environment.GetEnvironmentVariable(variable: "PATH"));
    /// <summary>Finds the program <paramref name="name"/> names along an explicit search path.</summary>
    /// <param name="name">A bare name, or a path, which resolves against the working directory.</param>
    /// <param name="path">The directories a bare name is looked up in, separated as PATH is.</param>
    /// <returns>The program's full path, or <see langword="null"/> when nothing startable has that name.</returns>
    public static string? Find(string name, string? path) {
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: name);
        var directories = (IsPath(name: name)
            ? new[] { string.Empty }
            : (path ?? string.Empty).Split(options: StringSplitOptions.RemoveEmptyEntries, separator: Path.PathSeparator));
        var endings = ((OperatingSystem.IsWindows() && !Startable.Contains(comparer: StringComparer.OrdinalIgnoreCase, value: Path.GetExtension(path: name)))
            ? Startable
            : new[] { string.Empty });

        return directories
            .SelectMany(selector: directory => endings.Select(selector: ending => Path.GetFullPath(path: Path.Combine(path1: directory.Trim(trimChar: '"'), path2: (name + ending)))))
            .FirstOrDefault(predicate: Runs);
    }
    /// <summary>Returns whether a name spells a path, which no shell looks up along PATH.</summary>
    /// <param name="name">The name.</param>
    /// <returns><see langword="true"/> when the name holds a directory separator.</returns>
    public static bool IsPath(string name) => (name.Contains(value: Path.DirectorySeparatorChar) || name.Contains(value: Path.AltDirectorySeparatorChar));
    /// <summary>Returns whether a program is a batch file, whose arguments <c>cmd.exe</c> parses a second time.</summary>
    /// <param name="program">The program's path.</param>
    /// <returns><see langword="true"/> for a <c>.bat</c> or <c>.cmd</c> file on Windows.</returns>
    public static bool IsBatch(string program) => (OperatingSystem.IsWindows() && (Path.GetExtension(path: program).ToLowerInvariant() is ".bat" or ".cmd"));

    private static bool Runs(string path) =>
        (File.Exists(path: path) && (OperatingSystem.IsWindows() || ((File.GetUnixFileMode(path: path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0)));
}
