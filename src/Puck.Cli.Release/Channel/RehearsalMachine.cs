using System.Diagnostics;
using System.Globalization;
using Puck.Assets;

namespace Puck.Cli.Channel;

/// <summary>A program the rehearsal started on a machine and left running.</summary>
/// <param name="Process">This machine's end of it.</param>
/// <param name="Output">What it wrote so far, both streams.</param>
internal sealed record RehearsalProgram(Process Process, Func<string> Output);
/// <summary>A machine a player release is rehearsed on: this one with none of its developer's environment, or another reached
/// through a command, such as a WSL distribution or a container that has never seen Puck. Every path is the machine's
/// own.</summary>
internal abstract class RehearsalMachine {
    /// <summary>Gets the platform the machine installs.</summary>
    public abstract string Rid { get; }
    /// <summary>Gets the folder the rehearsal may write, made anew for it.</summary>
    public abstract string Folder { get; }
    /// <summary>Gets whether the machine is the rehearsal's own, so an install may also make icons there.</summary>
    public abstract bool IsDisposable { get; }

    /// <summary>Returns the address the machine reaches this one at.</summary>
    /// <param name="port">The port a server listens on here.</param>
    /// <returns>The address.</returns>
    public abstract string AddressOf(int port);
    /// <summary>Deletes a file or a folder, if it is there.</summary>
    /// <param name="path">The path.</param>
    public abstract void Delete(string path);
    /// <summary>Returns one line for each file under a folder, its relative path and its content's hash, in order.</summary>
    /// <param name="path">The folder.</param>
    /// <returns>The lines, none for a missing folder.</returns>
    public abstract string Digest(string path);
    /// <summary>Ends every process whose command line names a text, at once and without asking it.</summary>
    /// <param name="text">The text.</param>
    public abstract void Kill(string text);
    /// <summary>Stops every process whose command line names a text from running, or lets it go on: what a sleeping machine
    /// looks like to a program.</summary>
    /// <param name="text">The text.</param>
    /// <param name="stopped">Whether to stop it.</param>
    /// <returns>Whether the machine can do that.</returns>
    public abstract bool Freeze(string text, bool stopped);
    /// <summary>Reads a text file.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The text, or <see langword="null"/> when there is no such file.</returns>
    public abstract string? Read(string path);
    /// <summary>Writes a text file and the folders above it.</summary>
    /// <param name="path">The path.</param>
    /// <param name="text">The text.</param>
    /// <param name="executable">Whether it is a program.</param>
    public abstract void Write(string path, string text, bool executable = false);
    /// <summary>Joins path segments as the machine spells them.</summary>
    /// <param name="segments">The segments.</param>
    /// <returns>The path.</returns>
    public abstract string Join(params string[] segments);
    /// <summary>Starts a program with the rehearsal's environment and leaves it running.</summary>
    /// <param name="program">The program's path.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>The running program.</returns>
    public abstract RehearsalProgram Start(string program, params string[] arguments);
    /// <summary>Runs a program to its end.</summary>
    /// <param name="program">The program's path.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>Its exit code and everything it wrote.</returns>
    /// <exception cref="TimeoutException">It did not end within ten minutes.</exception>
    public (int ExitCode, string Output) Run(string program, params string[] arguments) => Finish(running: Start(arguments: arguments, program: program));
    /// <summary>Waits for a started program to end.</summary>
    /// <param name="running">The program.</param>
    /// <returns>Its exit code and everything it wrote.</returns>
    /// <exception cref="TimeoutException">It did not end within ten minutes.</exception>
    public static (int ExitCode, string Output) Finish(RehearsalProgram running) {
        using var process = running.Process;

        if (!process.WaitForExit(timeout: TimeSpan.FromMinutes(minutes: 10))) {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException(message: $"a program did not end within ten minutes; it wrote: {running.Output()}");
        }
        // The overload without a deadline also waits for the last of the output.
        process.WaitForExit();
        return (process.ExitCode, running.Output());
    }

    /// <summary>Starts a process of this machine and gathers what it writes.</summary>
    /// <param name="startInfo">How to start it.</param>
    /// <returns>The running program.</returns>
    protected static RehearsalProgram StartHere(ProcessStartInfo startInfo) {
        var lines = new System.Text.StringBuilder();

        void Gather(object _, DataReceivedEventArgs line) {
            lock (lines) { if (line.Data is { } text) { _ = lines.AppendLine(value: text); } }
        }

        startInfo.CreateNoWindow = true;
        startInfo.RedirectStandardError = true;
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.UseShellExecute = false;
        var process = (Process.Start(startInfo: startInfo) ?? throw new InvalidOperationException(message: $"{startInfo.FileName} did not start"));

        process.ErrorDataReceived += Gather;
        process.OutputDataReceived += Gather;
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();
        process.StandardInput.Close();
        return new RehearsalProgram(Output: () => { lock (lines) { return lines.ToString(); } }, Process: process);
    }
}
/// <summary>This Windows machine, as a player's would be: no .NET, no tools and no variable of the developer's reach a
/// program, and nothing is written outside the rehearsal's folder, so no icon is made.</summary>
internal sealed class LocalRehearsalMachine(string folder) : RehearsalMachine {
    private static readonly string[] Kept = ["SystemRoot", "SystemDrive", "windir", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "USERNAME", "ComSpec", "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE", "ProgramData"];

    public override string Folder => folder;
    public override bool IsDisposable => false;
    public override string Rid => "win-x64";

    public override string AddressOf(int port) => string.Create(provider: CultureInfo.InvariantCulture, handler: $"http://127.0.0.1:{port}");
    public override void Delete(string path) {
        if (Directory.Exists(path: path)) { Puck.Confinement.ConfinedDirectory.RemoveTree(path: path); } else if (File.Exists(path: path)) { File.Delete(path: path); }
    }
    public override string Digest(string path) => (Directory.Exists(path: path)
        ? string.Join(separator: '\n', values: Directory.EnumerateFiles(path: path, searchOption: SearchOption.AllDirectories, searchPattern: "*").Select(selector: file => $"{Puck.Abstractions.PuckPaths.Relative(path: file, relativeTo: path)} {ContentPin.OfFile(path: file)}").Order(comparer: StringComparer.Ordinal))
        : string.Empty);
    public override bool Freeze(string text, bool stopped) => false;
    public override string Join(params string[] segments) => Path.Combine(paths: segments);
    // The rehearsal's programs run from its own folder, which is what tells them apart from any other Puck on this machine.
    public override void Kill(string text) {
        foreach (var process in Process.GetProcesses()) {
            using (process) {
                try {
                    if ((process.MainModule?.FileName is { } image) && Puck.Abstractions.PuckPaths.IsWithin(path: image, root: folder) && image.Contains(comparisonType: StringComparison.OrdinalIgnoreCase, value: text)) { process.Kill(); process.WaitForExit(); }
                } catch (Exception exception) when ((exception is System.ComponentModel.Win32Exception or InvalidOperationException)) { }
            }
        }
    }
    public override string? Read(string path) => (File.Exists(path: path) ? File.ReadAllText(path: path) : null);
    public override RehearsalProgram Start(string program, params string[] arguments) {
        if ((Path.GetFileName(path: program) == "Puck.Launcher.Setup.exe") &&
            !arguments.Contains(value: "--report") && !arguments.Contains(value: "--no-shortcuts")) {
            throw new InvalidOperationException(message: "A Windows rehearsal must leave the host's shortcuts and uninstall entry alone.");
        }
        var startInfo = new ProcessStartInfo(arguments: arguments, fileName: program) { WorkingDirectory = folder };
        var own = startInfo.Environment.ToDictionary(comparer: StringComparer.OrdinalIgnoreCase, elementSelector: static pair => pair.Value, keySelector: static pair => pair.Key);
        var temporary = Directory.CreateDirectory(path: Path.Combine(path1: folder, path2: "temp")).FullName;

        startInfo.Environment.Clear();
        foreach (var name in Kept) { if (own.TryGetValue(key: name, value: out var value)) { startInfo.Environment[name] = value; } }
        startInfo.Environment["PATH"] = $"{Path.Combine(path1: folder, path2: "path")};{Environment.SystemDirectory}";
        startInfo.Environment["TEMP"] = temporary;
        startInfo.Environment["TMP"] = temporary;
        // The installer unpacks what it carries here, as a player's does under their own profile.
        startInfo.Environment["DOTNET_BUNDLE_EXTRACT_BASE_DIR"] = temporary;
        return StartHere(startInfo: startInfo);
    }
    public override void Write(string path, string text, bool executable = false) {
        Directory.CreateDirectory(path: Path.GetDirectoryName(path: path)!);
        File.WriteAllText(contents: text, path: path);
    }
}
/// <summary>A Linux machine reached through a command that runs a shell there, such as <c>wsl -d puck-clean --</c> or
/// <c>docker exec -i puck-clean</c>.</summary>
internal sealed class LinuxRehearsalMachine : RehearsalMachine {
    private readonly string m_host;
    private readonly string[] m_prefix;

    /// <summary>Connects to the machine.</summary>
    /// <param name="prefix">The command, split at spaces.</param>
    /// <param name="host">The address it reaches this machine at, or <see langword="null"/> to take its default
    /// gateway.</param>
    /// <exception cref="InvalidOperationException">The command runs no shell there.</exception>
    public LinuxRehearsalMachine(string prefix, string? host) {
        m_prefix = prefix.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: ' ');
        Folder = Shell(script: "printf %s \"$HOME\"").Trim();
        m_host = (host ?? Shell(script: "ip route show default | awk '{print $3; exit}'").Trim());
    }

    public override string Folder { get; }
    public override bool IsDisposable => true;
    public override string Rid => "linux-x64";

    public override string AddressOf(int port) => string.Create(provider: CultureInfo.InvariantCulture, handler: $"http://{m_host}:{port}");
    public override void Delete(string path) => _ = Shell(script: $"rm -rf -- {Quoted(text: path)}");
    public override string Digest(string path) => Shell(script: $"cd {Quoted(text: path)} 2>/dev/null && find . -type f -print0 | LC_ALL=C sort -z | xargs -0 -r sha256sum || true").Trim();
    public override bool Freeze(string text, bool stopped) { _ = Shell(script: $"pkill -{(stopped ? "STOP" : "CONT")} -f -- {Quoted(text: Pattern(text: text))} || true"); return true; }
    public override string Join(params string[] segments) => string.Join(separator: '/', values: segments);
    public override void Kill(string text) => _ = Shell(script: $"pkill -KILL -f -- {Quoted(text: Pattern(text: text))} || true");
    public override string? Read(string path) => ((Shell(script: $"if [ -f {Quoted(text: path)} ]; then echo y; cat -- {Quoted(text: path)}; else echo n; fi") is ['y', '\n', .. var text]) ? text : null);
    public override RehearsalProgram Start(string program, params string[] arguments) => StartHere(startInfo: Command(script: $"export PATH={Quoted(text: $"{Folder}/path")}:/usr/bin:/bin; exec {string.Join(separator: ' ', values: arguments.Prepend(element: program).Select(selector: Quoted))}"));
    public override void Write(string path, string text, bool executable = false) =>
        _ = Shell(script: $"mkdir -p \"$(dirname -- {Quoted(text: path)})\" && printf %s {Quoted(text: text)} > {Quoted(text: path)}{(executable ? $" && chmod +x {Quoted(text: path)}" : string.Empty)}");
    /// <summary>Runs a shell script there.</summary>
    /// <param name="script">The script.</param>
    /// <returns>Its standard output and error.</returns>
    /// <exception cref="InvalidOperationException">It failed.</exception>
    public string Shell(string script) {
        var (exitCode, output) = Finish(running: StartHere(startInfo: Command(script: script)));

        return ((exitCode == 0) ? output.ReplaceLineEndings(replacementText: "\n") : throw new InvalidOperationException(message: $"the machine answered {exitCode}: {output}"));
    }

    private static string Quoted(string text) => $"'{text.Replace(comparisonType: StringComparison.Ordinal, newValue: "'\\''", oldValue: "'")}'";
    // A pattern that does not match the very command that carries it.
    private static string Pattern(string text) => $"[{text[0]}]{System.Text.RegularExpressions.Regex.Escape(str: text[1..])}";
    // The script travels encoded: the command in front (wsl.exe above all) reads quotes and dollar signs its own way.
    private ProcessStartInfo Command(string script) => new(arguments: [.. m_prefix.Skip(count: 1), "sh", "-c", $"echo {Convert.ToBase64String(inArray: System.Text.Encoding.UTF8.GetBytes(s: script))}|base64 -d>/tmp/puck-step.$$;. /tmp/puck-step.$$"], fileName: m_prefix[0]);
}
